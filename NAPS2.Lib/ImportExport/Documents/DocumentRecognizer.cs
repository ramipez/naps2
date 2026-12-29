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
    /// Recognizes the documents in the provided images. Unless separatePages is true, consecutive pages about the same
    /// subject are a single document, and all the documents that would have the same name are combined.
    ///
    /// OCR is only done if it's enabled in the provided parameters. The OCR results are cached, so exporting the same
    /// images to a PDF with the same parameters doesn't need to do it again.
    /// </summary>
    public async Task<List<RecognizedDocument>> Recognize(ICollection<ProcessedImage> images, OcrParams ocrParams,
        bool separatePages, DateTime currentDate, ProgressHandler progress)
    {
        return await Task.Run(async () =>
        {
            var extractor = new DocumentDataExtractor(getKeywords(), currentDate);
            var cancelToken = progress.CancelToken;
            int pagesDone = 0;
            var tasks = new List<Task<Page>>();
            foreach (var image in images)
            {
                if (cancelToken.IsCancellationRequested) return [];
                using var rendered = image.Render();
                var qrCodes = BarcodeDetector.DetectQrCodes(rendered);
                tasks.Add(CreatePage(image, qrCodes, ReadText(image, rendered, ocrParams, cancelToken)));
            }
            var pages = await Task.WhenAll(tasks);
            if (cancelToken.IsCancellationRequested) return [];

            var documents = separatePages ? pages.Select(x => new List<Page> { x }).ToList() : SplitPages(pages);
            return NameDocuments(documents, combine: !separatePages);

            async Task<Page> CreatePage(ProcessedImage image, IReadOnlyList<string> qrCodes, Task<string> textTask)
            {
                var text = await textTask;
                var invoice = qrCodes.Select(InvoiceQrCode.Decode).WhereNotNull().FirstOrDefault();
                var page = new Page(image, text, qrCodes, invoice, extractor.Extract(text, invoice));
                progress.Report(Interlocked.Increment(ref pagesDone), images.Count);
                return page;
            }

            List<RecognizedDocument> NameDocuments(List<List<Page>> splitDocuments, bool combine)
            {
                var results = new List<(string Name, bool CanCombine, List<Page> Pages)>();
                var namesByInvoiceKey = new Dictionary<string, string>();
                foreach (var document in splitDocuments)
                {
                    var data = ExtractAll(document);
                    var name = data.GetFileNameWithoutDate();
                    var invoiceKey = document.Select(x => x.InvoiceKey).WhereNotNull().FirstOrDefault();
                    if (invoiceKey != null && data.HasSubject)
                    {
                        // The CUIT in the QR code is exact, while the name could have OCR errors
                        name = namesByInvoiceKey.GetOrSet(invoiceKey, name);
                    }
                    int existing = combine && data.HasSubject
                        ? results.FindIndex(x => x.CanCombine && x.Name == name)
                        : -1;
                    if (existing != -1)
                    {
                        results[existing].Pages.AddRange(document);
                    }
                    else
                    {
                        results.Add((name, data.HasSubject, document.ToList()));
                    }
                }
                return results.Select(x =>
                {
                    // The invoices that are combined can have different dates, so we use the latest one
                    var data = ExtractAll(x.Pages) with
                    {
                        InvoiceDate = x.Pages.Max(page => page.Data.InvoiceDate),
                        ReceptionDate = x.Pages.Max(page => page.Data.ReceptionDate)
                    };
                    return new RecognizedDocument(
                        data.AddDate(x.Name, currentDate),
                        x.Pages.Select(page => page.Image).ToList(),
                        data,
                        x.Pages.SelectMany(page => page.QrCodes).Distinct().ToList());
                }).ToList();
            }

            DocumentData ExtractAll(List<Page> document) => document.Count == 1
                ? document[0].Data
                : extractor.Extract(string.Join("\n", document.Select(x => x.Text)),
                    document.Select(x => x.Invoice).WhereNotNull().FirstOrDefault());
        });
    }

    private static List<List<Page>> SplitPages(IEnumerable<Page> pages)
    {
        var documents = new List<List<Page>>();
        foreach (var page in pages)
        {
            var current = documents.LastOrDefault();
            if (current == null || current.Last().PdfPath != page.PdfPath || !IsSameDocument(current, page))
            {
                documents.Add([page]);
            }
            else
            {
                current.Add(page);
            }
        }
        return documents;
    }

    private static bool IsSameDocument(List<Page> document, Page page)
    {
        var invoiceKey = document.Select(x => x.InvoiceKey).WhereNotNull().FirstOrDefault();
        if (invoiceKey != null && page.InvoiceKey != null)
        {
            return invoiceKey == page.InvoiceKey;
        }
        // Pages where nothing was recognized are considered a continuation of the previous page
        return document.All(x => x.Data.IsCompatibleWith(page.Data));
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

    private record Page(ProcessedImage Image, string Text, IReadOnlyList<string> QrCodes, InvoiceQrCode? Invoice,
        DocumentData Data)
    {
        /// <summary>
        /// The imported PDF file the page comes from, if any.
        /// </summary>
        public string? PdfPath { get; } = Image.PostProcessingData.OriginalFilePath is { } path &&
                                          Path.GetExtension(path).ToLowerInvariant() == ".pdf"
            ? path
            : null;

        public string? InvoiceKey { get; } = Invoice?.RecipientId != null
            ? $"{Invoice.IssuerCuit}-{Invoice.RecipientId}"
            : null;
    }
}

/// <summary>
/// A document to be saved to its own file, which can have a name that's the same as other documents.
/// </summary>
internal record RecognizedDocument(string Name, IReadOnlyList<ProcessedImage> Images, DocumentData Data,
    IReadOnlyList<string> QrCodes);
