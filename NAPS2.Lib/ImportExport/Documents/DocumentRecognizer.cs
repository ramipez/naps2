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
    ///
    /// Pages that were scanned upside down or sideways are rotated in the returned documents. The documents must be
    /// disposed, which doesn't affect the provided images.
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
                tasks.Add(CreatePage(image, BarcodeDetector.DetectQrCodes(rendered), rendered));
            }
            var pages = await Task.WhenAll(tasks);
            if (cancelToken.IsCancellationRequested) return [];

            var documents = separatePages ? pages.Select(x => new List<Page> { x }).ToList() : SplitPages(pages);
            return NameDocuments(documents, combine: !separatePages);

            async Task<Page> CreatePage(ProcessedImage image, IReadOnlyList<QrCode> qrCodes, IMemoryImage rendered)
            {
                var (invoice, qrRotation) = qrCodes.Select(x => (Invoice: InvoiceQrCode.Decode(x.Text), x.Rotation))
                    .FirstOrDefault(x => x.Invoice != null);
                // Other QR codes (e.g. in a sticker) can have a different orientation than the page
                var (text, rotation) = invoice != null && qrRotation != 0
                    ? ((await ReadRotatedText(image, 360 - qrRotation, ocrParams, cancelToken)).Text, 360 - qrRotation)
                    : await ReadTextInAnyOrientation(image, rendered, ocrParams, cancelToken);
                var page = new Page(image, rotation, text, qrCodes.Select(x => x.Text).ToList(), invoice,
                    extractor.Extract(text, invoice));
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
                        ? results.FindIndex(x => x.CanCombine && x.Name == name && !IsHomonym(x.Pages, document))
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
                        x.Pages.Select(page => Rotate(page.Image, page.Rotation)).ToList(),
                        data,
                        x.Pages.SelectMany(page => page.QrCodes).Distinct().ToList());
                }).ToList();
            }

            // The CUIT is exact, so the full names are only compared if we don't have it
            bool IsHomonym(List<Page> document1, List<Page> document2)
            {
                var cuit1 = document1.Select(x => x.Invoice?.RecipientId).FirstOrDefault(x => x != null);
                var cuit2 = document2.Select(x => x.Invoice?.RecipientId).FirstOrDefault(x => x != null);
                return cuit1 != null && cuit2 != null
                    ? cuit1 != cuit2 && ExtractAll(document1).IsSubjectFromInitials
                    : ExtractAll(document1).IsHomonymOf(ExtractAll(document2));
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

    private static ProcessedImage Rotate(ProcessedImage image, int rotation) =>
        rotation == 0 ? image.Clone() : image.WithTransform(new RotationTransform(rotation));

    /// <summary>
    /// Gets the text of the page and the rotation needed to have it upright.
    /// </summary>
    private async Task<(string Text, int Rotation)> ReadTextInAnyOrientation(ProcessedImage image,
        IMemoryImage rendered, OcrParams ocrParams, CancellationToken cancelToken)
    {
        // Don't use the rendered image after the first await as it's only valid until then
        var original = await ReadText(image, rendered, ocrParams, cancelToken);
        // Tesseract can read text that's sideways, but if it's upside down the result has no actual words
        int[] rotations = original.IsSideways ? [90, 270] : TextOrientation.MayBeUpsideDown(original.Text) ? [180] : [];
        foreach (var rotation in rotations)
        {
            var rotated = await ReadRotatedText(image, rotation, ocrParams, cancelToken);
            if (!rotated.IsSideways && TextOrientation.IsReadable(rotated.Text)) return (rotated.Text, rotation);
        }
        return (original.Text, 0);
    }

    private async Task<PageText> ReadRotatedText(ProcessedImage image, int rotation, OcrParams ocrParams,
        CancellationToken cancelToken)
    {
        if (cancelToken.IsCancellationRequested) return new PageText("", false);
        using var rotatedImage = Rotate(image, rotation);
        using var rendered = rotatedImage.Render();
        return await ReadText(rotatedImage, rendered, ocrParams, cancelToken);
    }

    private Task<PageText> ReadText(ProcessedImage image, IMemoryImage rendered, OcrParams ocrParams,
        CancellationToken cancelToken)
    {
        var pdfText = PdfExporter.ReadPdfText(image, scanningContext.Logger);
        if (!string.IsNullOrWhiteSpace(pdfText))
        {
            return Task.FromResult(new PageText(pdfText!, false));
        }
        var engine = scanningContext.OcrEngine;
        if (engine == null || string.IsNullOrEmpty(ocrParams.LanguageCode))
        {
            return Task.FromResult(new PageText("", false));
        }
        var tempPath = Path.Combine(scanningContext.TempFolderPath, Path.GetRandomFileName() + ".jpg");
        if (!scanningContext.OcrRequestQueue.HasCachedResult(engine, image, ocrParams))
        {
            // OcrRequestQueue takes ownership of the file and deletes it
            rendered.Save(tempPath, ImageFileFormat.Jpeg);
        }
        return RunOcr();

        async Task<PageText> RunOcr()
        {
            var result = await scanningContext.OcrRequestQueue.Enqueue(
                scanningContext, engine, image, tempPath, ocrParams, OcrPriority.Foreground, cancelToken);
            return result == null
                ? new PageText("", false)
                : new PageText(string.Join("\n", result.Lines.Select(x => x.Text)), TextOrientation.IsSideways(result));
        }
    }

    private record PageText(string Text, bool IsSideways);

    private record Page(ProcessedImage Image, int Rotation, string Text, IReadOnlyList<string> QrCodes,
        InvoiceQrCode? Invoice, DocumentData Data)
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
    IReadOnlyList<string> QrCodes) : IDisposable
{
    public void Dispose()
    {
        foreach (var image in Images)
        {
            image.Dispose();
        }
    }
}
