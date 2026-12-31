using System.Text.RegularExpressions;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Extracts data from the text of Argentine administrative and health documents. This is based on labels
/// (e.g. "Apellido y Nombre:"), known names, and check digits, as the text comes from OCR and has no reliable layout.
/// </summary>
public class DocumentDataExtractor(DocumentKeywords keywords, DateTime currentDate)
{
    // OCR commonly confuses these letters with digits
    private const string D = "[0-9OIL]";

    private const string DNI_LABEL =
        @"(?<!\w)(?:D\.?\s?N\.?\s?I|L\.?\s?[EC]|DOCUMENTO(?:\s+NACIONAL\s+DE\s+IDENTIDAD)?|DOC)(?!\w)\.?";

    private static readonly Regex DniPattern = new(
        DNI_LABEL + @"\s*(?:TIPO\s*)?(?:Y\s*)?(?:DNI)?\s*(?:N(?:UMERO|UM|RO|O)?\.?\s?[°º*]?\.?)?\s*[:.\-]*\s*" +
        $@"({D}{{1,2}}[.,\s]?{D}{{3}}[.,\s]?{D}{{3}})(?!\w)");

    private static readonly Regex CuitPattern = new(
        @"(?<!\d)(2[034567]|3[034])[-–\s.]{0,3}(\d{2}\.?\d{3}\.?\d{3})[-–\s.]{0,3}(\d)(?!\d)");

    // The same, but it can have one digit more or less
    private static readonly Regex CuitWithErrorsPattern = new(
        @"(?<!\d)(?:\d{10,12}|\d{1,3}[-–\s.]{1,3}\d{2}\.?\d{3}\.?\d{3}[-–\s.]{0,3}\d|\d{2}[-–\s.]{1,3}\d{7,9}[-–\s.]{1,3}\d)(?!\d)");

    private static readonly Regex CbuPattern = new(@"(?<!\d)(?:\d[ \-.]?){21}\d(?!\d)");

    private static readonly Regex NumericDatePattern = new(
        @"(?<![\d/\-.])(?:(?<d>\d{1,2})\s?([/\-.])\s?(?<m>\d{1,2})\s?\1\s?(?<y>\d{4}|\d{2})|(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2}))(?![\d/\-]|\.\d)");

    private static readonly Regex InvoiceDateLabel = new(
        @"(?<!\w)FECHA\s+(?:DE\s+)?(?:LA\s+)?(?:EMISION|FACTURA|COMPROBANTE)[ \t]*[:.\-]*[ \t]*(?=\d)");

    // Usually from a stamp
    private static readonly Regex ReceptionLabel = new(
        @"(?<!\w)(?:FECHA\s+(?:DE\s+)?(?:LA\s+)?(?:RECEPCION|PRESENTACION|RECIBIDO|INGRESO)|RECIBID[OA]|RECEPCIONAD[OA]|" +
        @"PRESENTAD[OA]|RECEPCION|MESA\s+(?:GENERAL\s+)?DE\s+ENTRADAS?)(?!\w)");

    private static readonly Regex OtherDateLabel =
        new(@"(?<!\w)(?:EMISION|VTO|VENCIMIENTO|VENCE|PERIODO|NACIMIENTO|INICIO|HASTA)(?!\w)");

    private static readonly Regex StampDatePattern = new(
        @"(?<!\d)(\d ?\d|\d)[ \-/.,]*(?:DE\s+)?(ENE|FEB|MAR|ABR|MAY|JUN|JUL|AG[O0]|SEP|SET|[O0]CT|N[O0]V|DIC)[A-Z]*[ \-/.,]*(?:DEL?\s+)?" +
        @"(\d{4}|\d{2})(?!\d)");

    private static readonly Regex StampDateWithErrorsPattern = new(
        // A single digit must be at the start, as otherwise it can be the second one of a day that wasn't read correctly
        @"(?<!\d)(\d ?\d|(?<=^|\n)\d)[ \-/.,]*([EF]N[EF]|F[EF][B8]|MAR|ABR|MA[YV]|JUN|JUL|AG?[O0]|SEP|SET|[O0]CT|N[O0]V|D[I1L][CG])[A-Z]*[ \-/.,]*" +
        @"([\dO]{2,4})(?![\dO])");

    private static readonly Regex StampMonthPattern = new(
        @"^([EF]N[EF]|F[EF][B8]|MAR|ABR|MA[YV]|JUN|JUL|AG?[O0]|SEP|SET|[O0]CT|N[O0]V|D[I1L][CG])");

    private static readonly Regex CommonWords = new(
        @"(?<!\w)(DE|DEL|LA|LAS|LOS|POR|FECHA|TOTAL|SUBTOTAL|IMPORTE|CUIT|IVA|COMPROBANTE|OBRA|SOCIAL|ENTRADA|RECIBIDO|RECEPCION)(?!\w)");

    // E.g. "Punto de Venta: 00003 Comp. Nro: 00001234". OCR can add something between them (e.g. "00003 |<Comp. Nro").
    private static readonly Regex PointOfSaleNumberPattern = new(
        @"PUNTO\s+DE\s+VENTA\s*[:.]?\s*(\d{4,5})(?!\d)\s*(?:\S{1,2}\s?){0,2}\s*COMP[.\s]*N(?:RO|UMERO|[°º])\s*[:.]*\s*(\d{8})(?!\d)");

    // The same, but in separate lines because of the order in which OCR reads the page
    private static readonly Regex PointOfSaleLabel = new(@"PUNTO\s+DE\s+VENTA\s*[:.]?\s*(\d{4,5})(?!\d)");
    private static readonly Regex NumberLabel = new(@"(?<!\w)COMP[.\s]*N(?:RO|UMERO|[°º])\s*[:.]*\s*(\d{8})(?!\d)");

    // E.g. "Factura B N° 0003-00001234"
    private static readonly Regex InvoiceNumberPattern = new(
        @"(?<!\w)(?:N(?:RO|UMERO)?\s*[°º.:]*|FACTURA(?:\s+[""']?[ABCEM][""']?)?)[ \t]*[:.]?[ \t]*(\d{4,5})[ \t]?-[ \t]?(\d{8})(?!\d)");

