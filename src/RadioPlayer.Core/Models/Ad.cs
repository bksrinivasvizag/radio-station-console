using System.Text.Json.Serialization;

namespace RadioPlayer.Core.Models;

/// <summary>What the user set: it plays, it waits until it is turned on again, or it is not finished yet.</summary>
public enum AdStatus { On, Paused, Draft }

/// <summary>Where an ad stands in its break.</summary>
public enum AdPlace { Any, First, Last }

/// <summary>How a break comes in: when the playing song ends, or exactly at its time (then the next song, or the same song goes on).</summary>
public enum AdStart { AfterSong, CutNext, CutResume }

/// <summary>What a field of the user's own holds.</summary>
public enum AdFieldKind { Text, Number, Date, YesNo, List }

/// <summary>A sound file of an ad. With two or more they play in turn.</summary>
public sealed class AdFile
{
    public string Path { get; set; } = "";
    public double Seconds { get; set; }
    /// <summary>Only a part of it: from here (seconds), up to here (0: to its end).</summary>
    public double From { get; set; }
    public double To { get; set; }
    /// <summary>Louder or softer than the file, in decibels.</summary>
    public double Volume { get; set; }

    /// <summary>How long it plays.</summary>
    [JsonIgnore] public double Heard => Math.Max(0, (To > 0 && (Seconds <= 0 || To < Seconds) ? To : Seconds) - From);
    [JsonIgnore] public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public AdFile Copy() => (AdFile)MemberwiseClone();
}

/// <summary>Times of day (in minutes) on some days of the week; an ad can have other times on other days.</summary>
public sealed class AdTimes
{
    public DayFlags Days { get; set; } = DayFlags.All;
    public List<int> At { get; set; } = new();
    public AdTimes Copy() => new() { Days = Days, At = new(At) };
}

/// <summary>An advertisement: who pays for it, what it is about, its sounds, from which day to which day and at what times it plays.</summary>
public sealed class Ad
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public AdStatus Status { get; set; } = AdStatus.On;
    public string Advertiser { get; set; } = "";
    public string Agency { get; set; } = "";
    public string About { get; set; } = "";
    public string OrderNo { get; set; } = "";
    public string Type { get; set; } = "Commercial";
    public string Business { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Cost { get; set; } = "";
    public string MediaShop { get; set; } = "";
    public string Notes { get; set; } = "";
    public AdPlace Place { get; set; } = AdPlace.Any;
    /// <summary>The user's own fields: the field's key and what was typed.</summary>
    public Dictionary<string, string> Own { get; set; } = new();

    public List<AdFile> Files { get; set; } = new();
    /// <summary>The sound that plays next (counted on with every play; the sounds take turns).</summary>
    public int NextFile { get; set; }

    public DateTime Start { get; set; } = DateTime.Today;
    /// <summary>The last day it plays; null: until it is stopped.</summary>
    public DateTime? End { get; set; }
    public List<AdTimes> Times { get; set; } = new();
    /// <summary>It ends after so many plays in all (0: no limit).</summary>
    public int MostPlays { get; set; }

    [JsonIgnore] public string Name => string.IsNullOrWhiteSpace(Title) ? "Ad without a title" : Title.Trim();
    [JsonIgnore] public double Seconds => Files.Count == 0 ? 0 : Files.Max(f => f.Heard);
    [JsonIgnore] public string Company => string.Join(" · ", new[] { Advertiser.Trim(), Agency.Trim() }.Where(x => x.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase));

    public bool InDates(DateTime day) => day.Date >= Start.Date && (End is not { } e || day.Date <= e.Date);

    /// <summary>The times of day (minutes) on this day, in order; none outside its dates.</summary>
    public IReadOnlyList<int> TimesOn(DateTime day)
    {
        if (!InDates(day)) return Array.Empty<int>();
        var flag = DayTime.Flag(ProgramSchedule.DayIndex(day.DayOfWeek));
        return Times.Where(t => t.Days.HasFlag(flag)).SelectMany(t => t.At).Where(m => m is >= 0 and < DayTime.Day).Distinct().Order().ToList();
    }

    public Ad Copy()
    {
        var c = (Ad)MemberwiseClone();
        c.Files = Files.Select(f => f.Copy()).ToList();
        c.Times = Times.Select(t => t.Copy()).ToList();
        c.Own = new(Own);
        return c;
    }

    /// <summary>The same ad as a new one, not finished yet.</summary>
    public Ad Duplicate()
    {
        var c = Copy();
        c.Id = Guid.NewGuid();
        c.Title = Name + " (copy)";
        c.Status = AdStatus.Draft;
        c.NextFile = 0;
        return c;
    }
}

/// <summary>A company: an advertiser, an agency or a media shop, with how to reach it.</summary>
public sealed class AdCompany
{
    public string Name { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Address { get; set; } = "";
    public string TaxNo { get; set; } = "";
    public string Notes { get; set; } = "";
}

/// <summary>A field of the ad window: shown or not, and whether the report prints it. Kind and choices only for the user's own fields.</summary>
public sealed class AdField
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Shown { get; set; } = true;
    public bool OnReport { get; set; }
    /// <summary>A field of the player that the user deleted: it stands nowhere until it is put back (one of the user's own is really removed).</summary>
    public bool Deleted { get; set; }
    /// <summary>One of the user's own fields (it can be renamed and removed).</summary>
    public bool IsOwn { get; set; }
    public AdFieldKind Kind { get; set; } = AdFieldKind.Text;
    public List<string> Choices { get; set; } = new();
}

