using System.Threading.Channels;
using NAPS2.EtoForms;
using NAPS2.EtoForms.Notifications;
using NAPS2.ImportExport.Images;
using NAPS2.Pdf;
using NAPS2.Scan;

namespace NAPS2.ImportExport;

public class AutoSaver
{
    private readonly ErrorOutput _errorOutput;
    private readonly DialogHelper _dialogHelper;
    private readonly OperationProgress _operationProgress;
    private readonly ISaveNotify _notify;
    private readonly PdfExporter _pdfExporter;
    private readonly IOverwritePrompt _overwritePrompt;
    private readonly Naps2Config _config;
    private readonly ImageContext _imageContext;
    private readonly UiImageList _imageList;
    private readonly NameManager _nameManager;
    private readonly WriteAccessManager _writeAccessManager;

    public AutoSaver(ErrorOutput errorOutput, DialogHelper dialogHelper,
        OperationProgress operationProgress, ISaveNotify notify, PdfExporter pdfExporter,
        IOverwritePrompt overwritePrompt, Naps2Config config, ImageContext imageContext, UiImageList imageList,
        NameManager nameManager, WriteAccessManager writeAccessManager)
    {
        _errorOutput = errorOutput;
        _dialogHelper = dialogHelper;
        _operationProgress = operationProgress;
        _notify = notify;
        _pdfExporter = pdfExporter;
        _overwritePrompt = overwritePrompt;
        _config = config;
        _imageContext = imageContext;
        _imageList = imageList;
        _nameManager = nameManager;
        _writeAccessManager = writeAccessManager;
    }

    /// <summary>
    /// Saves the images while they're still being scanned. If there's a file for the whole scan or the user is prompted for
    /// the path, that's only possible at the end, except for placeholders like "$(doc)" as there's a file per document.
    /// </summary>
    public IAsyncEnumerable<ProcessedImage> Save(AutoSaveSettings settings, IAsyncEnumerable<ProcessedImage> images)
    {
        return AsyncProducers.RunProducer<ProcessedImage>(async produceImage =>
        {
            var imageList = new List<ProcessedImage>();
            ILiveSaver saver = IsDocumentName(settings)
                ? new DocumentSaver(this, settings)
                : new FileSaver(this, settings);
            try
            {
                await foreach (var img in images)
                {
                    imageList.Add(img);
                    if (!settings.ClearImagesAfterSaving)
                    {
                        produceImage(img.Clone());
                    }
                    saver.Add(img);
                }
            }
            finally
            {
                var savedImages = await saver.Finish();
                if (savedImages.Count > 0)
                {
                    // Normally we're supposed to take the CurrentState before the save operation starts, but that
                    // doesn't really work here since populating the UiImageList happens asynchronously so the images
                    // we're saving might not be present yet. In practice waiting until after saving will ensure the
                    // list is populated so that this logic works correctly.
                    _imageList.MarkSaved(_imageList.CurrentState, savedImages);
                }
                var savedSet = new HashSet<ProcessedImage>(savedImages, ReferenceEqualityComparer.Instance);
                foreach (var img in imageList)
                {
                    if (settings.ClearImagesAfterSaving && !savedSet.Contains(img) && !IsSeparator(settings, img))
                    {
                        // Fallback in case auto save failed; pipe back the images that aren't in a file
                        produceImage(img);
                    }
                    else
                    {
                        img.Dispose();
                    }
                }
            }
        });
    }

    private static bool IsSeparator(AutoSaveSettings settings, ProcessedImage image) =>
        settings.Separator == SaveSeparator.PatchT && image.PostProcessingData.Barcode.IsPatchT;

    private bool IsDocumentName(AutoSaveSettings settings) =>
        !settings.PromptForFilePath && NameManager.NeedsDocumentName(settings.FilePath) && IsPdf(settings.FilePath,
            new NameContext { DateTime = DateTime.Now });

    private bool IsPdf(string path, NameContext context) =>
        Path.GetExtension(_nameManager.Get(path, context)).Equals(".pdf", StringComparison.InvariantCultureIgnoreCase);

