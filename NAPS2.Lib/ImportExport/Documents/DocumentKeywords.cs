using System.Text;
using System.Text.RegularExpressions;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// The towns and health insurers to look for in documents. These are read from text files in the NAPS2 data folder that
/// the user can edit, with one name per line, optionally followed by alternatives separated by semicolons. The
/// alternatives can also be CUITs, which identify the name even if it can't be read in the document.
/// </summary>
public class DocumentKeywords
{
    public const string TOWNS_FILE = "municipios.txt";
    public const string HEALTH_INSURERS_FILE = "obras_sociales.txt";

    private const string DefaultTowns =
        """
        # Municipios o pueblos a buscar en los documentos, uno por línea.
        # Se pueden agregar otras formas de escribirlo separadas por punto y coma. Por ejemplo:
        # GENERAL PUEYRREDON; MAR DEL PLATA; GRAL. PUEYRREDON
        # También se puede agregar el CUIT del municipio, para reconocerlo aunque no se pueda leer el nombre. Por ejemplo:
        # MAR DEL PLATA; 30-12345678-1
        # Aunque un pueblo no esté en la lista, se reconoce si aparece como "Municipalidad de ..." o "Localidad: ..."
        """;

    private const string DefaultHealthInsurers =
        """
        # Obras sociales y prepagas a buscar en los documentos, una por línea.
        # Se pueden agregar otras formas de escribirla separadas por punto y coma.
        # También se puede agregar el CUIT, para reconocerla aunque no se pueda leer el nombre.
        # Lo primero es la sigla que se usa en el nombre de los archivos. Por ejemplo:
        # OSEJ; OBRA SOCIAL DE EJEMPLO; 30-12345678-1
        # Si una obra social no está en la lista y no se conoce su sigla, se usan sus iniciales.
        PAMI; INSSJP; INSTITUTO NACIONAL DE SERVICIOS SOCIALES PARA JUBILADOS Y PENSIONADOS
        IOMA; INSTITUTO DE OBRA MEDICO ASISTENCIAL
        OSDE
        OSECAC; OBRA SOCIAL DE LOS EMPLEADOS DE COMERCIO
        OSDEPYM
        OSPRERA
        OSPE
        OSPACA
        OSPAT
        OSPIT
        OSPIA
        OSPECON
        OSPEDYC
        OSUTHGRA
        OSUOMRA
        OSMATA
        OSPLAD
        OSDOP
        OSSEG
        OSPSA; OBRA SOCIAL DEL PERSONAL DE LA SANIDAD
        OSCHOCA
        OSFATLYF
        OSPRES
        OBSBA
        UPCN; UNION PERSONAL
        APROSS
        IAPOS
        IPROSS
        SEMPRE
        DASPU
        DOSUBA
        SWISS MEDICAL
        GALENO
        MEDIFE
        MEDICUS
        OMINT
        SANCOR SALUD
        PREVENCION SALUD
        AVALIAN; ACA SALUD
        FEDERADA SALUD
        ACCORD SALUD
        HOMINIS
        LUIS PASTEUR
        JERARQUICOS SALUD
        """;

    private static readonly Regex CuitValue = new(@"(?<=^(?:CUIT\s*:?\s*)?)\d{2}[-. ]?\d{2}\.?\d{3}\.?\d{3}[-. ]?\d$");

    private readonly List<HealthInsurerName> _healthInsurerNames = [];

    private DocumentKeywords(IEnumerable<string> towns, IEnumerable<string> healthInsurers)
    {
        Towns = ParseLines(towns);
        HealthInsurers = ParseLines(healthInsurers);
        SetHealthInsurerNames();
    }

    internal IReadOnlyList<Keyword> Towns { get; }

    internal IReadOnlyList<Keyword> HealthInsurers { get; }

    /// <summary>
    /// Loads the lists from the given folder, creating the files if they don't exist so the user can edit them.
    /// </summary>
    public static DocumentKeywords Load(string folder) => new(
        ReadOrCreate(Path.Combine(folder, TOWNS_FILE), DefaultTowns),
        ReadOrCreate(Path.Combine(folder, HEALTH_INSURERS_FILE), DefaultHealthInsurers));

