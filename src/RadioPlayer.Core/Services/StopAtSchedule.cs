using System.Globalization;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// "Stop the music at a time of day" (the same feature as in BK Audio Player). At a set time whatever plays fades out
/// and stops; the playlist does not go on. Several times can be set (07:00 every day, 22:30 once…).
/// The list lives in <see cref="AppSettings.StopAts"/>; the window saves the settings after a change.
/// </summary>
public sealed class StopAtSchedule
{
    private readonly AppSettings _settings;
    private readonly Dictionary<string, DateTime> _done = new();     // id → the time it last stopped the music at

    public StopAtSchedule(AppSettings settings) => _settings = settings;

    public IReadOnlyList<StopAtTime> Items => _settings.StopAts;

    /// <summary>Raised when the list changes (a time added, changed, taken out, or a "once" time that has been used).</summary>
    public event Action? Changed;

    public static int FadeOf(StopAtTime c) => Math.Clamp(c.FadeSeconds <= 0 ? 10 : c.FadeSeconds, 1, 300);

    public static bool IsTime(string? hm) => TryParse(hm, out _);

    private static bool TryParse(string? hm, out TimeSpan t)
    {
        t = default;
        return !string.IsNullOrWhiteSpace(hm)
               && TimeSpan.TryParseExact(hm.Trim(), new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out t)
               && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
    }

    private static DateTime DayTime(string hm, DateTime now, int plusDays)
    {
        TryParse(hm, out var t);
        return now.Date.AddDays(plusDays) + t;
    }

    /// <summary>The next time <paramref name="hm"/> comes: today, or tomorrow when it has passed.</summary>
    public static DateTime NextOf(string hm, DateTime now)
    {
        var t = DayTime(hm, now, 0);
        return t > now.AddSeconds(1) ? t : DayTime(hm, now, 1);
    }

    /// <summary>When <paramref name="c"/> stops the music next (null: not a valid time).</summary>
    public DateTime? When(StopAtTime c, DateTime now)
    {
        if (!IsTime(c.Time)) return null;
        if (!c.Daily) return c.At;
        var t = DayTime(c.Time, now, 0);
        var done = _done.TryGetValue(c.Id, out var d) ? d : DateTime.MinValue;
        return t > done && now < t.AddSeconds(1.5) ? t : DayTime(c.Time, now, 1);
    }

    /// <summary>The one that comes next (null: none is set).</summary>
    public (StopAtTime Item, DateTime At)? Next(DateTime now)
    {
        (StopAtTime, DateTime)? best = null;
        foreach (var c in Items)
            if (When(c, now) is { } at && (best == null || at < best.Value.Item2)) best = (c, at);
        return best;
    }

    /// <summary>
    /// Adds a time, or changes the one with the same id. The same time with the same "every day / once" a second time
    /// changes that one instead of adding a copy.
    /// </summary>
    public StopAtTime Put(StopAtTime c, DateTime now)
    {
        c.FadeSeconds = FadeOf(c);
        c.Time = DayTime(c.Time, now, 0).ToString("HH:mm", CultureInfo.InvariantCulture);
        c.At = c.Daily ? null : c.At ?? NextOf(c.Time, now);
        _settings.StopAts.RemoveAll(x => x.Id != c.Id && x.Time == c.Time && x.Daily == c.Daily);
        int k = _settings.StopAts.FindIndex(x => x.Id == c.Id);
        if (k >= 0) _settings.StopAts[k] = c; else _settings.StopAts.Add(c);
        _done.Remove(c.Id);
        Sort();
        Changed?.Invoke();
        return c;
    }

    public void Remove(string id)
    {
        if (_settings.StopAts.RemoveAll(x => x.Id == id) > 0) Changed?.Invoke();
    }

    public void Clear()
    {
        if (_settings.StopAts.Count == 0) return;
        _settings.StopAts.Clear();
        Changed?.Invoke();
    }

    private void Sort()
        => _settings.StopAts.Sort((a, b) =>
        {
            int t = string.CompareOrdinal(a.Time, b.Time);
            return t != 0 ? t : (a.Daily ? 0 : 1) - (b.Daily ? 0 : 1);
        });

    /// <summary>
    /// Call about twice a second. Returns the time whose fade-out starts now, with how long the fade must take
    /// (null: nothing to do). A "once" time leaves the list when it is used, or when its time passed while the player was closed.
    /// </summary>
    public (StopAtTime Item, DateTime At, double FadeSeconds)? Tick(DateTime now)
    {
        if (Items.Count == 0) return null;
        bool changed = false;
        (StopAtTime, DateTime, double)? due = null;
        foreach (var c in Items.ToList())
        {
            if (When(c, now) is not { } at) continue;
            if (!c.Daily && now > at.AddSeconds(60))
            {
                _settings.StopAts.Remove(c);
                changed = true;
                continue;
            }
            var fadeStart = c.FadeStartsAtTime ? at : at.AddSeconds(-FadeOf(c));
            if (now < fadeStart) continue;
            _done[c.Id] = at;
            if (!c.Daily) { _settings.StopAts.Remove(c); changed = true; }
            if (due == null)
            {
                double len = c.FadeStartsAtTime ? FadeOf(c) : Math.Max(0.2, (at - now).TotalSeconds);
                due = (c, at, len);
            }
        }
        if (changed) Changed?.Invoke();
        return due;
    }
}
