namespace NAPS2.ImportExport.Documents;

/// <summary>
/// The data recognized in a scanned document by <see cref="DocumentDataExtractor"/>.
/// </summary>
public record DocumentData
{
    private const string UNKNOWN_TOWN = "SIN PUEBLO";
    private const int MAX_PART_LENGTH = 100;

    public string? Town { get; init; }

    /// <summary>
    /// The health insurer ("obra social" or "prepaga").
    /// </summary>
    public string? HealthInsurer { get; init; }

    /// <summary>
    /// The surname of the main person in the document.
    /// </summary>
    public string? PersonSurname { get; init; }

    /// <summary>
    /// The given names of the main person in the document.
    /// </summary>
    public string? PersonGivenNames { get; init; }

    /// <summary>
    /// The DNI of the main person in the document.
    /// </summary>
    public string? PersonDni { get; init; }

    /// <summary>
    /// The issue date of the invoice, or null if the document isn't an invoice.
    /// </summary>
    public DateTime? InvoiceDate { get; init; }

    /// <summary>
    /// The date the invoice was received by or presented to the recipient (e.g. from a stamp), or null if there isn't one.
    /// </summary>
    public DateTime? ReceptionDate { get; init; }

    public IReadOnlyList<string> Dnis { get; init; } = [];

    public IReadOnlyList<string> Cuits { get; init; } = [];

    public IReadOnlyList<string> Cbus { get; init; } = [];

    public IReadOnlyList<string> Addresses { get; init; } = [];

    public IReadOnlyList<DateTime> Dates { get; init; } = [];

    /// <summary>
    /// Whether the document is about a person or a health insurer that could be recognized.
    /// </summary>
    public bool HasSubject => IsAboutOnePerson || CleanPart(HealthInsurer) != "";

    // E.g. a list of patients sent to a health insurer has many DNIs, and shouldn't be named after the first one
    private bool IsAboutOnePerson =>
        CleanPart(PersonSurname) != "" && CleanPart(PersonDni) != "" && Dnis.Count <= 1;

    /// <summary>
    /// Gets the file name (without extension) for the document, which is one of:
    /// "TOWN-SURNAME-NAME-DNI" if the document is about a single person,
    /// "TOWN-HEALTH INSURER" if it isn't and a health insurer was recognized, or
    /// "TOWN" if neither was recognized.
    /// The date is added at the end as " yyyy-MM-dd". It's the reception date for invoices, or the issue date if there's
    /// no reception date, or otherwise the current date.
    /// </summary>
    public string GetFileName(DateTime currentDate) => AddDate(GetFileNameWithoutDate(), currentDate);

    internal string AddDate(string name, DateTime currentDate) =>
        $"{name} {ReceptionDate ?? InvoiceDate ?? currentDate:yyyy-MM-dd}";

    internal string GetFileNameWithoutDate()
    {
        var town = CleanPart(Town);
        string?[] subject = CleanPart(HealthInsurer) != "" && !IsAboutOnePerson
            ? [HealthInsurer]
            : [PersonSurname, PersonGivenNames, PersonDni];
        return string.Join("-", subject.Select(CleanPart).Where(x => x != "").Prepend(town == "" ? UNKNOWN_TOWN : town));
    }

    /// <summary>
    /// Whether this can be the data of another page of the same document, i.e. it doesn't have a different subject.
    /// </summary>
    public bool IsCompatibleWith(DocumentData other)
    {
        if (!HasSubject || !other.HasSubject) return true;
        if (Town != null && other.Town != null && CleanPart(Town) != CleanPart(other.Town)) return false;
        if (IsAboutOnePerson && other.IsAboutOnePerson) return CleanPart(PersonDni) == CleanPart(other.PersonDni);
        return CleanPart(HealthInsurer) == CleanPart(other.HealthInsurer);
    }

    // The text comes from the document, so we need to make sure it can't affect the path in unexpected ways
    private static string CleanPart(string? value)
    {
        var folded = TextFolding.Fold(value ?? "");
        var chars = folded.Select(c => c is >= 'A' and <= 'Z' or 'Ñ' or >= '0' and <= '9' ? c : ' ').ToArray();
        var clean = string.Join(" ", new string(chars).Split([' '], StringSplitOptions.RemoveEmptyEntries));
        return clean.Length > MAX_PART_LENGTH ? clean.Substring(0, MAX_PART_LENGTH).TrimEnd() : clean;
    }
}
