using System.Threading;
using NAPS2.Ocr;
using NAPS2.Pdf;
using NAPS2.Scan;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Reads the text and QR codes of a scanned document to get the data used for the "$(doc)" file name placeholder.
/// </summary>
internal class DocumentRecognizer(ScanningContext scanningContext, Func<DocumentKeywords> getKeywords)
{
    public DocumentRecognizer(ScanningContext scanningContext)
        : this(scanningContext, () => DocumentKeywords.Load(Paths.AppData))
    {
    }

    /// <summary>
    /// Recognizes the document. OCR is only done if it's enabled in the provided parameters. The OCR results are cached,
    /// so exporting the same images to a PDF with the same parameters doesn't need to do it again.
    /// </summary>
    public async Task<RecognizedDocument> Recognize(ICollection<ProcessedImage> images, OcrParams ocrParams,
        CancellationToken cancelToken)
    {
        return await Task.Run(async () =>
        {
            var pages = new List<Task<string>>();
            var qrCodes = new List<string>();
            foreach (var image in images)
            {
                if (cancelToken.IsCancellationRequested) break;
                using var rendered = image.Render();
                qrCodes.AddRange(BarcodeDetector.DetectQrCodes(rendered));
                pages.Add(ReadText(image, rendered, ocrParams, cancelToken));
            }
            var text = string.Join("\n", await Task.WhenAll(pages));
            return new RecognizedDocument(
                new DocumentDataExtractor(getKeywords()).Extract(text),
                qrCodes.Distinct().ToList());
        });
    }

    private Task<string> ReadText(ProcessedImage image, IMemoryImage rendered, OcrParams ocrParams,
        CancellationToken cancelToken)
    {
        var pdfText = PdfExporter.ReadPdfText(image, scanningContext.Logger);
        if (!string.IsNullOrWhiteSpace(pdfText))
        {
            return Task.FromResult(pdfText!);
        }
        var engine = scanningContext.OcrEngine;
        if (engine == null || string.IsNullOrEmpty(ocrParams.LanguageCode))
        {
            return Task.FromResult("");
        }
        var tempPath = Path.Combine(scanningContext.TempFolderPath, Path.GetRandomFileName() + ".jpg");
        if (!scanningContext.OcrRequestQueue.HasCachedResult(engine, image, ocrParams))
        {
            // OcrRequestQueue takes ownership of the file and deletes it
            rendered.Save(tempPath, ImageFileFormat.Jpeg);
        }
        return RunOcr();

        async Task<string> RunOcr()
        {
            var result = await scanningContext.OcrRequestQueue.Enqueue(
                scanningContext, engine, image, tempPath, ocrParams, OcrPriority.Foreground, cancelToken);
            return result == null ? "" : string.Join("\n", result.Lines.Select(x => x.Text));
        }
    }
}

internal record RecognizedDocument(DocumentData Data, IReadOnlyList<string> QrCodes);
