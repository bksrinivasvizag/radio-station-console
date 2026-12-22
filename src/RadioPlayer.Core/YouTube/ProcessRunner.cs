using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace RadioPlayer.Core.YouTube;

/// <summary>One command to run. <see cref="Arguments"/> are passed as separate argv entries; there is never a shell or command-line string.</summary>
public sealed record ProcessRequest(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Kill the process and report <see cref="ProcessResult.TimedOut"/> after this long. Null / zero = no limit.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Kill the process (reported as <see cref="ProcessResult.TimedOut"/>) when it prints nothing at all for this long —
    /// a download that is stuck (as BK Audio Player: 5 minutes). Null / zero = no limit.</summary>
    public TimeSpan? StallTimeout { get; init; }

    /// <summary>While it answers true, saying nothing is not being stuck (a long sound being converted prints nothing).</summary>
    public Func<bool>? QuietAllowed { get; init; }

    /// <summary>Called for every stdout line while the process runs (may be called from a thread-pool thread).</summary>
    public Action<string>? OnStdoutLine { get; init; }

    /// <summary>Called for every stderr line while the process runs (may be called from a thread-pool thread).</summary>
    public Action<string>? OnStderrLine { get; init; }

    /// <summary>Extra environment variables for the child process.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
}

/// <param name="ExitCode">The exit code; -1 when the process was killed because of the timeout.</param>
/// <param name="StdoutLines">Every stdout line, in order.</param>
/// <param name="StderrLines">The stderr lines (the last few hundred when there are very many).</param>
/// <param name="TimedOut">True when <see cref="ProcessRequest.Timeout"/> expired and the process was killed.</param>
public sealed record ProcessResult(int ExitCode, IReadOnlyList<string> StdoutLines, IReadOnlyList<string> StderrLines, bool TimedOut = false);

/// <summary>The executable does not exist or could not be started.</summary>
public sealed class ProcessStartException : Exception
{
    public ProcessStartException(string fileName, Exception? inner = null)
        : base($"Could not start '{fileName}'" + (inner == null ? "." : ": " + inner.Message), inner) { }
}

/// <summary>
/// Runs an external program. Everything that launches yt-dlp / ffmpeg goes through this interface so tests can supply canned output.
/// Contract: honours <paramref name="cancellationToken"/> by killing the process tree and throwing <see cref="OperationCanceledException"/>;
/// reports a time-out through <see cref="ProcessResult.TimedOut"/>; throws <see cref="ProcessStartException"/> when the program cannot be started.
/// </summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);
}

/// <summary>The real runner: System.Diagnostics.Process, no shell, ArgumentList, UTF-8, no console window.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    private const int MaxStderrLines = 500;

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in request.Arguments) psi.ArgumentList.Add(arg);
        // yt-dlp is a Python program: make it speak UTF-8 on every OS
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        if (request.Environment != null)
            foreach (var (k, v) in request.Environment) psi.Environment[k] = v;

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) throw new ProcessStartException(request.FileName);
        }
        catch (Win32Exception ex)
        {
            throw new ProcessStartException(request.FileName, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new ProcessStartException(request.FileName, ex);
        }
        catch (IOException ex)
        {
            throw new ProcessStartException(request.FileName, ex);
        }

        try { process.StandardInput.Close(); } catch { /* the tool never reads stdin; don't let it wait for it */ }

        var stdout = new List<string>();
        var stderr = new Queue<string>();
        long lastLine = Environment.TickCount64;
        var outTask = PumpAsync(process.StandardOutput, line =>
        {
            Interlocked.Exchange(ref lastLine, Environment.TickCount64);
            lock (stdout) stdout.Add(line);
            request.OnStdoutLine?.Invoke(line);
        });
        var errTask = PumpAsync(process.StandardError, line =>
        {
            Interlocked.Exchange(ref lastLine, Environment.TickCount64);
            lock (stderr)
            {
                stderr.Enqueue(line);
                while (stderr.Count > MaxStderrLines) stderr.Dequeue();
            }
            request.OnStderrLine?.Invoke(line);
        });

        using var timeoutCts = request.Timeout is { } t && t > TimeSpan.Zero ? new CancellationTokenSource(t) : null;
        using var stallCts = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts?.Token ?? CancellationToken.None, stallCts.Token);
        if (request.StallTimeout is { } stall && stall > TimeSpan.Zero)
        {
            _ = Task.Run(async () =>         // the watchdog: nothing printed for that long = stuck
            {
                try
                {
                    while (!linked.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), linked.Token).ConfigureAwait(false);
                        if (request.QuietAllowed?.Invoke() == true) { Interlocked.Exchange(ref lastLine, Environment.TickCount64); continue; }
                        if (Environment.TickCount64 - Interlocked.Read(ref lastLine) > stall.TotalMilliseconds) { stallCts.Cancel(); return; }
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            });
        }

        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            await DrainAsync(process, outTask, errTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) throw;
            timedOut = true;
        }

        if (!timedOut)
        {
            // the pipes close when the process exits; make sure every last line has been delivered
            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        }

        List<string> outCopy, errCopy;
        lock (stdout) outCopy = new List<string>(stdout);
        lock (stderr) errCopy = new List<string>(stderr);
        return new ProcessResult(timedOut ? -1 : process.ExitCode, outCopy, errCopy, timedOut);
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                try { onLine(line); } catch { /* a faulty callback must not stop the pump */ }
            }
        }
        catch (IOException) { /* pipe closed because the process was killed */ }
        catch (ObjectDisposedException) { }
    }

    private static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* already gone */ }
        catch (Win32Exception) { /* access denied / exiting */ }
    }

    private static async Task DrainAsync(Process process, Task outTask, Task errTask)
    {
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        try { await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }
}
