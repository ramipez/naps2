using NAPS2.ImportExport;
using NAPS2.ImportExport.Documents;
using NAPS2.ImportExport.Email;
using NAPS2.Ocr;

namespace NAPS2.Pdf;

internal class SavePdfOperation : OperationBase
{
    private readonly PdfExporter _pdfExporter;
    private readonly IOverwritePrompt _overwritePrompt;
    private readonly NameManager _nameManager;
    private readonly IEmailProviderFactory? _emailProviderFactory;
    private readonly DocumentRecognizer _documentRecognizer;

    public SavePdfOperation(PdfExporter pdfExporter, IOverwritePrompt overwritePrompt, NameManager nameManager,
        IEmailProviderFactory? emailProviderFactory = null, DocumentRecognizer? documentRecognizer = null)
    {
        _pdfExporter = pdfExporter;
        _overwritePrompt = overwritePrompt;
        _nameManager = nameManager;
        _emailProviderFactory = emailProviderFactory;
        _documentRecognizer = documentRecognizer ?? new DocumentRecognizer(pdfExporter.ScanningContext);

        AllowCancel = true;
        AllowBackground = true;
    }

    public string? FirstFileSaved { get; private set; }

    /// <summary>
    /// Saves the provided images to a PDF file with the given name, or one PDF per image if specified by the settings.
    /// </summary>
    /// <param name="fileName">The file name to save to, which may contain placeholders.</param>
    /// <param name="images">The images to save.</param>
    /// <param name="pdfSettings">The PDF settings.</param>
    /// <param name="ocrParams">The OCR parameters.</param>
    /// <param name="emailMessage">If specified, the saved file(s) are attached to the message and it is sent.</param>
    /// <param name="saveParams">How files are named and existing files are handled.</param>
    public bool Start(string fileName, ICollection<ProcessedImage> images, PdfSettings pdfSettings,
        OcrParams ocrParams, EmailMessage? emailMessage = null, SaveParams? saveParams = null)
    {
        ProgressTitle = emailMessage != null ? UiStrings.EmailPdfProgress : UiStrings.SavePdfProgress;
        saveParams ??= new SaveParams();

        var subFileName = _nameManager.Get(fileName, NameContext.FromSaveParams(saveParams));
        if (Directory.Exists(subFileName))
        {
            // Not supposed to be a directory, but ok...
            fileName = Path.Combine(subFileName, "$(n).pdf");
        }
        var imagesByFile = pdfSettings.SinglePagePdfs
            ? images.Select(x => new[] { x }).ToArray()
            : new[] { images.ToArray() };
        saveParams = saveParams with { BatchCount = Math.Max(saveParams.BatchCount ?? 1, imagesByFile.Length) };
        var context = NameContext.FromSaveParams(saveParams);

        // With placeholders like "$(doc)" we only know each name after recognizing the document
        bool needsDocumentName = NameManager.NeedsDocumentName(fileName);
        var reservations = Enumerable.Range(0, needsDocumentName ? 0 : imagesByFile.Length)
            .Select(i => _nameManager.Reserve(fileName, context with { BatchIndex = (context.BatchIndex ?? 0) + i }))
            .ToList();

        Status = new OperationStatus
        {
            StatusText = needsDocumentName
                ? UiStrings.RecognizingDocument
                : string.Format(UiStrings.SavingFormat, Path.GetFileName(reservations[0].Name)),
            MaxProgress = images.Count
        };

        var singleFile = imagesByFile.Length == 1;
        if (singleFile && !needsDocumentName &&
            saveParams.OverwriteMode.ShouldPromptForPath(reservations[0].Name) &&
            _overwritePrompt.ConfirmOverwrite(reservations[0].Name, multipleFiles: false) != OverwriteResponse.Overwrite)
        {
            reservations.ForEach(x => x.Dispose());
            FailedToStart();
            return false;
        }

        RunAsync(async () =>
        {
            bool result = false;
            List<RecognizedDocument>? documents = null;
            try
            {
                if (needsDocumentName)
                {
                    documents = await _documentRecognizer.Recognize(images, ocrParams, pdfSettings.SinglePagePdfs,
                        context.DateTime, new ProgressHandler(OnProgress, CancelToken),
                        NameManager.NeedsSeparateInvoices(fileName));
                    imagesByFile = documents.Select(x => x.Images.ToArray()).ToArray();
                    singleFile = imagesByFile.Length == 1;
                    Status.CurrentProgress = 0;
                    Status.MaxProgress = singleFile ? images.Count : imagesByFile.Length;
                }
                int i = 0;
                foreach (var imagesForFile in imagesByFile)
                {
                    if (CancelToken.IsCancellationRequested)
                    {
                        result = false;
                        break;
                    }
                    var document = documents?[i];
                    if (document != null)
                    {
                        reservations.Add(_nameManager.Reserve(fileName, context with
                        {
                            BatchIndex = null,
                            DocumentValues = document.PlaceholderValues,
                            SiblingExtension = document.QrCodes.Any() ? QrTextFile.EXTENSION : null
                        }));
                    }
                    var currentFileName = reservations[i].Name;
                    Status.StatusText = string.Format(UiStrings.SavingFormat, Path.GetFileName(currentFileName));
                    InvokeStatusChanged();

                    var progress = new ProgressHandler(singleFile ? OnProgress : null, CancelToken);
                    // If the document was recognized its images are already straightened
                    var imagesToExport = imagesForFile
                        .Select(x => document != null ? x.Clone() : OcrDeskewer.Deskew(_pdfExporter.ScanningContext, x, ocrParams))
                        .ToList();
                    try
                    {
                        result = await RunWithRetry(async () =>
                                await WaitForFileNotInUse(currentFileName) &&
                                await _pdfExporter.Export(currentFileName, imagesToExport,
                                    new PdfExportParams(pdfSettings.Metadata.Substitute(_nameManager, context.DateTime),
                                        pdfSettings.Encryption, pdfSettings.Compat, pdfSettings.Compression),
                                    ocrParams, progress),
                            GetSaveErrorMessage);
                    }
                    finally
                    {
                        imagesToExport.ForEach(x => x.Dispose());
                    }
                    if (!result)
                    {
                        break;
                    }
                    if (document?.QrCodes.Any() == true && emailMessage == null)
                    {
                        QrTextFile.Write(Path.ChangeExtension(currentFileName, QrTextFile.EXTENSION), document);
                    }
                    emailMessage?.Attachments.Add(new EmailAttachment
                    {
                        FilePath = currentFileName,
                        AttachmentName = Path.GetFileName(currentFileName)
                    });
                    if (i == 0)
                    {
                        FirstFileSaved = currentFileName;
                    }
                    i++;
                    if (!singleFile)
                    {
                        OnProgress(i, imagesByFile.Length);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                InvokeError(UiStrings.DontHavePermission, ex);
            }
            catch (Exception ex)
            {
                Log.ErrorException(UiStrings.ErrorSaving, ex);
                InvokeError(UiStrings.ErrorSaving, ex);
            }
            finally
            {
                reservations.ForEach(x => x.Dispose());
                documents?.ForEach(x => x.Dispose());
                GC.Collect();
            }

            if (result && emailMessage != null && _emailProviderFactory != null)
            {
                if (CancelToken.IsCancellationRequested)
                {
                    return false;
                }
                Status.StatusText = UiStrings.UploadingEmail;
                Status.CurrentProgress = 0;
                Status.MaxProgress = 1;
                Status.ProgressType = OperationProgressType.MB;
                InvokeStatusChanged();

                result = await RunWithRetry(
                    () => _emailProviderFactory.Default.SendEmail(emailMessage, ProgressHandler),
                    _ => UiStrings.ErrorEmailing);
            }

            return result;
        });
        Success.ContinueWith(task =>
        {
            if (task.Result)
            {
                if (emailMessage != null)
                {
                    Log.Event(EventType.Email, new EventParams
                    {
                        Name = UiStrings.EmailPdf,
                        Pages = images.Count,
                        FileFormat = ".pdf"
                    });
                }
                else
                {
                    Log.Event(EventType.SavePdf, new EventParams
                    {
                        Name = UiStrings.SavePdf,
                        Pages = images.Count,
                        FileFormat = ".pdf"
                    });
                }
            }
        }, TaskContinuationOptions.OnlyOnRanToCompletion);

        return true;
    }
}
