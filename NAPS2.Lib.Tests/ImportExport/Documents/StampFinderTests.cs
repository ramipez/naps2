using NAPS2.Images.Bitwise;
using NAPS2.ImportExport.Documents;
using NAPS2.Sdk.Tests;
using Xunit;

namespace NAPS2.Lib.Tests.ImportExport.Documents;

public class StampFinderTests : ContextualTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(-36, false)]
    [InlineData(20, false)]
    [InlineData(0, true)]
    [InlineData(20, true)]
    public void FindsAndStraightensStamp(int degrees, bool isOnRule)
    {
        const int width = 1240, height = 1754, centerX = 900, centerY = 1000;
        double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180);
        var pixels = new byte[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            int x = i % width, y = i / width;
            double u = (x - centerX) * cos + (y - centerY) * sin, v = (y - centerY) * cos - (x - centerX) * sin;
            // A frame of 340x220 pixels with a mark at the top left, and light ink
            bool isStamp = Math.Abs(u) < 170 && Math.Abs(v) < 110 &&
                           (Math.Abs(u) > 165 || Math.Abs(v) > 105 || u < -100 && v < -60);
            // The rest of the page has a line, a large box and a small mark
            bool isOther = y is > 100 and < 105 && x is > 50 and < 1200 ||
                           x is > 50 and < 1200 && y is > 1300 and < 1305 or > 1600 and < 1605 && x is > 50 and < 1200 ||
                           x is > 200 and < 220 && y is > 700 and < 720;
            // A line that crosses the stamp
            isOther |= isOnRule && y is >= 1000 and < 1003 && x is > 50 and < 1200;
            pixels[i] = (byte) (isStamp ? 170 : isOther ? 0 : 250);
        }
        using var image = ImageContext.Create(width, height, ImagePixelFormat.Gray8);
        new CopyBitwiseImageOp().Perform(pixels, new PixelInfo(width, height, SubPixelType.Gray), image);
        var finder = new StampFinder(image);

        var stamp = Assert.Single(finder.FindStamps());
        using var stampImage = finder.GetImage(stamp, 100);

        Assert.InRange(stamp.Angle * 180 / Math.PI, degrees - 1.5, degrees + 1.5);
        Assert.InRange(stampImage.Width / (double) stampImage.Height, 1.4, 1.6);
        var result = new byte[stampImage.Width * stampImage.Height];
        new CopyBitwiseImageOp().Perform(stampImage, result,
            new PixelInfo(stampImage.Width, stampImage.Height, SubPixelType.Gray));
        Assert.True(result[stampImage.Width * 30 + 30] < 200);
        Assert.True(result[stampImage.Width * 30 + stampImage.Width - 30] > 200);
        Assert.True(result[stampImage.Width * (stampImage.Height - 30) + 30] > 200);

        using var turnedImage = finder.GetImage(stamp.Turn().Turn(), 100);
        new CopyBitwiseImageOp().Perform(turnedImage, result,
            new PixelInfo(turnedImage.Width, turnedImage.Height, SubPixelType.Gray));
        Assert.True(result[turnedImage.Width * 30 + 30] > 200);
        Assert.True(result[turnedImage.Width * (turnedImage.Height - 30) + turnedImage.Width - 30] < 200);
    }

    [Fact]
    public void EmptyPage()
    {
        using var image = ImageContext.Create(1240, 1754, ImagePixelFormat.RGB24);
        new FillColorImageOp(255, 255, 255, 255).Perform(image);
        Assert.Empty(new StampFinder(image).FindStamps());
    }
}
