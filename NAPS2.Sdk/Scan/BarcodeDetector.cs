using NAPS2.Images.Bitwise;
using ZXing;
using ZXing.Common;

namespace NAPS2.Scan;

/// <summary>
/// A wrapper around the ZXing library that detects patch-t and other barcodes.
/// http://www.alliancegroup.co.uk/patch-codes.htm
/// </summary>
internal static class BarcodeDetector
{
    // Equivalent to an A4 page at 200 dpi
    private const int MAX_PIXELS_TO_ENLARGE = 4_000_000;

    private const int MAX_ENLARGED_PIXELS = 16_000_000;

    private static readonly double[] EnlargedScales = [2, 2.67, 1.75];

    private static readonly BarcodeFormat PATCH_T_FORMAT = BarcodeFormat.CODE_39;

    public static Barcode Detect(IMemoryImage image, BarcodeDetectionOptions options)
    {
        // TODO: Probably shouldn't have DetectBarcodes be in the options class? The call shouldn't happen at all.
        if (!options.DetectBarcodes)
        {
            return Barcode.NoDetection;
        }

        var zxingOptions = options.ZXingOptions ?? new DecodingOptions
        {
            TryHarder = true,
            PossibleFormats = options.PatchTOnly ? [PATCH_T_FORMAT] : null
        };
        var reader = new BarcodeReader<IMemoryImage>(x => new MemoryImageLuminanceSource(x))
        {
             Options = zxingOptions
        };
        var result = reader.Decode(image);
        return new Barcode(true, result != null, result?.Text);
    }

    /// <summary>
    /// Gets all the QR codes in the image.
    /// </summary>
    public static IReadOnlyList<QrCode> DetectQrCodes(IMemoryImage image)
    {
        var qrCodes = DetectQrCodesAtOriginalSize(image);
        if (qrCodes.Count == 0 && (long) image.Width * image.Height > MAX_PIXELS_TO_ENLARGE)
        {
            // At higher resolutions the noise can be a problem, and it's removed by making the image smaller
            var scale = Math.Sqrt(MAX_PIXELS_TO_ENLARGE / ((double) image.Width * image.Height)) * 0.99;
            using var reduced = image.Clone().PerformTransform(new ScaleTransform(scale));
            return DetectQrCodes(reduced);
        }
        // With ~2 pixels per module ZXing often can't find or read the QR code, but it can if the image is larger. How the
        // pixels are combined at each size also matters if the image is blurry or has noise.
        foreach (var scale in EnlargedScales)
        {
            if (qrCodes.Count > 0) break;
            if (image.Width * scale * image.Height * scale > MAX_ENLARGED_PIXELS) continue;
            using var scaled = image.Clone().PerformTransform(new ScaleTransform(scale));
            qrCodes = DetectQrCodesAtOriginalSize(scaled);
        }
        return qrCodes;
    }

    private static IReadOnlyList<QrCode> DetectQrCodesAtOriginalSize(IMemoryImage image)
    {
        var reader = new BarcodeReader<IMemoryImage>(x => new MemoryImageLuminanceSource(x))
        {
            Options = new DecodingOptions
            {
                TryHarder = true,
                PossibleFormats = [BarcodeFormat.QR_CODE]
            }
        };
        var results = reader.DecodeMultiple(image);
        if (results == null)
        {
            var single = reader.Decode(image) ?? LowResolutionQrDecoder.Decode(new MemoryImageLuminanceSource(image));
            results = single == null ? [] : [single];
        }
        return results.Where(x => !string.IsNullOrEmpty(x.Text)).GroupBy(x => x.Text)
            .Select(x => new QrCode(x.Key, GetRotation(x.First()))).ToList();
    }

    private static int GetRotation(Result result)
    {
        // The points are the bottom left, top left and top right corners
        if (result.ResultPoints is not { Length: >= 3 } points) return 0;
        var angle = Math.Atan2(points[2].Y - points[1].Y, points[2].X - points[1].X) * 180 / Math.PI;
        return ((int) Math.Round(angle / 90) * 90 + 360) % 360;
    }

    private class MemoryImageLuminanceSource : LuminanceSource
    {
        public MemoryImageLuminanceSource(IMemoryImage image)
            : base(image.Width, image.Height)
        {
            var dstPixelInfo = new PixelInfo(image.Width, image.Height, SubPixelType.Gray);
            var matrix = new byte[dstPixelInfo.Length];
            new CopyBitwiseImageOp().Perform(image, matrix, dstPixelInfo);
            Matrix = matrix;
        }

        public override byte[] getRow(int y, byte[]? row)
        {
            row ??= new byte[Width];
            Array.Copy(Matrix, y * Width, row, 0, Width);
            return row;
        }

        public override byte[] Matrix { get; }
    }
}

/// <summary>
/// A QR code detected in an image. Rotation is how much it's rotated clockwise, as a multiple of 90 degrees.
/// </summary>
internal record QrCode(string Text, int Rotation);
