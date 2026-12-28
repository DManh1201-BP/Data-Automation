using Idp.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Idp.Api.Services;

/// <summary>Processes documents one at a time in the background, so uploads return immediately.</summary>
public sealed class ProcessingWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ProcessingQueue _queue;
    private readonly ILogger<ProcessingWorker> _log;

    public ProcessingWorker(IServiceScopeFactory scopes, ProcessingQueue queue, ILogger<ProcessingWorker> log) => (_scopes, _queue, _log) = (scopes, queue, log);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Pick up work that was interrupted when the application was last closed.
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            var pending = await db.Documents.Where(d => d.Status == DocumentStatus.Queued || d.Status == DocumentStatus.Processing).OrderBy(d => d.CreatedAt).ToListAsync(stop);
            foreach (var d in pending) d.Status = DocumentStatus.Queued;
            await db.SaveChangesAsync(stop);
            foreach (var d in pending) _queue.Add(d.Id);
        }
        await foreach (var id in _queue.ReadAllAsync(stop))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<DocumentService>().ProcessAsync(id, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { _log.LogError(e, "Worker could not process {Id}", id); }
        }
    }
}
