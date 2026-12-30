using System.Text.RegularExpressions;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// The name used for a health insurer, which is its acronym if possible.
/// </summary>
/// <param name="Name">The acronym, or another short name.</param>
/// <param name="FullName">The full name, or null if it isn't known.</param>
/// <param name="IsFromInitials">
/// Whether the acronym was made from the initials of the full name. In that case, different insurers can have the same one.
/// </param>
internal record HealthInsurerName(string Name, string? FullName = null, bool IsFromInitials = false)
{
    private const int MIN_WORDS = 3;
    private const int MAX_ACRONYM_LENGTH = 12;
    // Invoices only have the start of long names. Shorter names could be the start of many others.
    private const int MIN_PARTIAL_NAME_LENGTH = 30;

    private const string Organization =
        "(?:OBRA SOCIAL|ACCION SOCIAL|INSTITUTO|ASOCIACION MUTUAL|MUTUAL|CAJA|ADMINISTRACION PROVINCIAL|DIRECCION)";

    private static readonly Regex OrganizationName = new($@"^{Organization}(?!\w)");

    private static readonly Regex AcronymBeforeName = new($@"^([A-Z]{{3,{MAX_ACRONYM_LENGTH}}}) (?={Organization}(?!\w))");

    private static readonly HashSet<string> MinorWords =
        ["DE", "DEL", "LA", "LAS", "LOS", "EL", "Y", "E", "EN", "A", "AL", "PARA", "POR", "CON"];

    // From https://infocud.com/obra-social/, which has the insurers registered in the Superintendencia de Servicios de
    // Salud. The lists of the user have priority over this.
    private static readonly (string Acronym, string FullName)[] KnownAcronyms =
    [
        ("OSPRERA", "OBRA SOCIAL DEL PERSONAL RURAL Y ESTIBADORES DE LA REPUBLICA ARGENTINA"),
        ("OSPEDYC", "OBRA SOCIAL DEL PERSONAL DE ENTIDADES DEPORTIVAS Y CIVILES"),
        ("OSPECON", "OBRA SOCIAL DEL PERSONAL DE LA CONSTRUCCION"),
        ("OSPATCA", "OBRA SOCIAL DEL PERSONAL ADMINISTRATIVO Y TECNICO DE LA CONSTRUCCION Y AFINES"),
        ("OSPOCE", "OBRA SOCIAL DEL PERSONAL DEL ORGANISMO DE CONTROL EXTERNO"),
        ("OSDEPYM", "OBRA SOCIAL DE EMPRESARIOS, PROFESIONALES Y MONOTRIBUTISTAS"),
        ("OSFATLYF", "OBRA SOCIAL DE LA FEDERACION ARGENTINA DE TRABAJADORES DE LUZ Y FUERZA"),
        ("OSECAC", "OBRA SOCIAL DE LOS EMPLEADOS DE COMERCIO Y ACTIVIDADES CIVILES"),
        ("OSPM", "OBRA SOCIAL DEL PERSONAL DE MAESTRANZA"),
        ("OSPACP", "OBRA SOCIAL DEL PERSONAL AUXILIAR DE CASAS PARTICULARES"),
        ("OSPE", "OBRA SOCIAL DE PETROLEROS"),
        ("OSPE", "OBRA SOCIAL DE PETROLEROS O S PE"),
        ("OSPECOR", "OBRA SOCIAL DE PETROLEROS DE CORDOBA"),
        ("OSPEPRI", "OBRA SOCIAL DE PETROLEROS PRIVADOS"),
        ("OSSEG", "OBRA SOCIAL DE LA ACTIVIDAD DE SEGUROS, REASEGUROS, CAPITALIZACION Y AHORRO Y PRESTAMO PARA LA VIVIENDA"),
        ("OSUOMRA", "OBRA SOCIAL DE LA UNION OBRERA METALURGICA DE LA REPUBLICA ARGENTINA"),
        ("OSPF", "OBRA SOCIAL DEL PERSONAL DE FARMACIA"),
        ("OSIM", "OBRA SOCIAL DEL PERSONAL DE DIRECCION DE LA INDUSTRIA METALURGICA Y DEMAS ACTIVIDADES EMPRESARIAS"),
        ("OSCHOCA", "OBRA SOCIAL DE CHOFERES DE CAMIONES"),
        ("OSUTHGRA", "OBRA SOCIAL DE LA UNION DE TRABAJADORES DEL TURISMO, HOTELEROS Y GASTRONOMICOS DE LA REPUBLICA ARGENTINA"),
        ("OSSIMRA", "OBRA SOCIAL DE LOS SUPERVISORES DE LA INDUSTRIA METALMECANICA DE LA REPUBLICA ARGENTINA"),
        ("OSPS MERCEDES", "OBRA SOCIAL DEL PERSONAL SUPERIOR MERCEDES BENZ ARGENTINA"),
        ("OSTVLA", "OBRA SOCIAL DE TECNICOS DE VUELO DE LINEAS AEREAS"),
        ("OSOCNA", "OBRA SOCIAL DE COMISARIOS NAVALES"),
        ("OSCEP", "OBRA SOCIAL DE CAPATACES ESTIBADORES PORTUARIOS"),
        ("OSPAT", "OBRA SOCIAL DEL PERSONAL DE LA ACTIVIDAD DEL TURF"),
        ("OSCOEMA", "OBRA SOCIAL DE LA CONFEDERACION DE OBREROS Y EMPLEADOS MUNICIPALES ARGENTINA"),
        ("OPDEA", "OBRA SOCIAL DEL PERSONAL DE DIRECCION DE LAS EMPRESAS DE LA ALIMENTACION Y DEMAS ACTIVIDADES EMPRESARIAS"),
        ("OSFATUN", "OBRA SOCIAL DE LA FEDERACION ARGENTINA DEL TRABAJADOR DE LAS UNIVERSIDADES NACIONALES")
    ];

