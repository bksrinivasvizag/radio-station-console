using System.Globalization;
using System.Text;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>One line of the player log: everything the player did (songs, jingles, buttons pressed, the system).</summary>
public sealed record PlayerLogLine(string Time, string Kind, string Artist, string Title, string Path, string Source)
{
    public string KindText => Kind switch
    {
        "music" => "Song",
        "jingle" => "Jingle",
        "action" => "Operator",
        "system" => "System",
        _ => Kind,
    };
}

/// <summary>One song of the songs log: from what time to what time it played, where it was picked from, and its file.</summary>
public sealed record SongLogLine(string Date, string Start, string End, string Played, string Title, string Artist,
                                 string Source, string Path, string Ended);

/// <summary>
/// The two daily logs, as files in the log folder:
/// the player log "yyyy-MM-dd.csv" (time;type;artist;title;path;picked from — everything that happened), and
/// the songs log "yyyy-MM-dd songs.csv" (only the songs of the playlist, one line each when it leaves the air: start, end, how long,
/// title, artist, where it was picked from, its path and how it ended; comma separated with a header, so it opens in Excel).
/// Also the "now playing" text file.
/// </summary>
public sealed class BroadcastLog
{
    public const string SongsSuffix = " songs";
    private static readonly string[] SongsHeader =
        { "Date", "Start", "End", "Played", "Title", "Artist", "Picked from", "Path", "How it ended" };

    private readonly AppSettings _settings;
    private readonly object _lock = new();
    private readonly string _dir;

    public BroadcastLog(AppSettings settings, string? logDir = null)
    {
        _settings = settings;
        _dir = logDir ?? AppSettings.LogDir;
    }

    public string Folder => _dir;
    public string TodayFile => PlayerFile(DateTime.Today);
    public string PlayerFile(DateTime day) => Path.Combine(_dir, $"{day:yyyy-MM-dd}.csv");
    public string SongsFile(DateTime day) => Path.Combine(_dir, $"{day:yyyy-MM-dd}{SongsSuffix}.csv");

    // ---------------------------------------------------------------- writing

    public void LogTrack(TrackInfo t, string kind = "music", string source = "") => Append(kind, t.Artist, t.Title, t.Path, source);
    public void LogSystem(string message) => Append("system", "", message, "", "");
    /// <summary>A button the operator pressed (Stop, Pause, Next…).</summary>
    public void LogAction(string message) => Append("action", "", message, "", "");

    private void Append(string kind, string artist, string title, string path, string source)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(_dir);
                var line = string.Join(';', DateTime.Now.ToString("HH:mm:ss"), kind, Field(artist, ';'), Field(title, ';'), Field(path, ';'), Field(source, ';'));
                File.AppendAllText(TodayFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch { /* logging must never break playback */ }
    }

    /// <summary>A song of the playlist left the air: one line in the songs log of the day it started.</summary>
    /// <param name="reached">How far into the song it played (pauses not counted).</param>
    /// <param name="ended">How it ended, in words.</param>
    public void LogSong(PlaylistItem item, DateTime start, DateTime end, TimeSpan reached, string ended)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(_dir);
                var file = SongsFile(start.Date);
                bool isNew = !File.Exists(file);
                var fields = new[]
                {
                    start.ToString("yyyy-MM-dd"), start.ToString("HH:mm:ss"), end.ToString("HH:mm:ss"), Length(reached),
                    item.Title, item.Artist, item.Source, item.Path, ended
                };
                var text = new StringBuilder();
                if (isNew) text.AppendLine(string.Join(',', SongsHeader));
                text.AppendLine(string.Join(',', fields.Select(f => Field(f, ','))));
                // a new file starts with the UTF-8 mark, so Excel shows Telugu and Hindi names correctly
                File.AppendAllText(file, text.ToString(), new UTF8Encoding(isNew));
            }
        }
        catch { /* logging must never break playback */ }
    }

    private static string Length(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private static string Field(string? s, char sep)
    {
        s ??= "";
        s = s.Replace('\r', ' ').Replace('\n', ' ');
        return s.Contains(sep) || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    // ---------------------------------------------------------------- reading

    public IReadOnlyList<string> ReadToday()
    {
        try
        {
            lock (_lock) return File.Exists(TodayFile) ? File.ReadAllLines(TodayFile) : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>The player log of a day, newest first.</summary>
    public IReadOnlyList<PlayerLogLine> ReadPlayerLog(DateTime day)
    {
        var list = new List<PlayerLogLine>();
        foreach (var line in ReadLines(PlayerFile(day)))
        {
            var f = Split(line, ';');
            if (f.Count < 2) continue;
            string At(int i) => i < f.Count ? f[i] : "";
            list.Add(new PlayerLogLine(At(0), At(1), At(2), At(3), At(4), At(5)));
        }
        list.Reverse();
        return list;
    }

    /// <summary>The songs log of a day, newest first.</summary>
    public IReadOnlyList<SongLogLine> ReadSongsLog(DateTime day)
    {
        var list = new List<SongLogLine>();
        bool first = true;
        foreach (var line in ReadLines(SongsFile(day)))
        {
            var f = Split(line, ',');
            if (first) { first = false; if (f.Count > 0 && f[0].Trim('﻿') == SongsHeader[0]) continue; }
            if (f.Count < 3) continue;
            string At(int i) => i < f.Count ? f[i] : "";
            list.Add(new SongLogLine(At(0), At(1), At(2), At(3), At(4), At(5), At(6), At(7), At(8)));
        }
        list.Reverse();
        return list;
    }

    /// <summary>The days that have a player log or a songs log, newest first.</summary>
    public IReadOnlyList<DateTime> Days()
    {
        try
        {
            if (!Directory.Exists(_dir)) return Array.Empty<DateTime>();
            return Directory.EnumerateFiles(_dir, "*.csv")
                .Select(p => Path.GetFileNameWithoutExtension(p))
                .Select(n => n.EndsWith(SongsSuffix, StringComparison.Ordinal) ? n[..^SongsSuffix.Length] : n)
                .Select(n => DateTime.TryParseExact(n, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null)
                .Where(d => d != null).Select(d => d!.Value)
                .Distinct().OrderByDescending(d => d).ToList();
        }
        catch { return Array.Empty<DateTime>(); }
    }

    private IEnumerable<string> ReadLines(string file)
    {
        try
        {
            lock (_lock) return File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Splits one line of the log at <paramref name="sep"/>, honouring "quoted; fields" with "" for a quote.</summary>
    private static List<string> Split(string line, char sep)
    {
        var fields = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cur.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { fields.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        fields.Add(cur.ToString());
        return fields;
    }

    // ---------------------------------------------------------------- now playing file

    public void WriteNowPlaying(TrackInfo? t)
    {
        var file = _settings.NowPlayingFile;
        if (string.IsNullOrWhiteSpace(file)) return;
        try
        {
            var text = t == null
                ? ""
                : _settings.NowPlayingFormat
                    .Replace("{artist}", t.Artist)
                    .Replace("{title}", t.Title)
                    .Replace("{album}", t.Album)
                    .Replace("{genre}", t.Genre);
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }
        catch { /* ignore unwritable path */ }
    }
}