/// <summary>How ad breaks play, for the whole station.</summary>
public sealed class AdOptions
{
    /// <summary>Ads play. Off: every time that passes counts as missed.</summary>
    public bool On { get; set; } = true;
    public AdStart Start { get; set; } = AdStart.AfterSong;
    /// <summary>When the playing song ends — but no later than so many minutes: then the song fades out and goes on after the ads.
    /// 0: always wait for its end, however long.</summary>
    public int WaitMinutes { get; set; } = 10;
    /// <summary>Ads also play while the player is stopped (as schedules do).</summary>
    public bool WhenStopped { get; set; } = true;
    /// <summary>The same ad does not play again within so many minutes (a late break and the next one).</summary>
    public int ApartMinutes { get; set; } = 10;
    /// <summary>A missed play is played later on the same day.</summary>
    public bool MakeUp { get; set; } = true;
    /// <summary>A break longer than this is marked (0: no limit).</summary>
    public int MaxMinutes { get; set; } = 3;
    /// <summary>An ad with no more days left than this is marked.</summary>
    public int WarnDays { get; set; } = 3;
    /// <summary>Sounds that open and close every break ("": none).</summary>
    public string OpenSound { get; set; } = "";
    public string CloseSound { get; set; } = "";
    public double OpenSeconds { get; set; }
    public double CloseSeconds { get; set; }
    /// <summary>The hours of the times offered in the ad window.</summary>
    public int FirstHour { get; set; } = 6;
    public int LastHour { get; set; } = 23;
    /// <summary>A line under the report ("Station signature and seal").</summary>
    public string ReportNote { get; set; } = "Signature and seal of the station:";
    public List<AdField> Fields { get; set; } = new();
    public List<string> Types { get; set; } = new();
    public List<string> Businesses { get; set; } = new();

    public static readonly string[] FirstTypes = { "Commercial", "Government", "Public service", "Sponsor", "Station's own", "Other" };
    public static readonly string[] FirstBusinesses = { "General", "Bank and insurance", "Clothes and jewellery", "Education", "Food and restaurants", "Government", "Health", "Property", "Shops", "Vehicles" };

    /// <summary>The fields that can be hidden, as they are at first: the title, sounds, dates and times always stay.</summary>
    public static readonly (string Key, string Name, bool Shown, bool OnReport)[] BuiltIn =
    {
        ("advertiser", "Advertiser (company)", true, true),
        ("agency", "Ad agency", true, true),
        ("about", "What the ad is about", true, false),
        ("order", "Order no.", true, true),
        ("type", "Type of ad", false, false),
        ("business", "Line of business", false, false),
        ("contact", "Contact and phone", false, false),
        ("cost", "Cost", false, false),
        ("mediashop", "Media shop", false, false),
        ("place", "Place in the break", false, false),
        ("most", "Most plays in all", false, false),
        ("notes", "Notes", false, false),
    };

    /// <summary>Puts right what an old or edited file lacks; the user's order and own fields stay.</summary>
    public void Clean()
    {
        WaitMinutes = Math.Clamp(WaitMinutes, 0, 120);
        ApartMinutes = Math.Clamp(ApartMinutes, 0, 120);
        MaxMinutes = Math.Clamp(MaxMinutes, 0, 60);
        WarnDays = Math.Clamp(WarnDays, 0, 60);
        FirstHour = Math.Clamp(FirstHour, 0, 23);
        LastHour = Math.Clamp(LastHour, FirstHour + 1, 24);
        OpenSound ??= ""; CloseSound ??= ""; ReportNote ??= "";
        Types = Lines(Types, FirstTypes);
        Businesses = Lines(Businesses, FirstBusinesses);
        Fields = (Fields ?? new()).Where(f => f is { Key.Length: > 0 } && (f.IsOwn || BuiltIn.Any(b => b.Key == f.Key))).DistinctBy(f => f.Key).ToList();
        foreach (var (key, name, shown, report) in BuiltIn)
        {
            var f = Fields.FirstOrDefault(x => x.Key == key);
            if (f == null) Fields.Add(f = new AdField { Key = key, Shown = shown, OnReport = report });
            f.Name = name;
            if (f.Deleted) f.Shown = f.OnReport = false;
        }
    }

    private static List<string> Lines(List<string>? list, string[] first)
        => list is { Count: > 0 } ? list.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList() : first.ToList();

    public AdField? Field(string key) => Fields.FirstOrDefault(f => f.Key == key);
    public bool Shows(string key) => Field(key)?.Shown == true;
}

/// <summary>A play of an ad at another time than planned.</summary>
public sealed class AdMakeUp
{
    public Guid Ad { get; set; }
    public DateTime Planned { get; set; }
    public DateTime At { get; set; }
    public bool MadeUp { get; set; }
}

/// <summary>What ads.json holds.</summary>
public sealed class AdData
{
    public List<Ad> Ads { get; set; } = new();
    public List<AdCompany> Companies { get; set; } = new();
    public AdOptions Options { get; set; } = new();
    /// <summary>Until when every planned time is in the log (played, or missed and why).</summary>
    public DateTime CheckedTo { get; set; }
    /// <summary>Times skipped beforehand: "ad id|yyyy-MM-dd HH:mm".</summary>
    public List<string> Skips { get; set; } = new();
    /// <summary>Missed plays with a new time on the same day.</summary>
    public List<AdMakeUp> MakeUps { get; set; } = new();
    /// <summary>Handed to the player and not over yet (so a crash does not lose them).</summary>
    public List<AdMakeUp> Pending { get; set; } = new();
}
