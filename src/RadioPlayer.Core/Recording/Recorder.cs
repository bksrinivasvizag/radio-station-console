using System.Collections.Concurrent;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Recording;

/// <summary>A finished recording file (or why it could not be finished).</summary>
public sealed record RecordingResult(
    bool Ok, string File, long Size, double Seconds, string Format, int Markers,
    /// <summary>"file": the markers are inside the file; "list": in the .csv beside it; "": no markers.</summary>
    string MarkersIn, string MarkerList, string? Error, int Part, bool Last)
{
    public static RecordingResult Fail(string error, string file = "") => new(false, file, 0, 0, "", 0, "", "", error, 0, true);

    /// <summary>"3 markers" — and where they are when the file itself can't hold them.</summary>
    public string MarkerWords => Markers == 0 ? "" : $"{Markers} marker{(Markers == 1 ? "" : "s")}{(MarkersIn == "list" ? " in a list beside it" : "")}";
}

public sealed record MarkResult(bool Ok, RecordingMarker? Marker, int Count, bool Same, string? Error);

/// <summary>
/// The Recorder (as in BK Audio Player): a part of its own that has nothing to do with playing. Sound from a microphone, a line
/// input or a mixer — or what the player itself plays — is written to a file (MP3, WAV or FLAC) as it comes in, so a long recording
/// never sits in memory. The input can be opened before recording, so its level shows first (<see cref="Listen"/>).
///
/// Threads: the input calls in on its own thread; a writer thread of this class writes the file. Events may come on either: the UI
/// must marshal them.
/// </summary>
public sealed class Recorder : IDisposable
{
    private sealed class Job
    {
        public required string File;
        public required string Format;
        public required int Rate;              // of the file
        public required int Channels;
        public required IRecordingEncoder Encoder;
        public required bool MarkList;
        public required int Part;
        public long Frames;                    // written so far (at Rate)
        public long Bytes;
        public readonly List<RecordingMarker> Marks = new();
        public Task Listed = Task.CompletedTask;
        public bool Failed;
        public string? Error;
    }

    private readonly record struct Chunk(Job Job, byte[]? Data, int Count, bool Finish, TaskCompletionSource<RecordingResult>? Done, bool Last);

    private readonly object _sync = new();
    private readonly Func<PlayerEngine?> _player;
    private IAudioCapture? _capture;
    private string _source = "";
    private int _inRate = 48000;
    private Job? _job;
    private BlockingCollection<Chunk>? _queue;
    private LinearResampler? _resampler;
    private bool _on, _paused;
    private long _inFrames;                     // recorded so far (pauses left out), at the input's rate
    private volatile float _gain = 1f;
    private float _peakL, _peakR;
    private long _peakAt, _soundAt;
    private string _baseName = "";

    public Recorder(Func<PlayerEngine?> player) => _player = player;

    // ------------------------------------------------------------------ what it is doing

    public bool IsListening { get { lock (_sync) return _capture != null; } }
    public bool IsRecording { get { lock (_sync) return _on; } }
    public bool IsPaused { get { lock (_sync) return _on && _paused; } }
    /// <summary>The source that is open: "" (default input), <see cref="RecordingOptions.PlayerSource"/> or an input's id.</summary>
    public string Source { get { lock (_sync) return _source; } }
    public string? File { get { lock (_sync) return _job?.File; } }
    public string Format { get { lock (_sync) return _job?.Format ?? ""; } }
    /// <summary>How long it has recorded (pauses left out), over all its files.</summary>
    public double Seconds { get { lock (_sync) return _inFrames / (double)_inRate; } }
    /// <summary>How long the file being written is.</summary>
    public double FileSeconds { get { lock (_sync) return _job == null ? 0 : _job.Frames / (double)_job.Rate; } }
    /// <summary>1 for the first file; 2, 3 … after "a new file every …".</summary>
    public int Part { get { lock (_sync) return _job?.Part ?? 0; } }
    public DateTime StartedAt { get; private set; }
    public int MarkerCount { get { lock (_sync) return _job?.Marks.Count ?? 0; } }
    public RecordingMarker? LastMarker { get { lock (_sync) return _job is { Marks.Count: > 0 } j ? j.Marks[^1] : null; } }
    /// <summary>When the sound coming in was last louder than a whisper (for the silence warning).</summary>
    public DateTime LastSoundAt => new(Interlocked.Read(ref _soundAt));