    private void HandleError(Exception ex)
    {
        Log.ErrorException(UiStrings.AutoSaveError, ex);
        _errorOutput.DisplayError(UiStrings.AutoSaveError, ex);
    }

    private interface ILiveSaver
    {
        void Add(ProcessedImage image);

        /// <summary>
        /// Waits until everything is saved and returns the images that are in a file.
        /// </summary>
        Task<IReadOnlyList<ProcessedImage>> Finish();
    }

    /// <summary>
    /// Saves each document once it's recognized, for names with placeholders like "$(doc)".
    /// </summary>
    private class DocumentSaver(AutoSaver autoSaver, AutoSaveSettings settings) : ILiveSaver
    {
        private LiveSavePdfOperation? _op;

        public void Add(ProcessedImage image)
        {
            if (_op == null)
            {
                _op = new LiveSavePdfOperation(autoSaver._pdfExporter, autoSaver._nameManager);
                var pdfSettings = autoSaver._config.Get(c => c.PdfSettings);
                _op.Start(settings.FilePath, pdfSettings, autoSaver._config.DefaultOcrParams(),
                    pdfSettings.SinglePagePdfs);
                // This can't be modal as the user needs to see the progress of the scan
                autoSaver._operationProgress.ShowBackgroundProgress(_op);
            }
            if (IsSeparator(settings, image))
            {
                _op.AddSeparator();
                return;
            }
            _op.AddPage(image);
            if (settings.Separator == SaveSeparator.FilePerPage) _op.AddSeparator();
        }

        public async Task<IReadOnlyList<ProcessedImage>> Finish()
        {
            if (_op == null) return [];
            _op.CompleteAdding();
            try
            {
                await _op.Success;
            }
            catch (Exception ex)
            {
                autoSaver.HandleError(ex);
            }
            if (_op.FirstError is { } error)
            {
                autoSaver._errorOutput.DisplayError(error.ErrorMessage, error.Exception);
            }
            else if (_op.FirstFileSaved != null)
            {
                autoSaver._notify.PdfSaved(_op.FirstFileSaved);
            }
            return _op.SavedPages;
        }
    }

    /// <summary>
    /// Saves a file for each page, or for each group of pages between separators.
    /// </summary>
    private class FileSaver : ILiveSaver
    {
        private readonly AutoSaver _autoSaver;
        private readonly AutoSaveSettings _settings;
        private readonly TaskCompletionSource _scanEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<List<ProcessedImage>> _scans = Channel.CreateUnbounded<List<ProcessedImage>>();
        private readonly Task<IReadOnlyList<ProcessedImage>> _saveTask;
        private List<ProcessedImage> _images = [];

        public FileSaver(AutoSaver autoSaver, AutoSaveSettings settings)
        {
            _autoSaver = autoSaver;
            _settings = settings;
            _saveTask = Task.Run(SaveScans);
        }

        public void Add(ProcessedImage image)
        {
            bool isSeparator = IsSeparator(_settings, image);
            if (!isSeparator) _images.Add(image);
            if (isSeparator || _settings.Separator == SaveSeparator.FilePerPage) CompleteScan();
        }

        public Task<IReadOnlyList<ProcessedImage>> Finish()
        {
            _scanEnd.SetResult();
            CompleteScan();
            _scans.Writer.Complete();
            return _saveTask;
        }

        private void CompleteScan()
        {
            if (_images.Count == 0) return;
            _scans.Writer.TryWrite(_images);
            _images = [];
        }