    // E.g. "0003-00001234" in a list of invoices
    private static readonly Regex ListedInvoiceNumber = new(@"(?<![\d\-])\d{4,5}[ \t]?-[ \t]?\d{8}(?![\d\-])");

    private static readonly Regex OtherNumberLabel = new(@"(?<!\w)(?:REMITO|RECIBO|ASOCIAD[OA]S?|ORDEN|EXPEDIENTE)(?!\w)");

    private static readonly Regex DateLabel = new(@"(?<!\w)FECHA[ \t]*:[ \t]*(?=\d)");

    private static readonly Regex InvoiceTitle = new(
        "(?<!\\w)(?:FACTURA|NOTA\\s+DE\\s+(?:CREDITO|DEBITO))[ \\t]+[\"']?[ABCEM](?!\\w)");

    private static readonly string[] Months =
    [
        "ENERO", "FEBRERO", "MARZO", "ABRIL", "MAYO", "JUNIO", "JULIO", "AGOSTO", "SEPTIEMBRE", "OCTUBRE", "NOVIEMBRE",
        "DICIEMBRE"
    ];

    private static readonly Regex WrittenDatePattern = new(
        $@"(?<!\d)(\d{{1,2}})\s+(?:DIAS\s+)?(?:DEL?\s+)?(?:MES\s+DE\s+)?({string.Join("|", Months)}|SETIEMBRE)\s+(?:DEL?\s+)?(?:AÑO\s+)?(\d{{4}})(?!\d)");

    // Where a value ends when there are several fields on the same line
    private static readonly Regex NextFieldPattern = new(
        @"\t|\s{3,}|\||;|(?<!\w)(?:" +
        @"D\.?N\.?I|C\.?U\.?I\.?[TL]|C\.?B\.?U|DOC(?:UMENTO)?|DOMICILIO|DIRECCION|LOCALIDAD|PARTIDO|PROVINCIA|PCIA|" +
        @"FECHA|TEL(?:EFONO)?|CEL(?:ULAR)?|OBRA\s+SOCIAL|COBERTURA|PREPAGA|PLAN|(?:NRO|N[°º])|NUMERO|AFILIAD[OA]|CREDENCIAL|" +
        @"BENEFICIARI[OA]|PACIENTE|APELLIDOS?|NOMBRES?|EDAD|SEXO|C\.?P|E-?MAIL|CORREO|NACIONALIDAD|ESTADO\s+CIVIL|" +
        @"DIAGNOSTICO|HISTORIA|LEGAJO|CONDICION" +
        @")(?!\w)");

    private static readonly Regex SurnameFirstLabel =
        new(@"(?<!\w)APELLIDOS?\s*(?:\(S\)\s*)?(?:Y|E|,|/|-)\s*NOMBRES?(?:\s*\(S\))?(?!\w)(?:\s*/\s*RAZON\s+SOCIAL)?[ ]*[:.\-]*");

    private static readonly Regex NameFirstLabel =
        new(@"(?<!\w)NOMBRES?\s*(?:\(S\)\s*)?(?:Y|E|,|/|-)\s*APELLIDOS?(?:\s*\(S\))?(?!\w)[ ]*[:.\-]*");

    private static readonly Regex SurnameLabel = new(@"(?<!\w)APELLIDOS?\s*(?:\(S\))?\s*:");

    private static readonly Regex NameLabel = new(@"(?<!\w)NOMBRES?\s*(?:\(S\))?\s*:");

    private static readonly Regex PersonLabel = new(
        @"(?<!\w)(?:PACIENTE|AFILIAD[OA]|BENEFICIARI[OA]|TITULAR|SOLICITANTE|NOMBRE(?:\s+COMPLETO)?|SEÑORE?S?A?(?:\(A\))?)\s*:");

    private static readonly Regex TownLabel = new(
        @"(?<!\w)(?:MUNICIPALIDAD|MUNICIPIO|COMUNA)\s+DEL?\s+(?:LA\s+(?:CIUDAD|LOCALIDAD)\s+DE\s+)?");

    private static readonly Regex LocationLabel =
        new(@"(?<!\w)(?:LOCALIDAD|CIUDAD|PARTIDO|MUNICIPIO)\s*:\s*|(?<!\w)(?:PARTIDO|LOCALIDAD|CIUDAD)\s+DE\s+");

    private static readonly Regex InsurerLabel = new(
        @"(?<!\w)(?:OBRA\s+SOCIAL(?:\s*/\s*PREPAGA)?|O\.\s?SOCIAL|COBERTURA(?:\s+(?:MEDICA|SOCIAL))?|PREPAGA|O\.\s?S\.?)\s*:");

    private static readonly Regex InsurerFullName = new(@"(?<!\w)OBRA\s+SOCIAL\s+(?=(?:DEL?|PARA)\s)");

    private static readonly Regex InvoiceRecipientLabel =
        new(@"(?<!\w)[A-Z]{8}\s+Y\s+NOMBRE\s*/\s*RAZON\s+SOCIAL\s*[:.][ \t]*");

    private static readonly Regex CompanyNameEnd = new(
        @"\t|\s{3,}|\||;|(?<!\w)(?:DOMICILIO|CONDICION|CUIT|C\.U\.I\.T|DNI|FECHA|LOCALIDAD|TEL|TELEFONO|PERIODO)(?!\w)");

    private static readonly Regex InsurerNameEnd = new(
        @"\s+DE\s+LA\s+REP(?:UBLICA(?:\s+ARGENTINA)?)?\.?$|(?:\s+(?:DEL?|LA|LAS|LOS|EL|Y|E))+$");

    // E.g. "R-NOS: 110503" or "RNOS 1-1050-3"
    private static readonly Regex InsurerRegistryNumber =
        new(@"(?<!\w)R[-. ]?N[-. ]?O[-. ]?S[.: ]*(\d-?\d{4}-?\d)(?![\d-])");

    private static readonly Regex NoInsurer = new(@"^(?:NO|NINGUNA|SIN|PARTICULAR|S/)(?!\w)");

