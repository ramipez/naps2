using NAPS2.Sdk.Tests.Asserts;
using Xunit;

namespace NAPS2.Sdk.Tests.Images;

public class DeskewTests : ContextualTests
{
    [Fact]
    public void Deskew()
    {
        var image = LoadImage(ImageResources.skewed);
        var skewAngle = Deskewer.GetSkewAngle(image);
        Assert.InRange(skewAngle, 15.5, 16.5);
    }

    [Fact]
    public void DeskewBlackAndWhite()
    {
        var image = LoadImage(ImageResources.skewed_bw);
        var skewAngle = Deskewer.GetSkewAngle(image);
        Assert.InRange(skewAngle, 15.5, 16.5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameAngleWithOneBitPerPixel(bool invertedColorSpace)
    {
        var subPixelType = invertedColorSpace ? SubPixelType.InvertedBit : SubPixelType.Bit;
        foreach (var resource in new[] { ImageResources.skewed_bw, ImageResources.dog_bw })
        {
            using var image = LoadImage(resource);
            using var bitImage = new BlackAndWhiteImage(image, subPixelType);
            Assert.Equal(Deskewer.GetSkewAngle(image), Deskewer.GetSkewAngle(bitImage), 3);
        }
    }

    [Fact]
    public void DeskewTransform()
    {
        var image = LoadImage(ImageResources.skewed);
        var transform = Deskewer.GetDeskewTransform(image);
        var deskewedImage = image.PerformTransform(transform);
        ImageAsserts.Similar(ImageResources.deskewed, deskewedImage, ImageAsserts.XL_RMSE_THRESHOLD);
    }

    [Fact]
    public void NoSkewAngle()
    {
        // The cat picture doesn't have consistent lines, so deskewing should be a no-op
        var image = LoadImage(ImageResources.stock_cat);
        var skewAngle = Deskewer.GetSkewAngle(image);
        Assert.Equal(0, skewAngle);
    }
}