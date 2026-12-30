using NAPS2.Pdf;
using NAPS2.Scan;

namespace NAPS2.Ocr;

/// <summary>
/// Straightens pages before OCR, as it's more accurate if the text isn't at an angle. The page itself is transformed (and
/// not only the image used for OCR) so that the text in the PDF matches the image.
/// </summary>
internal static class OcrDeskewer
{
    /// <summary>
    /// Gets a copy of the image, straightened if OCR will be used for it. Images from PDF files that already have text don't
    /// need OCR, so they aren't changed.
    /// </summary>
    public static ProcessedImage Deskew(ScanningContext scanningContext, ProcessedImage image, OcrParams ocrParams)
    {
        if (!IsOcrEnabled(scanningContext, ocrParams) || IsDeskewed(image) || HasPdfText(scanningContext, image))
        {
            return image.Clone();
        }
        using var rendered = image.Render();
        return GetTransform(rendered) is { } transform ? image.WithTransform(transform) : image.Clone();
    }

    /// <summary>
    /// Gets the transform to straighten the rendered image, or null if it's already straight.
    /// </summary>
    public static RotationTransform? GetTransform(IMemoryImage rendered)
    {
        var transform = Deskewer.GetDeskewTransform(rendered);
        return transform.IsNull ? null : transform;
    }

    /// <summary>
    /// Whether the image was already straightened, either automatically or by the user.
    /// </summary>
    public static bool IsDeskewed(ProcessedImage image) => image.TransformState.Transforms
        .OfType<RotationTransform>().Any(x => Math.Abs(x.Angle / 90 - Math.Round(x.Angle / 90)) > 0.0001);

    public static bool IsOcrEnabled(ScanningContext scanningContext, OcrParams ocrParams) =>
        scanningContext.OcrEngine != null && !string.IsNullOrEmpty(ocrParams.LanguageCode);

    public static bool HasPdfText(ScanningContext scanningContext, ProcessedImage image) =>
        !string.IsNullOrWhiteSpace(PdfExporter.ReadPdfText(image, scanningContext.Logger));
}