    /// <summary>The recording volume: 0 to 2 (1 = the sound as it comes in). It counts at once, also while recording.</summary>
    public float Gain { get => _gain; set => _gain = Math.Clamp(value, 0f, 2f); }

    /// <summary>Start, stop, pause, marker, a new file: the window and the top bar show it again.</summary>
    public event Action? Changed;
    /// <summary>A file was finished: after Stop, after "a new file every …", or after it stopped by itself.</summary>
    public event Action<RecordingResult>? Saved;
    /// <summary>
    /// The recording stopped without Stop being pressed: the file could not be written any more (disk full, the drive went away) or
    /// the input went away. What was recorded is saved; the result says where (or why not).
    /// </summary>
    public event Action<RecordingResult, string>? EndedByItself;

    /// <summary>The loudest sound since the last call (0–1 each side), and whether anything came in lately (else 0, 0).</summary>
    public (float Left, float Right) TakePeaks()
    {
        lock (_sync)
        {
            bool live = _capture != null && DateTime.UtcNow.Ticks - _peakAt < TimeSpan.TicksPerMillisecond * 400;
            var p = live ? (_peakL, _peakR) : (0f, 0f);
            _peakL = _peakR = 0;
            return p;
        }
    }

    // ------------------------------------------------------------------ the input

    /// <summary>Opens the source, so its level shows; nothing is written until <see cref="Start"/>. Throws with a reason the user can act on.</summary>
    public void Listen(string source)
    {
        lock (_sync) if (_on) return;
        Close();
        IAudioCapture cap;
        if (source == RecordingOptions.PlayerSource)
            cap = new PlayerTapCapture(_player() ?? throw new AudioDeviceUnavailableException("The player is not ready yet."));
        else if (RecordingOptions.IsOutput(source))
            cap = RecordingBackend.Current.OpenOutput(source.Length > RecordingOptions.OutputPrefix.Length ? source[RecordingOptions.OutputPrefix.Length..] : null);
        else
            cap = RecordingBackend.Current.OpenInput(string.IsNullOrEmpty(source) ? null : source);
        cap.Samples += OnSamples;
        cap.Stopped += ex => OnInputStopped(cap, ex);
        try { cap.Start(); }
        catch { cap.Dispose(); throw; }
        lock (_sync)
        {
            _capture = cap;
            _source = source;
            _inRate = cap.SampleRate;
            _soundAt = DateTime.Now.Ticks;
        }
        Changed?.Invoke();
    }

    /// <summary>Lets the source go (its meters stop). Not while recording.</summary>
    public void Close()
    {
        IAudioCapture? cap;
        lock (_sync)
        {
            if (_on) return;
            cap = _capture;
            _capture = null;
            _source = "";
            _peakL = _peakR = 0;
        }
        if (cap == null) return;
        try { cap.Dispose(); } catch { /* already gone */ }
        Changed?.Invoke();
    }

    private void OnInputStopped(IAudioCapture cap, Exception? ex)
    {
        bool was, card;
        lock (_sync)
        {
            if (_capture != cap) return;
            was = _on;
            card = RecordingOptions.IsOutput(_source);
        }
        string why = (card ? "The sound card went away" : "The sound input went away") + (ex != null && !string.IsNullOrWhiteSpace(ex.Message) ? $" ({ex.Message.Trim()})" : "");
        if (!was) { Close(); return; }
        _ = Task.Run(async () =>
        {
            var r = await StopAsync().ConfigureAwait(false);
            Close();
            EndedByItself?.Invoke(r, why);
        });
    }

    // ------------------------------------------------------------------ recording

    /// <summary>
    /// Starts a recording into <paramref name="options"/>' folder as "<paramref name="baseName"/>.mp3" (or the next free name).
    /// Returns null when it runs, otherwise why it could not start.
    /// </summary>
    public string? Start(string baseName, RecordingOptions options)
    {
        lock (_sync) if (_on) return "A recording is already running";
        try
        {
            bool open;
            lock (_sync) open = _capture != null && _source == options.Source;
            if (!open) Listen(options.Source);
        }
        catch (Exception ex) { return ex.Message; }

        string dir = FolderOf(options);
        var made = Task.Run(() => Directory.CreateDirectory(dir));
        try
        {
            if (!made.Wait(TimeSpan.FromSeconds(10))) return $"Can’t use the folder “{dir}” (the folder does not answer — is the drive connected?)";
        }
        catch (AggregateException ex) { return $"Can’t use the folder “{dir}” ({ex.InnerException?.Message})"; }

        int inRate;
        lock (_sync) inRate = _inRate;
        var (job, error) = MakeJob(baseName, options, inRate, part: 1);
        if (job == null) return error;

        var queue = new BlockingCollection<Chunk>(new ConcurrentQueue<Chunk>());
        var writer = new Thread(() => WriterLoop(queue)) { IsBackground = true, Name = "Recorder writer", Priority = ThreadPriority.AboveNormal };
        lock (_sync)
        {
            _job = job;
            _queue = queue;
            _resampler = job.Rate != inRate ? new LinearResampler(inRate, job.Rate) : null;
            _on = true;
            _paused = false;
            _inFrames = 0;
            _baseName = baseName;
            StartedAt = DateTime.Now;
            _soundAt = DateTime.Now.Ticks;
        }
        writer.Start();
        Changed?.Invoke();
        return null;
    }

