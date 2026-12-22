using NAudio.CoreAudioApi;
using NAudio.Wave;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.WindowsAudio;

/// <summary>
/// The Windows sound backend: WASAPI shared mode for output (with WaveOut as a fallback for cards that refuse shared-mode conversion),
/// Media Foundation (through NAudio's AudioFileReader) for MP3, AAC / M4A, FLAC, WMA, WAV, and NVorbis for OGG.
/// </summary>
public sealed class WindowsAudioBackend : IAudioBackend
{
    public string Name => "Windows WASAPI";
    public string DefaultDeviceName => "Windows default output";

    public IReadOnlyList<AudioDevice> GetOutputDevices()
    {
        using var en = new MMDeviceEnumerator();
        var list = new List<AudioDevice>();
        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            list.Add(new AudioDevice(d.ID, d.FriendlyName));
            d.Dispose();
        }
        return list;
    }

    public IAudioOutput OpenOutput(ISampleProvider source, string? deviceId, bool allowDefaultFallback)
    {
        using var en = new MMDeviceEnumerator();
        var dev = Resolve(en, deviceId, allowDefaultFallback)   // not disposed here: the output keeps using it
                  ?? throw new AudioDeviceUnavailableException();

        IWavePlayer player;
        try
        {
            player = new WasapiOut(dev, AudioClientShareMode.Shared, true, 100);
            player.Init(source.ToWaveProvider());
        }
        catch when (allowDefaultFallback)
        {
            // Fallback for devices that refuse shared-mode auto-conversion (it plays on the default card, so never for the pre-listen card).
            player = new WaveOutEvent { DesiredLatency = 150 };
            player.Init(source.ToWaveProvider16());
        }
        player.Play();
        return new WavePlayerOutput(player);
    }

    public IAudioFileReader OpenFile(string path)
    {
        if (Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
            return ManagedAudioFiles.Open(path);

        var reader = new AudioFileReader(path);
        return WaveStreamSampleSource.Of(reader);
    }

    /// <summary>
    /// The sound card with this id. When it is not found: the Windows default card if <paramref name="allowDefault"/>, otherwise null,
    /// so that a card the user picked on purpose (the pre-listen card) never silently becomes another one.
    /// </summary>
    private static MMDevice? Resolve(MMDeviceEnumerator en, string? deviceId, bool allowDefault)
    {
        if (!string.IsNullOrEmpty(deviceId))
        {
            try
            {
                var d = en.GetDevice(deviceId);
                if (d.State == DeviceState.Active) return d;
                d.Dispose();
            }
            catch { /* unplugged or renamed */ }
            if (!allowDefault) return null;
        }
        try { return en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch { return null; }
    }

    private sealed class WavePlayerOutput : ILosableOutput
    {
        private IWavePlayer? _player;
        private int _lost;

        public WavePlayerOutput(IWavePlayer player)
        {
            _player = player;
            player.PlaybackStopped += (_, _) => OnStopped();
            if (player.PlaybackState == PlaybackState.Stopped) OnStopped();      // (it stopped before the line above)
        }

        public bool IsLost => Volatile.Read(ref _lost) != 0;
        public event Action? Lost;

        /// <summary>The source never ends, so a player that stops without being disposed has lost its card.</summary>
        private void OnStopped()
        {
            if (Volatile.Read(ref _player) == null || Interlocked.Exchange(ref _lost, 1) != 0) return;
            // (not on this thread: it can be the player's own, which Dispose waits for)
            ThreadPool.QueueUserWorkItem(_ => { try { Lost?.Invoke(); } catch { /* the listener's problem */ } });
        }

        public void Dispose()
        {
            var p = Interlocked.Exchange(ref _player, null);
            if (p == null) return;
            try { p.Stop(); } catch { /* ignore */ }
            p.Dispose();
        }
    }
}
