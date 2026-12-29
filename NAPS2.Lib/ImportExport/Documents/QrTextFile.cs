using System.Text;
using System.Text.Json;

namespace NAPS2.ImportExport.Documents;

/// <summary>
/// Creates the text file that's saved next to a document with QR codes. It has the content of the QR codes and the data
/// recognized in the document.
/// </summary>
internal static class QrTextFile
{
    public const string EXTENSION = ".txt";

    public static void Write(string path, RecognizedDocument document)
    {
        File.WriteAllText(path, GetContent(document), new UTF8Encoding(true));
    }

    public static string GetContent(RecognizedDocument document)
    {
        var text = new StringBuilder();
        foreach (var (qrCode, i) in document.QrCodes.Select((x, i) => (x, i)))
        {
            text.AppendLine($"QR {i + 1}:");
            text.AppendLine(qrCode);
            foreach (var (key, value) in DecodeInvoice(qrCode))
            {
                text.AppendLine($"  {key}: {value}");
            }
            text.AppendLine();
        }

        var data = document.Data;
        text.AppendLine("Datos del documento:");
        AddField("Pueblo", data.Town);
        AddField("Obra social", data.HealthInsurer);
        AddField("Apellido y nombre", data.PersonName);
        AddField("DNI", string.Join(", ", data.Dnis));
        AddField("CUIT/CUIL", string.Join(", ", data.Cuits));
        AddField("CBU", string.Join(", ", data.Cbus));
        AddField("Domicilio", string.Join(" / ", data.Addresses));
        AddField("Fechas", string.Join(", ", data.Dates.Select(x => x.ToString("yyyy-MM-dd"))));
        return text.ToString();

        void AddField(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) text.AppendLine($"  {name}: {value}");
        }
    }

    /// <summary>
    /// Decodes the QR code used in Argentine invoices, which is a link that has the invoice data as Base64-encoded JSON.
    /// See https://www.afip.gob.ar/fe/qr/especificaciones.asp
    /// </summary>
    private static List<(string, string)> DecodeInvoice(string qrCode)
    {
        const string param = "/fe/qr/?p=";
        int index = qrCode.IndexOf(param, StringComparison.OrdinalIgnoreCase);
        if (index == -1) return [];
        try
        {
            var base64 = Uri.UnescapeDataString(qrCode.Substring(index + param.Length)).Trim()
                .Replace('-', '+').Replace('_', '/').TrimEnd('=');
            base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');
            using var json = JsonDocument.Parse(Convert.FromBase64String(base64));
            return json.RootElement.EnumerateObject().Select(x => (x.Name, x.Value.ToString())).ToList();
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            // Not actually an invoice, but we still have the original text
            return [];
        }
    }
}
