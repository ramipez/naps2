using System.Text.RegularExpressions;
using NAPS2.Ocr;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Determines if the text of a page was read in the right orientation. Tesseract detects text that's sideways, but text
/// that's upside down is read as if it was upright (e.g. "eyoey" instead of "fecha").
/// </summary>
internal static class TextOrientation
{
    private const int MIN_WORDS = 8;
    private const int MIN_KNOWN_WORDS = 3;
    private const int MIN_WORD_LENGTH = 4;

    private static readonly Regex WordPattern = new(@"\w{3,}");

    // Common words in any text, and in the documents we expect. The ones that are similar upside down are avoided.
    private static readonly HashSet<string> KnownWords =
    [
        "QUE", "DEL", "LOS", "LAS", "POR", "CON", "PARA", "UNA", "COMO", "ESTE", "ESTA", "SUS", "SOBRE", "ENTRE",
        "FECHA", "FACTURA", "RECIBO", "TOTAL", "SUBTOTAL", "IMPORTE", "CUIT", "CUIL", "DNI", "IVA", "CAE", "CBU",
        "NOMBRE", "APELLIDO", "RAZON", "SOCIAL", "OBRA", "DOMICILIO", "CONDICION", "FRENTE", "VENTA", "PUNTO",
        "CODIGO", "PRODUCTO", "SERVICIO", "CANTIDAD", "PRECIO", "PERIODO", "DESDE", "HASTA", "PAGO", "CONTADO",
        "MUNICIPALIDAD", "MUNICIPIO", "COMUNA", "PROVINCIA", "LOCALIDAD", "CIUDAD", "BUENOS", "AIRES", "ARGENTINA",
        "HOSPITAL", "SALUD", "PACIENTE", "AFILIADO", "BENEFICIARIO", "MEDICO", "MEDICA", "MEDICAS", "PRESTACIONES",
        "DIAGNOSTICO", "TRATAMIENTO", "CONSULTA", "PRACTICA", "FIRMA", "SELLO", "NUMERO", "NRO", "TELEFONO",
        "DOCUMENTO", "EDAD", "SEXO", "NACIMIENTO", "PLAN", "ORIGINAL", "DUPLICADO", "TRIPLICADO", "COMPROBANTE",
        "SEÑOR", "SEÑORES", "ENERO", "FEBRERO", "MARZO", "ABRIL", "MAYO", "JUNIO", "JULIO", "AGOSTO", "SEPTIEMBRE",
        "OCTUBRE", "NOVIEMBRE", "DICIEMBRE"
    ];

    /// <summary>
    /// Whether the text has actual words.
    /// </summary>
    public static bool IsReadable(string text) =>
        GetWords(text).Where(KnownWords.Contains).Distinct().Count() >= MIN_KNOWN_WORDS;

    /// <summary>
    /// Whether there's enough text to expect actual words, but there aren't.
    /// </summary>
    public static bool MayBeUpsideDown(string text) => GetWords(text).Count() >= MIN_WORDS && !IsReadable(text);

    /// <summary>
    /// Whether most of the words go from top to bottom or from bottom to top.
    /// </summary>
    public static bool IsSideways(OcrResult result)
    {
        var words = result.Words.Where(x => x.Text.Length >= MIN_WORD_LENGTH).ToList();
        return words.Count >= MIN_WORDS && words.Count(x => x.Bounds.h > x.Bounds.w) > words.Count / 2;
    }

    private static IEnumerable<string> GetWords(string text) =>
        WordPattern.Matches(TextFolding.Fold(text)).Select(x => x.Value);
}
