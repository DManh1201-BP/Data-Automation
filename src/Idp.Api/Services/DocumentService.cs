using System.Diagnostics;
using System.Security.Cryptography;
using Idp.Api.Data;
using Idp.Core.Ai;
using Idp.Core.Extraction;
using Idp.Core.Imaging;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Idp.Core.Text;
using Idp.Core.Validation;
using Microsoft.EntityFrameworkCore;

namespace Idp.Api.Services;

public sealed record EditRequest(string TypeId, Dictionary<string, string?> Fields, List<Dictionary<string, string?>> Rows);

public sealed class DocumentService
{
    private readonly AppDb _db;
    private readonly FileStore _files;
    private readonly ProcessingQueue _queue;
    private readonly ProfileCatalog _catalog;
    private readonly DocumentReader _reader;
    private readonly DocumentExtractor _extractor;
    private readonly AiExtractor _ai;
    private readonly IImageCodec _codec;
    private readonly ILogger<DocumentService> _log;

    public DocumentService(AppDb db, FileStore files, ProcessingQueue queue, ProfileCatalog catalog, DocumentReader reader,
        DocumentExtractor extractor, AiExtractor ai, IImageCodec codec, ILogger<DocumentService> log)
    {
        (_db, _files, _queue, _catalog, _reader, _extractor, _ai, _codec, _log) = (db, files, queue, catalog, reader, extractor, ai, codec, log);
    }

    public async Task<Document> FindAsync(Guid id, CancellationToken ct) =>
        await _db.Documents.Include(d => d.Fields).Include(d => d.Rows.OrderBy(r => r.Position)).AsSplitQuery().FirstOrDefaultAsync(d => d.Id == id, ct)
        ?? throw new UserException("Không tìm thấy tài liệu.", 404);

    // ------------------------------------------------------------------ upload

    public async Task<Document> UploadAsync(string fileName, byte[] content, CancellationToken ct)
    {
        var name = Path.GetFileName(fileName);
        var extension = FileKind.Extension(content, name) ?? throw new UserException($"{name}: chỉ nhận {FileKind.Accepted}.");
        var hash = Convert.ToHexString(SHA256.HashData(content));
        if (await _db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Sha256 == hash, ct) is { } same)
            throw new UserException($"{name}: trùng hoàn toàn với \"{same.FileName}\" đã tải lên trước đó.", 409);

