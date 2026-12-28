namespace Idp.Core.Ocr;

public sealed record ToolPaths(string? Tesseract, string? PdfToText, string? PdfToPpm, string TessData);

/// <summary>Finds the external tools: configured path, then the project's tools folder, then the usual install folders, then PATH.</summary>
public static class ToolLocator
{
    public static ToolPaths Locate(string root, string? tesseract = null, string? popplerBin = null)
    {
        var tools = Path.Combine(root, "tools");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new ToolPaths(
            Find("tesseract", tesseract, tools, Path.Combine(programs, "Tesseract-OCR"), Path.Combine(local, "Programs", "Tesseract-OCR")),
            Find("pdftotext", popplerBin is null ? null : Path.Combine(popplerBin, Exe("pdftotext")), tools),
            Find("pdftoppm", popplerBin is null ? null : Path.Combine(popplerBin, Exe("pdftoppm")), tools),
            Path.Combine(root, "tessdata"));
    }

    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static string? Find(string name, string? configured, string tools, params string[] folders)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var exe = Exe(name);
        if (Directory.Exists(tools))
        {
            var hit = Directory.EnumerateFiles(tools, exe, SearchOption.AllDirectories).FirstOrDefault();
            if (hit is not null) return hit;
        }
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return folders.Concat(path).Select(f => Path.Combine(f.Trim('"'), exe)).FirstOrDefault(File.Exists);
    }
}
