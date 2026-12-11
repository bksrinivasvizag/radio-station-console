namespace RadioPlayer.Core.Audio;

/// <summary>
/// The pre-listen ("cue") player: a second, independent engine on its own sound card, for auditioning a track in headphones
/// while the main output stays on air. If the cue card is missing it stays silent and says so; it never falls back to the main card.
/// </summary>
public sealed class CuePlayer : IDisposable
{
    private readonly PlayerEngine _engine = new() { CrossfadeSeconds = 0, DuckForCarts = false };

    public string? DeviceId { get; private set; }
    public bool OutputOn { get; private set; }
    /// <summary>Why the cue card could not be started, or null.</summary>
    public string? Error { get; private set; }
    public string? CurrentPath { get; private set; }

    public bool IsPlaying => _engine.IsPlaying;
    public bool IsPaused => _engine.IsPaused;
    public bool HasTrack => _engine.HasTrack;
    public TimeSpan Position => _engine.Current?.Position ?? TimeSpan.Zero;
    public TimeSpan Length => _engine.Current?.Length ?? TimeSpan.Zero;

    public float Volume { get => _engine.MasterVolume; set => _engine.MasterVolume = value; }

    /// <summary>Pre-listen speed (pitch stays the same); its own, the main player has another.</summary>
    public double Speed { get => _engine.Speed; set => _engine.Speed = value; }

    /// <summary>Raised on an audio thread when the auditioned track has played to its end.</summary>
    public event Action? Finished;

    public CuePlayer()
    {
        _engine.PlaybackIdle += () => { CurrentPath = null; Finished?.Invoke(); };
    }

    /// <summary>Opens the cue card. Returns false (and sets <see cref="Error"/>) when it is missing; there is no fallback to another card.</summary>
    public bool Start(string? deviceId)
    {
        Stop();
        DeviceId = deviceId;
        Error = null;
        try
        {
            _engine.StartOutput(deviceId, allowDefaultFallback: false);
            OutputOn = true;
            return true;
        }
        catch (Exception ex)
        {
            OutputOn = false;
            Error = ex.Message;
            return false;
        }
    }

    public void CloseOutput()
    {
        Stop();
        _engine.StopOutput();
        OutputOn = false;
    }

    /// <summary>Plays a file from <paramref name="from"/> (the start by default) on the cue card.</summary>
    public bool Play(string path, TimeSpan? from = null)
    {
        if (!OutputOn && !Start(DeviceId)) return false;
        try
        {
            var voice = _engine.OpenVoice(path);
            _engine.Play(voice);
            if (from is { } f && f > TimeSpan.Zero) _engine.Seek(f);
            CurrentPath = path;
            return true;
        }
        catch (Exception ex)
        {
            Error = "Could not play that file: " + ex.Message;
            return false;
        }
    }

    public void Pause() => _engine.Pause();
    public void Resume() => _engine.Resume();
    public void Seek(TimeSpan position) => _engine.Seek(position);

    public void Stop()
    {
        CurrentPath = null;
        _engine.Stop(0.15);
    }

    public void Dispose()
    {
        _engine.Dispose();
    }
}
