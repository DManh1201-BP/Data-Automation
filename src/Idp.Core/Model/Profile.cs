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
    /// <summary>"rows" when each table line normally becomes its own row in the register.</summary>
    public string DefaultMode { get; set; } = "documents";
    /// <summary>Worksheet names that hold this document when the input is a workbook with many sheets.</summary>
    public List<string> Sheets { get; set; } = new();
    /// <summary>Known registers whose headings are missing or ambiguous: sheet name, then column letter to field.</summary>
    public Dictionary<string, Dictionary<string, string>> RegisterHints { get; set; } = new();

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

    /// <summary>The value must match this expression; it is also searched for where the label is missing.</summary>
    public string? Pattern { get; set; }
    /// <summary>Reads the value from another sheet of the same workbook.</summary>
    public LookupDef? Lookup { get; set; }
    /// <summary>Builds the value from another field of the same row.</summary>
    public DeriveDef? Derive { get; set; }

    public bool IsNumeric => Type is "money" or "number" or "integer" or "percent";
}

public sealed class LookupDef
{
    public string Sheet { get; set; } = "";
    public string Key { get; set; } = "";
    /// <summary>Compare only the first characters of the key, e.g. a part number without its version.</summary>
    public int KeyLength { get; set; }
    public string KeyColumn { get; set; } = "";
    public string ValueColumn { get; set; } = "";
}

public sealed class DeriveDef
{
    public string From { get; set; } = "";
    public string Pattern { get; set; } = "";
    public string Replace { get; set; } = "";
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
    /// <summary>Allowed difference; 1 suits amounts in dong, foreign currencies need less.</summary>
    public decimal? Tolerance { get; set; }
}

public sealed class ProfileCatalog
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    public IReadOnlyList<DocProfile> All { get; }

    public ProfileCatalog(IEnumerable<DocProfile> profiles) => All = profiles.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();

    public static ProfileCatalog Load(string directory)
    {
        var profiles = Read(directory).ToDictionary(p => p.Id);
        if (profiles.Count == 0) throw new InvalidOperationException($"No document profiles found in {directory}");
        // Private profiles sit next to the public ones, are not part of the repository, and win when the id is the same.
        var local = directory.TrimEnd('/', '\\') + ".local";
        if (Directory.Exists(local))
            foreach (var p in Read(local)) profiles[p.Id] = p;
        return new ProfileCatalog(profiles.Values);
    }

    private static IEnumerable<DocProfile> Read(string directory)
    {
        foreach (var file in Directory.GetFiles(directory, "*.json"))
            yield return JsonSerializer.Deserialize<DocProfile>(File.ReadAllText(file), Options) ?? throw new InvalidOperationException($"Profile {file} is empty");
    }

    public DocProfile? Find(string? id) => All.FirstOrDefault(p => p.Id == id);
}
