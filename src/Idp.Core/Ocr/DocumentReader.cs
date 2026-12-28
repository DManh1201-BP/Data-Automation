using System.Globalization;
using Idp.Core.Imaging;
using Idp.Core.Model;

namespace Idp.Core.Ocr;

/// <summary>
/// Turns a file into words with positions. A PDF with a text layer is read directly (exact and fast);
/// scanned PDFs and images go through preprocessing and OCR.
/// </summary>
public sealed class DocumentReader
{
    public const int Dpi = 200;
    public const int MaxPages = 20;
    private static readonly TimeSpan PdfTimeout = TimeSpan.FromSeconds(60);
    private readonly ToolPaths _tools;
    private readonly IOcrEngine _ocr;
    private readonly IImageCodec _codec;

    public DocumentReader(ToolPaths tools, IOcrEngine ocr, IImageCodec codec)
    {
        _tools = tools;
        _ocr = ocr;
        _codec = codec;
    }

    public async Task<List<PageLayout>> ReadAsync(string path, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (!FileKind.IsPdf(bytes)) return new List<PageLayout> { await OcrPageAsync(_codec.Decode(bytes), 1, ct) };

        if (_tools.PdfToText is null || _tools.PdfToPpm is null)
            throw new ToolException("Chưa có Poppler để đọc PDF. Hãy chạy scripts/setup.bat rồi thử lại.");
        var tsv = await ProcessRunner.RunAsync(_tools.PdfToText,
            new[] { "-tsv", "-enc", "UTF-8", "-l", MaxPages.ToString(CultureInfo.InvariantCulture), path, "-" }, null, PdfTimeout, ct);
        var textPages = SplitPages(tsv);

        var temp = Directory.CreateTempSubdirectory("idp-");
        try
        {
            await ProcessRunner.RunAsync(_tools.PdfToPpm,
                new[] { "-gray", "-r", Dpi.ToString(CultureInfo.InvariantCulture), "-l", MaxPages.ToString(CultureInfo.InvariantCulture), path, Path.Combine(temp.FullName, "p") },
                null, PdfTimeout, ct);
            var images = temp.GetFiles("p*.pgm").OrderBy(f => PageNumber(f.Name)).ToList();
            if (images.Count == 0) throw new ToolException("Không đọc được trang nào trong file PDF.");
            var pages = new List<PageLayout>();
            foreach (var file in images)
            {
                ct.ThrowIfCancellationRequested();
                var number = PageNumber(file.Name);
                var image = GrayImage.FromPgm(await File.ReadAllBytesAsync(file.FullName, ct));
                var words = textPages.GetValueOrDefault(number) ?? new List<Word>();
                // A handful of stray words (a stamp, a page number) does not count as a text layer.
                if (words.Count >= 10)
                    pages.Add(new PageLayout { Number = number, Width = image.Width, Height = image.Height, Words = words, Preview = image });
                else
                    pages.Add(await OcrPageAsync(image, number, ct));
            }
            return pages;
        }
        finally
        {
            try { temp.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private async Task<PageLayout> OcrPageAsync(GrayImage image, int number, CancellationToken ct)
    {
        var page = await Task.Run(() => PagePreprocessor.Prepare(image), ct);
        return new PageLayout
        {
            Number = number, Width = page.Straight.Width, Height = page.Straight.Height, SkewDegrees = page.SkewDegrees,
            Horizontal = page.Horizontal, Vertical = page.Vertical, Clean = page.Clean, Preview = page.Straight,
            Words = await _ocr.ReadAsync(page.Clean, singleLine: false, ct)
        };
    }

    private static Dictionary<int, List<Word>> SplitPages(string tsv) =>
        tsv.Split('\n').Select(l => (Line: l, Cols: l.Split('\t')))
            .Where(l => l.Cols.Length >= 12 && int.TryParse(l.Cols[1], out _))
            .GroupBy(l => int.Parse(l.Cols[1], CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => TesseractOcr.ParseTsv(string.Join('\n', g.Select(l => l.Line)), Dpi / 72.0));

    private static int PageNumber(string file) =>
        int.Parse(Path.GetFileNameWithoutExtension(file).Split('-')[^1], CultureInfo.InvariantCulture);
}

/// <summary>Checks the first bytes of an upload; the file name is not trusted.</summary>
public static class FileKind
{
    public static bool IsPdf(ReadOnlySpan<byte> b) => b.Length > 4 && b[..4].SequenceEqual("%PDF"u8);
    public static bool IsPng(ReadOnlySpan<byte> b) => b.Length > 8 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G';
    public static bool IsJpeg(ReadOnlySpan<byte> b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;
    public static bool IsZip(ReadOnlySpan<byte> b) => b.Length > 4 && b[0] == (byte)'P' && b[1] == (byte)'K' && b[2] == 3 && b[3] == 4;

    public static string? Extension(ReadOnlySpan<byte> b) => IsPdf(b) ? ".pdf" : IsPng(b) ? ".png" : IsJpeg(b) ? ".jpg" : null;
}
