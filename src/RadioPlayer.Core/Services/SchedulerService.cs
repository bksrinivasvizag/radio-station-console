using System.Collections.ObjectModel;
using System.Text.Json;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>Holds the scheduled events and raises <see cref="EventDue"/> when one's time arrives.</summary>
public sealed class SchedulerService : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _file;
    private readonly SynchronizationContext _ui;
    private Timer? _timer;

    public ObservableCollection<ScheduledEvent> Events { get; } = new();
    public event Action<ScheduledEvent>? EventDue;

    public SchedulerService(SynchronizationContext ui, string? file = null)
    {
        _ui = ui;
        _file = file ?? Path.Combine(AppSettings.DataDir, "schedule.json");
        Load();
    }

    public void Start() => _timer ??= new Timer(_ => _ui.Post(__ => Tick(DateTime.Now), null), null, 1000, 1000);

    /// <summary>Check all events against <paramref name="now"/>. Public so it can be driven by tests.</summary>
    public IReadOnlyList<ScheduledEvent> Tick(DateTime now)
    {
        var due = Events.Where(e => e.IsDueOn(now)).ToList();
        foreach (var e in due)
        {
            e.LastRun = now;
            EventDue?.Invoke(e);
        }
        // one-off events that have run are disabled so they don't linger as "active"
        foreach (var e in due.Where(e => e.Date.HasValue)) e.Enabled = false;
        if (due.Count > 0) Save();
        return due;
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var list = JsonSerializer.Deserialize<List<ScheduledEvent>>(File.ReadAllText(_file));
            Events.Clear();
            foreach (var e in list ?? new()) Events.Add(e);
        }
        catch { /* ignore a corrupt schedule file */ }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(Events.ToList(), Json));
    }

    public void Dispose() => _timer?.Dispose();
}
