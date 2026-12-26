using System.Text.Json;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>Loads and saves the clocks, the weekly schedule and the auto-program settings (program.json).</summary>
public sealed class ProgramStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _file;

    public ProgramData Data { get; private set; } = new();
    /// <summary>Counts up with every <see cref="Save"/>: something may have changed.</summary>
    public int Version { get; private set; }

    public ProgramStore(string? file = null)
    {
        _file = file ?? Path.Combine(AppSettings.DataDir, "program.json");
        Load();
    }

    public void Load()
    {
        Data = SafeFile.Load(_file, "The clocks and the week", s => JsonSerializer.Deserialize<ProgramData>(s)) ?? new ProgramData();

        if (Data.Schedule.Weekly.Length != 7 * 24)
        {
            var fixedGrid = new Guid?[7 * 24];
            Array.Copy(Data.Schedule.Weekly, fixedGrid, Math.Min(fixedGrid.Length, Data.Schedule.Weekly.Length));
            Data.Schedule.Weekly = fixedGrid;
        }
    }

    public void Save()
    {
        Version++;
        SafeFile.Write(_file, JsonSerializer.Serialize(Data, Json));
    }
}

/// <summary>Stores one compiled <see cref="DayLog"/> per date as JSON.</summary>
public sealed class DayLogStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly string _dir;

    public DayLogStore(string? dir = null)
    {
        _dir = dir ?? Path.Combine(AppSettings.DataDir, "Schedules");
    }

    private string FileFor(DateTime date) => Path.Combine(_dir, $"{date:yyyy-MM-dd}.json");

    public bool Exists(DateTime date) => File.Exists(FileFor(date));

    /// <summary>When the log of a day was written (null: there is none). A later time means it was made again.</summary>
    public DateTime? Written(DateTime date)
    {
        var f = FileFor(date);
        return File.Exists(f) ? File.GetLastWriteTimeUtc(f) : null;
    }

    public DayLog? Load(DateTime date)
    {
        try
        {
            var f = FileFor(date);
            var log = File.Exists(f) ? JsonSerializer.Deserialize<DayLog>(File.ReadAllText(f)) : null;
            log?.DropFolderSongs();
            return log;
        }
        catch { return null; }
    }

    public void Save(DayLog log)
    {
        SafeFile.Write(FileFor(log.Date), JsonSerializer.Serialize(log, Json), keepLast: false);      // (a damaged one is made again)
    }

    public void Delete(DateTime date)
    {
        var f = FileFor(date);
        if (File.Exists(f)) File.Delete(f);
    }

    /// <summary>Delete logs older than <paramref name="keepFrom"/>. Returns how many were removed.</summary>
    public int CleanUp(DateTime keepFrom)
    {
        if (!Directory.Exists(_dir)) return 0;
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(_dir, "*.json"))
        {
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d) && d < keepFrom.Date)
            {
                File.Delete(f);
                n++;
            }
        }
        return n;
    }

    public IReadOnlyList<DateTime> Dates()
    {
        if (!Directory.Exists(_dir)) return Array.Empty<DateTime>();
        var list = new List<DateTime>();
        foreach (var f in Directory.EnumerateFiles(_dir, "*.json"))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d))
                list.Add(d);
        list.Sort();
        return list;
    }
}
