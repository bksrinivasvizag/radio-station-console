using System.ComponentModel;
using System.Diagnostics;
using NAudio.Wave;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.YouTube;

/// <summary>
/// A YouTube live stream played as a song that never ends by itself (BK Audio Player's live streams): ffmpeg reads the live feed and
/// gives the sound to the player through a buffer. When the feed drops, the sound goes silent and it reconnects by itself — after 2, 5,
/// 10, 30 and then every 60 seconds; a stream that has given nothing for 20 seconds is reconnected as well. A channel's live page is
/// followed: when the channel starts a new broadcast, that one plays. When the broadcast has ended (or the channel is not live) three
/// times in a row it gives up, and the playlist goes on with the next song. It never blocks the sound card's thread.
/// </summary>
public sealed class LiveStreamReader : IAudioFileReader
{
    public const int Rate = 44100;
    private const int Channels = 2;
    private static readonly TimeSpan[] Waits = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };
    private static readonly TimeSpan Frozen = TimeSpan.FromSeconds(20);

    /// <summary>What a live stream is doing, for the status line: (its address, the words, a problem?). From a worker thread.</summary>
    public static event Action<string, string, bool>? StatusChanged;

    /// <summary>The broadcast found (its title and channel), when known: for the playlist's name of the song. From a worker thread.</summary>
    public static event Action<string, YouTubeVideo>? Found;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> TryUntil = new(StringComparer.Ordinal);

    /// <summary>A scheduled live (with "until"): while it is not live yet, it is tried every 30 seconds until <paramref name="until"/>
    /// instead of giving up (BK Audio Player's scheduled live streams).</summary>
    public static void KeepTrying(string url, DateTime until)
    {
        if (YouTubeUrl.TryParse(url, out var i) && (i.LiveUrl ?? i.VideoUrl) is { } key) TryUntil[key] = until;
        foreach (var old in TryUntil.Where(kv => kv.Value < DateTime.Now.AddHours(-1)).Select(kv => kv.Key).ToList()) TryUntil.TryRemove(old, out _);
    }

    private readonly YouTubeService _yt;
    private readonly string _url, _ffmpeg;
    private readonly bool _channel;
    private readonly float[] _ring = new float[Rate * Channels * 20];         // 20 seconds
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private int _readAt, _writeAt, _count;
    private bool _buffering = true, _over;
    private long _framesOut, _lastData;
    private Process? _proc;
    private volatile bool _disposed;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, Channels);

    /// <summary>A day: it plays on until it is stopped (or its time is up).</summary>
    public TimeSpan TotalTime { get; } = TimeSpan.FromHours(24);

    /// <summary>How long it has played. Setting it does nothing: a live stream can't be moved in.</summary>
    public TimeSpan CurrentTime
    {
        get => TimeSpan.FromSeconds((double)Interlocked.Read(ref _framesOut) / Rate);
        set { }
    }

    /// <param name="url">A live stream's watch address, or a channel's live page (both checked by <see cref="YouTubeUrl"/>).</param>
    public LiveStreamReader(YouTubeService yt, string url, string ffmpegPath)
    {
        if (!YouTubeUrl.TryParse(url, out var info) || (info.VideoId == null && info.ChannelPath == null))
            throw new ArgumentException("Not a YouTube live stream.", nameof(url));
        _yt = yt;
        _url = info.LiveUrl ?? info.VideoUrl!;
        _channel = info.ChannelPath != null;
        _ffmpeg = ffmpegPath;
        _ = Task.Run(PumpAsync);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (_disposed) return 0;
        int got = 0;
        lock (_lock)
        {
            if (_over && _count == 0) return 0;                                  // given up: the song ends, the playlist goes on
            if (_buffering && (_count >= Rate * Channels * 2 || _over)) _buffering = false;    // two seconds in hand before it plays
            if (!_buffering)
            {
                got = Math.Min(count, _count);
                int first = Math.Min(got, _ring.Length - _readAt);
                Array.Copy(_ring, _readAt, buffer, offset, first);
                if (got > first) Array.Copy(_ring, 0, buffer, offset + first, got - first);
                _readAt = (_readAt + got) % _ring.Length;
                _count -= got;
                if (_count == 0 && !_over) _buffering = true;                   // ran dry: silence until two seconds have come again
            }
        }
        if (got < count) Array.Clear(buffer, offset + got, count - got);
        Interlocked.Add(ref _framesOut, count / Channels);
        return count;
    }

    private void Write(float[] data, int n)
    {
        lock (_lock)
        {
            if (n > _ring.Length) { Array.Copy(data, n - _ring.Length, data, 0, _ring.Length); n = _ring.Length; }
            int over = _count + n - _ring.Length;
            if (over > 0) { _readAt = (_readAt + over) % _ring.Length; _count -= over; }      // full: the oldest goes
            int first = Math.Min(n, _ring.Length - _writeAt);
            Array.Copy(data, 0, _ring, _writeAt, first);
            if (n > first) Array.Copy(data, first, _ring, 0, n - first);
            _writeAt = (_writeAt + n) % _ring.Length;
            _count += n;
        }
        Interlocked.Exchange(ref _lastData, Environment.TickCount64);
    }

    private void Say(string text, bool problem = false)
    {
        try { StatusChanged?.Invoke(_url, text, problem); } catch { /* a listener's problem is not the stream's */ }
    }

    // =================================================================== connecting, and again after a drop

    private async Task PumpAsync()
    {
        var ct = _cts.Token;
        int tries = 0, notLive = 0;
        bool playedOnce = false;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            string why = "";
            try
            {
                string watch = _url;
                if (_channel)
                {
                    var v = await _yt.LiveNowAsync(_url, ct).ConfigureAwait(false);
                    if (v.IsUpcoming) throw new YouTubeException(YouTubeErrorKind.Unavailable, "The live stream has not started yet");
                    if (!v.IsLive) throw new YouTubeException(YouTubeErrorKind.Unavailable, "The channel is not live now");
                    watch = v.WebPageUrl;
                    try { Found?.Invoke(_url, v); } catch { }
                }
                _yt.InvalidateStreamUrl(watch);                                  // (an address of a live stream lasts minutes: always a fresh one)
                var s = await _yt.ResolveStreamUrlAsync(watch, ct).ConfigureAwait(false);
                if (!s.IsLive) throw new YouTubeException(YouTubeErrorKind.Unavailable, _channel ? "The channel is not live now" : "This live broadcast has ended");
                if (!s.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    throw new YouTubeException(YouTubeErrorKind.Other, "YouTube gave an address that can't be used");
                notLive = 0;
                Say(playedOnce ? "The live stream is back" : "Live stream connected");
                playedOnce = true;
                why = await RunFfmpegAsync(s, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (YouTubeException ex) when (ex.Kind == YouTubeErrorKind.Cancelled) { break; }
            catch (YouTubeException ex) when (ex.Kind == YouTubeErrorKind.Unavailable)
            {
                why = ex.Message.TrimEnd('.');
                if (TryUntil.TryGetValue(_url, out var until) && DateTime.Now < until.AddSeconds(-30))
                {
                    Say($"{why} — trying again every 30 seconds until {until:HH:mm}", true);
                    try { await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }
                if (++notLive >= 3)
                {
                    lock (_lock) _over = true;
                    Say($"{why} — the playlist goes on", true);
                    return;
                }
            }
            catch (YouTubeException ex) when (ex.Kind is YouTubeErrorKind.ToolMissing or YouTubeErrorKind.NeedsJsRuntime)
            {
                lock (_lock) _over = true;
                Say(ex.Message.TrimEnd('.') + " — the live stream can't play", true);
                return;
            }
            catch (Exception ex) { why = ex.Message.TrimEnd('.'); }
            if (ct.IsCancellationRequested) break;

            if (DateTime.UtcNow - started > TimeSpan.FromSeconds(30)) tries = 0;      // it played a while: the waits start again from 2 s
            var wait = Waits[Math.Min(tries++, Waits.Length - 1)];
            Say($"The live stream was interrupted{(why.Length > 0 ? $" ({why})" : "")} — reconnecting in {wait.TotalSeconds:0} s…", true);
            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>ffmpeg turns the feed into 44.1 kHz stereo floats; returns (why) when the feed has stopped.</summary>
    private async Task<string> RunFfmpegAsync(YouTubeStream s, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-nostdin" }) psi.ArgumentList.Add(a);
        var headers = new System.Text.StringBuilder();
        foreach (var (k, v) in s.Headers)
        {
            if (k.Length == 0 || k.Any(c => c is '\r' or '\n' or ':') || v.Any(c => c is '\r' or '\n')) continue;     // (never a header that could add another)
            if (k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) { psi.ArgumentList.Add("-user_agent"); psi.ArgumentList.Add(v); }
            else headers.Append(k).Append(": ").Append(v).Append("\r\n");
        }
        if (headers.Length > 0) { psi.ArgumentList.Add("-headers"); psi.ArgumentList.Add(headers.ToString()); }
        // (no -reconnect options: with a live HLS feed they make it stall — BK Audio Player found the same; this class reconnects itself)
        foreach (var a in new[] { "-i", s.Url, "-map", "0:a:0", "-vn", "-sn", "-dn", "-ac", "2", "-ar", Rate.ToString(), "-f", "f32le", "pipe:1" })
            psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start()) return "ffmpeg could not be started";
        }
        catch (Win32Exception ex) { throw new YouTubeException(YouTubeErrorKind.ToolMissing, "ffmpeg could not be started: " + ex.Message); }
        _proc = proc;
        try { proc.StandardInput.Close(); } catch { }
        string lastError = "";
        var errTask = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                    if (line.Trim().Length > 0) lastError = line.Trim();
            }
            catch { }
        });

        Interlocked.Exchange(ref _lastData, Environment.TickCount64);
        using var frozenCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool frozen = false;
        var watch = Task.Run(async () =>              // nothing for 20 seconds: it is stuck — reconnect
        {
            try
            {
                while (!frozenCts.IsCancellationRequested)
                {
                    await Task.Delay(2000, frozenCts.Token).ConfigureAwait(false);
                    if (Environment.TickCount64 - Interlocked.Read(ref _lastData) > Frozen.TotalMilliseconds)
                    {
                        frozen = true;
                        Kill(proc);
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

        var bytes = new byte[Rate * Channels * 4 / 5];          // a fifth of a second at a time
        var floats = new float[bytes.Length / 4];
        int carry = 0;
        try
        {
            var stdout = proc.StandardOutput.BaseStream;
            int n;
            while ((n = await stdout.ReadAsync(bytes.AsMemory(carry, bytes.Length - carry), ct).ConfigureAwait(false)) > 0)
            {
                n += carry;
                int whole = n - n % (4 * Channels);                 // whole frames only; the rest waits for the next read
                Buffer.BlockCopy(bytes, 0, floats, 0, whole);
                Write(floats, whole / 4);
                carry = n - whole;
                if (carry > 0) Buffer.BlockCopy(bytes, whole, bytes, 0, carry);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally
        {
            frozenCts.Cancel();
            Kill(proc);
            _proc = null;
        }
        try { await errTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        if (frozen) return "no sound for 20 seconds";
        return lastError.Contains("403", StringComparison.Ordinal) ? "YouTube refused the sound stream (HTTP 403)"
             : lastError.Length > 0 ? (lastError.Length > 120 ? lastError[..120] + "…" : lastError)
             : "the live feed stopped";
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        if (_proc is { } p) Kill(p);
    }
}
