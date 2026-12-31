using System.Threading;
using System.Threading.Channels;
using NAPS2.ImportExport;
using NAPS2.ImportExport.Documents;
using NAPS2.Ocr;

namespace NAPS2.Pdf;

/// <summary>
/// Saves PDF files with placeholders like "$(doc)" while the pages are still being scanned. Pages are recognized in the
/// background and each document is saved once it's complete, i.e. when there's a page from another document.
/// </summary>
internal class LiveSavePdfOperation : OperationBase
{
    private readonly PdfExporter _pdfExporter;
    private readonly NameManager _nameManager;
    private readonly DocumentRecognizer _documentRecognizer;

    private readonly Channel<ProcessedImage?> _pages = Channel.CreateUnbounded<ProcessedImage?>();
    private readonly List<ProcessedImage> _addedPages = [];
    private readonly HashSet<int> _savedPages = [];
    private readonly Dictionary<object, SavedFile> _savedFiles = new();
    private int _pagesDone;

    public LiveSavePdfOperation(PdfExporter pdfExporter, NameManager nameManager,
        DocumentRecognizer? documentRecognizer = null)
    {
        _pdfExporter = pdfExporter;
        _nameManager = nameManager;
        _documentRecognizer = documentRecognizer ?? new DocumentRecognizer(pdfExporter.ScanningContext);

        ProgressTitle = UiStrings.SavePdfProgress;
        AllowCancel = true;
        AllowBackground = true;
    }

    public string? FirstFileSaved { get; private set; }

    /// <summary>
    /// The first error, if any. The other documents are still saved.
    /// </summary>
    public OperationErrorEventArgs? FirstError { get; private set; }

    /// <summary>
    /// The pages that are in a file. This should only be used once the operation has finished.
    /// </summary>
    public IReadOnlyList<ProcessedImage> SavedPages => _addedPages.Where((_, i) => _savedPages.Contains(i)).ToList();

    /// <summary>
    /// Starts saving the pages provided to AddPage. Existing files are never overwritten.
    /// </summary>
    public void Start(string fileName, PdfSettings pdfSettings, OcrParams ocrParams, bool separatePages = false)
    {
        var dateTime = DateTime.Now;
        Status = new OperationStatus { StatusText = UiStrings.RecognizingDocument };
        Error += (_, args) => FirstError ??= args;

        RunAsync(async () =>
        {
            bool success = true;
            try
            {
                var documents = _documentRecognizer.RecognizeLive(_pages.Reader, ocrParams, separatePages, dateTime,
                    NameManager.NeedsSeparateInvoices(fileName), PageDone, CancelToken);
                await foreach (var document in documents)
                {
                    using var recognized = document.Document;
                    if (await RunWithRetry(() => Save(document, fileName, dateTime, pdfSettings, ocrParams),
                            GetSaveErrorMessage))
                    {
                        _savedPages.UnionWith(document.PageIndices);
                    }
                    else
                    {
                        success = false;
                    }
                    Status.StatusText = UiStrings.RecognizingDocument;
                    InvokeStatusChanged();
                }
            }
            catch (OperationCanceledException) when (CancelToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.ErrorException(UiStrings.ErrorSaving, ex);
                InvokeError(UiStrings.ErrorSaving, ex);
                return false;
            }
            finally
            {
                GC.Collect();
            }
            if (success && _savedPages.Count > 0)
            {
                Log.Event(EventType.SavePdf, new EventParams
                {
                    Name = UiStrings.SavePdf,
                    Pages = _savedPages.Count,
                    FileFormat = ".pdf"
                });
            }
            return success && !CancelToken.IsCancellationRequested;
        });
    }

    /// <summary>
    /// Adds a page, which must not be disposed until the operation has finished.
    /// </summary>
    public void AddPage(ProcessedImage image)
    {
        _addedPages.Add(image);
        _pages.Writer.TryWrite(image);
        OnProgress(Volatile.Read(ref _pagesDone), _addedPages.Count);
    }

    /// <summary>
    /// Saves the previous pages without waiting for the next ones, which will be in different files.
    /// </summary>
    public void AddSeparator() => _pages.Writer.TryWrite(null);

    /// <summary>
    /// Must be called once there are no more pages, so that the operation can finish.
    /// </summary>
    public void CompleteAdding() => _pages.Writer.TryComplete();

