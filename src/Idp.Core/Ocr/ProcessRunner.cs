using System.Diagnostics;
using System.Text;

namespace Idp.Core.Ocr;

public sealed class ToolException : Exception
{
    public ToolException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Runs Tesseract and Poppler. Arguments are passed as a list, never through a shell.</summary>
public static class ProcessRunner
{
    public static async Task<string> RunAsync(string exe, IEnumerable<string> args, byte[]? stdin, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["OMP_THREAD_LIMIT"] = "1";

        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Exception e) { throw new ToolException($"Cannot start {exe}", e); }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
            var stderr = process.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                if (stdin is not null) await process.StandardInput.BaseStream.WriteAsync(stdin, limit.Token);
                process.StandardInput.Close();
            }
            catch (IOException) { /* The tool stopped reading; its exit code below says why. */ }
            await process.WaitForExitAsync(limit.Token);
            var text = await stdout;
            var error = await stderr;
            if (process.ExitCode != 0)
                throw new ToolException($"{Path.GetFileName(exe)} failed with code {process.ExitCode}: {error.Trim()}");
            return text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ToolException($"{Path.GetFileName(exe)} did not finish within {timeout.TotalSeconds:0} seconds");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
    }
}