    private static readonly Regex AddressLabel = new(
        @"(?<!\w)(?:(?:DOMICILIO|DIRECCION)(?:\s+(?:REAL|LEGAL|FISCAL|PARTICULAR|COMERCIAL|POSTAL))?\s*:|DOMICILIO\s+EN\s|DOMICILIAD[OA]\s+EN\s)");

    // E.g. "Marcos Juárez 552"
    private static readonly Regex StreetAddress = new(@"^(?!.*(?<!\w)COD)[^\d:]+\s(?:N[°º]\s*)?\d{2,5}(?![\w/])");

    private static readonly HashSet<string> Connectors = ["DE", "DEL", "LA", "LAS", "LOS", "EL"];

    private static readonly HashSet<string> TownStopWords =
    [
        "PROVINCIA", "PCIA", "PROV", "SECRETARIA", "SUBSECRETARIA", "DIRECCION", "HOSPITAL", "INTENDENCIA", "HONORABLE",
        "CUIT", "CALLE", "AV", "AVENIDA", "TEL", "FECHA", "DEPARTAMENTO", "PARTIDO", "DECRETO", "ORDENANZA", "EXPEDIENTE",
        "CP", "REPUBLICA", "ARGENTINA", "AREA", "CENTRO", "OFICINA", "OBRA", "DNI", "DOMICILIO",
        "COD", "CODIGO", "FACTURA", "NOTA", "RECIBO", "ORIGINAL", "DUPLICADO", "TRIPLICADO", "PUNTO", "COMP", "RAZON",
        "INGRESOS", "CONDICION", "PERIODO", "APELLIDO"
    ];

    // Words that aren't the name of a town by themselves, so the name must have something else after them
    private static readonly HashSet<string> IncompleteTownNames =
    [
        "DE", "DEL", "LA", "LAS", "LOS", "EL", "VILLA", "SAN", "SANTA", "SANTO", "GENERAL", "CORONEL", "TENIENTE",
        "COMANDANTE", "PRESIDENTE", "ALMIRANTE", "CAPITAN", "SARGENTO", "DOCTOR", "INGENIERO", "GOBERNADOR", "INTENDENTE",
        "COLONIA", "PUERTO", "PUEBLO", "ESTACION", "MONTE", "RIO", "ARROYO", "LAGUNA", "CAÑADA", "VALLE", "ALTA", "ALTO",
        "BAJO", "ALDEA", "BUENA", "BELL", "MAR", "TRES", "JUAN", "JOSE", "MARCOS", "CARLOS", "ADELIA", "JESUS"
    ];

    private static readonly Dictionary<string, string> TownAbbreviations = new()
    {
        { "GRAL", "GENERAL" }, { "CNEL", "CORONEL" }, { "STA", "SANTA" }, { "STO", "SANTO" }, { "TTE", "TENIENTE" },
        { "CTE", "COMANDANTE" }, { "CDTE", "COMANDANTE" }, { "PTE", "PRESIDENTE" }, { "ALTE", "ALMIRANTE" }
    };

    private static readonly HashSet<string> Titles =
        ["SR", "SRA", "SRTA", "SEÑOR", "SEÑORA", "DON", "DOÑA", "DR", "DRA", "LIC", "ING"];

    /// <summary>
    /// Extracts the data from the text of a document. For invoices, the data in the QR code identifies the recipient,
    /// which is who the document is about.
    /// </summary>
    public DocumentData Extract(string text, InvoiceQrCode? invoice = null)
    {
        var folded = TextFolding.Fold(text);

        var cbus = CbuPattern.Matches(folded).Select(x => Digits(x.Value)).Where(IsValidCbu).Distinct().ToList();
        var cuits = CuitPattern.Matches(folded).Select(x => Digits(x.Value)).Where(IsValidCuit)
            .Select(x => $"{x.Substring(0, 2)}-{x.Substring(2, 8)}-{x.Substring(10)}").Distinct().ToList();
        var dniMatches = DniPattern.Matches(folded)
            .Select(x => (x.Index, Dni: Digits(x.Groups[1].Value).TrimStart('0')))
            .Where(x => x.Dni.Length is 7 or 8).ToList();

        var person = FindPerson(text, folded);
        string? personDni = null;
        if (dniMatches.Count > 0)
        {
            personDni = person == null
                ? dniMatches[0].Dni
                : dniMatches.FirstOrDefault(x => x.Index >= person.Value.Index, dniMatches[0]).Dni;
        }
        else
        {
            // The CUIT/CUIL of a person includes their DNI
            var personalCuits = cuits.Where(x => x[0] == '2').ToList();
            if (personalCuits.Count == 1)
            {
                personDni = personalCuits[0].Substring(3, 8).TrimStart('0');
            }
        }

        // If the name of the recipient is known, any other insurer in the text is only a mention or an OCR error
        var recipientName = FindInvoiceRecipient(text, folded, invoice);
        var insurer = FindHealthInsurer(text, folded, recipientName == null);
        var personName = person?.Name;
        if (invoice?.RecipientId != null && recipientName is { } recipient)
        {
            if (invoice.RecipientDni != null)
            {
                personName = NormalizeName(recipient, NameOrder.SurnameFirst) ?? personName;
                personDni = invoice.RecipientDni;
                dniMatches.Clear();
            }
            else
            {
                insurer = FindInsurerByName(recipient)?.HealthInsurerName ?? CreateInsurerName(recipient);
                personName = null;
                personDni = null;
            }
        }

        else if (invoice == null && recipientName != null && FindInsurerByName(recipientName) is { } known)
        {
            // Without the QR code we only know that the recipient isn't a person if it's an insurer in the list
            insurer = known.HealthInsurerName;
            personName = null;
            personDni = null;
        }

        // The name can be incomplete, but the number in the registry of insurers is short and easy to read
        if (InsurerRegistryNumber.Matches(folded).Select(x => HealthInsurerName.GetFullName(x.Groups[1].Value.Replace("-", "")))
                .WhereNotNull().Distinct().ToList() is [var registeredName])
        {
            insurer = keywords.GetHealthInsurerName(registeredName);
        }

        // The CUITs in the user's lists are exact, so they have priority over the names in the text
        var allCuits = new[] { invoice?.IssuerCuit, invoice?.RecipientId }.WhereNotNull()
            .Concat(cuits.Select(x => x.Replace("-", ""))).ToList();
        insurer = (FindByCuit(keywords.HealthInsurers, allCuits) ??
                   (invoice?.RecipientId == null ? FindBySimilarCuit(keywords.HealthInsurers, folded, allCuits) : null))
            ?.HealthInsurerName ?? insurer;

        var invoiceDate = invoice?.Date ?? FindInvoiceDate(folded);
        bool isInvoiceList = invoice == null && IsInvoiceList(text, folded);
        return new DocumentData
        {
            Town = isInvoiceList ? null
                : FindByCuit(keywords.Towns, allCuits)?.Name ?? FindTown(text, folded),
            IsInvoiceList = isInvoiceList,
            HealthInsurerName = insurer,
            PersonSurname = personName?.Surname,
            PersonGivenNames = personName?.GivenNames,
            PersonDni = personDni,
            InvoiceNumber = invoice != null ? invoice.Number ?? FindInvoiceNumber(folded)
                : invoiceDate != null || InvoiceTitle.IsMatch(folded) || HasPointOfSaleNumber(folded)
                    ? FindInvoiceNumber(folded)
                : null,
            InvoiceDate = invoiceDate,
            ReceptionDate = invoice != null || invoiceDate != null || InvoiceTitle.IsMatch(folded)
                ? FindReceptionDate(folded, invoiceDate)
                : null,
            Dnis = dniMatches.Select(x => x.Dni).Concat(personDni == null ? [] : [personDni]).Distinct().ToList(),
            Cuits = cuits,
            Cbus = cbus,
            Addresses = AddressLabel.Matches(folded).Select(x => GetValue(text, folded, x.Index + x.Length))
                .Where(x => x != "").Distinct().ToList(),
            Dates = FindDates(folded)
        };
    }

