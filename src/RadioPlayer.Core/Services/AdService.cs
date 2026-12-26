using System.Text.Json;
using System.Text.Json.Serialization;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

public enum AdState { On, EndsSoon, Waiting, Ended, Paused, Draft, Problem }

/// <summary>How an ad stands: its state in a few words and what it has played. <see cref="PlannedAll"/> null: it has no last day.</summary>
public sealed record AdStanding(AdState State, string Words, int PlayedToday, int PlannedToday, int PlayedAll, int? PlannedAll, int MissedAll);

/// <summary>
/// The ads (commercial spots): holds them (ads.json), says when a break is due (<see cref="Due"/>), and writes down what became of every
/// planned time (<see cref="AdLog"/>). Ads with the same time make one break. Rules: a time is planned once and always gets its line in
/// the log, also when the player was closed; a time missed by more than 2 minutes is not played late but made up on the same day, in
/// another break or between two of its times; the same ad does not play again within the minutes set. A skipped time is not made up.
/// </summary>
public sealed class AdService : IDisposable
{
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);
    /// <summary>How often a missed time is tried again on its day; and until how long after the ad's last time of the day.</summary>
    private const int Tries = 3, AfterLast = 60;
    public const string SkippedWords = "skipped by hand";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _file;
    private readonly SynchronizationContext _ui;
    private readonly List<AdSlot> _pending = new();
    private Timer? _timer;
    private bool _started;
    private DateTime _lastCopy;

    public AdData Data { get; private set; } = new();
    public AdOptions Options => Data.Options;
    public IReadOnlyList<Ad> Ads => Data.Ads;
    public AdLog Log { get; }
    /// <summary>Copies of ads that are on a network or USB drive: an ad still plays when the drive is not there.</summary>
    public ScheduleCopies Copies { get; }

    /// <summary>The clock (tests give their own).</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;

    /// <summary>A break's time has come (on the UI thread).</summary>
    public event Action<AdBreak>? Due;
    /// <summary>The ads, their settings or what has played changed.</summary>
    public event Action? Changed;
    public event Action<string>? Message;

    public AdService(SynchronizationContext ui, string? file = null, string? logDir = null, ScheduleCopies? copies = null)
    {
        _ui = ui;
        _file = file ?? Path.Combine(AppSettings.DataDir, "ads.json");
        string dir = Path.GetDirectoryName(_file)!;
        Data = SafeFile.Load(_file, "The ads", t => JsonSerializer.Deserialize<AdData>(t, Json)) ?? new();
        Data.Ads ??= new(); Data.Companies ??= new(); Data.Options ??= new(); Data.Skips ??= new(); Data.MakeUps ??= new(); Data.Pending ??= new();
        Options.Clean();
        Log = new AdLog(logDir ?? Path.Combine(dir, "Ads log"));
        Copies = copies ?? new ScheduleCopies(Path.Combine(dir, "Ad sounds"), Path.Combine(dir, "ad-copies.json"));
    }

    public void Start()
    {
        _timer ??= new Timer(_ => _ui.Post(__ => Tick(Now()), null), null, 1000, 1000);
        Tick(Now());
        CopySounds();
    }

    // ================================================================ the ads

    public Ad? Find(Guid id) => Data.Ads.FirstOrDefault(a => a.Id == id);

    /// <summary>Adds an ad, or puts the changed one in the place of the old one. New company names are remembered.</summary>
    public void Save(Ad ad)
    {
        int i = Data.Ads.FindIndex(a => a.Id == ad.Id);
        if (i >= 0)
        {
            ad.NextFile = Data.Ads[i].NextFile;
            Data.Ads[i] = ad;
        }
        else Data.Ads.Add(ad);
        foreach (var gone in ad.Own.Keys.Where(k => Options.Field(k) == null).ToList()) ad.Own.Remove(gone);      // (a field deleted while the ad was open)
        foreach (var name in new[] { ad.Advertiser, ad.Agency, ad.MediaShop }) Remember(name);
        // a time made up for this ad stays only while it can still play
        Data.MakeUps.RemoveAll(m => m.Ad == ad.Id && (ad.Status != AdStatus.On || !ad.InDates(m.At)));
        AfterChange();
        CopySounds();
    }

    public void SetStatus(Ad ad, AdStatus status)
    {
        if (Find(ad.Id) is not { } a) return;
        a.Status = status;
        if (status != AdStatus.On) Data.MakeUps.RemoveAll(m => m.Ad == a.Id);
        AfterChange();
        CopySounds();
    }

    /// <summary>Takes the ad out; what it has played stays in the log, for its report.</summary>
    public void Delete(Ad ad)
    {
        Data.Ads.RemoveAll(a => a.Id == ad.Id);
        Data.MakeUps.RemoveAll(m => m.Ad == ad.Id);
        AfterChange();
        CopySounds();
    }

    private void Remember(string name)
    {
        name = name.Trim();
        if (name.Length > 0 && !Data.Companies.Any(c => string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase))) Data.Companies.Add(new AdCompany { Name = name });
    }

    /// <summary>Puts the companies in the place of the old ones; an ad of a company with a new name gets that name.</summary>
    public void SaveCompanies(IEnumerable<(string OldName, AdCompany Company)> companies)
    {
        var list = companies.Where(c => c.Company.Name.Trim().Length > 0).ToList();
        static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);
        foreach (var a in Data.Ads)
        {
            string New(string name) => name.Trim().Length == 0 ? name : list.Where(c => c.OldName.Length > 0 && Same(c.OldName, name)).Select(c => c.Company.Name.Trim()).FirstOrDefault() ?? name;
            (a.Advertiser, a.Agency, a.MediaShop) = (New(a.Advertiser), New(a.Agency), New(a.MediaShop));
        }
        Data.Companies = list.Select(c => c.Company).ToList();
        AfterChange();
    }

    /// <summary>The settings were changed in place (or the ads turned on or off).</summary>
    public void OptionsChanged()
    {
        Options.Clean();
        AfterChange();
        CopySounds();
    }

    /// <summary>In how many ads this field is filled in.</summary>
    public int UsedIn(AdField f) => Ads.Count(a => f.Key switch
    {
        "type" => a.Type.Length > 0 && a.Type != AdOptions.FirstTypes[0],          // (every new ad has this one)
        "place" => a.Place != AdPlace.Any,
        _ => AdReport.ValueOf(a, f).Length > 0,
    });

    /// <summary>
    /// The user does not need this field: it goes away from the ad window, the list of fields and the report. One of their own is gone with
    /// what was typed in it; one of the player's keeps what was typed and can be put back.
    /// </summary>
    public void DeleteField(AdField f)
    {
        if (f.IsOwn)
        {
            Options.Fields.Remove(f);
            foreach (var a in Ads) a.Own.Remove(f.Key);
        }
        else f.Deleted = true;
        OptionsChanged();
    }

    /// <summary>A deleted field of the player stands in the ad window again.</summary>
    public void PutBackField(AdField f)
    {
        f.Deleted = false;
        f.Shown = true;
        OptionsChanged();
    }

    private void AfterChange()
    {
        if (_started) PlanMakeUps(Now());
        Write();
        Changed?.Invoke();
    }

    /// <summary>Writes ads.json (a full disk must never stop the music: it is said once and tried again with the next change).</summary>
    public void Write()
    {
        try { SafeFile.Write(_file, JsonSerializer.Serialize(Data, Json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message?.Invoke("The ads could not be saved: " + ex.Message); }
    }

    // ================================================================ the plan

    private static string KeyOf(Guid ad, DateTime planned) => $"{ad:N}|{planned:yyyy-MM-dd HH:mm}";

    /// <summary>What is still to come between two moments (after the first, up to the second), a break for each time.</summary>
    public IReadOnlyList<AdBreak> Breaks(DateTime after, DateTime until)
    {
        if (Data.CheckedTo > after) after = Data.CheckedTo;
        var at = new SortedDictionary<DateTime, List<AdSlot>>();
        void Put(DateTime t, AdSlot s)
        {
            if (!at.TryGetValue(t, out var l)) at[t] = l = new();
            if (l.All(x => x.Ad.Id != s.Ad.Id)) l.Add(s);
        }
        foreach (var ad in Data.Ads.Where(a => a.Status == AdStatus.On))
        {
            int left = ad.MostPlays > 0 ? ad.MostPlays - Log.Played(ad.Id) - _pending.Count(p => p.Ad.Id == ad.Id) - Data.MakeUps.Count(m => m.Ad == ad.Id) : int.MaxValue;
            // (with a limit the plays before the first day asked for count too)
            var day = ad.MostPlays > 0 && Data.CheckedTo != default && Data.CheckedTo < after ? Data.CheckedTo.Date : after.Date;
            if (day < ad.Start.Date) day = ad.Start.Date;
            for (; day <= until.Date && left > 0 && ad.InDates(day); day = day.AddDays(1))
                foreach (int m in ad.TimesOn(day))
                {
                    var t = day.AddMinutes(m);
                    if (t > until || left <= 0) break;
                    if (t <= Data.CheckedTo || Log.Has(ad.Id, t) || _pending.Any(p => p.Ad.Id == ad.Id && p.Planned == t)) continue;
                    left--;
                    if (t > after) Put(t, new AdSlot { Ad = ad, Planned = t, Skipped = Data.Skips.Contains(KeyOf(ad.Id, t)) });
                }
        }
        foreach (var m in Data.MakeUps.Where(m => m.At > after && m.At <= until))
            if (Find(m.Ad) is { Status: AdStatus.On } ad) Put(m.At, new AdSlot { Ad = ad, Planned = m.Planned, MadeUp = true });
        return at.Select(kv => MakeBreak(kv.Key, kv.Value)).ToList();
    }

    private AdBreak MakeBreak(DateTime at, List<AdSlot> slots, bool byHand = false)
    {
        var order = Order(slots, at);
        double len = order.Where(s => !s.Skipped).Sum(s => s.Ad.Seconds);
        if (len > 0) len += (Options.OpenSound.Length > 0 ? Options.OpenSeconds : 0) + (Options.CloseSound.Length > 0 ? Options.CloseSeconds : 0);
        return new AdBreak { At = at, Slots = order, ByHand = byHand, Seconds = len };
    }

    /// <summary>
    /// The order in a break: first the ads that are set to be first, last those set to be last; the others take turns at the front from
    /// break to break. Two of the same line of business don't stand side by side when that can be helped.
    /// </summary>
    public static List<AdSlot> Order(IReadOnlyList<AdSlot> slots, DateTime at)
    {
        var any = slots.Where(s => s.Ad.Place == AdPlace.Any).OrderBy(s => s.Ad.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Ad.Id).ToList();
        if (any.Count > 1)
        {
            int turn = (int)(((at.Date - new DateTime(2020, 1, 1)).Days + (long)at.TimeOfDay.TotalMinutes / 5) % any.Count);
            any = any.Skip(turn).Concat(any.Take(turn)).ToList();
        }
        var list = new List<AdSlot>(slots.Where(s => s.Ad.Place == AdPlace.First));
        while (any.Count > 0)
        {
            string last = list.LastOrDefault()?.Ad.Business.Trim() ?? "";
            var next = last.Length == 0 || last == "General" ? any[0] : any.FirstOrDefault(s => !string.Equals(s.Ad.Business.Trim(), last, StringComparison.CurrentCultureIgnoreCase)) ?? any[0];
            // (the ones that are most of what is left go first, or they end up side by side)
            var most = any.Where(s => s.Ad.Business.Trim().Length > 0 && s.Ad.Business.Trim() != "General" && !string.Equals(s.Ad.Business.Trim(), last, StringComparison.CurrentCultureIgnoreCase))
                          .GroupBy(s => s.Ad.Business.Trim(), StringComparer.CurrentCultureIgnoreCase).FirstOrDefault(g => g.Count() * 2 > any.Count);
            if (most != null) next = most.First();
            any.Remove(next);
            list.Add(next);
        }
        list.AddRange(slots.Where(s => s.Ad.Place == AdPlace.Last));
        return list;
    }

    public AdBreak? NextBreak(DateTime now)
    {
        if (!Options.On) return null;
        for (int d = 0; d < 8; d++)
        {
            var from = d == 0 ? now : now.Date.AddDays(d).AddTicks(-1);
            if (Breaks(from, now.Date.AddDays(d + 1).AddTicks(-1)).FirstOrDefault(b => !b.Skipped) is { } b) return b;
        }
        return null;
    }

    /// <summary>A break comes in the next moments: a clock of the auto program with the same time waits for it.</summary>
    public bool ComesNow(DateTime now, TimeSpan soon) => Options.On && _started && Breaks(now.AddSeconds(-2), now + soon).Any(b => !b.Skipped);

    /// <summary>Skips one play that is still to come, or lets it play after all.</summary>
    public void Skip(AdSlot slot, bool skip = true)
    {
        if (slot.Planned is not { } t) return;
        if (slot.MadeUp)
        {
            // (a play made up is only taken back: its line in the log says so)
            if (!skip || Data.MakeUps.RemoveAll(m => m.Ad == slot.Ad.Id && m.Planned == t) == 0) return;
            Miss(slot, SkippedWords, Now());
        }
        else
        {
            string key = KeyOf(slot.Ad.Id, t);
            Data.Skips.Remove(key);
            if (skip) Data.Skips.Add(key);
        }
        Write();
        Changed?.Invoke();
    }

    // ================================================================ the clock

    /// <summary>Looks at the time (once a second): every break since the last look is played, or written down as missed.</summary>
    public void Tick(DateTime now)
    {
        if (!_started)
        {
            _started = true;
            // what was waiting or playing when the player closed without saying so (a crash, a power cut)
            foreach (var p in Data.Pending)
                if (Find(p.Ad) is { } ad) Miss(new AdSlot { Ad = ad, Planned = p.Planned, MadeUp = p.MadeUp }, "the player closed before it had played", now);
            Data.Pending.Clear();
            if (Data.CheckedTo == default || Data.CheckedTo > now) Data.CheckedTo = now;           // (the first time; or the computer's clock was put back)
            Advance(now, now, closed: true);
            Data.Skips.RemoveAll(k => string.CompareOrdinal(k[(k.IndexOf('|') + 1)..], now.AddDays(-1).ToString("yyyy-MM-dd")) < 0);
            Data.MakeUps.RemoveAll(m => m.At.Date < now.Date);
            PlanMakeUps(now);
            Write();
            Changed?.Invoke();
            return;
        }
        if (Data.CheckedTo > now.AddMinutes(5)) Data.CheckedTo = now;                              // (the clock was put back while it runs)
        Advance(now, now, closed: false);
        if (now - _lastCopy > TimeSpan.FromMinutes(5)) CopySounds();
    }

    /// <summary>A schedule is about to play at <paramref name="at"/>: the ads of that time go first, so they come now.</summary>
    public void BringForward(DateTime at)
    {
        if (_started && at > Data.CheckedTo && at - Data.CheckedTo < TimeSpan.FromMinutes(1)) Advance(at, Now(), closed: false);
    }

    private void Advance(DateTime to, DateTime now, bool closed)
    {
        if (to <= Data.CheckedTo) return;
        var list = Breaks(Data.CheckedTo, to);
        bool gap = to - Data.CheckedTo > Grace;
        Data.CheckedTo = to;
        if (list.Count == 0) return;
        int missed = 0;
        foreach (var b in list)
        {
            var today = new List<AdSlot>();
            foreach (var s in b.Slots)
            {
                if (s.MadeUp) Data.MakeUps.RemoveAll(m => m.Ad == s.Ad.Id && m.Planned == s.Planned);
                string? why = s.Skipped ? SkippedWords
                    : !Options.On ? "the ads were turned off"
                    : now - b.At > Grace ? closed ? "the player was closed" : gap ? "the computer slept or the player stood still" : "it came too late"
                    : TooSoon(s, now);
                if (why == null) today.Add(s);
                else { Miss(s, why, now); if (!s.Skipped) missed++; }
            }
            if (today.Count > 0) Fire(MakeBreak(b.At, today), now);
        }
        missed += Data.MakeUps.RemoveAll(m => m.At <= to);           // (it met another play of the same ad: a new time)
        if (missed > 0) PlanMakeUps(now);
        Write();
        Changed?.Invoke();
    }

    /// <summary>The same ad is waiting, playing or has only just played (a late break before this one): why it does not play again now.</summary>
    private string? TooSoon(AdSlot s, DateTime now)
    {
        if (_pending.Any(p => p.Ad.Id == s.Ad.Id)) return "put off: the same ad was still waiting for its last time";
        if (Log.LastStart(s.Ad.Id) is not { } last) return null;
        double apart = Options.ApartMinutes;
        if (!s.MadeUp && s.Planned is { } t)
        {
            // (times that were chosen close together stay as they were chosen)
            var before = s.Ad.TimesOn(t).Where(m => t.Date.AddMinutes(m) < t).Select(m => (t - t.Date.AddMinutes(m)).TotalMinutes).DefaultIfEmpty(1e9).Min();
            apart = Math.Min(apart, before / 2);
        }
        return now - last < TimeSpan.FromMinutes(apart) && now >= last ? $"put off: it had just played at {last:HH:mm}" : null;
    }

    private void Fire(AdBreak b, DateTime now)
    {
        _pending.AddRange(b.Slots);
        Data.Pending = _pending.Where(p => p.Planned != null).Select(p => new AdMakeUp { Ad = p.Ad.Id, Planned = p.Planned!.Value, MadeUp = p.MadeUp, At = now }).ToList();
        if (Due == null) foreach (var s in b.Slots.ToList()) Reported(s, null, 0, 0, false, "there was nothing to play it");
        else Due.Invoke(b);
    }

    // ================================================================ by hand

    /// <summary>Plays an ad now, besides its planned times.</summary>
    public void PlayNow(Ad ad)
    {
        var now = Now();
        Fire(MakeBreak(now, new() { new AdSlot { Ad = Find(ad.Id) ?? ad } }, byHand: true), now);
        Write();
        Changed?.Invoke();
    }

    /// <summary>Plays now what is still to come later (a break), or was missed: it counts for its planned time.</summary>
    public void PlayNow(IEnumerable<AdSlot> slots)
    {
        var now = Now();
        var list = slots.Where(s => s.Planned != null && _pending.All(p => p.Ad.Id != s.Ad.Id || p.Planned != s.Planned))
            .Select(s => new AdSlot { Ad = Find(s.Ad.Id) ?? s.Ad, Planned = s.Planned, MadeUp = s.MadeUp || s.Planned < now }).ToList();
        if (list.Count == 0) return;
        foreach (var s in list)
        {
            Data.MakeUps.RemoveAll(m => m.Ad == s.Ad.Id && m.Planned == s.Planned);
            Data.Skips.Remove(KeyOf(s.Ad.Id, s.Planned!.Value));
        }
        Fire(MakeBreak(now, list, byHand: true), now);
        Write();
        Changed?.Invoke();
    }

    // ================================================================ what became of it

    /// <summary>Handed to the player and not over yet.</summary>
    public IReadOnlyList<AdSlot> Waiting => _pending;

    public bool IsWaiting(Guid ad, DateTime? planned) => _pending.Any(p => p.Ad.Id == ad && p.Planned == planned);

    /// <summary>The player says what became of an ad: when it started (null: it did not), how much was heard, and whether to its end.</summary>
    public void Reported(AdSlot slot, DateTime? started, double heard, double length, bool ended, string why)
    {
        if (!_pending.Remove(slot)) return;
        Data.Pending.RemoveAll(p => p.Ad == slot.Ad.Id && p.Planned == slot.Planned);
        if (started != null) heard = ended && length > 0 ? length : Math.Max(0, heard);
        if (started != null) Write(slot, ended ? AdResult.Played : AdResult.Cut, started, heard, length, ended ? "" : why);
        else if (slot.Planned != null) Miss(slot, why, Now());
        if (!ended)
        {
            if (slot.Planned != null) PlanMakeUps(Now());
            if (slot.Planned is { } p && Data.MakeUps.FirstOrDefault(m => m.Ad == slot.Ad.Id && m.Planned == p) is { } again)
                Message?.Invoke($"Ad “{slot.Ad.Name}” ({p:HH:mm}) {(started == null ? "did not play" : "was cut short")}: {why}. It plays again at {again.At:HH:mm}.");
            else Message?.Invoke($"Ad “{slot.Ad.Name}”{(slot.Planned is { } q ? $" ({q:HH:mm})" : "")} {(started == null ? "did not play" : "was cut short")}: {why}");
        }
        Write();
        Changed?.Invoke();
    }

    private void Miss(AdSlot s, string why, DateTime now) => Write(s, AdResult.Missed, null, 0, s.Ad.Seconds, why);

    private void Write(AdSlot s, AdResult result, DateTime? started, double heard, double length, string why)
    {
        Log.Add(new AdLogEntry(s.Ad.Id, s.Ad.Name, s.Ad.Advertiser.Trim(), s.Ad.Agency.Trim(), s.Planned, result, started, heard, length, s.File, why, s.MadeUp));
        if (Log.Problem.Length > 0) Message?.Invoke("The ads log could not be written: " + Log.Problem + " (is it open in Excel?)");
    }

    // ================================================================ made up on the same day

    /// <summary>
    /// Every play missed today that is not made up yet gets a new time: in the nearest break that keeps it well apart from its other
    /// times and does not grow too long, else a time of its own.
    /// </summary>
    internal void PlanMakeUps(DateTime now)
    {
        if (!Options.MakeUp || !Options.On) return;
        foreach (var ad in Data.Ads.Where(a => a.Status == AdStatus.On && a.InDates(now)).ToList())
        {
            var open = Log.Of(ad.Id).Where(e => e.Planned?.Date == now.Date).GroupBy(e => e.Planned!.Value)
                .Where(g => g.All(e => e.Result != AdResult.Played) && g.Last().Why != SkippedWords && g.Count() <= Tries)
                .Select(g => g.Key).Where(t => !IsWaiting(ad.Id, t) && !Data.MakeUps.Any(m => m.Ad == ad.Id && m.Planned == t)).Order().ToList();
            int left = ad.MostPlays > 0 ? ad.MostPlays - Log.Played(ad.Id) - Data.MakeUps.Count(m => m.Ad == ad.Id) - _pending.Count(p => p.Ad.Id == ad.Id) : int.MaxValue;
            foreach (var planned in open)
            {
                if (left-- <= 0 || FreeTime(ad, now) is not { } at) break;
                Data.MakeUps.Add(new AdMakeUp { Ad = ad.Id, Planned = planned, At = at });
            }
        }
    }

    private DateTime? FreeTime(Ad ad, DateTime now)
    {
        var times = ad.TimesOn(now);
        if (times.Count == 0) return null;
        var first = now.Date.AddMinutes(times[0]);
        var end = now.Date.AddMinutes(Math.Min(times[^1] + AfterLast, DayTime.Day - 2));
        var from = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(2);
        if (from < first) from = first;
        if (from > end) return null;

        var breaks = Breaks(now, now.Date.AddDays(1).AddTicks(-1));
        var own = breaks.Where(b => b.Slots.Any(s => s.Ad.Id == ad.Id)).Select(b => b.At).ToList();
        if (Log.LastStart(ad.Id) is { } last) own.Add(last);
        if (_pending.Any(p => p.Ad.Id == ad.Id)) own.Add(now);
        double need = Math.Max(5, Options.ApartMinutes);
        double Room(DateTime t) => own.Count == 0 ? 1e9 : own.Min(o => Math.Abs((o - t).TotalMinutes));
        static double Good(double room) => Math.Min(room, 30);          // (half an hour apart is as good as more: then the earlier one)

        double max = Options.MaxMinutes > 0 ? Options.MaxMinutes * 60 : double.MaxValue;
        var join = breaks.Where(b => b.At >= from && b.At <= end && !b.Skipped && Room(b.At) >= need && b.Seconds + ad.Seconds <= max)
                         .OrderByDescending(b => Good(Room(b.At))).ThenBy(b => b.At).FirstOrDefault();
        if (join != null) return join.At;

        DateTime? best = null;
        double good = 0;
        for (var t = from.AddMinutes((5 - from.Minute % 5) % 5); t <= end; t = t.AddMinutes(5))
        {
            double room = Room(t);
            if (room < need || breaks.Any(b => Math.Abs((b.At - t).TotalMinutes) < 5)) continue;
            if (Good(room) > good) (best, good) = (t, Good(room));
        }
        return best;
    }

    // ================================================================ how an ad stands

    /// <summary>What is known before the time comes: no times, no sound, a sound that is not there (checked by the window).</summary>
    public static string ProblemOf(Ad ad)
        => ad.Files.Count == 0 ? "No sound file" : ad.Times.All(t => t.At.Count == 0 || t.Days == DayFlags.None) ? "No times" : "";

    public AdStanding Standing(Ad ad, DateTime now)
    {
        var log = Log.Of(ad.Id);
        var keys = log.Where(e => e.Planned != null).GroupBy(e => e.Planned!.Value).ToList();
        int playedAll = keys.Count(g => g.Any(e => e.Result == AdResult.Played)), playedToday = keys.Count(g => g.Key.Date == now.Date && g.Any(e => e.Result == AdResult.Played));
        int waiting = _pending.Count(p => p.Ad.Id == ad.Id && p.Planned != null && !Log.Has(ad.Id, p.Planned.Value));
        int today = keys.Count(g => g.Key.Date == now.Date) + waiting;
        int past = keys.Count + waiting;
        bool on = ad.Status == AdStatus.On;
        int aheadToday = !on ? 0 : ad.TimesOn(now).Select(m => now.Date.AddMinutes(m)).Count(t => t > Data.CheckedTo && !Log.Has(ad.Id, t) && !IsWaiting(ad.Id, t));
        int? ahead = AdTimesOfDay.CountDays(ad, now.Date.AddDays(1));
        int? all = !on && ad.Status != AdStatus.Paused ? null : ahead is { } a ? past + aheadToday + a : null;
        bool full = ad.MostPlays > 0 && Log.Played(ad.Id) >= ad.MostPlays;
        if (ad.MostPlays > 0)
        {
            int left = Math.Max(0, ad.MostPlays - Log.Played(ad.Id) - waiting);
            aheadToday = Math.Min(aheadToday, left);
            all = all is { } n ? Math.Min(n, ad.MostPlays) : ad.MostPlays;
        }
        int missed = keys.Count(g => g.All(e => e.Result != AdResult.Played) && !IsWaiting(ad.Id, g.Key) && !Data.MakeUps.Any(m => m.Ad == ad.Id && m.Planned == g.Key));
        AdStanding Say(AdState s, string words) => new(s, words, playedToday, today + aheadToday, playedAll, all, missed);

        if (ad.Status == AdStatus.Draft) return Say(AdState.Draft, "Draft");
        if (full || (ad.End is { } end && end.Date < now.Date)) return Say(AdState.Ended, "Ended");
        if (ad.Status == AdStatus.Paused) return Say(AdState.Paused, "Paused");
        if (ProblemOf(ad) is { Length: > 0 } problem) return Say(AdState.Problem, problem);
        if (ad.Start.Date > now.Date) return Say(AdState.Waiting, "Waiting");
        if (ad.End is { } e2 && (e2.Date - now.Date).Days is var left2 && left2 < Options.WarnDays) return Say(AdState.EndsSoon, left2 == 0 ? "Last day" : $"{left2 + 1} days left");
        return Say(AdState.On, "On");
    }

    // ================================================================ sound files

    /// <summary>The sound that plays now: the next one in turn that is there (its copy on this computer, when it is on another drive).</summary>
    public async Task<string?> PickSoundAsync(AdSlot slot)
    {
        var ad = Find(slot.Ad.Id) ?? slot.Ad;
        for (int i = 0; i < ad.Files.Count; i++)
        {
            int n = (ad.NextFile + i) % ad.Files.Count;
            var f = ad.Files[n];
            if (await FindSoundAsync(f.Path) is not { } path) continue;
            ad.NextFile = (n + 1) % ad.Files.Count;
            slot.File = f.Path;
            slot.Sound = f;
            return path;
        }
        return null;
    }

    /// <summary>A sound file, or its copy here; null when neither can be found (a drive that does not answer counts as not there).</summary>
    public async Task<string?> FindSoundAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string? copy = Copies.CopyOf(path);
        var look = Task.Run<(string? Path, bool Same)>(() =>
        {
            try
            {
                var here = copy == null ? null : new FileInfo(copy);
                var there = new FileInfo(path);
                if (!there.Exists) return (null, false);
                return (path, here is { Exists: true } && here.Length == there.Length);
            }
            catch { return (null, false); }
        });
        bool answered = await Task.WhenAny(look, Task.Delay(copy == null ? 8000 : 1500)) == look;
        // (the copy is used while it is the same: a drive can go away in the middle)
        if (answered && look.Result.Path != null && !look.Result.Same) return path;
        if (copy != null && File.Exists(copy)) return copy;
        return answered ? look.Result.Path : null;
    }

    /// <summary>Ads on a network or USB drive are copied to this computer; copies of ads that have ended go.</summary>
    private void CopySounds()
    {
        _lastCopy = Now();
        var paths = Data.Ads.Where(a => a.Status != AdStatus.Draft && (a.End == null || a.End.Value.Date >= Now().Date)).SelectMany(a => a.Files.Select(f => f.Path))
            .Append(Options.OpenSound).Append(Options.CloseSound).Where(p => p.Length > 0).Distinct().ToList();
        if (!paths.Any(Copies.NeedsCopy) && Copies.Info().Count == 0) return;
        var holder = new ScheduledEvent { Name = "Ads", Songs = new(paths.Select(p => new ScheduleSong { Path = p, Name = Path.GetFileName(p) })) };
        _ = Copies.SyncAsync(() => new[] { holder });
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
        if (!_started) return;
        var now = Now();
        foreach (var s in _pending.ToList()) Reported(s, null, 0, 0, false, "the player was closed");
        if (now > Data.CheckedTo) Data.CheckedTo = now;
        Write();
        Log.Flush();
    }
}
