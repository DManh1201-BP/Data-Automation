using System.Globalization;
using Idp.Core.Grid;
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
    private readonly ILegacyWorkbookReader? _legacy;

    public DocumentReader(ToolPaths tools, IOcrEngine ocr, IImageCodec codec, ILegacyWorkbookReader? legacy = null)
    {
        _legacy = legacy;
        _tools = tools;
        _ocr = ocr;
        _codec = codec;
    }

    public async Task<List<PageLayout>> ReadAsync(string path, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        var sheets = FileKind.Extension(bytes, path) switch
        {
            ".xlsx" or ".xlsm" => GridReaders.Workbook(bytes),
            ".xls" or ".xlsb" => _legacy?.Read(bytes) ?? throw new InvalidDataException("Chưa hỗ trợ định dạng Excel này."),
            ".docx" => GridReaders.Word(bytes),
            ".csv" => GridReaders.Csv(bytes),
            _ => null
        };
        if (sheets is not null) return sheets.Select((s, i) => new PageLayout { Number = i + 1, Width = 1, Height = 1, Grid = s }).ToList();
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

    public static bool IsWebp(ReadOnlySpan<byte> b) => b.Length > 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8);
    public static bool IsBmp(ReadOnlySpan<byte> b) => b.Length > 26 && b[0] == (byte)'B' && b[1] == (byte)'M' && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0;
    /// <summary>The container of Office files before 2007, also used for encrypted new ones.</summary>
    public static bool IsOldOffice(ReadOnlySpan<byte> b) => b.Length > 8 && b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0;

    public const string Accepted = "PDF, ảnh (PNG, JPG, WEBP, BMP), Excel (.xlsx, .xlsm, .xls, .xlsb), Word (.docx) hoặc CSV";

    /// <summary>Kind of file, from its content. The name only separates formats that look the same inside. Null when not supported.</summary>
    public static string? Extension(byte[] b, string name)
    {
        if (IsPdf(b)) return ".pdf";
        if (IsPng(b)) return ".png";
        if (IsJpeg(b)) return ".jpg";
        if (IsWebp(b)) return ".webp";
        if (IsBmp(b)) return ".bmp";
        var ending = Path.GetExtension(name).ToLowerInvariant();
        if (IsOldOffice(b)) return ending is ".doc" or ".ppt" or ".msg" ? null : ".xls";
        if (IsZip(b))
        {
            try
            {
                using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(b));
                if (zip.GetEntry("xl/workbook.bin") is not null) return ".xlsb";
                if (zip.GetEntry("word/document.xml") is not null) return ".docx";
                if (zip.GetEntry("xl/workbook.xml") is not null || ending is ".xlsx" or ".xlsm") return zip.GetEntry("xl/vbaProject.bin") is not null || ending == ".xlsm" ? ".xlsm" : ".xlsx";
            }
            catch (InvalidDataException) { }
            return null;
        }
        return ending is ".csv" or ".tsv" or ".txt" && b.Length > 0 && (b.AsSpan(0, Math.Min(b.Length, 4000)).IndexOf((byte)0) < 0 || (b[0] == 0xFF && b.Length > 1 && b[1] == 0xFE)) ? ".csv" : null;
    }
}
