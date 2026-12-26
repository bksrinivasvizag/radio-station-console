using System.Text.Json;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Where the sound of each song begins and ends (for "Skip silence at the start and the end of songs"). A file is measured once, and again
/// when it has changed; what was found is kept in a small file of its own (silence.json). The songs themselves are never changed.
/// </summary>
public sealed class SilenceStore
{
    private const int Keep = 30000;

    private sealed class Entry
    {
        public long Size { get; set; }
        public long Changed { get; set; }
        public double First { get; set; }
        public double Last { get; set; }
    }

    private readonly string _file;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _one = new(1);                   // (one file at a time)
    private readonly Dictionary<string, Task<SoundSpan?>> _running = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Entry>? _known;
    private bool _saving;

    public SilenceStore(string file) { _file = file; }

    /// <summary>What is known of the file (false: it was not measured yet, or it changed since).</summary>
    public bool TryGet(string path, out SoundSpan span)
    {
        span = default;
        if (Stamp(path) is not { } now) return false;
        lock (_sync)
        {
            if (!Known().TryGetValue(path, out var e) || e.Size != now.Size || e.Changed != now.Changed) return false;
            span = new SoundSpan(e.First, e.Last);
            return true;
        }
    }

    /// <summary>Measures the file, away from the UI thread (null: it can't be measured now).</summary>
    public Task<SoundSpan?> MeasureAsync(string path)
    {
        lock (_sync)
        {
            if (_running.TryGetValue(path, out var task)) return task;
            return _running[path] = Task.Run(async () =>
            {
                await _one.WaitAsync();
                try
                {
                    if (TryGet(path, out var had)) return had;
                    if (Stamp(path) is not { } stamp || SilenceFinder.Measure(path) is not { } span) return (SoundSpan?)null;
                    lock (_sync)
                    {
                        var known = Known();
                        if (known.Count >= Keep) known.Remove(known.Keys.First());
                        known[path] = new Entry { Size = stamp.Size, Changed = stamp.Changed, First = span.First, Last = span.Last };
                    }
                    SaveSoon();
                    return span;
                }
                finally
                {
                    _one.Release();
                    lock (_sync) _running.Remove(path);
                }
            });
        }
    }

    private static (long Size, long Changed)? Stamp(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? (f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds()) : null;
        }
        catch { return null; }
    }

    private Dictionary<string, Entry> Known()
    {
        if (_known != null) return _known;
        try
        {
            var read = File.Exists(_file) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_file)) : null;
            _known = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, e) in read ?? new()) if (e != null) _known[path] = e;
        }
        catch { _known = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase); }       // (damaged: the songs are measured again)
        return _known;
    }

    /// <summary>Written a little later, so that several songs measured one after the other are written once.</summary>
    private void SaveSoon()
    {
        lock (_sync)
        {
            if (_saving) return;
            _saving = true;
        }
        Task.Delay(3000).ContinueWith(_ => Save());
    }

    /// <summary>Writes what is known now.</summary>
    public void Save()
    {
        string text;
        lock (_sync)
        {
            _saving = false;
            if (_known == null) return;
            text = JsonSerializer.Serialize(_known);
            try { SafeFile.Write(_file, text, keepLast: false); }
            catch { /* it stays in memory; the songs are measured again next time */ }
        }
    }
}
