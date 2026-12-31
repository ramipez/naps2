using NAPS2.Ocr;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Sorts pages by the data recognized in them. The pages of an invoice are kept together in their original order, and the
/// ones where the data can't be read are left at the end.
/// </summary>
internal class SortPagesOperation : OperationBase
{
    private readonly DocumentRecognizer _documentRecognizer;

    public SortPagesOperation(DocumentRecognizer documentRecognizer)
    {
        _documentRecognizer = documentRecognizer;

        AllowCancel = true;
        AllowBackground = true;
    }

    public bool Start(UiImageList imageList, IReadOnlyList<PageSortField> fields, OcrParams ocrParams)
    {
        fields = fields.Where(x => x != PageSortField.None).Distinct().ToList();
        var uiImages = imageList.Images;
        if (fields.Count == 0 || uiImages.Count == 0) return false;

        ProgressTitle = UiStrings.SortPagesFormTitle;
        Status = new OperationStatus
        {
            StatusText = UiStrings.RecognizingDocument,
            MaxProgress = uiImages.Count
        };
        var images = uiImages.Select(x => x.GetClonedImage()).ToList();

        RunAsync(async () =>
        {
            try
            {
                var groups = await _documentRecognizer.GroupPages(images, ocrParams,
                    fields.Contains(PageSortField.ReceptionDate), new ProgressHandler(OnProgress, CancelToken));
                if (CancelToken.IsCancellationRequested) return false;
                if (groups.All(x => fields.All(field => GetSortKey(x.Data, field) == null)))
                {
                    InvokeError(UiStrings.SortPagesNoData, new InvalidOperationException(UiStrings.SortPagesNoData));
                    return false;
                }
                // The sort is stable, so pages with the same data stay in the same order
                var sorted = groups.OrderBy(_ => 0);
                foreach (var field in fields)
                {
                    sorted = sorted.ThenBy(x => GetSortKey(x.Data, field) == null)
                        .ThenBy(x => GetSortKey(x.Data, field), StringComparer.Ordinal);
                }
                imageList.Mutate(new ListMutation<UiImage>.Arrange(
                    sorted.SelectMany(x => x.Indices).Select(i => uiImages[i])));
                return true;
            }
            finally
            {
                images.ForEach(x => x.Dispose());
            }
        });
        return true;
    }

    private static string? GetSortKey(DocumentData data, PageSortField field)
    {
        var key = field switch
        {
            PageSortField.Town => data.Town == null ? null : TextFolding.Fold(data.Town),
            PageSortField.HealthInsurer => data.HealthInsurer == null ? null : TextFolding.Fold(data.HealthInsurer),
            PageSortField.InvoiceNumber => data.InvoiceNumber,
            PageSortField.InvoiceDate => data.InvoiceDate?.ToString("yyyyMMdd"),
            PageSortField.ReceptionDate => data.ReceptionDate?.ToString("yyyyMMdd"),
            _ => null
        };
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
