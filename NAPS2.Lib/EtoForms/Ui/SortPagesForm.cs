using System.Collections.Immutable;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Widgets;
using NAPS2.ImportExport.Documents;

namespace NAPS2.EtoForms.Ui;

public class SortPagesForm : EtoDialogBase
{
    private static readonly PageSortField[] AllFields =
    [
        PageSortField.None, PageSortField.HealthInsurer, PageSortField.Town, PageSortField.InvoiceNumber,
        PageSortField.InvoiceDate, PageSortField.ReceptionDate
    ];

    // Any of the fields can be combined, so there's a level for each one
    private readonly List<DropDownWidget<PageSortField>> _levels =
        AllFields.Skip(1).Select(_ => new DropDownWidget<PageSortField> { Format = GetName, Items = AllFields }).ToList();

    public SortPagesForm(Naps2Config config) : base(config)
    {
    }

    /// <summary>
    /// The selected fields in order of priority, or null if the user cancelled.
    /// </summary>
    public IReadOnlyList<PageSortField>? Result { get; private set; }

    protected override void BuildLayout()
    {
        Title = UiStrings.SortPagesFormTitle;

        FormStateController.RestoreFormState = false;
        FormStateController.FixedHeightLayout = true;

        var fields = Config.Get(c => c.SortPagesFields);
        foreach (var (level, i) in _levels.Select((x, i) => (x, i)))
        {
            level.SelectedItem = i < fields.Count ? fields[i] : PageSortField.None;
        }

        LayoutController.Content = L.Column(
            C.Label(UiStrings.SortPagesPrompt),
            L.Column(_levels.Select((x, i) => L.Row(
                C.Label($"{i + 1}.").AlignCenter(),
                x.AsControl().Scale().NaturalWidth(300)
            )).Expand()),
            L.Row(
                C.Filler(),
                L.OkCancel(
                    C.OkButton(this, Submit),
                    C.CancelButton(this))
            )
        );
    }

    private void Submit()
    {
        var fields = _levels.Select(x => x.SelectedItem).Where(x => x != PageSortField.None).Distinct()
            .ToImmutableList();
        Config.User.Set(c => c.SortPagesFields, fields);
        Result = fields;
    }

    private static string GetName(PageSortField field) => field switch
    {
        PageSortField.HealthInsurer => UiStrings.SortPagesHealthInsurer,
        PageSortField.Town => UiStrings.SortPagesTown,
        PageSortField.InvoiceNumber => UiStrings.SortPagesInvoiceNumber,
        PageSortField.InvoiceDate => UiStrings.SortPagesInvoiceDate,
        PageSortField.ReceptionDate => UiStrings.SortPagesReceptionDate,
        _ => UiStrings.SortPagesNone
    };
}