        var document = new Document { FileName = name, SizeBytes = content.Length, Sha256 = hash };
        document.StoredName = $"{document.Id:N}{extension}";
        await File.WriteAllBytesAsync(_files.Document(document.StoredName), content, ct);
        _db.Documents.Add(document);
        Audit(document.Id, "upload", name);
        await _db.SaveChangesAsync(ct);
        _queue.Add(document.Id);
        return document;
    }

    // -------------------------------------------------------------- processing

    public async Task ProcessAsync(Guid id, CancellationToken ct)
    {
        var document = await _db.Documents.Include(d => d.Fields).Include(d => d.Rows).AsSplitQuery().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (document is null || document.Status != DocumentStatus.Queued) return;
        document.Status = DocumentStatus.Processing;
        await _db.SaveChangesAsync(ct);
        var watch = Stopwatch.StartNew();
        try
        {
            var pages = await _reader.ReadAsync(_files.Document(document.StoredName), ct);
            foreach (var page in pages.Where(p => p.Preview is not null))
                await File.WriteAllBytesAsync(_files.Page(id, page.Number), _codec.EncodeJpeg(page.Preview!), ct);
            document.PageCount = pages.Any(p => p.Grid is not null) ? 1 : pages.Count;

            var result = await _extractor.ExtractAsync(pages, document.TypeChosenByUser ? document.TypeId : null, ct);
            if (result.Picture is not null) await File.WriteAllBytesAsync(_files.Page(id, 1), _codec.DrawGrid(result.Picture), ct);
            var profile = _catalog.Find(result.TypeId)!;
            try
            {
                var filled = await _ai.FillMissingAsync(profile, result, ct);
                if (filled > 0) Audit(id, "ai", $"AI bổ sung {filled} trường");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException && !ct.IsCancellationRequested)
            {
                // The AI step is optional: the document is still usable without it.
                _log.LogWarning(e, "AI step failed for {Id}", id);
                Audit(id, "ai", "Không gọi được dịch vụ AI, giữ kết quả OCR");
            }

            document.TypeId = result.TypeId;
            document.TypeConfidence = result.TypeConfidence;
            Store(document, result.Fields, result.Rows);
            await RevalidateAsync(document, ct);
            document.Status = DocumentStatus.Review;
            document.FailureReason = null;
            Audit(id, "extract", $"{profile.Name}, {result.Rows.Count} dòng, {document.ErrorCount} lỗi, {document.WarningCount} cảnh báo");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // The application is stopping; the document is queued again at the next start.
        }
        catch (Exception e)
        {
            _log.LogError(e, "Processing {Id} failed", id);
            document.Status = DocumentStatus.Failed;
            document.FailureReason = e is ToolException or InvalidDataException ? e.Message : "Lỗi khi xử lý tài liệu. Xem log của máy chủ để biết chi tiết.";
            Audit(id, "failed", document.FailureReason);
        }
        document.ProcessingSeconds = Math.Round(watch.Elapsed.TotalSeconds, 2);
        document.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    public async Task ReprocessAsync(Guid id, string? typeId, CancellationToken ct)
    {
        var document = await FindAsync(id, ct);
        if (document.Status is DocumentStatus.Queued or DocumentStatus.Processing) throw new UserException("Tài liệu đang được xử lý.", 409);
        if (document.Status == DocumentStatus.Exported) throw new UserException("Tài liệu đã xuất ra Excel nên không thể xử lý lại.", 409);
        if (typeId is not null)
        {
            if (_catalog.Find(typeId) is null) throw new UserException("Loại tài liệu không hợp lệ.");
            document.TypeId = typeId;
            document.TypeChosenByUser = true;
        }
        document.Status = DocumentStatus.Queued;
        document.UpdatedAt = DateTime.UtcNow;
        Audit(id, "reprocess", typeId ?? "");
        await _db.SaveChangesAsync(ct);
        _queue.Add(id);
    }

    // ------------------------------------------------------------------ review

    public async Task<Document> EditAsync(Guid id, EditRequest edit, CancellationToken ct)
    {
        var document = await FindAsync(id, ct);
        if (document.Status is not (DocumentStatus.Review or DocumentStatus.Approved)) throw new UserException("Chỉ sửa được tài liệu đang chờ kiểm tra.", 409);
        if (document.TypeId != edit.TypeId) throw new UserException("Loại tài liệu đã thay đổi, hãy tải lại trang.", 409);
        var profile = _catalog.Find(edit.TypeId)!;
        var changes = new List<string>();

        var before = document.Fields.ToDictionary(f => f.Name, ToValue);
        var fields = profile.Fields.Select(def => Merge(def, before.GetValueOrDefault(def.Name), edit.Fields.GetValueOrDefault(def.Name), def.Label, changes)).ToList();

        var columns = profile.Table?.Columns ?? new List<FieldDef>();
        var oldRows = document.Rows.Select(r => Json.Read<RowValue>(r.CellsJson)).ToList();
        var rows = edit.Rows.Select((cells, i) =>
        {
            // Rows are matched by position; after an insert or delete the shifted rows count as user input.
            var old = i < oldRows.Count && oldRows.Count == edit.Rows.Count ? oldRows[i] : null;
            var row = new RowValue();
            foreach (var def in columns) row.Cells[def.Name] = Merge(def, old?.Cells.GetValueOrDefault(def.Name), cells.GetValueOrDefault(def.Name), $"Dòng {i + 1}, {def.Label}", changes);
            return row;
        }).ToList();
        if (oldRows.Count != rows.Count) changes.Insert(0, $"Số dòng: {oldRows.Count} → {rows.Count}");

        Store(document, fields, rows);
        await RevalidateAsync(document, ct);
        document.Status = DocumentStatus.Review;
        document.UpdatedAt = DateTime.UtcNow;
        if (changes.Count > 0) Audit(id, "edit", string.Join("; ", changes.Take(20)));
        await _db.SaveChangesAsync(ct);
        return document;
    }

    private static FieldValue Merge(FieldDef def, FieldValue? old, string? input, string label, List<string> changes)
    {
        var text = string.IsNullOrWhiteSpace(input) ? null : input.Trim();
        // An unreadable entry is kept as typed, so validation can point at it instead of silently dropping it.
        var value = text is null ? null : ValueParser.ParseInput(text, def.Type);
        if (old is not null && old.Value == value) return old;
        changes.Add($"{label}: {old?.Value ?? "(trống)"} → {value ?? "(trống)"}");
        return new FieldValue { Name = def.Name, Value = value, Confidence = 1, Source = "user", Box = old?.Box };
    }

    public async Task<Document> ApproveAsync(Guid id, CancellationToken ct)
    {
        var document = await FindAsync(id, ct);
        if (document.Status != DocumentStatus.Review) throw new UserException("Tài liệu này không ở trạng thái chờ kiểm tra.", 409);
        await RevalidateAsync(document, ct);
        if (document.ErrorCount > 0) throw new UserException($"Còn {document.ErrorCount} lỗi cần sửa trước khi duyệt.", 409);
        document.Status = DocumentStatus.Approved;
        document.UpdatedAt = DateTime.UtcNow;
        Audit(id, "approve", "");
        await _db.SaveChangesAsync(ct);
        return document;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var document = await FindAsync(id, ct);
        if (document.Status == DocumentStatus.Processing) throw new UserException("Tài liệu đang được xử lý.", 409);
        _db.Documents.Remove(document);
        Audit(null, "delete", document.FileName);
        await _db.SaveChangesAsync(ct);
        _files.DeleteDocument(id, document.StoredName, document.PageCount);
    }

    // ----------------------------------------------------------------- helpers

    public static FieldValue ToValue(DocumentField f) => new()
    {
        Name = f.Name, Value = f.Value, Confidence = f.Confidence, Source = f.Source, Box = f.BoxJson is null ? null : Json.Read<SourceBox>(f.BoxJson)
    };

    private void Store(Document document, List<FieldValue> fields, List<RowValue> rows)
    {
        // Update in place: the (document, name) index would reject delete-and-insert in one save.
        foreach (var gone in document.Fields.Where(f => fields.All(n => n.Name != f.Name)).ToList()) document.Fields.Remove(gone);
        foreach (var f in fields)
        {
            var target = document.Fields.FirstOrDefault(x => x.Name == f.Name);
            if (target is null) document.Fields.Add(target = new DocumentField { DocumentId = document.Id, Name = f.Name });
            (target.Value, target.Confidence, target.Source, target.BoxJson) = (f.Value, f.Confidence, f.Source, f.Box is null ? null : Json.Write(f.Box));
        }
        document.Rows.Clear();
        document.Rows.AddRange(rows.Select((r, i) => new DocumentRow { DocumentId = document.Id, Position = i, CellsJson = Json.Write(r) }));
    }

    private async Task RevalidateAsync(Document document, CancellationToken ct)
    {
        var profile = _catalog.Find(document.TypeId)!;
        var fields = document.Fields.Select(ToValue).ToList();
        var issues = DocumentValidator.Validate(profile, fields, document.Rows.OrderBy(r => r.Position).Select(r => Json.Read<RowValue>(r.CellsJson)).ToList());
        document.DuplicateKey = DocumentValidator.DuplicateKey(profile, fields);
        if (document.DuplicateKey is not null)
        {
            var twin = await _db.Documents.AsNoTracking().Where(d => d.DuplicateKey == document.DuplicateKey && d.Id != document.Id).Select(d => d.FileName).FirstOrDefaultAsync(ct);
            if (twin is not null) issues.Insert(0, new Issue { Code = "duplicate.document", Message = $"Có thể trùng với tài liệu \"{twin}\" đã có trong hệ thống." });
        }
        document.IssuesJson = Json.Write(issues);
        document.ErrorCount = issues.Count(i => i.Severity == "error");
        document.WarningCount = issues.Count - document.ErrorCount;
    }

    private void Audit(Guid? id, string action, string detail) => _db.AuditLogs.Add(new AuditLog { DocumentId = id, Action = action, Detail = detail });
}
