namespace Idp.Api.Data;

public static class DocumentStatus
{
    public const string Queued = "queued";
    public const string Processing = "processing";
    public const string Review = "review";
    public const string Approved = "approved";
    public const string Exported = "exported";
    public const string Failed = "failed";
}

public sealed class Document
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileName { get; set; } = "";
    /// <summary>File name inside the data folder; built from the id, never from user input.</summary>
    public string StoredName { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string Status { get; set; } = DocumentStatus.Queued;
    public string? TypeId { get; set; }
    /// <summary>Set when the reviewer chooses the type, so reprocessing does not guess again.</summary>
    public bool TypeChosenByUser { get; set; }
    public double TypeConfidence { get; set; }
    public int PageCount { get; set; }
    public string? DuplicateKey { get; set; }
    public string IssuesJson { get; set; } = "[]";
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public string? FailureReason { get; set; }
    public double? ProcessingSeconds { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<DocumentField> Fields { get; set; } = new();
    public List<DocumentRow> Rows { get; set; } = new();
}

public sealed class DocumentField
{
    public int Id { get; set; }
    public Guid DocumentId { get; set; }
    public string Name { get; set; } = "";
    public string? Value { get; set; }
    public double Confidence { get; set; }
    public string Source { get; set; } = "";
    public string? BoxJson { get; set; }
}

public sealed class DocumentRow
{
    public int Id { get; set; }
    public Guid DocumentId { get; set; }
    public int Position { get; set; }
    /// <summary>Columns differ per document type, so one row is stored as JSON.</summary>
    public string CellsJson { get; set; } = "{}";
}

public sealed class Workbook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileName { get; set; } = "";
    public string StoredName { get; set; } = "";
    public long SizeBytes { get; set; }
    /// <summary>The workbook this version was produced from; null for an upload.</summary>
    public Guid? ParentId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class Export
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceWorkbookId { get; set; }
    public Guid ResultWorkbookId { get; set; }
    public string Sheet { get; set; } = "";
    public string TypeId { get; set; } = "";
    public string MappingJson { get; set; } = "{}";
    public string ReportJson { get; set; } = "{}";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<ExportItem> Items { get; set; } = new();
}

public sealed class ExportItem
{
    public int Id { get; set; }
    public Guid ExportId { get; set; }
    public Guid DocumentId { get; set; }
}

/// <summary>
/// An Excel file on this computer that approved documents are added to, such as the leave register of the HR department.
/// The file itself is updated; a copy of the previous state is kept as a <see cref="Workbook"/>.
/// </summary>
public sealed class Register
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Sheet { get; set; } = "";
    public int HeaderRow { get; set; }
    public string TypeId { get; set; } = "";
    public string Mode { get; set; } = "documents";
    public string MappingJson { get; set; } = "{}";
    /// <summary>Headings of the mapped columns. If they change later, writing stops instead of filling the wrong column.</summary>
    public string HeadersJson { get; set; } = "{}";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastWrittenAt { get; set; }
}

public sealed class AuditLog
{
    public int Id { get; set; }
    public Guid? DocumentId { get; set; }
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
}
