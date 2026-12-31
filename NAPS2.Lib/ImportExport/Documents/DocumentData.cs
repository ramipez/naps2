namespace NAPS2.ImportExport.Documents;

/// <summary>
/// The data recognized in a scanned document by <see cref="DocumentDataExtractor"/>.
/// </summary>
public record DocumentData
{
    private const string UNKNOWN_TOWN = "SIN PUEBLO";
    private const string UNKNOWN_HEALTH_INSURER = "SIN OBRA SOCIAL";
    private const string UNKNOWN_INVOICE_NUMBER = "SIN NUMERO";
    private const string UNKNOWN_INVOICE_DATE = "SIN EMISION";
    private const int MAX_PART_LENGTH = 100;

    public string? Town { get; init; }

    /// <summary>
    /// The health insurer ("obra social" or "prepaga"). This is the acronym if possible.
    /// </summary>
    public string? HealthInsurer
    {
        get => HealthInsurerName?.Name;
        init => HealthInsurerName = value == null ? null : new HealthInsurerName(value);
    }

    internal HealthInsurerName? HealthInsurerName { get; init; }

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
    /// The number of the invoice including the point of sale (e.g. "00003-00001234"), or null if it isn't known or the
    /// document has several invoices.
    /// </summary>
    public string? InvoiceNumber { get; init; }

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
    /// Whether it's a list of invoices from several towns. In that case there's no town.
    /// </summary>
    internal bool IsInvoiceList { get; init; }

    /// <summary>
    /// Whether the document is about a person or a health insurer that could be recognized.
    /// </summary>
    public bool HasSubject => IsAboutOnePerson || CleanPart(HealthInsurer) != "";

    /// <summary>
    /// Whether the health insurer isn't a known one, so its name could have OCR errors.
    /// </summary>
    internal bool IsInsurerDoubtful => !IsAboutOnePerson && HealthInsurerName is { IsKnown: false };

    /// <summary>
    /// Whether the document is about a health insurer with an acronym that others could have too.
    /// </summary>
    internal bool IsSubjectFromInitials => !IsAboutOnePerson && HealthInsurerName?.IsFromInitials == true;

    // E.g. a list of patients sent to a health insurer has many DNIs, and shouldn't be named after the first one
    private bool IsAboutOnePerson =>
        CleanPart(PersonSurname) != "" && CleanPart(PersonDni) != "" && Dnis.Count <= 1;

    /// <summary>
    /// Gets the file name (without extension) for the document, which is one of:
    /// "TOWN-SURNAME-NAME-DNI" if the document is about a single person,
    /// "TOWN-HEALTH INSURER" if it isn't and a health insurer was recognized, or
    /// "TOWN" if neither was recognized.
    /// The date is added at the end as "-yyyy-MM-dd". For invoices it's the issue date, followed by the reception date if
    /// there is one, as "-yyyy-MM-dd yyyy-MM-dd". Otherwise it's the current date.
    /// </summary>
    public string GetFileName(DateTime currentDate) => AddDate(GetFileNameWithoutDate(), currentDate);

    internal string AddDate(string name, DateTime currentDate)
    {
        var dates = new[] { InvoiceDate, ReceptionDate }.Where(x => x != null).DefaultIfEmpty(currentDate);
        return $"{name}-{string.Join(" ", dates.Select(x => $"{x:yyyy-MM-dd}"))}";
    }

    /// <summary>
    /// Gets the values of the placeholders that can be used in paths. Only the reception date can be empty: the others have
    /// a text that shows what's missing, so the files can be found and their dates can't be confused.
    /// </summary>
    internal Dictionary<string, string> GetPlaceholderValues(string name)
    {
        return new Dictionary<string, string>
        {
            { NameManager.DOCUMENT, name },
            { NameManager.DOCUMENT_TOWN, GetPart(Town, UNKNOWN_TOWN) },
            { NameManager.DOCUMENT_HEALTH_INSURER, GetPart(HealthInsurer, UNKNOWN_HEALTH_INSURER) },
            { NameManager.DOCUMENT_INVOICE_NUMBER, InvoiceNumber ?? UNKNOWN_INVOICE_NUMBER },
            { NameManager.DOCUMENT_INVOICE_DATE, InvoiceDate?.ToString("yyyy-MM-dd") ?? UNKNOWN_INVOICE_DATE },
            { NameManager.DOCUMENT_RECEPTION_DATE, ReceptionDate?.ToString("yyyy-MM-dd") ?? "" }
        };

        static string GetPart(string? value, string defaultValue) =>
            CleanPart(value) is var part && part != "" ? part : defaultValue;
    }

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
        if (IsInvoiceList != other.IsInvoiceList && Town != other.Town) return false;
        if (!HasSubject || !other.HasSubject) return true;
        if (Town != null && other.Town != null && CleanPart(Town) != CleanPart(other.Town)) return false;
        if (IsAboutOnePerson && other.IsAboutOnePerson) return CleanPart(PersonDni) == CleanPart(other.PersonDni);
        return CleanPart(HealthInsurer) == CleanPart(other.HealthInsurer) && !IsHomonymOf(other);
    }

    /// <summary>
    /// Whether this is about a different health insurer than the other document, but with the same name as its acronym was
    /// made from the initials.
    /// </summary>
    internal bool IsHomonymOf(DocumentData other) =>
        !IsAboutOnePerson && !other.IsAboutOnePerson && HealthInsurerName != null && other.HealthInsurerName != null &&
        HealthInsurerName.IsHomonymOf(other.HealthInsurerName);

    // The text comes from the document, so we need to make sure it can't affect the path in unexpected ways
    private static string CleanPart(string? value)
    {
        var folded = TextFolding.Fold(value ?? "");
        var chars = folded.Select(c => c is >= 'A' and <= 'Z' or 'Ñ' or >= '0' and <= '9' ? c : ' ').ToArray();
        var clean = string.Join(" ", new string(chars).Split([' '], StringSplitOptions.RemoveEmptyEntries));
        return clean.Length > MAX_PART_LENGTH ? clean.Substring(0, MAX_PART_LENGTH).TrimEnd() : clean;
    }
}