    private static DocumentKeywords.Keyword? FindByCuit(IReadOnlyList<DocumentKeywords.Keyword> keywords,
        IEnumerable<string> cuits) =>
        cuits.Select(cuit => keywords.FirstOrDefault(x => x.Cuits.Contains(cuit))).FirstOrDefault(x => x != null);

    /// <summary>
    /// Finds the keyword with a CUIT that is the same as an invalid one in the text except for one digit that's different,
    /// missing or added, which must be an OCR error.
    /// </summary>
    private static DocumentKeywords.Keyword? FindBySimilarCuit(IReadOnlyList<DocumentKeywords.Keyword> keywords,
        string folded, IReadOnlyCollection<string> validCuits)
    {
        var invalidCuits = CuitWithErrorsPattern.Matches(folded).Select(x => Digits(x.Value))
            .Where(x => !IsValidCuit(x)).Distinct().ToList();
        var similar = keywords.Where(keyword => keyword.Cuits.Any(cuit => !validCuits.Contains(cuit) &&
            invalidCuits.Any(x => HasOneError(x, cuit)))).ToList();
        return similar.Count == 1 ? similar[0] : null;

        static bool HasOneError(string cuit, string correct)
        {
            int start = 0, end = 0;
            int length = Math.Min(cuit.Length, correct.Length);
            while (start < length && cuit[start] == correct[start]) start++;
            while (end < length - start && cuit[cuit.Length - 1 - end] == correct[correct.Length - 1 - end]) end++;
            return Math.Max(cuit.Length, correct.Length) - start - end == 1;
        }
    }

    /// <summary>
    /// Whether the text is a list of invoices from several towns, so it isn't about any of them.
    /// </summary>
    private bool IsInvoiceList(string text, string folded)
    {
        if (HasPointOfSaleNumber(folded) ||
            ListedInvoiceNumber.Matches(folded).Select(x => x.Value).Distinct().Take(2).Count() < 2)
        {
            return false;
        }
        var towns = TownLabel.Matches(folded).Select(x => ReadTown(text.Substring(x.Index + x.Length))?.Name).WhereNotNull()
            .Select(x => FindKeyword(keywords.Towns, x, x)?.Name ?? x)
            .Concat(keywords.Towns.Where(x => x.Find(text, folded, true).Any()).Select(x => x.Name))
            .Distinct().ToList();
        // The name can be cut off
        return towns.Count(x => !towns.Any(y => y != x && y.StartsWith(x))) > 1;
    }

    /// <summary>
    /// Gets the number of the invoice, or null if there isn't one or there are several and it isn't clear which one it is.
    /// </summary>
    private static string? FindInvoiceNumber(string folded)
    {
        var matches = PointOfSaleNumberPattern.Matches(folded).ToList();
        if (matches.Count == 0 && HasPointOfSaleNumber(folded))
        {
            var pointsOfSale = PointOfSaleLabel.Matches(folded).Select(x => x.Groups[1].Value.PadLeft(5, '0')).Distinct().ToList();
            var separateNumbers = NumberLabel.Matches(folded).Select(x => x.Groups[1].Value).Distinct().ToList();
            return pointsOfSale.Count == 1 && separateNumbers.Count == 1 ? $"{pointsOfSale[0]}-{separateNumbers[0]}" : null;
        }
        if (matches.Count == 0)
        {
            matches = InvoiceNumberPattern.Matches(folded).Where(x =>
            {
                int lineStart = x.Index == 0 ? 0 : folded.LastIndexOf('\n', x.Index - 1) + 1;
                return !OtherNumberLabel.IsMatch(folded.Substring(lineStart, x.Index - lineStart));
            }).ToList();
        }
        var numbers = matches.Select(x => $"{x.Groups[1].Value.PadLeft(5, '0')}-{x.Groups[2].Value}").Distinct().ToList();
        return numbers.Count == 1 ? numbers[0] : null;
    }

    private static bool HasPointOfSaleNumber(string folded) => PointOfSaleNumberPattern.IsMatch(folded) ||
        PointOfSaleLabel.IsMatch(folded) && NumberLabel.IsMatch(folded);

