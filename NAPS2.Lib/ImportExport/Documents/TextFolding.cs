using System.Globalization;
using System.Text;

namespace NAPS2.ImportExport.Documents;

internal static class TextFolding
{
    /// <summary>
    /// Converts the text to uppercase without accents (but keeping "Ñ"), so it can be compared regardless of how it was
    /// written. The result has the same length as the input so that indices can be used interchangeably.
    /// </summary>
    public static string Fold(string text)
    {
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            var c = char.ToUpperInvariant(chars[i]);
            if (c > 127 && c != 'Ñ' && char.IsLetter(c))
            {
                var baseChar = c.ToString().Normalize(NormalizationForm.FormD)[0];
                if (CharUnicodeInfo.GetUnicodeCategory(baseChar) == UnicodeCategory.UppercaseLetter) c = baseChar;
            }
            chars[i] = c;
        }
        return new string(chars);
    }
}
