using NAPS2.ImportExport.Documents;
using NAPS2.Sdk.Tests;
using Xunit;

namespace NAPS2.Lib.Tests.ImportExport.Documents;

public class StampDayReaderTests : ContextualTests
{
    private const int ROW_HEIGHT = 110;

    // Each row has the two digits of a day and a rectangle in the place of the month
    private const string DaysImage =
        "iVBORw0KGgoAAAANSUhEUgAAAKoAAARMAQAAAAAhXzWjAAAE+ElEQVR42u2cT27bRhSHP1IEzFXEXCDiMboIYCHISYoeIosgZtwssswRfJAipQ" +
        "svcgy56D500AVb0HxdSE4szm9UjSPbLfC4Mj4MHmeGI8+HN38yQzznOfJx7NjxLXzZAKfAVbZ+KsCsWZiNnJh1m6JzazFjbjZwvIVzjB4GVpPY" +
        "I0AvajIAdFP8BOCHaenhKdC9DILUb4DT/gG76qgFFvsHyQHKfUpjZjMzG+aTjsUKYKimQVTP5jCUQFdPcV8Bq+UUdzXQNlO8WgJvg9htA5YHOA" +
        "MogubctGYyTkRrdoyTEqDes7+Hqxy68/Lxf1I9MPktQOazlGPHjh07fnjDO8+KLcPL4ewsLF1AM1dBLJifv83cxAwPaXgTW9gY3rEFNal/BCxp" +
        "Qh8riYdIV9XK8IRXrZ+lNjxdugu8ikaWtgK4RBoe2vBC3FfAb0jDC0tPVPDG2RrbaOi2gu4wPDuShrf/OCkBi/RgKQ3vEX5Soza8WTcdsfOvTf" +
        "n2l/9TcuzYsWPH94avkDm8zsxGggm9A0YaFXugDWSBMJ2Rr2UoTNlcIXN46+dlp3AXaeXpno2fr3Z11QHyg6vsfzpOTOL6MK9M0vImYusSV7/o" +
        "0p+qhFeW7Kn8G3VbTvXWxG9n47bZz9uG56k9x44dO3Z8r4ZXMM3hAdh1mPcB/taGhza8Xhse2vC6V1Llplmif5n+8wMY3mKMBEmRBf6UVsCHSO" +
        "zlnh2LVuddNUnr2PwQy99ab88tJUhMKt9oTYwZnvZBUj5xGTO8IMgCyCcfzQ3PsWPHjh0/huG9495yeGJ/1VL6ydrwknJ4eyfrxAu/Gl4W66oD" +
        "SI6laUvMZkiwmepTSuwyqSaFVudZoXWrP8SI1aJ9GSn9Wvv3+5RXVlrlIv4dLIyvc3hDJnN4sxy5Sjv4PyXHjh07dnxgrE5a5HDWgp0EkxcLfd" +
        "KiCzfX5es5vtcHMGInLZ4HQZ4O0L2Y4vXbtlWTAuqfgOx75WwM5+7d65dVM8U9S+CjTgddaIGKqQXaqGUOr0fKcPdcN/5F2FUtIjlawiEWnZP2" +
        "yq0i/d2oChafgfpjUPpLAVxEXjn9xHkstVdCGaT2Mir50Zoa8nDxdmVm9tZuP63n8Bw7duzY8X3hczYz4LbhtUtV2poV00VDcsIdcQA2cCR35w" +
        "NcB7GHZ0MwFX89rRniOtLKJrVPjgNZOGojQYqU2Nf62MMfkZpUGnca9yk1eaZPtkQ6dpoyvNtgk8PnatkmBClj4ncq8Wdd+ovERaze8hPLuuSy" +
        "A8GsOd4I3K1hf2N420+bh6ez/Z+SY8eOHTs+CL6u4K+sUvvwROkhKXafVLrbUfokSEz9jr6JBaLb88LSFzteGR4+fQ/w63bwGyNojqcyvFY2mW" +
        "frYsI6beU63flKV/Bd4MhLYLHvFrpeaCwF5BmxLXSJgy1pw915gOfjE2CUqdT6tY4dW46tFK5izakVLsOs3Dg3G8KtDFkHsxlynAz4WVrHjh07" +
        "dvxwODxLuz4PeKLSb6Pe+R9dNYzUpJNY78MT9+Gt690/dFctEoOkXeei8SD9JLbNrZN+Iu7DA4L78DZf3jKZeLXIERZ9XGMsJQ7vw9s5TuqU/v" +
        "5P3IcnzN6PVDh27Nix4wfHfuPxvvj+bzw2kzceh7HvcB9eiBPuw8tDFdzgTDfnpjXffR/e3l/nse7DC7HKXPt9eI4d3xH/A1qJWx89RmHnAAAA" +
        "AElFTkSuQmCC";

    [Theory]
    [InlineData(0, 22)]
    [InlineData(1, 27)]
    [InlineData(2, 10)]
    [InlineData(3, 13)]
    [InlineData(4, 19)]
    [InlineData(5, 8)]
    [InlineData(6, 31)]
    // 45 isn't a day
    [InlineData(7, null)]
    // Only one digit
    [InlineData(8, null)]
    // The second digit is only the top half of a 2
    [InlineData(9, null)]
    public void ReadDay(int row, int? expected)
    {
        using var image = ImageContext.Load(new MemoryStream(Convert.FromBase64String(DaysImage)));
        var reader = new StampDayReader(image, 300);

        Assert.Equal(expected, reader.ReadDay((92, row * ROW_HEIGHT + 36, 64, 38)));
    }

    [Fact]
    public void NoDigits()
    {
        using var image = ImageContext.Load(new MemoryStream(Convert.FromBase64String(DaysImage)));
        var reader = new StampDayReader(image, 300);

        Assert.Null(reader.ReadDay((0, 36, 64, 38)));
        Assert.Null(reader.ReadDay((-20, -20, 10, 10)));
    }
}