    /// <summary>
    /// Whether the two names are for different insurers even if they have the same initials.
    /// </summary>
    public bool IsHomonymOf(HealthInsurerName other) =>
        (IsFromInitials || other.IsFromInitials) &&
        !(FullName != null && other.FullName != null &&
          (FullName.StartsWith(other.FullName) || other.FullName.StartsWith(FullName)));

    /// <summary>
    /// Gets the short name for the name of an insurer that was read from a document or a list.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="userNames">The names in the list of the user, which have priority.</param>
    public static HealthInsurerName Create(string name, IReadOnlyCollection<HealthInsurerName> userNames)
    {
        var fullName = Normalize(name);
        if (FindByFullName(fullName, userNames) is { } userName) return userName;
        // E.g. "OPDEA-OBRA SOCIAL DEL PERSONAL DE DIRECCION"
        var acronym = AcronymBeforeName.Match(fullName);
        if (acronym.Success)
        {
            return new HealthInsurerName(acronym.Groups[1].Value, fullName.Substring(acronym.Length));
        }
        if (!OrganizationName.IsMatch(fullName)) return new HealthInsurerName(TextFolding.Fold(name));
        if (FindByFullName(fullName, KnownNames) is { } knownName) return knownName;
        var words = fullName.Split(' ').Where(x => !MinorWords.Contains(x)).ToList();
        return words.Count < MIN_WORDS
            ? new HealthInsurerName(fullName)
            : new HealthInsurerName(new string(words.Select(x => x[0]).ToArray()), fullName, true);
    }

    /// <summary>
    /// Gets the names in a line of the user's list. This can be empty if there's no acronym, only a full name.
    /// </summary>
    public static IEnumerable<HealthInsurerName> FromList(string[] names)
    {
        var acronym = !IsFullName(names[0])
            ? names[0]
            : names.FirstOrDefault(x => x.Length <= MAX_ACRONYM_LENGTH && !x.Contains(' '));
        if (acronym == null) return [];
        // Some acronyms are normally written with periods, e.g. "O.S.P.E."
        acronym = TextFolding.Fold(acronym.Contains(' ') ? acronym : acronym.Replace(".", ""));
        var fullNames = names.Where(IsFullName).Select(Normalize).ToList();
        return fullNames.Count == 0
            ? [new HealthInsurerName(acronym)]
            : fullNames.Select(x => new HealthInsurerName(acronym, x));
    }

    private static readonly HealthInsurerName[] KnownNames =
        KnownAcronyms.Select(x => new HealthInsurerName(x.Acronym, Normalize(x.FullName))).ToArray();

    private static bool IsFullName(string name) => OrganizationName.IsMatch(Normalize(name));

    private static HealthInsurerName? FindByFullName(string fullName, IReadOnlyCollection<HealthInsurerName> names)
    {
        var exact = names.FirstOrDefault(x => x.FullName == fullName);
        if (exact != null || fullName.Length < MIN_PARTIAL_NAME_LENGTH) return exact;
        var partial = names.Where(x => x.FullName?.StartsWith(fullName) == true).ToList();
        return partial.Select(x => x.Name).Distinct().Count() == 1 ? partial[0] : null;
    }

    private static string Normalize(string name) =>
        Regex.Replace(TextFolding.Fold(name), @"[^A-ZÑ0-9]+", " ").Trim();
}
