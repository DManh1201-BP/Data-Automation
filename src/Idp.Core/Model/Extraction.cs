namespace Idp.Core.Model;

/// <summary>Position on a page as fractions of the page size, so the UI can highlight it at any zoom.</summary>
public sealed record SourceBox(int Page, double X, double Y, double W, double H);

/// <summary>
/// Values are canonical strings: numbers use '.' as decimal separator and no grouping, dates are yyyy-MM-dd.
/// </summary>
public sealed class FieldValue
{
    public string Name { get; set; } = "";
    public string? Value { get; set; }
    public double Confidence { get; set; }
    /// <summary>text (PDF text layer), ocr, reread (confirmed by arithmetic), sequence (row numbers), sheet (cell value), lookup (other sheet), ai, user</summary>
    public string Source { get; set; } = "ocr";
    public SourceBox? Box { get; set; }
}

public sealed class RowValue
{
    public Dictionary<string, FieldValue> Cells { get; set; } = new();
    public string? Get(string name) => Cells.TryGetValue(name, out var v) ? v.Value : null;
}

public sealed class Issue
{
    /// <summary>error blocks approval, warning does not.</summary>
    public string Severity { get; set; } = "warning";
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Field { get; set; }
    public int? Row { get; set; }
    public string? Suggestion { get; set; }
}

public sealed class ExtractionResult
{
    public string TypeId { get; set; } = "";
    public double TypeConfidence { get; set; }
    public List<FieldValue> Fields { get; set; } = new();
    public List<RowValue> Rows { get; set; } = new();
    public string RawText { get; set; } = "";
    /// <summary>The worksheet that was read, laid out for the preview. Null for pages and pictures.</summary>
    public Idp.Core.Grid.GridPicture? Picture { get; set; }
    public string? Get(string name) => Fields.FirstOrDefault(f => f.Name == name)?.Value;
}