    private void PageDone() => OnProgress(Interlocked.Increment(ref _pagesDone), _addedPages.Count);

    private async Task<bool> Save(LiveDocument liveDocument, string fileName, DateTime dateTime, PdfSettings pdfSettings,
        OcrParams ocrParams)
    {
        var document = liveDocument.Document;
        var nameContext = new NameContext
        {
            DateTime = dateTime,
            Numbering = Numbering.OnConflict,
            DocumentValues = document.PlaceholderValues,
            SiblingExtension = document.QrCodes.Any() ? QrTextFile.EXTENSION : null
        };

        if (!_savedFiles.TryGetValue(liveDocument.Key, out var previous))
        {
            using var reservation = _nameManager.Reserve(fileName, nameContext);
            if (!await Export(reservation.Name)) return false;
            FinishFile(reservation.Name);
            return true;
        }

        // The document has more pages than when it was saved, so the file is replaced. The previous file is kept until
        // the new one is complete.
        var tempPath = Path.Combine(Path.GetDirectoryName(previous.PdfPath)!, Path.GetRandomFileName());
        try
        {
            if (!await Export(tempPath, previous.PdfPath)) return false;
            using var backup = previous.MoveToBackup();
            using var reservation = _nameManager.Reserve(fileName, nameContext);
            Directory.CreateDirectory(Path.GetDirectoryName(reservation.Name)!);
            File.Move(tempPath, reservation.Name);
            backup?.Delete();
            FinishFile(reservation.Name);
            return true;
        }
        finally
        {
            File.Delete(tempPath);
        }

        Task<bool> Export(string path, string? displayPath = null)
        {
            Status.StatusText = string.Format(UiStrings.SavingFormat, Path.GetFileName(displayPath ?? path));
            InvokeStatusChanged();
            return _pdfExporter.Export(path, document.Images.ToList(),
                new PdfExportParams(pdfSettings.Metadata.Substitute(_nameManager, dateTime),
                    pdfSettings.Encryption, pdfSettings.Compat, pdfSettings.Compression),
                ocrParams, CancelToken);
        }

        void FinishFile(string path)
        {
            var textPath = document.QrCodes.Any() ? Path.ChangeExtension(path, QrTextFile.EXTENSION) : null;
            // Set this first so that the PDF isn't saved twice if there's an error with the text file and it's retried
            _savedFiles[liveDocument.Key] = new SavedFile(path, textPath);
            if (FirstFileSaved == null || FirstFileSaved == previous?.PdfPath) FirstFileSaved = path;
            if (textPath != null) QrTextFile.Write(textPath, document);
        }
    }

    /// <summary>
    /// A file saved by this operation, which can be replaced if it wasn't changed by anything else.
    /// </summary>
    private class SavedFile(string pdfPath, string? textPath)
    {
        private readonly (long, DateTime) _version = GetVersion(pdfPath);

        public string PdfPath => pdfPath;

        /// <summary>
        /// Renames the files so their names are available. If it isn't possible (e.g. the PDF is open in another program)
        /// they're left as they are and this returns null.
        /// </summary>
        public Backup? MoveToBackup()
        {
            var backup = new Backup();
            try
            {
                if (!File.Exists(pdfPath) || GetVersion(pdfPath) != _version) return null;
                backup.Move(pdfPath);
                if (textPath != null && File.Exists(textPath)) backup.Move(textPath);
                return backup;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.ErrorException("Could not replace a file, so another one will be saved", ex);
                backup.Dispose();
                return null;
            }
        }

        private static (long, DateTime) GetVersion(string path)
        {
            var info = new FileInfo(path);
            return (info.Length, info.LastWriteTimeUtc);
        }
    }

    /// <summary>
    /// Files that were renamed, which are restored when disposed unless they were deleted.
    /// </summary>
    private class Backup : IDisposable
    {
        private readonly List<(string Path, string BackupPath)> _files = [];

        public void Move(string path)
        {
            var backupPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
            File.Move(path, backupPath);
            _files.Add((path, backupPath));
        }

        public void Delete()
        {
            foreach (var (_, backupPath) in _files)
            {
                try
                {
                    File.Delete(backupPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.ErrorException("Could not delete a file that was replaced", ex);
                }
            }
            _files.Clear();
        }

        public void Dispose()
        {
            foreach (var (path, backupPath) in _files) File.Move(backupPath, path);
            _files.Clear();
        }
    }
}
