using System.Globalization;
using Idp.Core.Imaging;
using Idp.Core.Model;

namespace Idp.Core.Ocr;

public interface IOcrEngine
{
    /// <param name="singleLine">True for one table cell, false for a whole page.</param>
    Task<List<Word>> ReadAsync(GrayImage image, bool singleLine, CancellationToken ct);
}

public sealed class TesseractOcr : IOcrEngine
{
    private readonly ToolPaths _tools;
    private readonly string _language;

    public TesseractOcr(ToolPaths tools, string language = "vie")
    {
        _tools = tools;
        _language = language;
    }

    public async Task<List<Word>> ReadAsync(GrayImage image, bool singleLine, CancellationToken ct)
    {
        if (_tools.Tesseract is null)
            throw new ToolException("Chưa cài Tesseract OCR. Hãy chạy scripts/setup.bat rồi thử lại.");
        var args = new[]
        {
            "stdin", "stdout", "--tessdata-dir", _tools.TessData, "-l", _language,
            "--psm", singleLine ? "7" : "6", "--dpi", "200", "-c", "tessedit_create_tsv=1"
        };
        var tsv = await ProcessRunner.RunAsync(_tools.Tesseract, args, image.ToPgm(), TimeSpan.FromSeconds(90), ct);
        return ParseTsv(tsv, 1);
    }

    /// <summary>Tesseract and "pdftotext -tsv" share the same column layout; level 5 is a word.</summary>
    public static List<Word> ParseTsv(string tsv, double scale)
    {
        var words = new List<Word>();
        foreach (var line in tsv.Split('\n'))
        {
            var c = line.TrimEnd('\r').Split('\t');
            if (c.Length < 12 || c[0] != "5" || string.IsNullOrWhiteSpace(c[11])) continue;
            double N(int i) => double.Parse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            words.Add(new Word((int)(N(6) * scale), (int)(N(7) * scale), Math.Max(1, (int)(N(8) * scale)), Math.Max(1, (int)(N(9) * scale)),
                Math.Clamp(N(10) / 100, 0, 1), c[11].Trim().Normalize()));
        }
        return words;
    }
}
