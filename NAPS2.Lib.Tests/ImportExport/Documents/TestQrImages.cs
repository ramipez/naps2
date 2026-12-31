using NAPS2.Images.Bitwise;
using NAPS2.Scan;
using ZXing;
using ZXing.Common;

namespace NAPS2.Lib.Tests.ImportExport.Documents;

internal static class TestQrImages
{
    /// <summary>
    /// Creates a page with the provided QR codes, one below the other.
    /// </summary>
    public static ProcessedImage Create(ScanningContext scanningContext, params string[] qrCodes)
    {
        var image = scanningContext.ImageContext.Create(600, 600 * qrCodes.Length, ImagePixelFormat.RGB24);
        new FillColorImageOp(255, 255, 255, 255).Perform(image);
        foreach (var (qrCode, i) in qrCodes.Select((x, i) => (x, i)))
        {
            var matrix = new MultiFormatWriter().encode(qrCode, BarcodeFormat.QR_CODE, 400, 400);
            var pixels = new byte[400 * 400 * 3];
            for (int p = 0; p < pixels.Length; p++)
            {
                pixels[p] = (byte) (matrix[p / 3 % 400, p / 3 / 400] ? 0 : 255);
            }
            new CopyBitwiseImageOp { DestXOffset = 100, DestYOffset = 100 + 600 * i }
                .Perform(pixels, new PixelInfo(400, 400, SubPixelType.Rgb), image);
        }
        return scanningContext.CreateProcessedImage(image);
    }
}
