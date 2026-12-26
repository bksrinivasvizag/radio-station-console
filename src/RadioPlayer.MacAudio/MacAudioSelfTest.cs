using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.MacAudio;

/// <summary>
/// A check of the Mac sound backend that needs no speakers and plays nothing: the struct layouts, the sound cards CoreAudio reports,
/// an output AudioQueue made and thrown away without starting, whether FLAC can be written, and a few seconds of a file decoded
/// (and pushed through the engine's own track chain). It never opens an input (that would ask for the microphone permission).
/// Returns a text report; it does not throw.
/// </summary>
public static class MacAudioSelfTest
{
    private const double DecodeSeconds = 5;

    public static string Run(string? audioFile)
    {
        var r = new StringBuilder();
        r.AppendLine("Radio Station Console — macOS sound self-test");
        r.AppendLine($"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture} · .NET {Environment.Version} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        r.AppendLine();

        Section(r, "Struct layouts (64-bit C sizes)", Layouts);

        if (!OperatingSystem.IsMacOS())
        {
            r.AppendLine("Not macOS: the CoreAudio / AudioToolbox parts are skipped (files go to the managed decoders).");
            r.AppendLine();
        }
        else
        {
            Section(r, "Sound cards (CoreAudio)", ListDevices);
            Section(r, "Output AudioQueue on the default card (made, not started)", QueueCheck);
            Section(r, "Recording formats", Formats);
            Section(r, "Recording what a sound card plays (made for every card, not started)", Taps);
        }

        if (!string.IsNullOrWhiteSpace(audioFile)) Section(r, "Decoding " + audioFile, s => Decode(s, audioFile!));
        else r.AppendLine("(No file given: decoding not checked.)");
        return r.ToString();
    }

    private static void Taps(StringBuilder r)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(14, 2)) { r.AppendLine("Needs macOS 14.2 or later."); return; }
        foreach (var (name, uid) in CoreAudioDevices.List(output: true).Select(d => (d.Name, (string?)d.Id)).Prepend(("Everything", null)))
        {
            try
            {
                using var tap = new MacOutputTap(uid);
                r.AppendLine($"{name}: OK, {tap.Words}");
            }
            catch (Exception ex) { r.AppendLine($"{name}: FAILED: {ex.Message}"); }
        }
    }

    /// <summary>
    /// A few seconds of the sound of this process alone (never another program's) through a tap, counted and thrown away. Without the
    /// user's permission it is silent, but as long as it should be.
    /// </summary>
    public static string OwnSound(int seconds)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(14, 2)) return "Needs macOS 14.2 or later.";
        uint me = MacOutputTap.ThisProcess();
        if (me == 0) return "This process plays nothing.";
        long frames = 0;
        float peak = 0;
        string? stopped = null;
        using var tap = new MacOutputTap(null, me);
        tap.Samples += (b, o, n) => { frames += n; for (int i = o; i < o + 2 * n; i++) peak = Math.Max(peak, Math.Abs(b[i])); };
        tap.Stopped += ex => stopped = ex?.Message ?? "no reason";
        var sw = Stopwatch.StartNew();
        tap.Start();
        Thread.Sleep(seconds * 1000);
        double t = sw.Elapsed.TotalSeconds;
        return $"{tap.Words}: {frames} frames in {t:0.00} s ({frames / t / tap.SampleRate:P1} of the time), loudest {peak:0.000000}{(stopped != null ? ", stopped: " + stopped : "")}";
    }

    private static void Section(StringBuilder r, string title, Action<StringBuilder> body)
    {
        r.AppendLine("== " + title);
        var sw = Stopwatch.StartNew();
        try { body(r); }
        catch (Exception ex) { r.AppendLine($"FAILED: {ex.GetType().Name}: {ex.Message}"); }
        r.AppendLine($"({sw.ElapsedMilliseconds} ms)");
        r.AppendLine();
    }

    private static unsafe void Layouts(StringBuilder r)
    {
        void Size(string name, int actual, int expected)
            => r.AppendLine($"{name}: {actual} bytes {(actual == expected ? "OK" : $"WRONG, expected {expected}")}");
        Size("AudioObjectPropertyAddress", sizeof(AudioObjectPropertyAddress), 12);
        Size("AudioStreamBasicDescription", sizeof(AudioStreamBasicDescription), 40);
        Size("AudioBuffer", sizeof(AudioBuffer), 16);
        Size("AudioBufferList (1 buffer)", sizeof(AudioBufferList1), 24);
        Size("AudioQueueBuffer", sizeof(AudioQueueBuffer), 56);
        Size("CFRange", sizeof(CFRange), 16);
        var list = new AudioBufferList1();
        r.AppendLine($"AudioBufferList.mBuffers offset: {(byte*)&list.mBuffers - (byte*)&list} {((byte*)&list.mBuffers - (byte*)&list == 8 ? "OK" : "WRONG, expected 8")}");
        var qb = new AudioQueueBuffer();
        long o1 = (byte*)&qb.mAudioData - (byte*)&qb, o2 = (byte*)&qb.mAudioDataByteSize - (byte*)&qb, o3 = (byte*)&qb.mPacketDescriptionCount - (byte*)&qb;
        r.AppendLine($"AudioQueueBuffer offsets mAudioData {o1}, mAudioDataByteSize {o2}, mPacketDescriptionCount {o3} {(o1 == 8 && o2 == 16 && o3 == 48 ? "OK" : "WRONG, expected 8, 16, 48")}");
    }

    [SupportedOSPlatform("macos")]
    private static void ListDevices(StringBuilder r)
    {
        uint defOut = CoreAudioDevices.DefaultOutput(), defIn = CoreAudioDevices.DefaultInput();
        var all = CoreAudioDevices.All();
        r.AppendLine($"{all.Count} device(s); default output id {defOut}, default input id {defIn}");
        foreach (var d in all)
        {
            var tags = new List<string>();
            if (d.Id == defOut) tags.Add("DEFAULT OUTPUT");
            if (d.Id == defIn) tags.Add("DEFAULT INPUT");
            if (!d.Alive) tags.Add("not alive");
            if (d.Hidden) tags.Add("hidden");
            r.AppendLine($"- [{d.Id}] “{d.Name}”  UID “{d.Uid}”  out {(d.HasOutput ? d.OutputChannels + " ch" : "-")}  in {(d.HasInput ? d.InputChannels + " ch" : "-")}  "
                         + $"{d.SampleRate.ToString("0.#", CultureInfo.InvariantCulture)} Hz{(tags.Count > 0 ? "  (" + string.Join(", ", tags) + ")" : "")}");
        }

        var backend = new MacAudioBackend();
        r.AppendLine($"Output list the player shows: “{backend.DefaultDeviceName}” ({backend.DefaultOutputDevice() ?? "none"}), "
                     + string.Join(", ", backend.GetOutputDevices().Select(d => $"“{d.Name}”")));
        var rec = new MacRecordingBackend();
        r.AppendLine($"Input list the Recorder shows: “{rec.DefaultInputName}” ({rec.DefaultInputDevice() ?? "none"}), "
                     + string.Join(", ", rec.GetInputDevices().Select(d => $"“{d.Name}”")));
        foreach (var d in backend.GetOutputDevices())
        {
            uint again = CoreAudioDevices.FindUsable(d.Id, K.kAudioObjectPropertyScopeOutput);
            r.AppendLine($"  found again by UID: “{d.Name}” -> {(again != 0 ? "id " + again : "NOT FOUND")}");
        }
    }

    [SupportedOSPlatform("macos")]
    private static unsafe void QueueCheck(StringBuilder r)
    {
        uint def = CoreAudioDevices.DefaultOutput();
        if (def == K.kAudioObjectUnknown) { r.AppendLine("No default output card: skipped."); return; }
        string? uid = CoreAudioDevices.Uid(def);
        var format = AudioFormats.Float32(PlayerEngine.SampleRate, 2);
        IntPtr q = IntPtr.Zero, cf = IntPtr.Zero;
        try
        {
            Native.Check(Native.AudioQueueNewOutput(&format, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&NoBuffer, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, &q),
                "AudioQueueNewOutput");
            r.AppendLine("AudioQueueNewOutput: OK (44100 Hz, 2 ch, float32)");
            if (uid != null)
            {
                cf = Native.CFStringFrom(uid);
                Native.Check(Native.AudioQueueSetProperty(q, K.kAudioQueueProperty_CurrentDevice, &cf, (uint)IntPtr.Size), "AudioQueueSetProperty(CurrentDevice)");
                IntPtr back = IntPtr.Zero;
                uint size = (uint)IntPtr.Size;
                int st = Native.AudioQueueGetProperty(q, K.kAudioQueueProperty_CurrentDevice, &back, &size);
                // (not released: whether the queue hands over a reference is not documented; one leaked string is harmless, a double release is not)
                string got = st == 0 && back != IntPtr.Zero ? Native.StringFrom(back) : $"(error {CoreAudioException.Describe(st)})";
                r.AppendLine($"CurrentDevice set to “{uid}”, read back “{got}” {(got == uid ? "OK" : "DIFFERENT")}");
            }
            const uint bytes = 2646 * 8;
            IntPtr b;
            Native.Check(Native.AudioQueueAllocateBuffer(q, bytes, &b), "AudioQueueAllocateBuffer");
            var qb = (AudioQueueBuffer*)b;
            r.AppendLine($"Buffer: capacity {qb->mAudioDataBytesCapacity} (asked {bytes}), data {(qb->mAudioData != IntPtr.Zero ? "allocated" : "NULL")}, "
                         + $"size {qb->mAudioDataByteSize} {(qb->mAudioDataBytesCapacity == bytes && qb->mAudioData != IntPtr.Zero ? "OK" : "LAYOUT SUSPECT")}");
            uint running = 99, rs = sizeof(uint);
            int rst = Native.AudioQueueGetProperty(q, K.kAudioQueueProperty_IsRunning, &running, &rs);
            r.AppendLine($"IsRunning before start: {(rst == 0 ? running.ToString(CultureInfo.InvariantCulture) : CoreAudioException.Describe(rst))} (expected 0)");
        }
        finally
        {
            if (q != IntPtr.Zero) r.AppendLine($"AudioQueueDispose: {CoreAudioException.Describe(Native.AudioQueueDispose(q, 1))}");
            if (cf != IntPtr.Zero) Native.CFRelease(cf);
        }
    }

    [UnmanagedCallersOnly]
    private static void NoBuffer(IntPtr user, IntPtr queue, IntPtr buffer) { }

    [SupportedOSPlatform("macos")]
    private static void Formats(StringBuilder r)
    {
        var rec = new MacRecordingBackend();
        foreach (var f in new[] { "wav", "flac", "mp3" })
            r.AppendLine($"{f}: {(rec.CanEncode(f) ? "can be written" : "can't be written")}");
    }

    private static void Decode(StringBuilder r, string path)
    {
        var backend = new MacAudioBackend();
        var sw = Stopwatch.StartNew();
        using (var reader = backend.OpenFile(path))
        {
            r.AppendLine($"Opened in {sw.ElapsedMilliseconds} ms by {DecoderOf(reader)}");
            var f = reader.WaveFormat;
            r.AppendLine($"Gives: {f.Encoding} {f.SampleRate} Hz, {f.Channels} channel(s); length {reader.TotalTime:hh\\:mm\\:ss\\.fff}");

            sw.Restart();
            var (frames, peak, rms, bad) = ReadFor(reader, DecodeSeconds);
            r.AppendLine($"First {DecodeSeconds:0} s: {frames} frames ({frames / (double)f.SampleRate:0.000} s) in {sw.ElapsedMilliseconds} ms; "
                         + $"peak {peak:0.0000}, RMS {rms:0.0000}{(bad > 0 ? $", {bad} NaN/infinite samples!" : "")}; position now {reader.CurrentTime:mm\\:ss\\.fff}");

            if (reader.TotalTime > TimeSpan.FromSeconds(2))
            {
                var to = TimeSpan.FromSeconds(Math.Min(reader.TotalTime.TotalSeconds / 2, 60));
                sw.Restart();
                reader.CurrentTime = to;
                var (f2, p2, _, b2) = ReadFor(reader, 1);
                r.AppendLine($"Seek to {to:mm\\:ss\\.fff}: {sw.ElapsedMilliseconds} ms, then {f2} frames, peak {p2:0.0000}{(b2 > 0 ? ", NaN!" : "")}; position now {reader.CurrentTime:mm\\:ss\\.fff}");
                reader.CurrentTime = reader.TotalTime;
                var tail = new float[4096 * Math.Max(1, f.Channels)];
                r.AppendLine($"Seek to the end, then Read gives {reader.Read(tail, 0, tail.Length)} samples (expected 0)");
            }
            if (OperatingSystem.IsMacOS() && reader is MacAudioFileReader m && m.LastReadError != 0) r.AppendLine($"ExtAudioFileRead error on the way: {CoreAudioException.Describe(m.LastReadError)}");
        }

        // the engine's own chain (stereo at 44.1 kHz, resampler) on the same decoder
        sw.Restart();
        using var voice = new TrackVoice(path, PlayerEngine.SampleRate, backend.OpenFile(path));
        var buf = new float[PlayerEngine.SampleRate * 2];
        int n = voice.Read(buf, 0, buf.Length);
        float vp = 0;
        for (int i = 0; i < n; i++) vp = Math.Max(vp, Math.Abs(buf[i]));
        r.AppendLine($"Through TrackVoice (44100 Hz stereo): {n / 2} frames of 44100 in {sw.ElapsedMilliseconds} ms, peak {vp:0.0000}, length {voice.Length:hh\\:mm\\:ss\\.fff}");
    }

    private static string DecoderOf(IAudioFileReader reader)
        => OperatingSystem.IsMacOS() && reader is MacAudioFileReader m ? $"AudioToolbox ExtAudioFile (file: {m.FileFormat})" : $"the managed decoders ({reader.GetType().Name})";

    private static (long Frames, float Peak, double Rms, int Bad) ReadFor(IAudioFileReader reader, double seconds)
    {
        int ch = Math.Max(1, reader.WaveFormat.Channels);
        var buf = new float[reader.WaveFormat.SampleRate / 10 * ch];
        long want = (long)(seconds * reader.WaveFormat.SampleRate), frames = 0;
        float peak = 0;
        double sum = 0;
        int bad = 0;
        while (frames < want)
        {
            int ask = (int)Math.Min(buf.Length, (want - frames) * ch);
            int n = reader.Read(buf, 0, ask);
            if (n <= 0) break;
            for (int i = 0; i < n; i++)
            {
                float v = buf[i];
                if (!float.IsFinite(v)) { bad++; continue; }
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                sum += v * (double)v;
            }
            frames += n / ch;
            if (n < ask) break;
        }
        double rms = frames > 0 ? Math.Sqrt(sum / (frames * ch)) : 0;
        return (frames, peak, rms, bad);
    }
}
