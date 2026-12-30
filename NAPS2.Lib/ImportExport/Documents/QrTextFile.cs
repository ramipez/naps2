using System.Text;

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
            foreach (var (key, value) in InvoiceQrCode.Decode(qrCode)?.Fields ?? [])
            {
                text.AppendLine($"  {key}: {value}");
            }
            text.AppendLine();
        }

        var data = document.Data;
        text.AppendLine("Datos del documento:");
        AddField("Pueblo", data.Town);
        AddField("Obra social", data.HealthInsurer);
        AddField("Nombre completo de la obra social", data.HealthInsurerName?.FullName);
        AddField("Apellido y nombre", $"{data.PersonSurname} {data.PersonGivenNames}".Trim());
        AddField("DNI", string.Join(", ", data.Dnis));
        AddField("CUIT/CUIL", string.Join(", ", data.Cuits));
        AddField("CBU", string.Join(", ", data.Cbus));
        AddField("Domicilio", string.Join(" / ", data.Addresses));
        AddField("Número de factura", data.InvoiceNumber);
        AddField("Fecha de factura", data.InvoiceDate?.ToString("yyyy-MM-dd"));
        AddField("Fecha de recepción", data.ReceptionDate?.ToString("yyyy-MM-dd"));
        AddField("Fechas", string.Join(", ", data.Dates.Select(x => x.ToString("yyyy-MM-dd"))));
        return text.ToString();

        void AddField(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) text.AppendLine($"  {name}: {value}");
        }
    }
}
