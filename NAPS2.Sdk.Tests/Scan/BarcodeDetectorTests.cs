using NAPS2.Images.Bitwise;
using NAPS2.Scan;
using Xunit;
using ZXing;

namespace NAPS2.Sdk.Tests.Scan;

public class BarcodeDetectorTests : ContextualTests
{
    // Same length as the QR code of an invoice
    private static readonly string LongText = "https://example.com/?p=" + string.Concat(Enumerable.Repeat("aB3dE6gH9k", 28));

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void DetectQrCodes_Rotation(int rotation)
    {
        using var image = CreateQrImage("hola", 5, 0).PerformTransform(new RotationTransform(rotation));

        var qrCode = Assert.Single(BarcodeDetector.DetectQrCodes(image));

        Assert.Equal(new QrCode("hola", rotation), qrCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void DetectQrCodes_LowResolution(int rotation)
    {
        using var image = CreateQrImage(LongText, 1.9, 0.7).PerformTransform(new RotationTransform(rotation));

        var qrCode = Assert.Single(BarcodeDetector.DetectQrCodes(image));

        Assert.Equal(new QrCode(LongText, rotation), qrCode);
    }

    [Fact]
    public void DetectQrCodes_NoiseInHighResolutionPage()
    {
        // Like a page scanned at 300 dpi
        const int width = 2480, height = 3508;
        using var qrImage = CreateQrImage(LongText, 5, 0.7);
        var qrPixels = new byte[qrImage.Width * qrImage.Height];
        new CopyBitwiseImageOp().Perform(qrImage, qrPixels, new PixelInfo(qrImage.Width, qrImage.Height, SubPixelType.Gray));
        var random = new Random(1);
        var pixels = new byte[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            int x = i % width - 200, y = i / width - 2900;
            bool isQr = x >= 0 && y >= 0 && x < qrImage.Width && y < qrImage.Height;
            var color = 60 + (isQr ? qrPixels[y * qrImage.Width + x] : 245) * 0.65 + (random.NextDouble() - 0.5) * 160;
            pixels[i] = (byte) Math.Max(0, Math.Min(255, color));
        }
        using var image = ImageContext.Create(width, height, ImagePixelFormat.Gray8);
        new CopyBitwiseImageOp().Perform(pixels, new PixelInfo(width, height, SubPixelType.Gray), image);

        Assert.Equal(LongText, Assert.Single(BarcodeDetector.DetectQrCodes(image)).Text);
    }

    [Fact]
    public void DetectQrCodes_None()
    {
        Assert.Empty(BarcodeDetector.DetectQrCodes(LoadImage(ImageResources.dog)));
    }

    /// <summary>
    /// Creates an image similar to a scanned QR code, where the edges of the modules aren't aligned to the pixels.
    /// </summary>
    private IMemoryImage CreateQrImage(string text, double moduleSize, double skewDegrees)
    {
        const int samples = 6;

        var matrix = new MultiFormatWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0);
        int size = (int) (matrix.Width * moduleSize) + 60;
        var pixels = new byte[size * size * 3];
        double sin = Math.Sin(skewDegrees * Math.PI / 180), cos = Math.Cos(skewDegrees * Math.PI / 180);
        for (int i = 0; i < size * size; i++)
        {
            int dark = 0;
            for (int s = 0; s < samples * samples; s++)
            {
                // Each pixel also gets some light from the ones around it
                double x = i % size - 30.3 + (s % samples + 0.5) / samples * 1.6 - 0.3;
                double y = i / size - 30.3 + (s / samples + 0.5) / samples * 1.6 - 0.3;
                int moduleX = (int) Math.Floor((x * cos + y * sin) / moduleSize);
                int moduleY = (int) Math.Floor((y * cos - x * sin) / moduleSize);
                if (moduleX >= 0 && moduleY >= 0 && moduleX < matrix.Width && moduleY < matrix.Height &&
                    matrix[moduleX, moduleY])
                {
                    dark++;
                }
            }
            pixels[i * 3] = pixels[i * 3 + 1] = pixels[i * 3 + 2] = (byte) (245 - 215 * dark / (samples * samples));
        }
        var image = ImageContext.Create(size, size, ImagePixelFormat.RGB24);
        new CopyBitwiseImageOp().Perform(pixels, new PixelInfo(size, size, SubPixelType.Rgb), image);
        return image;
    }
}
