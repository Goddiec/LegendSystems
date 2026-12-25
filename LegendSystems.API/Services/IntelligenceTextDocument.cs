using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace LegendSystems.API.Services;

internal static class IntelligenceTextDocument
{
    internal static object Inspect(string name, string base64, string question)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl) ||
            base64.Length > 5_464 || question.Length > 1000)
            throw new ArgumentException("Select one TXT or CSV file of up to 4 KB.");
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".txt" or ".csv"))
            throw new ArgumentException("Document inspection supports UTF-8 TXT and CSV files.");
        string text;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length is < 1 or > 4096) throw new FormatException();
            text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            throw new ArgumentException("The document must be a valid UTF-8 text file.");
        }
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new ArgumentException("The document contains unsupported control characters.");
        if (extension == ".csv")
        {
            using var parser = new TextFieldParser(new StringReader(text));
            parser.SetDelimiters(",");
            parser.HasFieldsEnclosedInQuotes = true;
            try
            {
                var headers = parser.ReadFields();
                if (headers is null || headers.Length is < 1 or > 32)
                    throw new ArgumentException("Use a CSV with up to 32 columns.");
                var count = 0;
                while (!parser.EndOfData)
                {
                    if (parser.ReadFields()?.Length != headers.Length)
                        throw new ArgumentException("CSV rows must match the header column count.");
                    count++;
                }
                return new { kind = "CSV", name, columns = headers.Select(s => s[..Math.Min(s.Length, 80)]).ToArray(), rows = count };
            }
            catch (MalformedLineException)
            {
                throw new ArgumentException("The document is not a well-formed comma-separated file.");
            }
        }
        var terms = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= 4).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        var matches = text.Split('\n').Where(line => terms.Any(term => line.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Take(8).Select(line => line.Trim()[..Math.Min(line.Trim().Length, 220)]).ToArray();
        return new { kind = "TXT", name, lines = text.Split('\n').Length, matches };
    }
}
