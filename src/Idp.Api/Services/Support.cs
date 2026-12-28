using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;

namespace Idp.Api.Services;

/// <summary>Raised for problems the user can fix. The message is shown as it is.</summary>
public sealed class UserException : Exception
{
    public int Status { get; }
    public UserException(string message, int status = 400) : base(message) => Status = status;
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string text) => JsonSerializer.Deserialize<T>(text, Options) ?? throw new JsonException("Unexpected null");
}

/// <summary>Where uploads, previews and results are kept. All names are generated from ids.</summary>
public sealed class FileStore
{
    public string Root { get; }

    public FileStore(string root)
    {
        Root = root;
        foreach (var folder in new[] { "documents", "pages", "workbooks" }) Directory.CreateDirectory(Path.Combine(root, folder));
    }

    public string Document(string storedName) => Path.Combine(Root, "documents", storedName);
    public string Workbook(string storedName) => Path.Combine(Root, "workbooks", storedName);
    public string Page(Guid id, int number) => Path.Combine(Root, "pages", $"{id:N}-{number}.jpg");

    public void DeleteDocument(Guid id, string storedName, int pages)
    {
        File.Delete(Document(storedName));
        for (var i = 1; i <= pages; i++) File.Delete(Page(id, i));
    }
}

/// <summary>Hands document ids from the upload request to the background worker.</summary>
public sealed class ProcessingQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();
    public void Add(Guid id) => _channel.Writer.TryWrite(id);
    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
