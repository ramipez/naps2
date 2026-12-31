using NAPS2.ImportExport.Documents;
using NAPS2.Sdk.Tests;
using Xunit;

namespace NAPS2.Lib.Tests.ImportExport.Documents;

// All the data here is made up
public class DocumentDataExtractorTests : ContextualTests
{
    private static readonly DateTime CurrentDate = new(2026, 12, 30, 15, 30, 0);

    private DocumentData Extract(string text, string towns = null)
    {
        if (towns != null)
        {
            File.WriteAllText(P(DocumentKeywords.TOWNS_FILE), towns);
        }
        return new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate).Extract(text);
    }

    private string FileName(string text, string towns = null)
    {
        const string suffix = "-2026-12-30";
        var name = Extract(text, towns).GetFileName(CurrentDate);
        // Without an invoice the name has the current date
        Assert.EndsWith(suffix, name);
        return name.Substring(0, name.Length - suffix.Length);
    }

    [Fact]
    public void PersonForm()
    {
        var data = Extract("""
            MUNICIPALIDAD DE GRAL. PUEYRREDÓN
            Secretaría de Salud
            Apellido y Nombre: Pérez Gómez, Juan Ignacio   DNI: 12.345.678
            CUIL: 20-12345678-6   Fecha de nacimiento: 03/02/1958
            Domicilio: Calle Falsa 123, 2° B   Localidad: Batán
            Obra Social: OSDE   N° Afiliado: 123
            CBU: 0140999 8 0123456789012 6
            Se firma a los 5 días del mes de marzo de 2026
            """);
        Assert.Equal("GENERAL PUEYRREDON-PEREZ GOMEZ-JUAN IGNACIO-12345678-2026-12-30", data.GetFileName(CurrentDate));
        Assert.Equal("OSDE", data.HealthInsurer);
        Assert.Equal(["20-12345678-6"], data.Cuits);
        Assert.Equal(["Calle Falsa 123, 2° B"], data.Addresses);
        Assert.Equal([new DateTime(1958, 2, 3), new DateTime(2026, 3, 5)], data.Dates);
        Assert.Equal(["0140999801234567890126"], data.Cbus);
    }

    [Theory]
    [InlineData("Obra Social: OSECAC")]
    [InlineData("Facturación a O.S.E.C.A.C. del mes de marzo")]
    [InlineData("Obra Social de los Empleados de Comercio")]
    public void HealthInsurerDocument(string line)
    {
        Assert.Equal("TANDIL-OSECAC", FileName($"Municipalidad de Tandil, Hospital\n{line}"));
    }

    [Fact]
    public void ListOfPatients_NamedByHealthInsurer()
    {
        Assert.Equal("TANDIL-IOMA", FileName("""
            MUNICIPALIDAD DE TANDIL
            Obra Social: IOMA
            Paciente: PEREZ JUAN DNI 12.345.678
            Paciente: GOMEZ ANA DNI 23.456.789
            """));
    }

    [Theory]
    [InlineData("Nombre y Apellido: Juan Pérez\nDNI N° 12345678")]
    [InlineData("Apellido: Pérez\nNombre: Juan\nD.N.I. Nº 12.345.678")]
    [InlineData("Apellido y Nombre\nPEREZ JUAN\nDocumento: 12 345 678")]
    [InlineData("Paciente: PEREZ, JUAN DNI: 12.345.678")]
    [InlineData("Paciente: Juan PEREZ DNI: l2.345.678")]
    [InlineData("por una parte el Sr. Juan Pérez, DNI 12.345.678, y por la otra")]
    [InlineData("y por la otra el Sr. Juan\nPérez, DNI 12.345.678")]
    [InlineData("Secretaría de Salud\nJuan Pérez, DNI 12.345.678")]
    [InlineData("PEREZ JUAN - DNI 12345678")]
    [InlineData("Titular: PEREZ JUAN\nCUIL 20123456786")]
    public void PersonFormats(string text)
    {
        Assert.Equal("TANDIL-PEREZ-JUAN-12345678", FileName($"Municipio de Tandil\n{text}"));
    }

    [Theory]
    [InlineData("Municipalidad de la Ciudad de La Plata, a los 3 días", "LA PLATA")]
    [InlineData("la Municipalidad de San Antonio de Areco representada por", "SAN ANTONIO DE ARECO")]
    [InlineData("MUNICIPALIDAD DE 25 DE MAYO", "25 DE MAYO")]
    [InlineData("MUNICIPALIDAD DE LA MATANZA SECRETARIA DE SALUD", "LA MATANZA")]
    [InlineData("Municipalidad de\nCañuelas", "CAÑUELAS")]
    [InlineData("Localidad: Batán   Provincia: Buenos Aires", "BATAN")]
    // Title split in two lines
    [InlineData("MUNICIPALIDAD DE VILLA\nNUEVA", "VILLA NUEVA")]
    [InlineData("MUNICIPALIDAD DE VILLA C FACTURA\nNUEVA COD. 011\nRazón Social: MUNICIPALIDAD DE VILLA NUEVA", "VILLA NUEVA")]
    [InlineData("MUNICIPALIDAD DE VILLA\nC FACTURA\nNUEVA COD. 011\nRazón Social: MUNICIPALIDAD DE VILLA NUEVA Fecha", "VILLA NUEVA")]
    [InlineData("MUNICIPALIDAD DE\nVILLA CARLOS\nPAZ COD. 011", "VILLA CARLOS PAZ")]
    [InlineData("MUNICIPALIDAD DE LA\r\nPLATA COD. 011", "LA PLATA")]
    [InlineData("MUNICIPALIDAD DE SAN ANTONIO\nDE ARECO\nRazón Social: MUNICIPALIDAD DE SAN ANTONIO DE ARECO", "SAN ANTONIO DE ARECO")]
    [InlineData("MUNICIPALIDAD DE TANDIL\nFACTURA\nMunicipalidad de Tandil Norte", "TANDIL NORTE")]
    [InlineData("Municipalidad de Tandil\nPEREZ JUAN", "TANDIL")]
    [InlineData("MUNICIPALIDAD DE VILLA NUEVA\nSan Martín 552 - Villa Nueva", "VILLA NUEVA")]
    [InlineData("MUNICIPALIDAD DE PUEBLO ALTO\nSan Martín 552 - Pueblo Alto", "PUEBLO ALTO")]
    [InlineData("nada reconocible", "SIN PUEBLO")]
    public void Towns(string text, string expected)
    {
        Assert.Equal(expected, FileName(text));
    }

    [Fact]
    public void TownsFile()
    {
        const string towns = "# comentario\nGENERAL PUEYRREDON; MAR DEL PLATA\nTANDIL";
        Assert.Equal("GENERAL PUEYRREDON", FileName("Hospital de Mar del Plata", towns));
        Assert.Equal("TANDIL", FileName("Municipalidad de Tandil Area Contable", towns));
    }

    [Fact]
    public void InvalidDataIsIgnored()
    {
        var data = Extract("CUIT 20-12345678-9 CBU 0140999801234567890129 Fecha 31/02/2026 Obra social: no posee");
        Assert.Empty(data.Cuits);
        Assert.Empty(data.Cbus);
        Assert.Empty(data.Dates);
        Assert.Null(data.HealthInsurer);
    }

    [Fact]
    public void FileNameHasNoPathCharacters()
    {
        var data = new DocumentData { Town = @"..\..\A/B:C", HealthInsurer = "$(n) %TEMP%" };
        Assert.Equal("A B C-N TEMP-2026-12-30", data.GetFileName(CurrentDate));
    }

    [Fact]
    public void Surnames()
    {
        Assert.Equal("TANDIL-DE LA FUENTE-JUAN CARLOS-12345678",
            FileName("Municipalidad de Tandil\nApellido y Nombre: DE LA FUENTE JUAN CARLOS DNI 12345678"));
        Assert.Equal("TANDIL-DE LA FUENTE-JUAN CARLOS-12345678",
            FileName("Municipalidad de Tandil\nSr. Juan Carlos de la Fuente, DNI 12345678"));
    }

    // The text in the original PDF files isn't in reading order
    private const string INVOICE_PDF_TEXT = """
        MUNICIPALIDAD DE TANDIL
        Apellido y Nombre / Razón Social:
        Domicilio:
        01/09/2026 31/10/2026 29/12/2026
        30123456781
        {0}
        Calle Falsa 123 Piso:1 - Capital Federal
        Contado
        CUIT:
        Razón Social:
        descuento Afiliado Juan Pérez OSDE
        """;

    private const string INVOICE_OCR_TEXT = """
        Razón Social: MUNICIPALIDAD DE TANDIL Fecha de Emisión: 29/12/2026
        CUIT: 30123456781 Apellido y Nombre / Razón Social: {0}
        Condición frente al IVA: IVA Sujeto Exento Domicilio: Calle Falsa 123
        descuento Afiliado Juan Pérez OSDE
        """;

    [Theory]
    [InlineData(80, 30123456781, "ACCION SOCIAL INVENTADA", "ASI")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE EJEMPLOS Y\nPRUEBAS", "OSPEP")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE EJEMPLOS\nDE LA REPUBLICA", "OSPE")]
    [InlineData(80, 30123456781, "EJEMP-OBRA SOCIAL DEL PERSONAL DE EJEMPLOS", "EJEMP")]
    // The name is cut off in the invoice
    [InlineData(80, 30123456781, "OBRA SOCIAL DE LA CONFEDERACION DE OBREROS Y\nEMPLEADOS MUNIC", "OSCOEMA")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DE PETROLEROS DE CORDOBA", "OSPECOR")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE LA INDUSTRIA\nLECHERA O S P I L", "OSPIL")]
    [InlineData(80, 30123456781, "OBRA SOCIAL PARA EL PERSONAL DE LA INDUSTRIA\nFIDEERA", "OSPIF")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DE LOS TRABAJADORES ASOCIADOS A LA\nASOCIACION MU", "OSTAMMA")]
    // OCR errors
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE LA INDUSTRIA\nLFCHERA", "OSPIL")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DE LA UNION OBRERA METALURGTCA DE\nLA REPUBLICA A", "OSUOMRA")]
    // It can be several ones, unless it has the registry number
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE LA INDUSTRIA", "OSPI")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE LA INDUSTRIA\nR-NOS: 110503", "OSPIL")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DEL PERSONAL DE LA INDUSTRIA\nR-NOS: 999999", "OSPI")]
    [InlineData(80, 30123456781, "EMPRESA INVENTADA SRL", "EMPRESA INVENTADA SRL")]
    [InlineData(80, 30123456781, "OBRA SOCIAL DE LOS EMPLEADOS DE COMERCIO", "OSECAC")]
    [InlineData(80, 20123456786, "PEREZ JUAN", "PEREZ-JUAN-12345678")]
    [InlineData(96, 12345678, "PEREZ JUAN", "PEREZ-JUAN-12345678")]
    public void Invoice(int recipientType, long recipient, string name, string expected)
    {
        var invoice = InvoiceQrCode.Decode(CreateInvoiceQr(1, recipientType, recipient, "2026-12-29"));
        var extractor = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate);
        foreach (var format in new[] { INVOICE_PDF_TEXT, INVOICE_OCR_TEXT })
        {
            var data = extractor.Extract(string.Format(format, name), invoice);
            Assert.Equal($"TANDIL-{expected}-2026-12-29", data.GetFileName(CurrentDate));
        }
    }

    [Theory]
    [InlineData("Fecha de Emisión: 03/11/2026\nFecha de Vto. para el pago: 13/11/2026", "2026-11-03")]
    [InlineData("Factura B\nFecha: 03-11-26", "2026-11-03")]
    [InlineData("Fecha de Emisión: 03/11/2026\nRECIBIDO\n12 NOV 2026", "2026-11-03 2026-11-12")]
    [InlineData("Fecha de Emisión: 03/11/2026\n12 NOV. 2026\nRECIBIDO", "2026-11-03 2026-11-12")]
    [InlineData("Fecha de Emisión: 03/11/2026\nMESA DE ENTRADAS N° 123 Fecha: 12/11/26", "2026-11-03 2026-11-12")]
    [InlineData("Fecha de presentación: 12/11/2026\nFecha de Emisión: 03/11/2026", "2026-11-03 2026-11-12")]
    // Reception before the issue date or in the future must be an error
    [InlineData("Fecha de Emisión: 03/11/2026\nRecibido: 12/11/2006", "2026-11-03")]
    [InlineData("Fecha de Emisión: 03/11/2026\nRecibido: 12/11/2028", "2026-11-03")]
    [InlineData("Fecha de Emisión: 03/11/2026\nRecibido conforme\nVto. 13/11/2026", "2026-11-03")]
    // No recognized dates
    [InlineData("Factura B\nFecha de Emisión:\n01/09/2026 31/10/2026", "2026-12-30")]
    // Not an invoice
    [InlineData("Fecha: 03/11/2026\nRecibido: 12/11/2026", "2026-12-30")]
    [InlineData("Fecha de nacimiento: 03/11/1980", "2026-12-30")]
    public void NameDate(string text, string expected)
    {
        var data = Extract($"Municipalidad de Tandil\nObra Social: OSDE\n{text}");
        Assert.Equal($"TANDIL-OSDE-{expected}", data.GetFileName(CurrentDate));
    }

    [Theory]
    [InlineData("MESA DE ENTRADA\n8\n23 JUN, 2026", "2026-06-23")]
    [InlineData("21 0CT. 2026", "2026-10-21")]
    [InlineData("0 4 NOV. 2026", "2026-11-04")]
    [InlineData("RECIBIDO 12/06/26", "2026-06-12")]
    // OCR errors
    [InlineData("23 JUN. 7076", "2026-06-23")]
    [InlineData("27 JUN 202", "2026-06-27")]
    [InlineData("2 1 JUN. 2026", "2026-06-21")]
    [InlineData("N1 JUN. 2026", null)]
    [InlineData("23 JUN. 2046", null)]
    [InlineData("7 JUN- 703", null)]
    [InlineData("23 JUN 205", null)]
    [InlineData("5 MAR 2026", null)]
    // Not a stamp, or it isn't clear which date it is
    [InlineData("Fecha de Vto. de CAE: 12/06/2026", null)]
    [InlineData("12 JUN 2026\n15 JUN 2026", null)]
    public void StampDate(string text, string expected)
    {
        var extractor = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate);
        Assert.Equal(expected, extractor.ExtractStampDate(text, new DateTime(2026, 5, 30))?.ToString("yyyy-MM-dd"));
    }

    [Theory]
    // Too long after the invoice
    [InlineData("23 JUN. 2026", "2024-05-30", null)]
    // Before the invoice
    [InlineData("23 ABR. 2026", "2026-05-30", null)]
    // Errors in the year or the month
    [InlineData("5 MAV 7023", "2023-03-01", "2023-05-05")]
    [InlineData("3 AO 7073", "2023-07-01", "2023-08-03")]
    [InlineData("7 FEB- 703", "2022-12-20", "2023-02-07")]
    [InlineData("8 ENE 202", "2022-12-20", "2023-01-08")]
    [InlineData("8 FNE 7023", "2022-12-20", "2023-01-08")]
    [InlineData("7 FFB 7023", "2022-12-20", "2023-02-07")]
    [InlineData("8 ENE 2025", "2022-12-20", null)]
    public void StampDateWithInvoice(string text, string invoiceDate, string expected)
    {
        var extractor = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate);
        Assert.Equal(expected, extractor.ExtractStampDate(text, DateTime.Parse(invoiceDate))?.ToString("yyyy-MM-dd"));
    }

    [Theory]
    // In the QR code, when nothing can be read
    [InlineData("", true, "TANDIL-OSDE")]
    // The lists have priority over the text
    [InlineData("Municipalidad de Tandll\nObra Social: 0SDF", true, "TANDIL-OSDE")]
    // In the text
    [InlineData("CUIT: 30123456781\nCUIT: 30-71234567-1", false, "TANDIL-OSDE")]
    [InlineData("CUIT: 30-11111111-8", false, "SIN PUEBLO")]
    public void CuitsInLists(string text, bool hasQrCode, string expected)
    {
        File.WriteAllText(Path.Combine(FolderPath, DocumentKeywords.TOWNS_FILE),
            "30-11111111-8\nAzul; 30-22222222-7\nTandil; 30-12345678-1");
        File.WriteAllText(Path.Combine(FolderPath, DocumentKeywords.HEALTH_INSURERS_FILE),
            "CUIT 30712345671; OSDE");
        var invoice = hasQrCode ? InvoiceQrCode.Decode(CreateInvoiceQr(1, 80, 30712345671)) : null;

        var data = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate).Extract(text, invoice);

        Assert.Equal($"{expected}-{CurrentDate:yyyy-MM-dd}", data.GetFileName(CurrentDate));
    }

    [Theory]
    [InlineData("Apellido y Nombre / Razón Social", "EJEMPLO MEDICA SA", "EJEMPLO MEDICA")]
    [InlineData("Apellido y Nombre / Razón Social", "EJEMPL! MEDICA SA", "EJEMPLO MEDICA")]
    [InlineData("Apeilido y Nombre / Razón Social", "EJEMPLO MEDICA", "EJEMPLO MEDICA")]
    // It can't be read, but it's another insurer
    [InlineData("Apellido y Nombre / Razón Social", "E.-J4MP NEDCA", null)]
    [InlineData("Apellido y Nombre / Razón Social", "", "OTRA SALUD")]
    public void InvoiceRecipientWithoutQrCode(string label, string recipient, string expected)
    {
        Directory.CreateDirectory(FolderPath);
        File.WriteAllText(Path.Combine(FolderPath, DocumentKeywords.HEALTH_INSURERS_FILE), "OTRA SALUD\nEJEMPLO MEDICA");

        var data = Extract($"Municipalidad de Tandil\nOTRA SALUD\n{label}: {recipient}");

        Assert.Equal(expected, data.HealthInsurer);
    }

    [Theory]
    [InlineData("Municipalidad de Tandil 0003-00001234\nMunicipalidad de Azul 0002-00000777", null)]
    [InlineData("Municipalidad de Tandil 0003-00001234\nMunicipalidad de Tandil 0003-00001235", "TANDIL")]
    [InlineData("Municipalidad de Tandil\nComprobante asociado: 0003-00001234\nMunicipalidad de Azul", "TANDIL")]
    public void ListOfInvoices(string text, string expectedTown)
    {
        var data = Extract("OSECAC\n" + text);

        Assert.Equal(expectedTown, data.Town);
        Assert.Equal(expectedTown == null, data.IsInvoiceList);
        Assert.Equal("OSECAC", data.HealthInsurer);
        // It isn't another page of an invoice
        Assert.Equal(expectedTown != null, data.IsCompatibleWith(Extract("Municipalidad de Tandil\nOSECAC")));
    }

    [Theory]
    // The CUIT in the list is 30-71234567-1
    [InlineData("30-71234567-1", "MISIGLA")]
    [InlineData("30-71234667-1", "MISIGLA")]
    [InlineData("30-71234661-1", "OSPE")]
    [InlineData("33-71234567-1", "MISIGLA")]
    [InlineData("307123456671", "MISIGLA")]
    [InlineData("3071234561", "MISIGLA")]
    [InlineData("30-7123456-1", "MISIGLA")]
    [InlineData("307123451", "OSPE")]
    public void InsurerCuitWithErrors(string cuit, string expected)
    {
        Directory.CreateDirectory(FolderPath);
        File.WriteAllText(Path.Combine(FolderPath, DocumentKeywords.HEALTH_INSURERS_FILE), "MISIGLA; 30-71234567-1");
        var extractor = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate);

        var data = extractor.Extract($"OBRA SOCIAL DEL PERSONAL DE EJEMPLOS\nCUIT: {cuit}");

        Assert.Equal(expected, data.HealthInsurer);
        Assert.Equal(expected != "MISIGLA", data.IsInsurerDoubtful);
    }

    [Theory]
    [InlineData("OSPECON OBRA SOCIAL DEL PERSONAL DE LA", "OSPECON")]
    [InlineData("OBRA SOCIAL DEL PERSONAL DE LA", "OSP")]
    public void IncompleteHealthInsurerNames(string text, string expected)
    {
        var data = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate).Extract(text);
        Assert.Equal(expected, data.HealthInsurer);
    }

    [Theory]
    [InlineData("MISIGLA; OBRA SOCIAL DEL PERSONAL DE EJEMPLOS; 30-71234567-1", "MISIGLA")]
    // The order doesn't matter
    [InlineData("OBRA SOCIAL DEL PERSONAL DE EJEMPLOS; 30-71234567-1; M.I.S.", "MIS")]
    // Lines without an acronym
    [InlineData("OBRA SOCIAL DEL PERSONAL DE EJEMPLOS; 30-71234567-1", "OSPE")]
    [InlineData("OBRA SOCIAL DEL PERSONAL DE EJEMPLOS; 30-71234567-1\nMISIGLA; 30-71234567-1", "MISIGLA")]
    // It has priority over the ones we know
    [InlineData("MIPETRO; OBRA SOCIAL DE PETROLEROS; 30-71234567-1", "MIPETRO")]
    public void HealthInsurerAcronymsInList(string lines, string expected)
    {
        File.WriteAllText(Path.Combine(FolderPath, DocumentKeywords.HEALTH_INSURERS_FILE), lines);
        var extractor = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate);
        var fullName = lines.Contains("PETROLEROS") ? "OBRA SOCIAL DE PETROLEROS" : "OBRA SOCIAL DEL PERSONAL DE EJEMPLOS";

        Assert.Equal(expected, extractor.Extract(fullName).HealthInsurer);
        Assert.Equal(expected, extractor.Extract("CUIT: 30-71234567-1").HealthInsurer);
    }

    [Theory]
    [InlineData("MESA DE ENTRADA\nLa recepción no implica\naceptación del contenido\n8\n17 ABR 2026\nTotal", "2026-04-17")]
    [InlineData("Prestaciones del 17 de abril de 2026", null)]
    [InlineData("17 ABR 2026\n18 ABR 2026", null)]
    [InlineData("17 FEB 2026", null)]
    public void UnlabelledStampDate(string text, string expected)
    {
        var extractor = new DocumentDataExtractor(DocumentKeywords.Load(FolderPath), CurrentDate);
        Assert.Equal(expected,
            extractor.ExtractUnlabelledStampDate(text, new DateTime(2026, 3, 28))?.ToString("yyyy-MM-dd"));
    }

    [Theory]
    [InlineData("Punto de Venta: 00003 Comp. Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003\nComp. Nro: 00001234\nFac. C: 00002-00000999", "00003-00001234")]
    [InlineData("Punto de Venta: 00003 1 Comp. Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003 ¡ Comp.Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003 tComp.Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003 'Comp. Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003 (Comp. Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003 |<Comp. Nro: 00001234", "00003-00001234")]
    // The order of the text can be different
    [InlineData("Punto de Venta: 00003\nFecha de Emisión:\nCUIT: 30123456781\nComp. Nro: 00001234", "00003-00001234")]
    [InlineData("Punto de Venta: 00003\nOriginal\nComp. Nro: 00001234\nComp. Nro: 00001235", null)]
    [InlineData("Factura B N° 0003-00001234", "00003-00001234")]
    [InlineData("Remito Nro: 0001-00000777\nNro. 0003 - 00001234", "00003-00001234")]
    // It isn't clear which one it is
    [InlineData("N° 0003-00001234\nN° 0003-00001235", null)]
    [InlineData("Comprobante asociado: Factura B 0003-00001234", null)]
    [InlineData("Tel: 0353-49999999", null)]
    public void InvoiceNumber(string text, string expected)
    {
        Assert.Equal(expected, Extract("Fecha de Emisión: 03/11/2026\n" + text).InvoiceNumber);
        // Only invoices have a number, but the point of sale is enough to know it's an invoice
        Assert.Equal(text.StartsWith("Punto de Venta") ? expected : null, Extract(text.Replace("Factura B", "")).InvoiceNumber);
    }

    internal static string CreateInvoiceQr(int number, int recipientType, long recipient, string date = "",
        int pointOfSale = 3, int type = 6)
    {
        var json = $"{{\"ver\":1,\"fecha\":\"{date}\",\"cuit\":30123456781,\"ptoVta\":{pointOfSale},\"tipoCmp\":{type},\"nroCmp\":{number},\"importe\":1500.5," +
                   $"\"tipoDocRec\":{recipientType},\"nroDocRec\":{recipient}}}";
        return "https://www.arca.gob.ar/fe/qr/?p=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
    }
}
