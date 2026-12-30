using NAPS2.Pdf.Pdfium;

namespace NAPS2.Pdf;

internal class PdfiumPdfReader
{
    public PdfMetadata ReadMetadata(string path, string? password = null)
    {
        lock (PdfiumNativeLibrary.Instance)
        {
            using var doc = PdfDocument.Load(path, password);
            return new PdfMetadata
            {
                Author = doc.GetMetaText("Author"),
                Title = doc.GetMetaText("Title"),
                Subject = doc.GetMetaText("Subject"),
                Keywords = doc.GetMetaText("Keywords"),
                Creator = doc.GetMetaText("Creator")
            };
        }
    }

    public IEnumerable<string> ReadTextByPage(string path, string? password = null)
    {
        lock (PdfiumNativeLibrary.Instance)
        {
            using var doc = PdfDocument.Load(path, password);
            foreach (var text in DoReadTextByPage(doc))
            {
                yield return text;
            }
        }
    }

    public IEnumerable<string> ReadTextByPage(byte[] buffer, int length, string? password = null)
    {
        lock (PdfiumNativeLibrary.Instance)
        {
            using var doc = PdfDocument.Load(buffer, length, password);
            foreach (var text in DoReadTextByPage(doc))
            {
                yield return text;
            }
        }
    }

    /// <summary>
    /// Whether all pages only have a single image that fills them, other than hidden text (e.g. from OCR).
    /// </summary>
    public bool IsScanned(string path)
    {
        lock (PdfiumNativeLibrary.Instance)
        {
            using var doc = PdfDocument.Load(path);
            return IsScanned(doc);
        }
    }

    /// <inheritdoc cref="IsScanned(string)"/>
    public bool IsScanned(byte[] buffer, int length)
    {
        lock (PdfiumNativeLibrary.Instance)
        {
            using var doc = PdfDocument.Load(buffer, length);
            return IsScanned(doc);
        }
    }

    private static bool IsScanned(PdfDocument doc)
    {
        for (int i = 0; i < doc.PageCount; i++)
        {
            using var page = doc.GetPage(i);
            using var image = PdfiumImageExtractor.GetSingleImageObject(page, true);
            if (image == null) return false;
        }
        return true;
    }

    private static IEnumerable<string> DoReadTextByPage(PdfDocument doc)
    {
        var pageCount = doc.PageCount;
        for (int pageIndex = 0; pageIndex < pageCount; pageIndex++)
        {
            using var page = doc.GetPage(pageIndex);
            using var text = page.GetText();
            yield return text.ReadAll();
        }
    }
}