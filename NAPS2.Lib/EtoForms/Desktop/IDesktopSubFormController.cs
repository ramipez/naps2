using NAPS2.EtoForms.Ui;
using NAPS2.ImportExport.Documents;

namespace NAPS2.EtoForms.Desktop;

public interface IDesktopSubFormController
{
    IDesktopSubFormController WithSelection(Func<ListSelection<UiImage>> selectionFunc,
        Action<ImageEditor>? editorHost = null);
    void ShowCropForm();
    void ShowBrightnessContrastForm();
    void ShowHueSaturationForm();
    void ShowBlackWhiteForm();
    void ShowSharpenForm();
    void ShowCompressForm();
    void ShowSplitForm();
    void ShowCombineForm();
    void ShowRotateForm();
    void ShowProfilesForm();
    void ShowOcrForm();
    void ShowBatchScanForm();
    void ShowScannerSharingForm();
    void ShowPreview();
    void ShowPreviewPane();
    void ShowPreviewWindow();
    void ShowPdfSettingsForm();
    void ShowImageSettingsForm();
    void ShowEmailSettingsForm();
    void ShowAboutForm();
    void ShowSettingsForm();
    void ShowToolbarSettingsForm();
    void ShowManualDuplexForm();
    IReadOnlyList<PageSortField>? ShowSortPagesForm();
}