    /// <summary>The folder the recordings go to: the one chosen, or Music › Radio Station Console recordings.</summary>
    public static string FolderOf(RecordingOptions o)
        => !string.IsNullOrWhiteSpace(o.Folder) ? o.Folder
         : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) is { Length: > 0 } m ? m : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Radio Station Console recordings");

    private static (Job? Job, string? Error) MakeJob(string baseName, RecordingOptions o, int inRate, int part)
    {
        string format = RecordingOptions.Formats.Contains(o.Format) ? o.Format : "mp3";
        // a format this computer cannot write falls back to FLAC, else WAV
        if (format != "wav" && !RecordingBackend.Current.CanEncode(format))
            format = RecordingBackend.Current.CanEncode("flac") ? "flac" : "wav";
        // MP3 can only be written at 32, 44.1 or 48 kHz: an input at another rate is converted to 48 kHz
        int rate = format == "mp3" && inRate is not (32000 or 44100 or 48000) ? 48000 : inRate;
        int channels = o.Mono ? 1 : 2;
        string dir = FolderOf(o), file = "";
        try
        {
            file = RecordingNames.FreeFile(dir, RecordingNames.CleanPart(baseName) is { Length: > 0 } b ? b : RecordingNames.FileName("", DateTime.Now), format);
            var enc = format == "wav"
                ? new WavRecordingWriter(file, rate, channels)
                : RecordingBackend.Current.CreateEncoder(format, file, rate, channels, o.Kbps);
            return (new Job { File = file, Format = format, Rate = rate, Channels = channels, Encoder = enc, MarkList = o.MarkList, Part = part }, null);
        }
        catch (Exception ex)
        {
            try { if (file.Length > 0 && System.IO.File.Exists(file) && new FileInfo(file).Length == 0) System.IO.File.Delete(file); } catch { /* leave it */ }
            return (null, $"The recording could not start ({ex.Message.Trim()})");
        }
    }

    public void Pause(bool on)
    {
        lock (_sync)
        {
            if (!_on || _paused == on) return;
            _paused = on;
        }
        Changed?.Invoke();
    }

    /// <summary>A marker at this moment of the recording: "Marker 01", "Marker 02" … (or the name given). Two clicks close together are one marker.</summary>
    public MarkResult Mark(string? name = null)
    {
        RecordingMarker m;
        int count;
        lock (_sync)
        {
            if (!_on || _job == null) return new MarkResult(false, null, 0, false, "Nothing is being recorded");
            var j = _job;
            long frame = j.Frames;
            if (j.Marks.Count > 0 && frame - j.Marks[^1].Frame < j.Rate * 0.4)
                return new MarkResult(true, j.Marks[^1], j.Marks.Count, true, null);
            if (j.Marks.Count >= 999) return new MarkResult(false, null, j.Marks.Count, false, "This recording has 999 markers: no more fit");
            int n = j.Marks.Count + 1;
            string clean = RecordingMarkers.CleanName(name);
            m = new RecordingMarker(n, clean.Length > 0 ? clean : RecordingMarkers.MarkerName(n), frame, frame / (double)j.Rate);
            j.Marks.Add(m);
            count = n;
            // noted in the list beside the recording at once (a crash loses no marker); put into the file when it is finished
            var all = j.Marks.ToList();
            j.Listed = j.Listed.ContinueWith(_ => { try { RecordingMarkers.WriteList(j.File, all, j.Rate); } catch { /* the file is the main thing */ } }, TaskScheduler.Default);
        }
        Changed?.Invoke();
        return new MarkResult(true, m, count, false, null);
    }

    /// <summary>
    /// "A new file every …": the file so far is finished (and saved with its markers) and the recording goes on, without a gap, in a
    /// new file named with the time now. Returns why it could not, or null.
    /// </summary>
    public string? NewFile(string baseName, RecordingOptions options)
    {
        int inRate, part;
        lock (_sync)
        {
            if (!_on || _job == null) return "Nothing is being recorded";
            inRate = _inRate;
            part = _job.Part + 1;
        }
        var (job, error) = MakeJob(baseName, options, inRate, part);
        if (job == null) return error;
        lock (_sync)
        {
            if (!_on || _job == null || _queue == null) { try { job.Encoder.Dispose(); System.IO.File.Delete(job.File); } catch { } return "Nothing is being recorded"; }
            var old = _job;
            try { _queue.Add(new Chunk(old, null, 0, true, null, false)); }
            catch (InvalidOperationException) { /* it is stopping */ }
            _job = job;
            _resampler = job.Rate != inRate ? new LinearResampler(inRate, job.Rate) : null;
            _baseName = baseName;
        }
        Changed?.Invoke();
        return null;
    }

    /// <summary>The file is finished and closed (the markers put into it). The input stays open (its meters go on) until <see cref="Close"/>.</summary>
    public Task<RecordingResult> StopAsync()
    {
        var done = new TaskCompletionSource<RecordingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            if (!_on || _job == null || _queue == null) return Task.FromResult(RecordingResult.Fail("Nothing is being recorded"));
            _on = false;
            _paused = false;
            try
            {
                _queue.Add(new Chunk(_job, null, 0, true, done, true));
                _queue.CompleteAdding();
            }
            catch (InvalidOperationException) { done.TrySetResult(RecordingResult.Fail("The recording had already stopped", _job.File)); }
            _job = null;
            _queue = null;
            _resampler = null;
        }
        Changed?.Invoke();
        return WithTimeout(done.Task);
    }

    private static async Task<RecordingResult> WithTimeout(Task<RecordingResult> t)
    {
        var first = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(60))).ConfigureAwait(false);
        return first == t ? await t.ConfigureAwait(false) : RecordingResult.Fail("Finishing the file took too long — it may be incomplete");
    }

    // ------------------------------------------------------------------ the sound coming in (the input's thread)

    private void OnSamples(float[] buffer, int offset, int frames)
    {
        if (frames <= 0) return;
        float g = _gain, pl = 0, pr = 0;
        var gained = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float l = buffer[offset + 2 * i] * g, r = buffer[offset + 2 * i + 1] * g;
            gained[2 * i] = l;
            gained[2 * i + 1] = r;
            float al = Math.Abs(l), ar = Math.Abs(r);
            if (al > pl) pl = al;
            if (ar > pr) pr = ar;
        }
        long now = DateTime.UtcNow.Ticks;
        if (pl > 0.003f || pr > 0.003f) Interlocked.Exchange(ref _soundAt, DateTime.Now.Ticks);      // (about −50 dB: louder than a whisper)

        lock (_sync)
        {
            if (pl > _peakL) _peakL = pl;
            if (pr > _peakR) _peakR = pr;
            _peakAt = now;
            if (!_on || _paused || _job == null || _queue == null) return;

            var job = _job;
            float[] src = gained;
            int outFrames = frames;
            if (_resampler != null) (src, outFrames) = _resampler.Process(gained, frames);
            if (outFrames <= 0) return;

            var bytes = new byte[outFrames * job.Channels * 2];
            int k = 0;
            for (int i = 0; i < outFrames; i++)
            {
                if (job.Channels == 1) Put(bytes, ref k, (src[2 * i] + src[2 * i + 1]) * 0.5f);
                else { Put(bytes, ref k, src[2 * i]); Put(bytes, ref k, src[2 * i + 1]); }
            }
            try { _queue.Add(new Chunk(job, bytes, bytes.Length, false, null, false)); }
            catch (InvalidOperationException) { return; }
            job.Frames += outFrames;
            _inFrames += frames;
        }
    }

    private static void Put(byte[] b, ref int k, float v)
    {
        int s = v >= 1f ? short.MaxValue : v <= -1f ? short.MinValue : (int)MathF.Round(v * 32767f);
        b[k++] = (byte)s;
        b[k++] = (byte)(s >> 8);
    }

    // ------------------------------------------------------------------ the writer thread

    private void WriterLoop(BlockingCollection<Chunk> queue)
    {
        foreach (var c in queue.GetConsumingEnumerable())
        {
            if (c.Finish)
            {
                var r = FinishJob(c.Job, c.Last);
                c.Done?.TrySetResult(r);
                try { Saved?.Invoke(r); } catch { /* the UI's problem */ }
                continue;
            }
            if (c.Job.Failed || c.Data == null) continue;
            try
            {
                c.Job.Encoder.Write(c.Data, c.Count);
                c.Job.Bytes += c.Count;
            }
            catch (Exception ex)
            {
                c.Job.Failed = true;
                c.Job.Error = ex.Message.Trim();
                WriteFailed(c.Job, queue);
            }
        }
    }

    /// <summary>The file can't be written any more: the recording ends, and what was written is kept.</summary>
    private void WriteFailed(Job job, BlockingCollection<Chunk> queue)
    {
        lock (_sync)
        {
            if (_job != job || !_on) return;
            _on = false;
            _paused = false;
            _job = null;
            _queue = null;
            _resampler = null;
            try { queue.CompleteAdding(); } catch { /* already */ }
        }
        var r = FinishJob(job, true);
        try { Saved?.Invoke(r); } catch { }
        Changed?.Invoke();
        EndedByItself?.Invoke(r, $"The file could not be written ({job.Error})");
    }

    private static RecordingResult FinishJob(Job j, bool last)
    {
        try { j.Encoder.Finish(); }
        catch (Exception ex) { j.Error ??= ex.Message.Trim(); }
        try { j.Encoder.Dispose(); } catch { /* closed */ }
        long size = 0;
        try { size = new FileInfo(j.File).Length; } catch { /* gone */ }
        double secs = j.Frames / (double)j.Rate;
        if (size == 0)
            return new RecordingResult(false, j.File, 0, secs, j.Format, 0, "", "", j.Error ?? "Nothing was written", j.Part, last);

        string markersIn = "", list = "";
        if (j.Marks.Count > 0)
        {
            try { j.Listed.Wait(TimeSpan.FromSeconds(10)); } catch { }
            bool inFile = RecordingMarkers.Embed(j.File, j.Format, j.Marks, j.Rate);
            markersIn = inFile ? "file" : "list";
            if (inFile)
            {
                try { size = new FileInfo(j.File).Length; } catch { }
                if (!j.MarkList) { try { System.IO.File.Delete(RecordingMarkers.ListFile(j.File)); } catch { } }
            }
            else { try { RecordingMarkers.WriteList(j.File, j.Marks, j.Rate); } catch { } }
            if (markersIn == "list" || j.MarkList) list = RecordingMarkers.ListFile(j.File);
        }
        return new RecordingResult(true, j.File, size, secs, j.Format, j.Marks.Count, markersIn, list, j.Failed ? j.Error : null, j.Part, last);
    }

    /// <summary>The app is closing: what was recorded is saved (waits for the file to be finished).</summary>
    public void Dispose()
    {
        if (IsRecording)
        {
            try { StopAsync().Wait(TimeSpan.FromSeconds(30)); } catch { /* closing anyway */ }
        }
        Close();
    }

    /// <summary>Plain rate conversion for an input that MP3 can't take as it is (for example 96 kHz to 48 kHz).</summary>
    private sealed class LinearResampler
    {
        private readonly double _step;
        private double _pos = 1;               // the next output's place, in input frames; 0 is the last frame of the block before
        private float _lastL, _lastR;

        public LinearResampler(int inRate, int outRate) => _step = inRate / (double)outRate;

        public (float[] Out, int Frames) Process(float[] stereo, int frames)
        {
            var output = new float[(int)(frames / _step) * 2 + 8];
            int n = 0;
            while (true)
            {
                int i = (int)Math.Floor(_pos);
                if (i >= frames) break;
                double f = _pos - i;
                float al = i == 0 ? _lastL : stereo[2 * (i - 1)], ar = i == 0 ? _lastR : stereo[2 * (i - 1) + 1];
                float bl = stereo[2 * i], br = stereo[2 * i + 1];
                if (2 * n + 1 >= output.Length) Array.Resize(ref output, output.Length * 2);
                output[2 * n] = (float)(al + (bl - al) * f);
                output[2 * n + 1] = (float)(ar + (br - ar) * f);
                n++;
                _pos += _step;
            }
            _pos -= frames;
            _lastL = stereo[2 * (frames - 1)];
            _lastR = stereo[2 * (frames - 1) + 1];
            return (output, n);
        }
    }
}
