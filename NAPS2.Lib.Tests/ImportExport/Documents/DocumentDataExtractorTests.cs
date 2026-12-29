using NAPS2.ImportExport.Documents;
using NAPS2.Sdk.Tests;
using Xunit;

namespace NAPS2.Lib.Tests.ImportExport.Documents;

// All the data here is made up
public class DocumentDataExtractorTests : ContextualTests
{
    private static readonly DateTime ScanDate = new(2026, 12, 29, 15, 30, 0);

    private DocumentData Extract(string text, string towns = null)
    {
        if (towns != null)
        {
            File.WriteAllText(P(DocumentKeywords.TOWNS_FILE), towns);
        }
        return new DocumentDataExtractor(DocumentKeywords.Load(FolderPath)).Extract(text);
    }

    private string FileName(string text, string towns = null) => Extract(text, towns).GetFileName(ScanDate);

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
        Assert.Equal("GENERAL PUEYRREDON PEREZ GOMEZ JUAN IGNACIO 12345678 2026-12-29", data.GetFileName(ScanDate));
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
        Assert.Equal("TANDIL-OSECAC 2026-12-29", FileName($"Municipalidad de Tandil, Hospital\n{line}"));
    }

    [Fact]
    public void ListOfPatients_NamedByHealthInsurer()
    {
        Assert.Equal("TANDIL-IOMA 2026-12-29", FileName("""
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
        Assert.Equal("TANDIL PEREZ JUAN 12345678 2026-12-29", FileName($"Municipio de Tandil\n{text}"));
    }

    [Theory]
    [InlineData("Municipalidad de la Ciudad de La Plata, a los 3 días", "LA PLATA")]
    [InlineData("la Municipalidad de San Antonio de Areco representada por", "SAN ANTONIO DE ARECO")]
    [InlineData("MUNICIPALIDAD DE 25 DE MAYO", "25 DE MAYO")]
    [InlineData("MUNICIPALIDAD DE LA MATANZA SECRETARIA DE SALUD", "LA MATANZA")]
    [InlineData("Municipalidad de\nCañuelas", "CAÑUELAS")]
    [InlineData("Localidad: Batán   Provincia: Buenos Aires", "BATAN")]
    [InlineData("nada reconocible", "SIN PUEBLO")]
    public void Towns(string text, string expected)
    {
        Assert.Equal($"{expected} 2026-12-29", FileName(text));
    }

    [Fact]
    public void TownsFile()
    {
        const string towns = "# comentario\nGENERAL PUEYRREDON; MAR DEL PLATA\nTANDIL";
        Assert.Equal("GENERAL PUEYRREDON 2026-12-29", FileName("Hospital de Mar del Plata", towns));
        Assert.Equal("TANDIL 2026-12-29", FileName("Municipalidad de Tandil Area Contable", towns));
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
        Assert.Equal("A B C-N TEMP 2026-12-29", data.GetFileName(ScanDate));
    }
}
