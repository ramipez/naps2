namespace NAPS2.ImportExport.Documents;

/// <summary>
/// The data recognized in a scanned document by <see cref="DocumentDataExtractor"/>.
/// </summary>
public record DocumentData
{
    private const string UNKNOWN_TOWN = "SIN PUEBLO";
    private const int MAX_PART_LENGTH = 60;

    public string? Town { get; init; }

    /// <summary>
    /// The health insurer ("obra social" or "prepaga").
    /// </summary>
    public string? HealthInsurer { get; init; }

    /// <summary>
    /// The name of the main person in the document, with the surname first.
    /// </summary>
    public string? PersonName { get; init; }

    /// <summary>
    /// The DNI of the main person in the document.
    /// </summary>
    public string? PersonDni { get; init; }

    public IReadOnlyList<string> Dnis { get; init; } = [];

    public IReadOnlyList<string> Cuits { get; init; } = [];

    public IReadOnlyList<string> Cbus { get; init; } = [];

    public IReadOnlyList<string> Addresses { get; init; } = [];

    public IReadOnlyList<DateTime> Dates { get; init; } = [];

    /// <summary>
    /// Gets the file name (without extension) for the document, which is one of:
    /// "TOWN SURNAME NAME DNI yyyy-MM-dd" if the document is about a single person,
    /// "TOWN-HEALTH INSURER yyyy-MM-dd" if it isn't and a health insurer was recognized, or
    /// "TOWN yyyy-MM-dd" if neither was recognized.
    /// </summary>
    public string GetFileName(DateTime scanDate)
    {
        var town = CleanPart(Town);
        if (town == "") town = UNKNOWN_TOWN;
        var insurer = CleanPart(HealthInsurer);
        var person = CleanPart(PersonName);
        var dni = CleanPart(PersonDni);

        // E.g. a list of patients sent to a health insurer has many DNIs, and shouldn't be named after the first one
        bool isAboutOnePerson = person != "" && dni != "" && Dnis.Count <= 1;
        var subject = insurer != "" && !isAboutOnePerson
            ? $"-{insurer}"
            : string.Concat(new[] { person, dni }.Where(x => x != "").Select(x => $" {x}"));
        return $"{town}{subject} {scanDate:yyyy-MM-dd}";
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
