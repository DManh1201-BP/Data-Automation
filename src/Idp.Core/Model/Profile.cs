using System.Text.Json;

namespace Idp.Core.Model;

/// <summary>Describes one document type. Loaded from config/profiles/*.json, so new types need no code change.</summary>
public sealed class DocProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Pairs of [phrase, weight] used by the classifier.</summary>
    public List<JsonElement[]> Keywords { get; set; } = new();
    public List<string> DuplicateKey { get; set; } = new();
    public List<FieldDef> Fields { get; set; } = new();
    public TableDef? Table { get; set; }
    public List<RuleDef> Rules { get; set; } = new();

    public IEnumerable<(string Phrase, double Weight)> WeightedKeywords() =>
        Keywords.Where(k => k.Length == 2).Select(k => (k[0].GetString() ?? "", k[1].GetDouble()));
}

public sealed class TableDef
{
    public List<FieldDef> Columns { get; set; } = new();
}

public sealed class FieldDef
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>text, code, date, money, number, integer, percent, taxCode, idNumber, phone, keyword</summary>
    public string Type { get; set; } = "text";
    public List<string> Aliases { get; set; } = new();
    public bool Required { get; set; }
    /// <summary>Accept only a label that appears below the label of this field (e.g. the buyer's tax code).</summary>
    public string? After { get; set; }
    public string? Before { get; set; }
    /// <summary>Accept an unlabelled date anywhere outside the table.</summary>
    public bool FreeDate { get; set; }
    public Dictionary<string, string>? Keywords { get; set; }
    /// <summary>Take the value from the total row of this table column.</summary>
    public string? TotalOf { get; set; }

    public bool IsNumeric => Type is "money" or "number" or "integer" or "percent";
}

/// <summary>rowProduct, rowDifference, columnSum, fieldSum, percentOf, dateOrder</summary>
public sealed class RuleDef
{
    public string Kind { get; set; } = "";
    public string? A { get; set; }
    public string? B { get; set; }
    public string? Result { get; set; }
    public string? Column { get; set; }
    public string? Field { get; set; }
    public string? Percent { get; set; }
}

public sealed class ProfileCatalog
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    public IReadOnlyList<DocProfile> All { get; }

    public ProfileCatalog(IEnumerable<DocProfile> profiles) => All = profiles.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();

    public static ProfileCatalog Load(string directory)
    {
        var files = Directory.GetFiles(directory, "*.json");
        if (files.Length == 0) throw new InvalidOperationException($"No document profiles found in {directory}");
        return new ProfileCatalog(files.Select(f =>
            JsonSerializer.Deserialize<DocProfile>(File.ReadAllText(f), Options)
            ?? throw new InvalidOperationException($"Profile {f} is empty")));
    }

    public DocProfile? Find(string? id) => All.FirstOrDefault(p => p.Id == id);
}