    private string? FindTown(string text, string folded)
    {
        return FindLabelled(TownLabel) ?? FindKeyword(keywords.Towns, text, folded)?.Name ?? FindLabelled(LocationLabel);

        string? FindLabelled(Regex label)
        {
            var towns = label.Matches(folded).Select(x => ReadTown(text.Substring(x.Index + x.Length)))
                .OfType<(string Name, bool CanBeIncomplete)>().ToList();
            var known = towns.Select(x => FindKeyword(keywords.Towns, x.Name, x.Name)?.Name).FirstOrDefault(x => x != null);
            if (known != null) return known;
            if (towns.Count == 0) return null;

            // Titles are often split in several lines (e.g. "MUNICIPALIDAD DE VILLA / NUEVA"), so if the first name could be
            // incomplete we look for the full name in the rest of the document
            var (name, canBeIncomplete) = towns[0];
            var fullName = towns.Select(x => x.Name).FirstOrDefault(x => x.StartsWith(name + " "));
            return canBeIncomplete && fullName != null ? fullName : name;
        }
    }

    /// <summary>
    /// Reads the town at the start of the text. CanBeIncomplete is true if the name could continue in another line.
    /// </summary>
    private static (string Name, bool CanBeIncomplete)? ReadTown(string text)
    {
        var lines = text.TrimStart().Split('\n');
        var (words, isWholeLine) = ReadTownWords(lines[0]);
        if (isWholeLine && words.Count > 0 && lines.Length > 1 && !StreetAddress.IsMatch(lines[1]) &&
            IncompleteTownNames.Contains(words[words.Count - 1]))
        {
            // The rest of the name must be on the next line
            words.AddRange(ReadTownWords(lines[1]).Words);
        }
        bool canBeIncomplete = isWholeLine || words.Count > 0 && IncompleteTownNames.Contains(words[words.Count - 1]);
        while (words.Count > 0 && Connectors.Contains(words[words.Count - 1]))
        {
            words.RemoveAt(words.Count - 1);
        }
        var town = string.Join(" ", words);
        return town.Any(char.IsLetter) && town.Length > 2 ? (town, canBeIncomplete) : null;
    }

    private static (List<string> Words, bool IsWholeLine) ReadTownWords(string line)
    {
        var words = new List<string>();
        foreach (var token in Tokenize(line.Trim()))
        {
            var word = TextFolding.Fold(token).Trim('.', ',', ';', ':', '"', '\'', '(', ')', '-');
            bool isNumber = words.Count == 0 && word.Length <= 2 && word.All(char.IsDigit); // E.g. "25 de Mayo"
            if (word.Length == 0 || TownStopWords.Contains(word)) return (words, false);
            if (!isNumber && (word.Length == 1 || !word.All(char.IsLetter))) return (words, false);
            // In normal sentences the name ends at the first word in lowercase
            if (char.IsLower(token.TrimStart('"', '\'', '(')[0]) && !Connectors.Contains(word)) return (words, false);
            bool isAbbreviation = TownAbbreviations.TryGetValue(word, out var fullWord);
            words.Add(fullWord ?? word);
            if (words.Count == 6 || !isAbbreviation && !char.IsLetterOrDigit(token[token.Length - 1])) return (words, false);
        }
        return (words, true);
    }

    // The end of the name is often cut off, so it's removed to always have the same name
    private HealthInsurerName CreateInsurerName(string name) =>
        keywords.GetHealthInsurerName(InsurerNameEnd.Replace(TextFolding.Fold(name), ""));

    private HealthInsurerName? FindHealthInsurer(string text, string folded, bool allowMentions)
    {
        var labelled = InsurerLabel.Matches(folded).Select(x => GetValue(text, folded, x.Index + x.Length))
            .Where(x => x.Count(char.IsLetter) >= 3 && !NoInsurer.IsMatch(TextFolding.Fold(x))).ToList();
        foreach (var value in labelled)
        {
            var known = FindKeyword(keywords.HealthInsurers, value, TextFolding.Fold(value), false);
            if (known != null) return known.HealthInsurerName;
        }
        if (labelled.Count > 0) return CreateInsurerName(labelled[0]);
        var fullName = InsurerFullName.Match(folded);
        var name = fullName.Success ? ReadCompanyName(text, fullName.Index) : null;
        if (name != null)
        {
            // The acronym can be before the full name, e.g. "OSPECON OBRA SOCIAL DEL PERSONAL DE LA CONSTRUCCION"
            int lineStart = fullName.Index == 0 ? 0 : text.LastIndexOf('\n', fullName.Index - 1) + 1;
            var nameWithAcronym = text.Substring(lineStart, fullName.Index - lineStart) + name;
            var known = FindKeyword(keywords.HealthInsurers, nameWithAcronym, TextFolding.Fold(nameWithAcronym));
            if (known != null) return known.HealthInsurerName;
            // A line in uppercase is the actual name, but otherwise it can be a sentence that mentions other things too
            if (!name.Any(char.IsLower)) return CreateInsurerName(name);
        }
        return (allowMentions ? FindKeyword(keywords.HealthInsurers, text, folded)?.HealthInsurerName : null) ??
               (name != null ? CreateInsurerName(name.Split(',', '.')[0]) : null);
    }

    /// <summary>
    /// Finds the insurer in the list that has the provided name, which can have a wrong letter because of OCR errors.
    /// </summary>
    private DocumentKeywords.Keyword? FindInsurerByName(string name)
    {
        const int minLength = 10;

        var folded = TextFolding.Fold(name);
        if (FindKeyword(keywords.HealthInsurers, name, folded) is { } known) return known;
        var similar = keywords.HealthInsurers.Where(x => x.Aliases.Select(TextFolding.Fold).Any(alias =>
            alias.Length >= minLength && folded.Length >= alias.Length &&
            (folded.Length == alias.Length || !char.IsLetterOrDigit(folded[alias.Length])) &&
            alias.Zip(folded, (a, b) => a != b).Count(isDifferent => isDifferent) == 1)).ToList();
        return similar.Count == 1 ? similar[0] : null;
    }

