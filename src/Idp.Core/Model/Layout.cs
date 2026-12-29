using Idp.Core.Imaging;

namespace Idp.Core.Model;

/// <summary>One recognised word. Coordinates are page pixels, confidence is 0..1.</summary>
public sealed record Word(int X, int Y, int W, int H, double Confidence, string Text)
{
    /// <summary>Exact value when the source stores one (a number or date cell), in canonical form.</summary>
    public string? Canonical { get; init; }
    public double CenterX => X + W / 2.0;
    public double CenterY => Y + H / 2.0;
    public int Right => X + W;
}

public sealed class TextLine
{
    public List<Word> Words { get; } = new();
    public double CenterY { get; set; }
    public double Height { get; set; }
    public int Page { get; set; }
    public string Text => string.Join(" ", Words.Select(w => w.Text));
}

public readonly record struct RuleLine(int Start, int End, int From, int To)
{
    public int Middle => (Start + End) / 2;
}

public sealed class PageLayout
{
    public int Number { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public List<Word> Words { get; init; } = new();
    public List<RuleLine> Horizontal { get; init; } = new();
    public List<RuleLine> Vertical { get; init; } = new();
    /// <summary>Set when the page is a worksheet, a CSV file or a Word document instead of a picture.</summary>
    public Idp.Core.Grid.GridSheet? Grid { get; init; }
    /// <summary>Straightened page without ruling lines; null when the text came straight from a PDF.</summary>
    public GrayImage? Clean { get; init; }
    /// <summary>What the reviewer sees next to the extracted data. Same coordinates as Words.</summary>
    public GrayImage? Preview { get; init; }
    public double SkewDegrees { get; init; }
    public bool IsOcr => Clean is not null;
}
