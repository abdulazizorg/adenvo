using System.Diagnostics;
using System.Text;

namespace Adenvo.Frame.Media.Ffmpeg;

public sealed record ProcessResult(int ExitCode, byte[] StdOut, string StdErrTail, TimeSpan Elapsed)
{
    public string StdOutText => Encoding.UTF8.GetString(StdOut);
}

/// <summary>
/// Runs external tools with an argument list (never a shell string), bounded output capture,
/// timeouts and cancellation that kills the whole process tree.
/// </summary>
public static class ProcessRunner
{
    public const int StdErrTailLines = 60;

    public static async Task<ProcessResult> RunAsync(
        string exe,
        IEnumerable<string> args,
        CancellationToken ct = default,
        TimeSpan? timeout = null,
        long maxStdOutBytes = 256L * 1024 * 1024,
        Func<Stream, CancellationToken, Task>? stdOutHandler = null,
        Action<string>? stdErrLine = null,
        Func<Stream, CancellationToken, Task>? stdInHandler = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(10));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var sw = Stopwatch.StartNew();
        using var proc = new Process { StartInfo = psi };
        var tail = new Queue<string>();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (tail)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > StdErrTailLines) tail.Dequeue();
            }
            stdErrLine?.Invoke(e.Data);
        };

        try
        {
            proc.Start();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ToolNotFoundException($"Could not start '{exe}': {e.Message}");
        }
        proc.BeginErrorReadLine();

        using var reg = linked.Token.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        byte[] stdout = [];
        Task feeding = Task.CompletedTask;
        if (stdInHandler is null) proc.StandardInput.Close();
        else feeding = Task.Run(async () =>
        {
            try { await stdInHandler(proc.StandardInput.BaseStream, linked.Token).ConfigureAwait(false); }
            finally { try { proc.StandardInput.Close(); } catch (IOException) { } }
        });
        try
        {
            if (stdOutHandler is not null)
            {
                await stdOutHandler(proc.StandardOutput.BaseStream, linked.Token).ConfigureAwait(false);
                if (proc.StandardOutput.BaseStream.CanRead) await proc.StandardOutput.BaseStream.CopyToAsync(Stream.Null, linked.Token).ConfigureAwait(false);
            }
            else
            {
                stdout = await ReadBoundedAsync(proc.StandardOutput.BaseStream, maxStdOutBytes, linked.Token).ConfigureAwait(false);
            }
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            await feeding.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                throw new TimeoutException($"'{Path.GetFileName(exe)}' did not finish within {(timeout ?? TimeSpan.FromMinutes(10)).TotalSeconds:0} s.");
            throw;
        }
        proc.WaitForExit(); // flush async stderr events
        string tailText;
        lock (tail) tailText = string.Join('\n', tail);
        return new ProcessResult(proc.ExitCode, stdout, tailText, sw.Elapsed);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream s, long max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > max) throw new InvalidOperationException($"Tool output exceeded {max} bytes.");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}

public sealed class ToolNotFoundException(string message) : Exception(message);
