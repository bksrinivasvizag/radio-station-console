using System.Text.Json.Serialization;

namespace RadioPlayer.Core.Models;

/// <summary>One planned track in a day's final log.</summary>
public sealed class LogEntry
{
    public int Seq { get; set; }
    public DateTime PlannedStart { get; set; }
    /// <summary>When the piece of the day it belongs to starts: an hour of the week, or a program (08:05).</summary>
    public int Hour { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Minute { get; set; }
    /// <summary>The first track of a program that starts exactly on time: at <see cref="PlannedStart"/> the song on air fades out.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnTime { get; set; }
    /// <summary>It fades out here, because a program starts exactly on time (null: it plays to its end).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? CutAt { get; set; }
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public TrackKind Kind { get; set; }
    public int CategoryId { get; set; }
    public string Category { get; set; } = "";
    public double DurationSeconds { get; set; }
    public string ClockName { get; set; } = "";
    /// <summary>A rule had to be relaxed to find this track (see the problems log).</summary>
    public bool Relaxed { get; set; }

    [JsonIgnore] public int BlockStart => Hour * 60 + Minute;
    /// <summary>What is special about it, in a word or two (the day log's "Note").</summary>
    [JsonIgnore] public string Note => string.Join(", ", new[] { OnTime ? "on time" : "", Relaxed ? "relaxed" : "", CutAt != null ? "cut" : "" }.Where(w => w.Length > 0));
    public DateTime PlannedEnd => CutAt is { } cut && cut < PlannedStart.AddSeconds(DurationSeconds) ? cut : PlannedStart.AddSeconds(DurationSeconds);
    public string DisplayName => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
}

/// <summary>A piece of the day as a log was made from it. When the clocks or the week change, it no longer looks like this.</summary>
/// <param name="From">Minutes after midnight; <paramref name="To"/> is exclusive.</param>
/// <param name="Lines">A short mark of what the clock plays ("" = nothing: no clock, or one without lines).</param>
public sealed record PlannedPiece(int From, int To, Guid? Clock, bool OnTime, string Lines)
{
    /// <summary>Would this piece sound the same at that minute?</summary>
    public bool SameAt(int minute, PlannedPiece other)
        => Lines == other.Lines && (Lines.Length == 0 || (Clock == other.Clock && (From == minute) == (other.From == minute) && (From != minute || OnTime == other.OnTime)));
}

/// <summary>The compiled programming of one day: every track in order with its planned start time.</summary>
public sealed class DayLog
{
    public DateTime Date { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<LogEntry> Entries { get; set; } = new();
    /// <summary>What the scheduler did, hour by hour.</summary>
    public List<string> Creation { get; set; } = new();
    /// <summary>Things you should look at: empty hours, relaxed rules, tracks that were hard to place.</summary>
    public List<string> Problems { get; set; } = new();
    /// <summary>False in logs of older versions, which could also hold the songs of the default folder (<see cref="DropFolderSongs"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClocksOnly { get; set; }

    /// <summary>A day log has only what the clocks play: the default folder is no part of it any more. (AUTO chooses those songs while it is on.)</summary>
    public void DropFolderSongs()
    {
        if (ClocksOnly) return;
        ClocksOnly = true;
        if (Entries.RemoveAll(e => e.ClockName == ProgramData.DefaultClockName) == 0) return;
        Creation.RemoveAll(c => c.Contains($"  {ProgramData.DefaultClockName}: ", StringComparison.Ordinal));
        Plan = Plan?.Select(p => p.Clock == null ? p with { Lines = "" } : p).ToList();
    }

    /// <summary>What the clocks and the week looked like (null in logs of older versions).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlannedPiece>? Plan { get; set; }

    /// <summary>
    /// The parts of the day in order: each hour or program with its clock. Hours that the default folder fills one after the other are one part.
    /// </summary>
    public IReadOnlyList<(int From, string Clock, IReadOnlyList<LogEntry> Entries)> Parts()
    {
        var parts = new List<(int From, string Clock, List<LogEntry> Entries)>();
        foreach (var g in Entries.GroupBy(e => e.BlockStart).OrderBy(g => g.Key))
        {
            var names = g.Select(e => e.ClockName).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
            var name = names.FirstOrDefault(c => c != ProgramData.DefaultClockName) ?? names.FirstOrDefault() ?? "";
            if (name == ProgramData.DefaultClockName && parts.Count > 0 && parts[^1].Clock == name) parts[^1].Entries.AddRange(g);
            else parts.Add((g.Key, name, g.ToList()));
        }
        return parts.Select(p => (p.From, p.Clock, (IReadOnlyList<LogEntry>)p.Entries)).ToList();
    }

    /// <summary>"07:00–09:32 and 10:00–11:01": the times of the day that have tracks.</summary>
    public string TimesWords()
    {
        var times = new List<(DateTime From, DateTime To)>();
        foreach (var e in Entries.OrderBy(e => e.PlannedStart))
            if (times.Count > 0 && e.PlannedStart <= times[^1].To.AddMinutes(1)) times[^1] = (times[^1].From, e.PlannedEnd > times[^1].To ? e.PlannedEnd : times[^1].To);
            else times.Add((e.PlannedStart, e.PlannedEnd));
        string Text(DateTime t) => t >= Date.AddDays(1) ? "24:00" : t.ToString("HH:mm");
        var words = times.Select(t => $"{Text(t.From)}–{Text(t.To)}").ToList();
        if (words.Count > 6) words = words.Take(5).Append($"{words.Count - 5} more times").ToList();
        return words.Count < 2 ? string.Concat(words) : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";
    }

    /// <summary>How many tracks the part has in which this one plays.</summary>
    public int TracksOf(LogEntry e) => Parts().FirstOrDefault(p => p.Entries.Contains(e)).Entries?.Count ?? 0;

    /// <summary>
    /// From which minute on this log no longer says what the clocks and the week say; null when it does. What has begun by
    /// <paramref name="now"/> and has tracks stays as it is: nobody wants the program on air to be planned again.
    /// </summary>
    public int? OutOfDateFrom(IReadOnlyList<PlannedPiece> plan, DateTime now)
    {
        int minute = now <= Date ? -1 : (int)Math.Min((now - Date).TotalMinutes, DayTime.Day);
        PlannedPiece? At(IReadOnlyList<PlannedPiece> pieces, int m) => pieces.FirstOrDefault(p => p.From <= m && p.To > m);
        bool HasTracks(PlannedPiece p) => Entries.Any(e => e.PlannedStart >= Date.AddMinutes(p.From) && e.PlannedStart < Date.AddMinutes(p.To));
        bool Missing(PlannedPiece p) => p.Lines.Length > 0 && !HasTracks(p);

        // the piece that runs now: only when it was silent and has a clock by now
        if (minute >= 0 && At(plan, minute) is { } running && Missing(running)
            && (Plan == null || (At(Plan, minute) is { } was && was.Lines.Length == 0))) return Math.Max(running.From, minute);
        if (Plan == null) return plan.FirstOrDefault(p => p.From > minute && Missing(p))?.From;
        foreach (int m in plan.Concat(Plan).Select(p => p.From).Where(m => m > minute).Distinct().Order())
            if (At(plan, m) is { } p && At(Plan, m) is { } old && !p.SameAt(m, old)) return m;
        return null;
    }

    public TimeSpan TotalDuration => TimeSpan.FromSeconds(Entries.Sum(e => e.DurationSeconds));
}
