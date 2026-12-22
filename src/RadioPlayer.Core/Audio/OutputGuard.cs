namespace RadioPlayer.Core.Audio;

/// <summary>
/// Keeps the on-air sound card open: when it goes away (unplugged, switched off) the front end is told at once, and the same card is
/// tried again every few seconds until it is back. The sound never moves to another card by itself; the song waits where it was.
/// Everything here runs on the UI thread.
/// </summary>
public sealed class OutputGuard : IDisposable
{
    private readonly PlayerEngine _engine;
    private readonly SynchronizationContext _ui;
    private readonly TimeSpan _every;
    private Timer? _timer;
    private string? _deviceId;
    private bool _disposed;

    /// <summary>The card went away.</summary>
    public event Action? Lost;
    /// <summary>It is there again and plays.</summary>
    public event Action? Back;

    public bool IsLost { get; private set; }

    public OutputGuard(PlayerEngine engine, SynchronizationContext ui, TimeSpan? every = null)
    {
        _engine = engine;
        _ui = ui;
        _every = every ?? TimeSpan.FromSeconds(3);
        _engine.OutputLost += OnLost;
    }

    /// <summary>Opens the card (null or "": the system's default one). Throws as <see cref="PlayerEngine.StartOutput"/> does.</summary>
    public void Start(string? deviceId)
    {
        StopTrying();
        _deviceId = deviceId;
        _engine.StartOutput(deviceId);
    }

    private void OnLost() => _ui.Post(_ =>
    {
        if (_disposed || IsLost) return;
        IsLost = true;
        _timer = new Timer(_ => _ui.Post(__ => TryAgain(), null), null, _every, _every);
        Lost?.Invoke();
    }, null);

    /// <summary>Tries the card once more (public for tests).</summary>
    public void TryAgain()
    {
        if (_disposed || !IsLost) return;
        // the chosen card only; with "the default card", whatever is the default now
        try { _engine.StartOutput(_deviceId, allowDefaultFallback: false); }
        catch { return; }
        StopTrying();
        Back?.Invoke();
    }

    private void StopTrying()
    {
        IsLost = false;
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose()
    {
        _disposed = true;
        StopTrying();
        _engine.OutputLost -= OnLost;
    }
}
