using NAPS2.Images.Bitwise;
using NAPS2.ImportExport.Documents;
using NAPS2.Ocr;
using NAPS2.Sdk.Tests;
using Xunit;
using ZXing;
using ZXing.Common;

namespace NAPS2.Lib.Tests.ImportExport.Documents;

// All the data here is made up
public class SortPagesOperationTests : ContextualTests
{
    private const long CUIT_1 = 30111111118, CUIT_2 = 30712345671;

    private readonly UiImageList _imageList = new();

    public SortPagesOperationTests()
    {
        File.WriteAllText(P(DocumentKeywords.HEALTH_INSURERS_FILE),
            $"OSZZ; OBRA SOCIAL ZETA; {CUIT_1}\nOSAA; OBRA SOCIAL ALFA; {CUIT_2}");
    }

    private void AddPages(params string[] qrCodes)
    {
        foreach (var qrCode in qrCodes)
        {
            var image = ImageContext.Create(600, 600, ImagePixelFormat.RGB24);
            new FillColorImageOp(255, 255, 255, 255).Perform(image);
            if (qrCode != null)
            {
                var matrix = new MultiFormatWriter().encode(qrCode, BarcodeFormat.QR_CODE, 400, 400);
                var pixels = new byte[400 * 400 * 3];
                for (int p = 0; p < pixels.Length; p++)
                {
                    pixels[p] = (byte) (matrix[p / 3 % 400, p / 3 / 400] ? 0 : 255);
                }
                new CopyBitwiseImageOp { DestXOffset = 100, DestYOffset = 100 }
                    .Perform(pixels, new PixelInfo(400, 400, SubPixelType.Rgb), image);
            }
            _imageList.Mutate(new ListMutation<UiImage>.Append(new UiImage(ScanningContext.CreateProcessedImage(image))));
        }
    }

    private static string Invoice(int number, long recipient, string date) =>
        DocumentDataExtractorTests.CreateInvoiceQr(number, 80, recipient, date);

    private async Task<(bool Success, int[] Order)> Sort(params PageSortField[] fields)
    {
        var original = _imageList.Images;
        var op = new SortPagesOperation(new DocumentRecognizer(ScanningContext, () => DocumentKeywords.Load(FolderPath)));
        Assert.True(op.Start(_imageList, fields, OcrParams.Empty));
        bool success = await op.Success;
        return (success, _imageList.Images.Select(x => original.IndexOf(x)).ToArray());
    }

    [Theory]
    [InlineData(new[] { PageSortField.HealthInsurer }, new[] { 3, 4, 5, 1, 6, 2, 0 })]
    [InlineData(new[] { PageSortField.InvoiceDate }, new[] { 2, 4, 5, 1, 6, 3, 0 })]
    [InlineData(new[] { PageSortField.InvoiceNumber }, new[] { 4, 5, 2, 3, 1, 6, 0 })]
    [InlineData(new[] { PageSortField.HealthInsurer, PageSortField.InvoiceDate }, new[] { 4, 5, 3, 2, 1, 6, 0 })]
    // There are no reception dates, so it's the same as only using the other field
    [InlineData(new[] { PageSortField.ReceptionDate, PageSortField.InvoiceDate }, new[] { 2, 4, 5, 1, 6, 3, 0 })]
    public async Task SortsInvoices(PageSortField[] fields, int[] expected)
    {
        AddPages(
            // Without data, so it goes at the end
            null,
            Invoice(9, CUIT_1, "2023-03-01"),
            Invoice(5, CUIT_1, "2023-01-01"),
            Invoice(7, CUIT_2, "2023-04-01"),
            Invoice(3, CUIT_2, "2023-02-01"),
            // A page without data is a continuation of the previous one
            null,
            // A copy of the first invoice
            Invoice(9, CUIT_1, "2023-03-01"));

        var original = _imageList.Images;
        var (success, order) = await Sort(fields);

        Assert.True(success);
        Assert.Equal(expected, order);
        await _imageList.Undo();
        Assert.Equal(original, _imageList.Images);
    }

    [Fact]
    public async Task NoData()
    {
        AddPages("hola", null);
        var (success, order) = await Sort(PageSortField.Town, PageSortField.InvoiceNumber);
        Assert.False(success);
        Assert.Equal([0, 1], order);
    }

    [Fact]
    public void NoFields()
    {
        AddPages("hola");
        var op = new SortPagesOperation(new DocumentRecognizer(ScanningContext, () => DocumentKeywords.Load(FolderPath)));
        Assert.False(op.Start(_imageList, [PageSortField.None], OcrParams.Empty));
    }
}