    private static string? FindInvoiceRecipient(string text, string folded, InvoiceQrCode? invoice)
    {
        // With OCR the name is after its label, but the text in the original PDF files is in a different order, with the
        // name after the issuer's CUIT
        foreach (Match match in InvoiceRecipientLabel.Matches(folded))
        {
            int start = match.Index + match.Length;
            if (ReadCompanyName(text, start) is { } name) return name;
        }
        if (invoice == null) return null;
        var issuer = Regex.Match(folded, $@"(?<=^|\n){Regex.Escape(invoice.IssuerCuit ?? "-")}\s*\n");
        return issuer.Success ? ReadCompanyName(text, issuer.Index + issuer.Length) : null;
    }

    /// <summary>
    /// Gets the name of a company or organization, which can take two lines if it's long. Returns null if there's no name
    /// in the line.
    /// </summary>
    private static string? ReadCompanyName(string text, int start)
    {
        const int minWrappedLength = 30;

        var lines = text.Substring(start).Split('\n');
        var name = CutAtNextField(lines[0]);
        if (name.Count(char.IsLetter) < 3) return null;
        if (lines.Length > 1 && name.Length >= minWrappedLength && !name.Any(char.IsLower))
        {
            var next = lines[1].Trim();
            if (next != "" && next == CutAtNextField(next) &&
                next.All(c => char.IsUpper(c) || c is ' ' or '.' or '-' or ',' or '(' or ')'))
            {
                name += " " + next;
            }
        }
        return name;

        static string CutAtNextField(string line)
        {
            var next = CompanyNameEnd.Match(TextFolding.Fold(line));
            return (next.Success ? line.Substring(0, next.Index) : line).Trim(' ', '\r', '.', ',', ':', '-');
        }
    }

    private static DocumentKeywords.Keyword? FindKeyword(IReadOnlyList<DocumentKeywords.Keyword> keywords, string text,
        string folded, bool requireUpperAcronyms = true)
    {
        // Prefer the name that appears the most, and then the one that appears first, and the longest one if
        // a name is the start of another
        return keywords
            .Select(x => (Keyword: x, Matches: x.Find(text, folded, requireUpperAcronyms).ToList()))
            .Where(x => x.Matches.Count > 0)
            .OrderByDescending(x => x.Matches.Count).ThenBy(x => x.Matches.Min(y => y.Index))
            .ThenByDescending(x => x.Matches.Max(y => y.Length))
            .Select(x => x.Keyword).FirstOrDefault();
    }

    private static (PersonName Name, int Index)? FindPerson(string text, string folded)
    {
        return FindLabelled(SurnameFirstLabel, NameOrder.SurnameFirst)
               ?? FindSeparateNames()
               ?? FindLabelled(NameFirstLabel, NameOrder.NameFirst)
               ?? FindLabelled(PersonLabel, NameOrder.Unknown)
               ?? FindBeforeDni();

        (PersonName, int)? FindLabelled(Regex label, NameOrder order)
        {
            foreach (Match match in label.Matches(folded))
            {
                var name = NormalizeName(GetValue(text, folded, match.Index + match.Length), order);
                if (name != null) return (name, match.Index);
            }
            return null;
        }

        (PersonName, int)? FindSeparateNames()
        {
            var surnameLabel = SurnameLabel.Match(folded);
            if (!surnameLabel.Success) return null;
            var nameLabel = NameLabel.Match(folded, surnameLabel.Index);
            if (!nameLabel.Success) nameLabel = NameLabel.Match(folded);
            if (!nameLabel.Success) return null;
            var surname = ReadNameWords(GetValue(text, folded, surnameLabel.Index + surnameLabel.Length));
            var name = ReadNameWords(GetValue(text, folded, nameLabel.Index + nameLabel.Length));
            if (surname.Count == 0 || name.Count == 0) return null;
            return (new PersonName(JoinWords(surname), JoinWords(name)), Math.Min(surnameLabel.Index, nameLabel.Index));
        }

        // E.g. "Juan Pérez, DNI 12.345.678"
        (PersonName, int)? FindBeforeDni()
        {
            foreach (Match match in DniPattern.Matches(folded))
            {
                int lineStart = match.Index == 0 ? 0 : text.LastIndexOf('\n', match.Index - 1) + 1;
                var tokens = Tokenize(text.Substring(lineStart, match.Index - lineStart)).ToList();
                var nameTokens = new List<string>();
                for (int i = tokens.Count - 1; i >= 0 && nameTokens.Count < 5; i--)
                {
                    var token = tokens[i];
                    var word = token.TrimEnd(',', '-', '–', '(');
                    if (word == "" && nameTokens.Count == 0) continue;
                    bool isName = word.Length > 1 && word.All(c => char.IsLetter(c) || c == '\'') &&
                                  (char.IsUpper(word[0]) || Connectors.Contains(TextFolding.Fold(word)));
                    if (!isName || Titles.Contains(TextFolding.Fold(word))) break;
                    // Drop the comma just before the DNI, but not the one in "PÉREZ, Juan"
                    nameTokens.Insert(0, nameTokens.Count == 0 ? word : token);
                }
                if (nameTokens.Count > 0 && nameTokens.Count == tokens.Count && lineStart > 0)
                {
                    nameTokens.InsertRange(0, GetNameStartFromPreviousLine(lineStart));
                }
                while (nameTokens.Count > 0 && char.IsLower(nameTokens[0][0])) nameTokens.RemoveAt(0);
                var name = NormalizeName(string.Join(" ", nameTokens), NameOrder.Unknown);
                if (name != null) return (name, lineStart);
            }
            return null;
        }

        // In normal sentences the name can be split between two lines. We only consider that if it's clear where the name
        // starts (e.g. "... y el Sr. Juan"), as otherwise the previous line could be anything.
        IEnumerable<string> GetNameStartFromPreviousLine(int lineStart)
        {
            var previousLine = text.Substring(0, lineStart - 1);
            var tokens = Tokenize(previousLine.Substring(previousLine.LastIndexOf('\n') + 1).TrimEnd('\r'));
            int title = Array.FindLastIndex(tokens, x => Titles.Contains(TextFolding.Fold(x).Trim('.', ',')));
            var start = tokens.Skip(title + 1).ToList();
            return title >= 0 && start.Count <= 4 && start.All(x => x.All(char.IsLetter)) ? start : [];
        }
    }