        private async Task<IReadOnlyList<ProcessedImage>> SaveScans()
        {
            // Don't interrupt the scan with dialogs
            if (_settings.PromptForFilePath) await _scanEnd.Task;

            var savedImages = new List<ProcessedImage>();
            string? firstFileSaved = null;
            bool ok = true;
            int count = 0;
            var saveParams = new SaveParams
            {
                OverwriteMode = OverwriteMode.Never,
                OpenEndedSequence = true
            };
            // A single file can have a different name than the first one of several, so we need to know if there's another
            List<ProcessedImage>? first = null;
            await foreach (var scan in _scans.Reader.ReadAllAsync())
            {
                if (count == 0 && first == null)
                {
                    first = scan;
                    continue;
                }
                if (first != null)
                {
                    await Save(first, true);
                    first = null;
                }
                await Save(scan, true);
            }
            if (first != null) await Save(first, false);
            if (count > 1 && ok)
            {
                _autoSaver._notify.ImagesSaved(savedImages.Count, firstFileSaved!);
            }
            return savedImages;

            async Task Save(List<ProcessedImage> images, bool multiple)
            {
                try
                {
                    // The actual count isn't known yet, but in an open-ended sequence it only matters if it's more than one
                    var fileParams = saveParams with { BatchCount = multiple ? 2 : 1, BatchIndex = count++ };
                    var (success, filePath) = await _autoSaver.SaveOneFile(_settings, fileParams, images, !multiple,
                        !_scanEnd.Task.IsCompleted);
                    if (success)
                    {
                        savedImages.AddRange(images);
                        firstFileSaved ??= filePath;
                    }
                    ok &= success;
                }
                catch (Exception ex)
                {
                    // Only show the first error, as the next files probably have the same one
                    if (ok) _autoSaver.HandleError(ex);
                    ok = false;
                }
            }
        }
    }

    private async Task<(bool, string?)> SaveOneFile(AutoSaveSettings settings, SaveParams saveParams,
        List<ProcessedImage> images, bool doNotify, bool scanning)
    {
        string path = settings.FilePath;
        if (settings.PromptForFilePath)
        {
            // The dialog handles conflicts itself, so the default is just the configured name with placeholders filled in
            var defaultPath = _nameManager.Get(path, new NameContext { DateTime = saveParams.DateTime });
            string? newPath = null!;
            if (Invoker.Current.InvokeGet(() => _dialogHelper.PromptToSavePdfOrImage(defaultPath, out newPath)))
            {
                path = newPath!;
                // The user chose (and confirmed overwriting) this exact name, so it shouldn't be numbered as part of
                // the sequence
                saveParams = saveParams with
                {
                    OverwriteMode = OverwriteMode.Confirmed,
                    OpenEndedSequence = false,
                    BatchIndex = null,
                    BatchCount = null
                };
            }
            else
            {
                return (false, null);
            }
        }
        bool isPdf = IsPdf(path, NameContext.FromSaveParams(saveParams));
        if (settings.PromptForFilePath)
        {
            if (!_writeAccessManager.EnsureWriteAccess(path, out var accessPath,
                    images.Count == 1 || isPdf && !_config.Get(c => c.PdfSettings.SinglePagePdfs)
                        ? WriteAccessContext.Default
                        : WriteAccessContext.RequireDirectory))
            {
                return (false, null);
            }
            path = accessPath;
        }
        if (isPdf)
        {
            var op = new SavePdfOperation(_pdfExporter, _overwritePrompt, _nameManager);
            if (op.Start(path, images, _config.Get(c => c.PdfSettings), _config.DefaultOcrParams(),
                    saveParams: saveParams))
            {
                ShowProgress(op, scanning);
            }
            bool success = await op.Success;
            if (success && doNotify && op.FirstFileSaved != null)
            {
                _notify.PdfSaved(op.FirstFileSaved);
            }
            return (success, op.FirstFileSaved);
        }
        else
        {
            var op = new SaveImagesOperation(_overwritePrompt, _imageContext, _nameManager);
            if (op.Start(path, images, _config.Get(c => c.ImageSettings), saveParams))
            {
                ShowProgress(op, scanning);
            }
            bool success = await op.Success;
            if (success && doNotify && op.FirstFileSaved != null)
            {
                _notify.ImagesSaved(images.Count, op.FirstFileSaved);
            }
            return (success, op.FirstFileSaved);
        }
    }

    private void ShowProgress(IOperation op, bool scanning)
    {
        if (scanning)
        {
            // The user is already seeing the progress of the scan
            _operationProgress.Attach(op);
        }
        else
        {
            _operationProgress.ShowProgress(op);
        }
    }
}
