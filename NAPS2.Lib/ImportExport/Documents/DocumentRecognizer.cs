using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using NAPS2.Ocr;
using NAPS2.Pdf;
using NAPS2.Scan;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Reads the text and QR codes of a scanned document to get the data used for the "$(doc)" file name placeholder.
/// </summary>
internal class DocumentRecognizer(ScanningContext scanningContext, Func<DocumentKeywords> getKeywords)
{
    // Reading the stamp at different sizes is a simple way to detect OCR errors
    private static readonly int[] StampResolutions = [300, 375, 250, 450, 200];
    private const int MIN_EQUAL_READINGS = 3;
    private const int MIN_SHAPE_READINGS = 2;

    // Limits the pages that are kept in memory and the OCR processes that run at the same time
    private readonly SemaphoreSlim _stampPageSemaphore = new(Math.Max(1, Environment.ProcessorCount / 2));
    private readonly SemaphoreSlim _stampOcrSemaphore = new(Environment.ProcessorCount);

    public DocumentRecognizer(ScanningContext scanningContext)
        : this(scanningContext, () => DocumentKeywords.Load(Paths.AppData))
    {
    }

    /// <summary>
    /// Recognizes the documents in the provided images. Unless separatePages is true, consecutive pages about the same
    /// subject are a single document, and all the documents that would have the same name are combined.
    ///
    /// If separateInvoices is true, invoices are only in the same document if they have the same number (e.g. the original
    /// and its copies).
    ///
    /// OCR is only done if it's enabled in the provided parameters. The OCR results are cached, so exporting the same
    /// images to a PDF with the same parameters doesn't need to do it again.
    ///
    /// Pages that were scanned upside down or sideways are rotated in the returned documents. The documents must be
    /// disposed, which doesn't affect the provided images.
    /// </summary>
    public async Task<List<RecognizedDocument>> Recognize(ICollection<ProcessedImage> images, OcrParams ocrParams,
        bool separatePages, DateTime currentDate, ProgressHandler progress, bool separateInvoices = false)
    {
        return await Task.Run(async () =>
        {
            var extractor = new DocumentDataExtractor(getKeywords(), currentDate);
            var pages = await ReadPages(images, extractor, ocrParams, progress);
            try
            {
                if (progress.IsCancellationRequested) return [];
                var grouper = new DocumentGrouper(extractor, currentDate, separatePages, separateInvoices);
                foreach (var page in pages) grouper.Add(page);
                grouper.EndGroup();
                return grouper.Documents.Select(x => grouper.CreateDocument(x)).ToList();
            }
            finally
            {
                DisposeImages(pages);
            }
        });
    }