    /// <summary>
    /// Splits a name into surname and given names. Returns null if it doesn't look like a full name.
    /// </summary>
    private static PersonName? NormalizeName(string value, NameOrder order)
    {
        int comma = value.IndexOf(',');
        if (comma > 0)
        {
            var surname = ReadNameWords(value.Substring(0, comma));
            var name = ReadNameWords(value.Substring(comma + 1));
            if (surname.Count is > 0 and <= 3 && name.Count > 0)
            {
                return new PersonName(JoinWords(surname), JoinWords(name));
            }
            value = value.Substring(0, comma);
        }

        var words = ReadNameWords(value);
        if (words.Count < 2) return null;
        if (order == NameOrder.SurnameFirst) return SplitSurnameFirst(words);

        // E.g. "Juan PÉREZ"
        var upper = words.Where(x => !x.Any(char.IsLower)).ToList();
        if (upper.Count > 0 && upper.Count < words.Count)
        {
            return new PersonName(JoinWords(upper), JoinWords(words.Except(upper)));
        }

        // Without other information, names in uppercase are usually from forms and lists that have the surname first
        if (order == NameOrder.Unknown && upper.Count == words.Count) return SplitSurnameFirst(words);

        int surnameStart = words.Count - 1;
        while (surnameStart > 1 && Connectors.Contains(TextFolding.Fold(words[surnameStart - 1]))) surnameStart--;
        return new PersonName(JoinWords(words.Skip(surnameStart)), JoinWords(words.Take(surnameStart)));
    }

    // We can't know if there are two surnames, so we assume there's only one
    private static PersonName SplitSurnameFirst(List<string> words)
    {
        int surnameLength = 1;
        while (surnameLength < words.Count - 1 && Connectors.Contains(TextFolding.Fold(words[surnameLength - 1])))
        {
            surnameLength++;
        }
        return new PersonName(JoinWords(words.Take(surnameLength)), JoinWords(words.Skip(surnameLength)));
    }

    private static string JoinWords(IEnumerable<string> words) => TextFolding.Fold(string.Join(" ", words));

    private static List<string> ReadNameWords(string value)
    {
        var words = new List<string>();
        foreach (var token in Tokenize(value))
        {
            var word = token.Trim('.', ',', ':', '-', '_');
            if (words.Count == 0 && (word == "" || Titles.Contains(TextFolding.Fold(word)))) continue;
            if (word == "" || !word.All(c => char.IsLetter(c) || c is '\'' or '-') || words.Count == 6) break;
            words.Add(word);
        }
        return words;
    }

    /// <summary>
    /// Gets the value of a field given the position after its label, which may be on the next line.
    /// </summary>
    private static string GetValue(string text, string folded, int start)
    {
        while (start < text.Length && text[start] is ' ' or '\t' or '_' or '.') start++;
        if (start < text.Length && text[start] is '\r' or '\n')
        {
            while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        }
        int end = text.IndexOf('\n', Math.Min(start, text.Length));
        if (end == -1) end = text.Length;
        var next = NextFieldPattern.Match(folded, start, end - start);
        if (next.Success) end = next.Index;
        return text.Substring(start, end - start).Trim(' ', '\r', '.', ',', '-', '_', ':', '(');
    }

    private static DateTime? FindInvoiceDate(string folded)
    {
        // A date with no more details is only the invoice date if the document is actually an invoice
        var label = InvoiceDateLabel.Match(folded);
        if (!label.Success && InvoiceTitle.IsMatch(folded)) label = DateLabel.Match(folded);
        if (!label.Success) return null;
        int start = label.Index + label.Length;
        var match = NumericDatePattern.Match(folded, start);
        return match.Success && match.Index == start ? ParseNumericDate(match) : null;
    }

    private DateTime? FindReceptionDate(string folded, DateTime? invoiceDate)
    {
        const int maxDistance = 60;

        foreach (Match label in ReceptionLabel.Matches(folded))
        {
            int start = label.Index + label.Length;
            var after = folded.Substring(start, Math.Min(maxDistance, folded.Length - start));
            var otherLabel = OtherDateLabel.Match(after);
            if (otherLabel.Success) after = after.Substring(0, otherLabel.Index);
            var date = NumericDatePattern.Matches(after).Select(x => (x.Index, Date: ParseNumericDate(x)))
                .Concat(FindStampDates(after)).OrderBy(x => x.Index).Select(x => x.Date).FirstOrDefault(x => IsPossibleReceptionDate(x, invoiceDate));
            if (date != null) return date;

            // Stamps can also have the date above the text. Other dates in the invoice are normally numeric, so we only
            // consider the format used by stamps.
            int beforeStart = Math.Max(0, label.Index - maxDistance);
            date = FindStampDates(folded.Substring(beforeStart, label.Index - beforeStart))
                .Select(x => x.Date).LastOrDefault(x => IsPossibleReceptionDate(x, invoiceDate));
            if (date != null) return date;
        }
        return null;
    }

    /// <summary>
    /// Gets the reception date of an invoice from the text of a stamp. As all the text is from the stamp it doesn't need
    /// to have a label, but there must be only one date.
    /// </summary>
    public DateTime? ExtractStampDate(string text, DateTime invoiceDate)
    {
        var folded = TextFolding.Fold(text);
        var dates = StampDateWithErrorsPattern.Matches(folded)
            .Select(x => ParseStampDateWithErrors(x, invoiceDate))
            .Concat(ReceptionLabel.IsMatch(folded)
                ? NumericDatePattern.Matches(folded).Select(ParseNumericDate)
                : [])
            .Distinct().ToList();
        return dates.Count == 1 && IsPossibleReceptionDate(dates[0], invoiceDate) ? dates[0] : null;
    }

    /// <summary>
    /// Whether the text has several words that are common in invoices and stamps, so it isn't upside down.
    /// </summary>
    public static bool HasCommonWords(string text) => CommonWords.Matches(TextFolding.Fold(text)).Count >= 3;

    /// <summary>
    /// Whether the text has the date with the month as a number.
    /// </summary>
    public bool HasNumericDate(string text, DateTime date) =>
        NumericDatePattern.Matches(TextFolding.Fold(text)).Any(x => ParseNumericDate(x) == date);