    /// <summary>
    /// Gets the short name for an insurer that isn't in the list, or that is but has its name cut off.
    /// </summary>
    internal HealthInsurerName GetHealthInsurerName(string name) => HealthInsurerName.Create(name, _healthInsurerNames);

    private void SetHealthInsurerNames()
    {
        var withoutAcronym = new List<Keyword>();
        foreach (var keyword in HealthInsurers)
        {
            var names = HealthInsurerName.FromList(keyword.Aliases).ToList();
            if (names.Count == 0)
            {
                withoutAcronym.Add(keyword);
                continue;
            }
            keyword.HealthInsurerName = names[0];
            _healthInsurerNames.AddRange(names);
        }
        // The acronym can be in another line with the same name or CUIT
        foreach (var keyword in withoutAcronym)
        {
            keyword.HealthInsurerName =
                HealthInsurers.FirstOrDefault(x => !withoutAcronym.Contains(x) && x.Cuits.Intersect(keyword.Cuits).Any())
                    ?.HealthInsurerName ?? GetHealthInsurerName(keyword.Aliases[0]) with { IsKnown = true };
        }
    }

    private static string[] ReadOrCreate(string path, string defaultContent)
    {
        try
        {
            if (File.Exists(path))
            {
                return File.ReadAllLines(path);
            }
            File.WriteAllText(path, defaultContent.ReplaceLineEndings(), new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ErrorException($"Could not access {path}", ex);
        }
        return defaultContent.Split('\n');
    }

    private static List<Keyword> ParseLines(IEnumerable<string> lines) => lines
        .Select(line => line.Trim())
        .Where(line => line != "" && !line.StartsWith("#"))
        .Select(line => line.Split(';').Select(x => x.Trim()).Where(x => x != "").ToArray())
        .Select(values => (
            Names: values.Where(x => ParseCuit(x) == null).ToArray(),
            Cuits: values.Select(ParseCuit).WhereNotNull().ToArray()))
        .Where(x => x.Names.Length > 0)
        .Select(x => new Keyword(x.Names[0], x.Names, x.Cuits))
        .ToList();

    private static string? ParseCuit(string value)
    {
        var match = CuitValue.Match(TextFolding.Fold(value));
        return match.Success ? new string(match.Value.Where(char.IsDigit).ToArray()) : null;
    }

    /// <summary>
    /// A name to look for, which can be written in several ways.
    /// </summary>
    internal class Keyword(string name, string[] aliases, string[] cuits)
    {
        private const int MAX_ACRONYM_LENGTH = 6;

        private readonly (Regex Regex, bool IsShort)[] _patterns = aliases.Select(alias =>
        {
            var words = TextFolding.Fold(alias).Split([' '], StringSplitOptions.RemoveEmptyEntries);
            bool isShort = words.Length == 1 && words[0].Length <= MAX_ACRONYM_LENGTH;
            // Acronyms can be written with periods, e.g. "O.S.D.E."
            var pattern = isShort
                ? string.Join(@"\.?", words[0].Select(c => Regex.Escape(c.ToString())))
                : string.Join(@"\s+", words.Select(Regex.Escape));
            return (new Regex($@"(?<!\w){pattern}(?!\w)"), isShort);
        }).ToArray();

        public string Name { get; } = TextFolding.Fold(name);

        public string[] Aliases { get; } = aliases;

        /// <summary>
        /// The name to use for the keyword if it's a health insurer.
        /// </summary>
        public HealthInsurerName HealthInsurerName { get; set; } =
            new(TextFolding.Fold(name)) { IsKnown = true };

        /// <summary>
        /// The CUITs that identify the keyword, which only have digits.
        /// </summary>
        public IReadOnlyList<string> Cuits { get; } = cuits;

        /// <summary>
        /// Gets the positions and lengths where the keyword appears. Acronyms must be in uppercase if requireUpperAcronyms is true,
        /// as otherwise they could be normal words (e.g. "sempre").
        /// </summary>
        public IEnumerable<(int Index, int Length)> Find(string text, string foldedText, bool requireUpperAcronyms) =>
            _patterns.SelectMany(pattern => pattern.Regex.Matches(foldedText)
                .Where(match => !(requireUpperAcronyms && pattern.IsShort) ||
                                !text.Substring(match.Index, match.Length).Any(char.IsLower))
                .Select(match => (match.Index, match.Length)));
    }
}