    /// <summary>
    /// Recognizes documents while their pages are still being added (e.g. scanned), with the same result as Recognize. A
    /// null image separates the previous pages from the next ones, so they're never in the same document.
    ///
    /// Each document is returned as soon as there's a page from another one. If it has more pages later (e.g. a copy of an
    /// invoice), it's returned again with all of them once there are no more images. This only happens once, as otherwise
    /// a document could be saved many times.
    ///
    /// The returned documents must be disposed. The provided images aren't disposed and must be kept until this finishes.
    /// </summary>
    public async IAsyncEnumerable<LiveDocument> RecognizeLive(ChannelReader<ProcessedImage?> images,
        OcrParams ocrParams, bool separatePages, DateTime currentDate, bool separateInvoices, Action pageDone,
        [EnumeratorCancellation] CancellationToken cancelToken = default)
    {
        var extractor = new DocumentDataExtractor(getKeywords(), currentDate);
        var grouper = new DocumentGrouper(extractor, currentDate, separatePages, separateInvoices);
        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
        var stopToken = stopCts.Token;
        // The pages are read at the same time, but they're grouped in order
        var pageTasks = Channel.CreateUnbounded<Task<Page>?>();
        var allPageTasks = new List<Task<Page>>();
        var pageIndices = new Dictionary<Page, int>(ReferenceEqualityComparer.Instance);
        var readTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var image in images.ReadAllAsync(stopToken))
                {
                    var task = image == null ? null : ReadPage(image, extractor, ocrParams, true, pageDone, stopToken);
                    if (task != null) allPageTasks.Add(task);
                    pageTasks.Writer.TryWrite(task);
                }
                pageTasks.Writer.Complete();
            }
            catch (Exception ex)
            {
                pageTasks.Writer.Complete(ex);
            }
        });
        try
        {
            await foreach (var pageTask in pageTasks.Reader.ReadAllAsync(cancelToken))
            {
                if (pageTask == null)
                {
                    foreach (var document in grouper.EndGroup()) yield return CreateLiveDocument(document);
                    continue;
                }
                var page = await pageTask;
                // The text could be incomplete if it was cancelled
                cancelToken.ThrowIfCancellationRequested();
                pageIndices.Add(page, pageIndices.Count);
                if (grouper.Add(page) is { } completed) yield return CreateLiveDocument(completed);
            }
            foreach (var document in grouper.EndGroup()) yield return CreateLiveDocument(document);
        }
        finally
        {
            stopCts.Cancel();
            await readTask;
            foreach (var task in allPageTasks)
            {
                try
                {
                    (await task).Image.Dispose();
                }
                catch (Exception)
                {
                    // If it's relevant it was already thrown above
                }
            }
        }

        LiveDocument CreateLiveDocument(DocumentGrouper.Document document) => new(document,
            grouper.CreateDocument(document), document.Pages.Select(x => pageIndices[x]).ToList());
    }

    /// <summary>
    /// Recognizes the provided images to group the ones from the same invoice (or other document), without changing them.
    /// The groups have the indices of their images. The groups and their images are in the original order.
    ///
    /// Reading stamps is slow, so reception dates are only complete if readStamps is true.
    /// </summary>
    public async Task<List<(DocumentData Data, IReadOnlyList<int> Indices)>> GroupPages(
        ICollection<ProcessedImage> images, OcrParams ocrParams, bool readStamps, ProgressHandler progress)
    {
        return await Task.Run(async () =>
        {
            var extractor = new DocumentDataExtractor(getKeywords(), DateTime.Now);
            var pages = await ReadPages(images, extractor, ocrParams, progress, readStamps);
            // Only the data is needed
            DisposeImages(pages);
            if (progress.IsCancellationRequested) return [];

            var groups = new List<List<Page>>();
            foreach (var document in SplitPages(pages, true))
            {
                // Copies of an invoice can be anywhere
                var sameInvoice = document.Any(x => x.IsInvoice)
                    ? groups.Find(x => IsSameInvoice(x, document) && document.All(page => IsSameDocument(x, page)))
                    : null;
                if (sameInvoice != null)
                {
                    sameInvoice.AddRange(document);
                }
                else
                {
                    groups.Add(document);
                }
            }

            var dataByInvoiceKey = new Dictionary<string, DocumentData>();
            return groups.Select(group =>
            {
                var data = ExtractAll(extractor, group);
                data = data with
                {
                    InvoiceNumber = group.Select(x => x.Data.InvoiceNumber).FirstOrDefault(x => x != null),
                    InvoiceDate = group.Select(x => x.Data.InvoiceDate).FirstOrDefault(x => x != null),
                    ReceptionDate = group.Select(x => x.Data.ReceptionDate).FirstOrDefault(x => x != null)
                };
                var invoiceKey = group.Select(x => x.InvoiceKey).WhereNotNull().FirstOrDefault();
                if (invoiceKey != null && data.HasSubject)
                {
                    // The CUIT in the QR code is exact, while the names could have OCR errors
                    var first = dataByInvoiceKey.GetOrSet(invoiceKey, data);
                    data = data with { Town = first.Town, HealthInsurerName = first.HealthInsurerName };
                }
                return (data, (IReadOnlyList<int>) group.Select(x => Array.IndexOf(pages, x)).ToList());
            }).ToList();
        });
    }

    private static DocumentData ExtractAll(DocumentDataExtractor extractor, List<Page> document) => document.Count == 1
        ? document[0].Data
        : extractor.Extract(string.Join("\n", document.Select(x => x.Text)),
            document.Select(x => x.Invoice).WhereNotNull().FirstOrDefault());

    private async Task<Page[]> ReadPages(ICollection<ProcessedImage> images, DocumentDataExtractor extractor,
        OcrParams ocrParams, ProgressHandler progress, bool readStamps = true)
    {
        int pagesDone = 0;
        var tasks = new List<Task<Page>>();
        foreach (var image in images)
        {
            if (progress.IsCancellationRequested) break;
            tasks.Add(ReadPage(image, extractor, ocrParams, readStamps,
                () => progress.Report(Interlocked.Increment(ref pagesDone), images.Count), progress.CancelToken));
        }
        return await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Reads the page in the background. The image is only used until this returns the task.
    /// </summary>
    private Task<Page> ReadPage(ProcessedImage image, DocumentDataExtractor extractor, OcrParams ocrParams,
        bool readStamps, Action pageDone, CancellationToken cancelToken)
    {
        using var rendered = image.Render();
        var qrCodes = DetectQrCodes(image, rendered);
        if (OcrDeskewer.CanDeskew(scanningContext, image, ocrParams) && OcrDeskewer.GetTransform(rendered) is { } transform)
        {
            var deskewed = image.WithTransform(transform);
            using var renderedDeskewed = deskewed.Render();
            // The page will need new OCR, but it could be worse than the previous one
            var previousText = PdfExporter.ReadPdfText(image, scanningContext.Logger);
            return CreatePage(deskewed, qrCodes, renderedDeskewed, image, previousText);
        }
        return CreatePage(image.Clone(), qrCodes, rendered);

        async Task<Page> CreatePage(ProcessedImage image, IReadOnlyList<QrCode> qrCodes, IMemoryImage rendered,
            ProcessedImage? imageBeforeDeskew = null, string? previousText = null)
        {
            var (invoice, qrRotation) = qrCodes.Select(x => (Invoice: InvoiceQrCode.Decode(x.Text), x.Rotation))
                .FirstOrDefault(x => x.Invoice != null);
            // Other QR codes (e.g. in a sticker) can have a different orientation than the page
            var (text, rotation) = invoice != null && qrRotation != 0
                ? ((await ReadRotatedText(image, 360 - qrRotation, ocrParams, cancelToken)).Text, 360 - qrRotation)
                : await ReadTextInAnyOrientation(image, rendered, ocrParams, cancelToken);
            var data = extractor.Extract(text, invoice);
            if (rotation == 0 && HasPdfText(image) && (DocumentDataExtractor.IsIncomplete(data, text) ||
                    (data.IsInsurerDoubtful || data.InvoiceDate != null && data.InvoiceNumber == null) &&
                    PdfExporter.IsScannedPdf(image, scanningContext.Logger)))
            {
                // The text in the PDF can be from a previous OCR that wasn't good
                var (newText, newRotation) = await ReadRenderedText(image, ocrParams, cancelToken);
                var newData = extractor.Extract(newText, invoice);
                if (CountFields(newData) > CountFields(data)) (text, rotation, data) = (newText, newRotation, newData);
            }
            if (!string.IsNullOrWhiteSpace(previousText))
            {
                var previousData = extractor.Extract(previousText!, invoice);
                if (CountFields(previousData) > CountFields(data)) (text, data) = (previousText!, previousData);
            }
            if (readStamps && data.InvoiceDate is { } invoiceDate && CanUseOcr(ocrParams))
            {
                data = data with
                {
                    // Stamps have their own angle, so it's better to straighten them directly from the original image
                    ReceptionDate = await ReadReceptionDate(imageBeforeDeskew ?? image, rotation, invoiceDate,
                        data.ReceptionDate ?? extractor.ExtractUnlabelledStampDate(text, invoiceDate),
                        extractor, ocrParams, cancelToken)
                };
            }
            var page = new Page(image, rotation, text, qrCodes.Select(x => x.Text).ToList(), invoice, data);
            pageDone();
            return page;
        }
    }

    private static List<QrCode> DetectQrCodes(ProcessedImage image, IMemoryImage rendered)
    {
        var qrCodes = BarcodeDetector.DetectQrCodes(rendered);
        if (qrCodes.Count == 0 && image.TransformState.Transforms is [RotationTransform rotation] && OcrDeskewer.IsDeskewed(image))
        {
            // Straightening the page slightly blurs it, which can affect small QR codes
            using var original = image.WithNoTransforms();
            using var renderedOriginal = original.Render()
                .PerformTransform(new RotationTransform(Math.Round(rotation.Angle / 90) * 90));
            qrCodes = BarcodeDetector.DetectQrCodes(renderedOriginal);
        }
        return qrCodes.ToList();
    }

    private static void DisposeImages(IEnumerable<Page> pages)
    {
        foreach (var page in pages) page.Image.Dispose();
    }

    private static List<List<Page>> SplitPages(IEnumerable<Page> pages, bool separateInvoices)
    {
        var documents = new List<List<Page>>();
        foreach (var page in pages)
        {
            var current = documents.LastOrDefault();
            if (current == null || !IsContinuation(current, page, separateInvoices))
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

    /// <summary>
    /// Whether the page is part of the document, which has the pages just before it.
    /// </summary>
    private static bool IsContinuation(List<Page> document, Page page, bool separateInvoices) =>
        document.Last().PdfPath == page.PdfPath && IsSameDocument(document, page) &&
        !(separateInvoices && page.IsInvoice && !IsSameInvoice(document, [page]));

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

    /// <summary>
    /// Whether the documents have the same invoice. If a number couldn't be read they're assumed to be different.
    /// </summary>
    private static bool IsSameInvoice(List<Page> document1, List<Page> document2)
    {
        var invoice1 = document1.FirstOrDefault(x => x.IsInvoice);
        var invoice2 = document2.FirstOrDefault(x => x.IsInvoice);
        if (invoice1 == null && invoice2 == null) return true;
        if (invoice1?.Data.InvoiceNumber == null || invoice1.Data.InvoiceNumber != invoice2?.Data.InvoiceNumber) return false;
        var (type1, type2) = (invoice1.Invoice?.InvoiceType, invoice2.Invoice?.InvoiceType);
        return type1 == null || type2 == null || type1 == type2;
    }

    private static int CountFields(DocumentData data) =>
        new[] { data.Town != null, data.HasSubject, data.HasSubject && !data.IsInsurerDoubtful, data.InvoiceDate != null, data.InvoiceNumber != null }.Count(x => x);

    private bool HasPdfText(ProcessedImage image) => OcrDeskewer.HasPdfText(scanningContext, image);

    /// <summary>
    /// Gets the text of the page with OCR even if it's a PDF that already has text.
    /// </summary>
    private async Task<(string Text, int Rotation)> ReadRenderedText(ProcessedImage image, OcrParams ocrParams,
        CancellationToken cancelToken)
    {
        if (cancelToken.IsCancellationRequested) return ("", 0);
        using var original = image.Render();
        using var deskewed = OcrDeskewer.IsDeskewed(image) || OcrDeskewer.GetTransform(original) is not { } transform
            ? image.Clone()
            : image.WithTransform(transform);
        using var rendered = deskewed.Render();
        return await ReadTextInAnyOrientation(deskewed, rendered, ocrParams, cancelToken, true);
    }

    private static ProcessedImage Rotate(ProcessedImage image, int rotation) =>
        rotation == 0 ? image.Clone() : image.WithTransform(new RotationTransform(rotation));

    /// <summary>
    /// Gets the text of the page and the rotation needed to have it upright.
    /// </summary>
    private async Task<(string Text, int Rotation)> ReadTextInAnyOrientation(ProcessedImage image,
        IMemoryImage rendered, OcrParams ocrParams, CancellationToken cancelToken, bool ignorePdfText = false)
    {
        // Don't use the rendered image after the first await as it's only valid until then
        var original = await ReadText(image, rendered, ocrParams, cancelToken, ignorePdfText);
        // Tesseract can read text that's sideways, but if it's upside down the result has no actual words
        int[] rotations = original.IsSideways ? [90, 270] : TextOrientation.MayBeUpsideDown(original.Text) ? [180] : [];
        foreach (var rotation in rotations)
        {
            var rotated = await ReadRotatedText(image, rotation, ocrParams, cancelToken);
            if (!rotated.IsSideways && TextOrientation.IsReadable(rotated.Text)) return (rotated.Text, rotation);
        }
        return (original.Text, 0);
    }

    /// <summary>
    /// Gets the date of the stamp in an invoice, or null if there isn't one or it can't be read reliably. If a date was
    /// found in the text, it's only used if it can be read again.
    /// </summary>
    private async Task<DateTime?> ReadReceptionDate(ProcessedImage image, int rotation, DateTime invoiceDate,
        DateTime? dateInText, DocumentDataExtractor extractor, OcrParams ocrParams, CancellationToken cancelToken)
    {
        var engine = scanningContext.OcrEngine!;
        ocrParams = ocrParams with { SparseText = true, Mode = ocrParams.Mode & ~OcrMode.WithPreProcess };
        StampFinder? finder = null;
        await _stampPageSemaphore.WaitAsync();
        try
        {
            if (cancelToken.IsCancellationRequested) return null;
            using var rotatedImage = Rotate(image, rotation);
            using var rendered = rotatedImage.Render();
            finder = new StampFinder(rendered);
            // This is faster than looking for stamps. But if the day has a single digit, there could be a missing one.
            bool confirmFirst = dateInText is { Day: >= 10 };
            if (confirmFirst && await IsDateInPage()) return dateInText;
            // Reading several stamps at the same time is a lot faster, but the first ones have priority
            foreach (var stamps in finder.FindStamps().Chunk(Math.Max(1, Environment.ProcessorCount)))
            {
                var dates = await Task.WhenAll(stamps.Select(x => Task.Run(() => ReadStampDate(x))));
                if (dates.FirstOrDefault(x => x != null) is { } date) return date;
            }
            return dateInText != null && !confirmFirst && await IsDateInPage() ? dateInText : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This date is optional, so the document can still be saved without it
            Log.ErrorException("Could not read the stamps in the page", ex);
            return null;
        }
        finally
        {
            _stampPageSemaphore.Release();
        }

        async Task<bool> IsDateInPage()
        {
            using var pageImage = finder!.GetImage(finder.WholePage, StampResolutions[0]);
            var (text, shapeDates) = await ReadStampText(pageImage, StampResolutions[0]);
            return shapeDates.Contains(dateInText!.Value) || extractor.HasNumericDate(text, dateInText.Value);
        }

        async Task<DateTime?> ReadStampDate(StampFinder.Area stamp)
        {
            // Stamps are normally wider than tall, but they can be upside down
            var area = stamp.Width >= stamp.Height ? stamp : stamp.Turn();
            var (date, isUpright) = await ReadDate(area);
            return date != null || isUpright ? date : (await ReadDate(area.Turn().Turn())).Date;
        }

        async Task<(DateTime? Date, bool IsUpright)> ReadDate(StampFinder.Area area)
        {
            // The date must be read several times. OCR can always make the same mistake with the digits of the day, so if the
            // month is a word the day must also be confirmed by their shape.
            var numericDates = new List<DateTime>();
            var ocrDates = new List<DateTime>();
            var shapeDates = new List<DateTime>();
            bool isUpright = false;
            for (int i = 0; i < StampResolutions.Length; i++)
            {
                using var stampImage = finder!.GetImage(area, StampResolutions[i]);
                var (stampText, newShapeDates) = await ReadStampText(stampImage, StampResolutions[i]);
                isUpright |= DocumentDataExtractor.HasCommonWords(stampText);
                if (newShapeDates.Distinct().ToList() is [var shapeDate]) shapeDates.Add(shapeDate);
                if (extractor.ExtractStampDate(stampText, invoiceDate) is { } ocrDate)
                {
                    (extractor.HasNumericDate(stampText, ocrDate) ? numericDates : ocrDates).Add(ocrDate);
                }
                if (shapeDates.Count == 0 && numericDates.Count == 0 && ocrDates.Count == 0 && i > 0) break;
                if (numericDates.Concat(shapeDates).Distinct().Count() > 1) break;
                if (numericDates.Count >= MIN_EQUAL_READINGS) return (numericDates[0], true);
                if (shapeDates.Count >= MIN_SHAPE_READINGS &&
                    shapeDates.Count + ocrDates.Count(x => x == shapeDates[0]) >= MIN_EQUAL_READINGS)
                {
                    return (shapeDates[0], true);
                }
            }
            return (null, isUpright);
        }

        async Task<(string Text, List<DateTime> ShapeDates)> ReadStampText(IMemoryImage stampImage, int dpi)
        {
            var tempPath = Path.Combine(scanningContext.TempFolderPath, Path.GetRandomFileName() + ".png");
            await _stampOcrSemaphore.WaitAsync();
            try
            {
                stampImage.Save(tempPath, ImageFileFormat.Png);
                var result = await engine.ProcessImage(scanningContext, tempPath, ocrParams, cancelToken);
                if (result == null) return ("", []);
                var lines = JoinSparseLines(result.Lines);
                return (string.Join("\n", lines.Select(x => string.Join(" ", x.Select(y => y.Text)))),
                    ReadDatesByShape(stampImage, dpi, lines, invoiceDate, extractor));
            }
            finally
            {
                _stampOcrSemaphore.Release();
                DeleteTempFile(tempPath);
            }
        }
    }

    /// <summary>
    /// Gets the dates that have the month as a word, reading the day from the shape of its digits.
    /// </summary>
    private static List<DateTime> ReadDatesByShape(IMemoryImage image, int dpi, List<List<OcrResultElement>> lines,
        DateTime invoiceDate, DocumentDataExtractor extractor)
    {
        var dates = new List<DateTime>();
        StampDayReader? dayReader = null;
        foreach (var line in lines)
        {
            var words = line.SelectMany(x => x.Children).ToList();
            for (int i = 0; i < words.Count; i++)
            {
                if (!DocumentDataExtractor.IsStampMonth(words[i].Text)) continue;
                dayReader ??= new StampDayReader(image, dpi);
                if (dayReader.ReadDay(words[i].Bounds) is not { } day) continue;
                var text = $"{day:00} {string.Join(" ", words.Skip(i).Select(x => x.Text))}";
                if (extractor.ExtractStampDate(text, invoiceDate) is { } date) dates.Add(date);
            }
        }
        return dates;
    }

    private static void DeleteTempFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It can still be in use for a moment (e.g. by an antivirus). It's in the temp folder, so it's deleted later.
            Log.ErrorException("Could not delete a temporary file", ex);
        }
    }

    /// <summary>
    /// Joins the lines that are next to each other, as they can be parts of the same date.
    /// </summary>
    private static List<List<OcrResultElement>> JoinSparseLines(IEnumerable<OcrResultElement> lines)
    {
        var joined = new List<List<OcrResultElement>>();
        OcrResultElement? previous = null;
        foreach (var line in lines)
        {
            bool isSameLine = false;
            if (previous != null)
            {
                var (a, b) = (previous.Bounds, line.Bounds);
                int overlap = Math.Min(a.y + a.h, b.y + b.h) - Math.Max(a.y, b.y);
                int distance = b.x - (a.x + a.w);
                isSameLine = overlap > Math.Min(a.h, b.h) / 2 && Math.Abs(distance) < Math.Max(a.h, b.h);
            }
            if (!isSameLine) joined.Add([]);
            joined[joined.Count - 1].Add(line);
            previous = line;
        }
        return joined;
    }

    private bool CanUseOcr(OcrParams ocrParams) => OcrDeskewer.IsOcrEnabled(scanningContext, ocrParams);

    private async Task<PageText> ReadRotatedText(ProcessedImage image, int rotation, OcrParams ocrParams,
        CancellationToken cancelToken)
    {
        if (cancelToken.IsCancellationRequested) return new PageText("", false);
        using var rotatedImage = Rotate(image, rotation);
        using var rendered = rotatedImage.Render();
        return await ReadText(rotatedImage, rendered, ocrParams, cancelToken);
    }

    private Task<PageText> ReadText(ProcessedImage image, IMemoryImage rendered, OcrParams ocrParams,
        CancellationToken cancelToken, bool ignorePdfText = false)
    {
        var pdfText = ignorePdfText ? null : PdfExporter.ReadPdfText(image, scanningContext.Logger);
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

    /// <summary>
    /// Groups pages into documents as they're added. Unless separatePages is true, documents that would have the same name
    /// are combined even if they aren't consecutive.
    /// </summary>
    internal class DocumentGrouper(
        DocumentDataExtractor extractor, DateTime currentDate, bool separatePages, bool separateInvoices)
    {
        private readonly Dictionary<string, (string Name, DocumentData Data)> _namesByInvoiceKey = new();
        private readonly List<Page> _current = [];
        // The first document that can be combined with the new ones
        private int _groupStart;

        public List<Document> Documents { get; } = [];

        /// <summary>
        /// Adds a page. If it isn't part of the previous document, that document is returned unless it was combined with
        /// one that was already returned.
        /// </summary>
        public Document? Add(Page page)
        {
            var completed = _current.Count > 0 && (separatePages || !IsContinuation(_current, page, separateInvoices))
                ? CompleteCurrent()
                : null;
            _current.Add(page);
            return completed;
        }

        /// <summary>
        /// Completes all the documents, so the next pages will be in different ones. This returns the last document and the
        /// ones that have more pages than when they were returned.
        /// </summary>
        public List<Document> EndGroup()
        {
            var last = _current.Count > 0 ? CompleteCurrent() : null;
            var changed = Documents.Skip(_groupStart).Where(x => x == last || x.HasNewPages).ToList();
            changed.ForEach(x => x.HasNewPages = false);
            _groupStart = Documents.Count;
            _namesByInvoiceKey.Clear();
            return changed;
        }

        private Document? CompleteCurrent()
        {
            var pages = _current.ToList();
            _current.Clear();
            var data = ExtractAll(extractor, pages);
            var (name, nameData) = (data.GetFileNameWithoutDate(), data);
            var invoiceKey = pages.Select(x => x.InvoiceKey).WhereNotNull().FirstOrDefault();
            if (invoiceKey != null && data.HasSubject)
            {
                // The CUIT in the QR code is exact, while the name could have OCR errors
                (name, nameData) = _namesByInvoiceKey.GetOrSet(invoiceKey, (name, nameData));
            }
            var existing = !separatePages && data.HasSubject
                ? Documents.Skip(_groupStart).FirstOrDefault(x =>
                    x.NameData.HasSubject && x.Name == name && !IsHomonym(x.Pages, pages) &&
                    (!separateInvoices || IsSameInvoice(x.Pages, pages)))
                : null;
            if (existing != null)
            {
                existing.Pages.AddRange(pages);
                existing.HasNewPages = true;
                return null;
            }
            var document = new Document(name, nameData, pages);
            Documents.Add(document);
            return document;
        }

        public RecognizedDocument CreateDocument(Document document)
        {
            var pages = document.Pages;
            // The invoices that are combined can have different dates, so we use the latest one
            var invoiceDate = pages.Max(page => page.Data.InvoiceDate);
            var receptionDate = pages.Max(page => page.Data.ReceptionDate);
            var numbers = pages.Select(page => page.Data.InvoiceNumber).WhereNotNull().Distinct().ToList();
            var data = ExtractAll(extractor, pages) with
            {
                InvoiceNumber = numbers.Count == 1 ? numbers[0] : null,
                InvoiceDate = invoiceDate,
                // If the latest invoice has no reception date, the one from a previous invoice would be confusing
                ReceptionDate = receptionDate < invoiceDate ? null : receptionDate
            };
            var name = data.AddDate(document.Name, currentDate);
            return new RecognizedDocument(
                name,
                pages.Select(page => Rotate(page.Image, page.Rotation)).ToList(),
                data,
                (data with
                {
                    Town = document.NameData.Town, HealthInsurerName = document.NameData.HealthInsurerName
                }).GetPlaceholderValues(name),
                pages.SelectMany(page => page.QrCodes).Distinct().ToList());
        }

        // The CUIT is exact, so the full names are only compared if we don't have it
        private bool IsHomonym(List<Page> document1, List<Page> document2)
        {
            var cuit1 = document1.Select(x => x.Invoice?.RecipientId).FirstOrDefault(x => x != null);
            var cuit2 = document2.Select(x => x.Invoice?.RecipientId).FirstOrDefault(x => x != null);
            return cuit1 != null && cuit2 != null
                ? cuit1 != cuit2 && ExtractAll(extractor, document1).IsSubjectFromInitials
                : ExtractAll(extractor, document1).IsHomonymOf(ExtractAll(extractor, document2));
        }

        internal class Document(string name, DocumentData nameData, List<Page> pages)
        {
            public string Name { get; } = name;
            public DocumentData NameData { get; } = nameData;
            public List<Page> Pages { get; } = pages;
            public bool HasNewPages { get; set; }
        }
    }

    private record PageText(string Text, bool IsSideways);

    internal record Page(ProcessedImage Image, int Rotation, string Text, IReadOnlyList<string> QrCodes,
        InvoiceQrCode? Invoice, DocumentData Data)
    {
        /// <summary>
        /// The imported PDF file the page comes from, if any.
        /// </summary>
        public string? PdfPath { get; } = Image.PostProcessingData.OriginalFilePath is { } path &&
                                          Path.GetExtension(path).ToLowerInvariant() == ".pdf"
            ? path
            : null;

        public bool IsInvoice => Invoice != null || Data.InvoiceDate != null || Data.InvoiceNumber != null;

        public string? InvoiceKey { get; } = Invoice?.RecipientId != null
            ? $"{Invoice.IssuerCuit}-{Invoice.RecipientId}"
            : null;
    }
}

/// <summary>
/// A document to be saved to its own file, which can have a name that's the same as other documents.
/// </summary>
internal record RecognizedDocument(string Name, IReadOnlyList<ProcessedImage> Images, DocumentData Data,
    IReadOnlyDictionary<string, string> PlaceholderValues, IReadOnlyList<string> QrCodes) : IDisposable
{
    public void Dispose()
    {
        foreach (var image in Images)
        {
            image.Dispose();
        }
    }
}

/// <summary>
/// A document from DocumentRecognizer.RecognizeLive. If it's returned again with more pages, it has the same key. The page
/// indices are the positions of its pages in the provided images, not including separators.
/// </summary>
internal record LiveDocument(object Key, RecognizedDocument Document, IReadOnlyList<int> PageIndices);