    /// <summary>
    /// Whether the word is a month as written in stamps, allowing common OCR errors.
    /// </summary>
    public static bool IsStampMonth(string word) => StampMonthPattern.IsMatch(TextFolding.Fold(word));

    /// <summary>
    /// Parses a date where the year can have OCR errors (e.g. "7073" or "203" instead of "2023"). This is only possible as
    /// the stamp is from the year of the invoice or the next one, and the year must only be similar to one of them.
    /// </summary>
    private DateTime? ParseStampDateWithErrors(Match match, DateTime invoiceDate)
    {
        var month = GetStampMonth(match.Groups[2].Value);
        int day = int.Parse(match.Groups[1].Value.Replace(" ", ""));
        var year = match.Groups[3].Value;
        var dates = new[] { invoiceDate.Year, invoiceDate.Year + 1 }
            .Where(x => IsSimilarYear(year, x.ToString()))
            .Select(x => ParseDate(day, month, x))
            .Where(x => IsPossibleReceptionDate(x, invoiceDate)).ToList();
        return dates.Count == 1 ? dates[0] : null;
    }

    private static bool IsSimilarYear(string text, string year)
    {
        if (text.Length == 2) return text == year.Substring(2);
        if (text.Length == 3)
        {
            return Enumerable.Range(0, year.Length).Any(i => IsSimilar(text, year.Remove(i, 1)));
        }
        return IsSimilar(text, year);

        static bool IsSimilar(string text, string year) => text.Length == year.Length && text.Zip(year, (a, b) =>
            a == b || (a, b) is ('7', '2') or ('7', '1') or ('8', '3') or ('O', '0')).All(x => x);
    }

    /// <summary>
    /// Gets the date of a stamp from the text of a whole invoice, when it isn't next to a label. The format is one that's
    /// only used by stamps, e.g. "17 ABR 2023".
    /// </summary>
    public DateTime? ExtractUnlabelledStampDate(string text, DateTime invoiceDate)
    {
        var dates = FindStampDates(TextFolding.Fold(text), false).Select(x => x.Date)
            .Where(x => IsPossibleReceptionDate(x, invoiceDate)).Distinct().ToList();
        return dates.Count == 1 ? dates[0] : null;
    }

    /// <summary>
    /// Whether something that every document should have couldn't be found, so the text could have OCR errors.
    /// </summary>
    public static bool IsIncomplete(DocumentData data, string text) =>
        data.Town == null || !data.HasSubject ||
        data.InvoiceDate == null && TextFolding.Fold(text).Contains("FACTURA");

    // A wrong date is worse than none, so this avoids using dates with OCR errors
    private bool IsPossibleReceptionDate(DateTime? date, DateTime? invoiceDate) =>
        date != null && date <= currentDate.Date &&
        (invoiceDate == null || date >= invoiceDate && date <= invoiceDate.Value.AddYears(1));

    private static IEnumerable<(int Index, DateTime? Date)> FindStampDates(string text,
        bool allowSentences = true) =>
        StampDatePattern.Matches(text).Where(x => allowSentences || !x.Value.Contains(" DE")).Select(x =>
            (x.Index, ParseDate(int.Parse(x.Groups[1].Value.Replace(" ", "")), GetStampMonth(x.Groups[2].Value),
                int.Parse(x.Groups[3].Value))));

    private static int GetStampMonth(string text)
    {
        var month = text.Replace('0', 'O') switch
        {
            "FNE" or "ENF" or "FNF" => "ENE",
            "FFB" or "FE8" or "FF8" => "FEB",
            "SET" => "SEP",
            "AO" => "AGO",
            "MAV" => "MAY",
            "D1C" or "DLC" or "DIG" or "D1G" or "DLG" => "DIC",
            var x => x
        };
        return Array.FindIndex(Months, x => x.StartsWith(month)) + 1;
    }

    private static List<DateTime> FindDates(string folded)
    {
        var numeric = NumericDatePattern.Matches(folded).Select(x => (x.Index, Date: ParseNumericDate(x)));
        var written = WrittenDatePattern.Matches(folded).Select(x => (x.Index, Date: ParseDate(
            int.Parse(x.Groups[1].Value),
            x.Groups[2].Value == "SETIEMBRE" ? 9 : Array.IndexOf(Months, x.Groups[2].Value) + 1,
            int.Parse(x.Groups[3].Value))));
        return numeric.Concat(written).OrderBy(x => x.Index).Select(x => x.Date).OfType<DateTime>().Distinct().ToList();
    }

    private static DateTime? ParseNumericDate(Match match) => ParseDate(
        int.Parse(match.Groups["d"].Value), int.Parse(match.Groups["m"].Value), int.Parse(match.Groups["y"].Value));

    private static DateTime? ParseDate(int day, int month, int year)
    {
        if (year < 100) year += year > 50 ? 1900 : 2000;
        if (year is < 1900 or > 2100 || month is < 1 or > 12) return null;
        if (day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day);
    }

    internal static bool IsValidCuit(string digits)
    {
        if (digits.Length != 11) return false;
        int[] weights = [5, 4, 3, 2, 7, 6, 5, 4, 3, 2];
        int check = 11 - weights.Select((w, i) => w * (digits[i] - '0')).Sum() % 11;
        return check % 11 == digits[10] - '0';
    }

    internal static bool IsValidCbu(string digits)
    {
        return digits.Length == 22 && digits.Any(x => x != '0') &&
               HasCheckDigit(digits.Substring(0, 8)) && HasCheckDigit(digits.Substring(8));

        static bool HasCheckDigit(string block)
        {
            int[] weights = [3, 1, 7, 9]; // From right to left
            int sum = block.Reverse().Skip(1).Select((c, i) => (c - '0') * weights[i % 4]).Sum();
            return (10 - sum % 10) % 10 == block[block.Length - 1] - '0';
        }
    }

    private static string Digits(string value) => new(value
        .Select(c => c switch { 'O' => '0', 'I' or 'L' => '1', _ => c })
        .Where(c => c is >= '0' and <= '9').ToArray());

    private static string[] Tokenize(string text) => text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    private record PersonName(string Surname, string GivenNames);

    private enum NameOrder
    {
        Unknown,
        SurnameFirst,
        NameFirst
    }
}
