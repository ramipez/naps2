using System.Globalization;
using System.Text.Json;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// The QR code used in Argentine invoices, which is a link that has the invoice data as Base64-encoded JSON.
/// See https://www.afip.gob.ar/fe/qr/especificaciones.asp
/// </summary>
public class InvoiceQrCode
{
    private const string LINK_PART = "/fe/qr/?p=";
    private const string DOCUMENT_TYPE_CUIT = "80";
    private const string DOCUMENT_TYPE_CUIL = "86";
    private const string DOCUMENT_TYPE_DNI = "96";

    private InvoiceQrCode(IReadOnlyList<(string Key, string Value)> fields)
    {
        Fields = fields;
        IssuerCuit = GetField("cuit");
        Date = DateTime.TryParseExact(GetField("fecha"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)
            ? date
            : null;
        // The point of sale and the number have at most 5 and 8 digits
        if (int.TryParse(GetField("ptoVta"), out int pointOfSale) && pointOfSale is > 0 and <= 99999 &&
            int.TryParse(GetField("nroCmp"), out int invoiceNumber) && invoiceNumber is > 0 and <= 99999999)
        {
            Number = $"{pointOfSale:D5}-{invoiceNumber:D8}";
        }
        InvoiceType = GetField("tipoCmp");
        var type = GetField("tipoDocRec");
        var number = GetField("nroDocRec");
        if (type is DOCUMENT_TYPE_CUIT or DOCUMENT_TYPE_CUIL && number is { Length: 11 })
        {
            RecipientId = number;
            // CUITs that start with 2 are for people, and include their DNI
            RecipientDni = number[0] == '2' ? number.Substring(2, 8).TrimStart('0') : null;
        }
        else if (type == DOCUMENT_TYPE_DNI && number is { Length: 7 or 8 })
        {
            RecipientId = RecipientDni = number;
        }
    }

    public IReadOnlyList<(string Key, string Value)> Fields { get; }

    public string? IssuerCuit { get; }

    public DateTime? Date { get; }

    /// <summary>
    /// The number including the point of sale, e.g. "00003-00001234".
    /// </summary>
    public string? Number { get; }

    /// <summary>
    /// The code of the type of document (e.g. invoice or credit note), as different types can have the same number.
    /// </summary>
    public string? InvoiceType { get; }

    /// <summary>
    /// The CUIT or DNI of the recipient, or null if it isn't identified.
    /// </summary>
    public string? RecipientId { get; }

    /// <summary>
    /// The DNI of the recipient, or null if it isn't a person.
    /// </summary>
    public string? RecipientDni { get; }

    private string? GetField(string key) => Fields.Where(x => x.Key == key).Select(x => x.Value).FirstOrDefault();

    /// <summary>
    /// Decodes the text of a QR code. Returns null if it isn't from an invoice.
    /// </summary>
    public static InvoiceQrCode? Decode(string qrCode)
    {
        int index = qrCode.IndexOf(LINK_PART, StringComparison.OrdinalIgnoreCase);
        if (index == -1) return null;
        try
        {
            var base64 = Uri.UnescapeDataString(qrCode.Substring(index + LINK_PART.Length)).Trim()
                .Replace('-', '+').Replace('_', '/').TrimEnd('=');
            base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');
            using var json = JsonDocument.Parse(Convert.FromBase64String(base64));
            return new InvoiceQrCode(json.RootElement.EnumerateObject()
                .Select(x => (x.Name, x.Value.ToString())).ToList());
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
