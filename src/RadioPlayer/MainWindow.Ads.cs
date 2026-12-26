using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The Ads tab (commercial spots): the list of ads with how each stands, the next break, what was missed today, and the ways to its
/// windows (an ad, the breaks of a day, the report, the companies, the settings). When the ads play is AdService in the Core; the
/// ScheduleRunner puts them on air.
/// </summary>
public partial class MainWindow
{
    /// <summary>A line of the list.</summary>
    private sealed record AdRow(Guid Id, string Title, string Under, string Dates, string Today, string TodayUnder, Visibility UnderShown, string All, string Words, Brush Ink, Brush Back, double Fade, string Tip);

    private readonly AdService _ads;
    private readonly DispatcherTimer _adsSoon = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<Guid, AdWindow> _adWindows = new();
    private AdBreaksWindow? _adBreaks;
    private AdReportWindow? _adReport;
    private AdCompaniesWindow? _adCompanies;
    private AdSettingsWindow? _adSettings;
    private List<AdRow> _adRows = new();
    private AdBreak? _adNext;
    private DateTime _adNextUntil;                       // (the next break is worked out again after this)
    private string _adShow = "";
    private bool _adsNarrow;

    private void InitAds()
    {
        _runner.Ads = _ads;
        _ads.Message += m => Dispatcher.InvokeAsync(() => { SetStatus(m); _log.LogSystem("Ads: " + m); });
        _ads.Changed += () => Dispatcher.InvokeAsync(() => { _adNextUntil = default; _adsSoon.Stop(); _adsSoon.Start(); });
        _ads.Due += b => _log.LogSystem($"Ads: {b.Name} ({AdViews.Count(b.Count)})");
        _adsSoon.Tick += (_, _) => { _adsSoon.Stop(); AdsUi(); RefreshPlanned(); };
        AdsHead.Children.Add(CornerHelp.For("Ads", WindowHelp.Ads));
        AddSearchClear(AdsFind, AdsFindHost);
        AdsFind.TextChanged += (_, _) => { MarkSearch(AdsFind, AdsFindIcon, !string.IsNullOrWhiteSpace(AdsFind.Text)); AdsListUi(); };
        foreach (var (key, name) in new[] { ("", "All ads"), ("on", "On now"), ("waiting", "Waiting"), ("ended", "Ended"), ("off", "Paused, draft") }) AdsShow.Items.Add(new ComboItem<string>(key, name));
        AdsShow.DisplayMemberPath = nameof(ComboItem<string>.Text);
        AdsShow.SelectedIndex = 0;
        AdsShow.SelectionChanged += (_, _) => { _adShow = Ui.Picked<string>(AdsShow) ?? ""; AdsListUi(); };
        AdsGrid.SizeChanged += (_, _) => FitAdColumns();
        AdsGrid.ContextMenu = new ContextMenu();
        AdsGrid.ContextMenuOpening += (_, e) => FillAdsMenu(e);
        AdsPanel.IsVisibleChanged += (_, _) => AdsUi();
        AdsUi();
    }

    private bool AdsOk() => OpOk(OperatorArea.Scheduler, "Changing the ads is locked. Type the PIN to open it.");       // (the operator lock)

    /// <summary>The next break (worked out again when something changed, when it has passed, and every minute).</summary>
    private AdBreak? NextAdBreak(DateTime now)
    {
        if (now < _adNextUntil && (_adNext == null || _adNext.At > now)) return _adNext;
        _adNext = _ads.NextBreak(now);
        _adNextUntil = now.AddMinutes(1);
        return _adNext;
    }

    // =================================================================== what the tab shows

    private void AdsUi()
    {
        AdsOnCheck.IsChecked = _ads.Options.On;
        if (!AdsPanel.IsVisible) return;
        AdsListUi();
        AdsNowUi();
        var today = AdViews.MissedToday(AdViews.Day(_ads, DateTime.Today, DateTime.Now), _ads);
        string warn = _ads.Log.Problem.Length > 0 ? "The ads log could not be written: " + _ads.Log.Problem : today;
        AdsWarnText.Text = warn;
        AdsWarn.Visibility = warn.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Once a second: the next break, or what is on air now.</summary>
    private void AdsNowUi()
    {
        var now = DateTime.Now;
        string on = _runner.AdsText;
        AdsNextText.Text = on.Length > 0 ? on : AdViews.NextBreak(NextAdBreak(now), _ads.Options, now);
        AdsNextText.SetResourceReference(TextBlock.ForegroundProperty, on.Length > 0 || !_ads.Options.On ? "WarnBrush" : "InfoBrush");
        AdsNextIcon.SetResourceReference(Controls.Icon.ForegroundProperty, on.Length > 0 || !_ads.Options.On ? "WarnBrush" : "InfoBrush");
    }

    private void AdsTick(DateTime now)
    {
        _runner.AdsTick(now);
        if (!AdsPanel.IsVisible) return;
        AdsNowUi();
        if (now.Second == 0) AdsUi();                        // (a new day, an ad that ended)
    }

    private void AdsListUi()
    {
        var now = DateTime.Now;
        var rows = AdViews.List(_ads, now, _adShow, AdsFind.Text).Select(x =>
        {
            var (a, s) = x;
            var ink = Res(AdUi.StateBrush(s.State));
            var back = ink.Clone();
            back.Opacity = 0.16;
            string words = s.State == AdState.Ended ? "Ended · report" : s.Words;
            string tip = s.State switch
            {
                AdState.Ended => "It is over: click for its report",
                AdState.Problem => "It cannot play: click to put it right",
                AdState.Paused => "It waits until it is turned on again (right-click)",
                AdState.Draft => "It is not finished yet: it does not play",
                AdState.Waiting => $"Its first day is {a.Start:d MMM yyyy}",
                _ => "It plays at its times",
            } + (s.MissedAll > 0 ? $"\n{s.MissedAll} missed so far" : "");
            string dates = AdViews.Dates(a, now), inAll = s.PlannedAll is { } all ? $"{s.PlayedAll} of {all}" : $"{s.PlayedAll}";
            return new AdRow(a.Id, a.Name, !_adsNarrow ? a.Company : a.Company.Length > 0 ? $"{dates} · {a.Company}" : dates, dates, s.PlannedToday > 0 ? $"{s.PlayedToday} of {s.PlannedToday}" : "–",
                $"{inAll} in all", _adsNarrow ? Visibility.Visible : Visibility.Collapsed, inAll, words, ink, back, s.State is AdState.Ended or AdState.Paused or AdState.Draft ? 0.62 : 1, tip);
        }).ToList();
        bool Same(AdRow a, AdRow b) => a with { Back = b.Back } == b;
        if (rows.Count != _adRows.Count || !rows.Zip(_adRows).All(z => Same(z.First, z.Second)))
        {
            var keep = (AdsGrid.SelectedItem as AdRow)?.Id;
            _adRows = rows;
            AdsGrid.ItemsSource = rows;
            if (keep != null && rows.FirstOrDefault(r => r.Id == keep) is { } again) AdsGrid.SelectedItem = again;
        }
        AdsEmpty.Text = _ads.Ads.Count == 0
            ? "No ads yet. “New ad…” makes one: its sound, from which day to which day, and how many times a day. The ads of the same time make a break by themselves."
            : "No ad fits what you look for.";
        AdsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AdsCount.Text = rows.Count == _ads.Ads.Count ? $"{rows.Count}" : $"{rows.Count} of {_ads.Ads.Count}";
    }

    /// <summary>In a narrow box the dates stand under the title, and "in all" under "today": the status stays in sight.</summary>
    private void FitAdColumns()
    {
        bool narrow = AdsGrid.ActualWidth is > 0 and < 500;
        if (narrow == _adsNarrow) return;
        _adsNarrow = narrow;
        _vis.NoRoomFor("ads", narrow ? new[] { "Dates", "In all" } : Array.Empty<string>());
        AdsGrid.Columns[2].MinWidth = narrow ? 98 : 60;
        AdsGrid.Columns[4].MinWidth = narrow ? 112 : 90;
        AdsListUi();
    }

    private Ad? ChosenAd => AdsGrid.SelectedItem is AdRow r ? _ads.Find(r.Id) : null;

    // =================================================================== the buttons and the menu

    private void AdNew_Click(object sender, RoutedEventArgs e)
        => EditAd(new Ad { Start = DateTime.Today, End = DateTime.Today.AddDays(29), Type = _ads.Options.Types.FirstOrDefault() ?? "Commercial" });

    private void AdBreaks_Click(object sender, RoutedEventArgs e) => OpenAdBreaks();
    private void AdReport_Click(object sender, RoutedEventArgs e) => OpenAdReport(ChosenAd);
    private void AdCompanies_Click(object sender, RoutedEventArgs e) => OpenAdCompanies();
    private void AdSettings_Click(object sender, RoutedEventArgs e) => OpenAdSettings();
    private void AdsWarn_Click(object sender, MouseButtonEventArgs e) => OpenAdBreaks();

    private void Ads_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) != null && ChosenAd is { } ad) EditAd(ad);
    }

    /// <summary>The words at the end of a line: the report of an ad that is over, else the ad itself.</summary>
    private void AdState_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AdRow r || _ads.Find(r.Id) is not { } ad || e.ClickCount > 1) return;
        var state = _ads.Standing(ad, DateTime.Now).State;
        if (state == AdState.Ended) OpenAdReport(ad);
        else if (state is AdState.Problem or AdState.Draft) EditAd(ad);
    }

    private void AdsOn_Click(object sender, RoutedEventArgs e)
    {
        bool on = AdsOnCheck.IsChecked == true;
        if (on != _ads.Options.On && AdsOk() && (on || Ui.Confirm(this, "Turn all ads off?\n\nNo ad plays until they are on again, and every time that passes is written down as missed.")))
        {
            _ads.Options.On = on;
            _ads.OptionsChanged();
            SetStatus(on ? "The ads are on" : "The ads are off: no ad plays");
            _log.LogSystem(on ? "The ads are on" : "The ads are off");
        }
        AdsOnCheck.IsChecked = _ads.Options.On;
    }

    private void FillAdsMenu(ContextMenuEventArgs e)
    {
        if (OnColumnHeader(e)) return;                                         // the columns' own menu (ticks)
        var menu = AdsGrid.ContextMenu!;
        menu.Items.Clear();
        var ad = ChosenAd;
        bool any = ad != null;
        menu.Items.Add(PlItem("Open…", "edit", () => EditAd(ad!), enabled: any));
        menu.Items.Add(PlItem("Report…", "list", () => OpenAdReport(ad), enabled: any));
        menu.Items.Add(PlItem("Pre-listen", "headphones", () => PrelistenFile(ad!.Files[0].Path, ad.Name), enabled: ad is { Files.Count: > 0 }));
        menu.Items.Add(PlItem("Play now", "play", () => { _ads.PlayNow(ad!); SetStatus($"“{ad!.Name}” plays after the song on air (besides its planned times)"); }, enabled: ad is { Files.Count: > 0 }));
        menu.Items.Add(new Separator());
        menu.Items.Add(ad?.Status == AdStatus.On
            ? PlItem("Pause it", "pause", () => SetAdStatus(ad, AdStatus.Paused))
            : PlItem("Turn it on", "check", () => SetAdStatus(ad!, AdStatus.On), enabled: any));
        menu.Items.Add(PlItem("New ad like this one…", "plus", () => { var copy = ad!.Duplicate(); if (copy.End < DateTime.Today) (copy.Start, copy.End) = (DateTime.Today, DateTime.Today + (copy.End.Value - copy.Start)); copy.Status = AdStatus.On; EditAd(copy); }, enabled: any));
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Delete…", "trash", () => DeleteAd(ad!), enabled: any, danger: true));
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("New ad…", "plus", () => AdNew_Click(this, new RoutedEventArgs())));
    }

    private void SetAdStatus(Ad ad, AdStatus status)
    {
        if (!AdsOk()) return;
        if (status == AdStatus.On && AdService.ProblemOf(ad).Length > 0) { EditAd(ad); return; }
        _ads.SetStatus(ad, status);
        string words = $"Ad “{ad.Name}” {(status == AdStatus.On ? "on" : "paused")}";
        SetStatus(words);
        _log.LogSystem(words);
    }

    private void DeleteAd(Ad ad)
    {
        if (!AdsOk()) return;
        int played = _ads.Log.Played(ad.Id);
        if (!Ui.Confirm(this, $"Delete the ad “{ad.Name}”?" + (played > 0 ? $"\n\nIts {played} play{(played == 1 ? "" : "s")} stay in the ads log: its report can still be made." : ""))) return;
        _ads.Delete(ad);
        SetStatus($"Ad “{ad.Name}” deleted");
        _log.LogSystem($"Ad “{ad.Name}” deleted");
    }

    // =================================================================== the windows

    private void EditAd(Ad ad)
    {
        if (_adWindows.TryGetValue(ad.Id, out var open)) { open.Window.Activate(); return; }
        if (!AdsOk()) return;
        var win = new AdWindow(this, _ads, ad, (p, t) => PrelistenFile(p, t));
        _adWindows[ad.Id] = win;
        win.Window.Tag = OpLockedTag;
        win.Window.Closed += (_, _) =>
        {
            _adWindows.Remove(ad.Id);
            if (win.Result is not { } saved) return;
            SetStatus($"Ad “{saved.Name}” saved: {AdTimesOfDay.TotalWords(saved)}");
            _log.LogSystem($"Ad “{saved.Name}” saved");
            AdsListUi();
            if (_adRows.FirstOrDefault(r => r.Id == saved.Id) is { } row) { AdsGrid.SelectedItem = row; AdsGrid.ScrollIntoView(row); }
        };
        win.Window.Show();
    }

    private void OpenAdBreaks()
    {
        if (_adBreaks != null) { _adBreaks.Window.Activate(); return; }
        _adBreaks = new AdBreaksWindow(this, _ads, AdsOk, id => { if (_ads.Find(id) is { } ad) EditAd(ad); });
        _adBreaks.Window.Closed += (_, _) => _adBreaks = null;
        _adBreaks.Window.Show();
    }

    private void OpenAdReport(Ad? ad)
    {
        _adReport?.Window.Close();
        var win = _adReport = new AdReportWindow(this, _ads, ad, () => _settings.StationName, $"Made by {AppSettings.AppName} {AppUpdater.CurrentText}", (m, bad) => SetStatus(m, bad));
        win.Window.Closed += (_, _) => { if (_adReport == win) _adReport = null; };
        win.Window.Show();
    }

    private void OpenAdCompanies()
    {
        if (_adCompanies != null) { _adCompanies.Window.Activate(); return; }
        if (!AdsOk()) return;
        _adCompanies = new AdCompaniesWindow(this, _ads);
        _adCompanies.Window.Tag = OpLockedTag;
        _adCompanies.Window.Closed += (_, _) => _adCompanies = null;
        _adCompanies.Window.Show();
    }

    private void OpenAdSettings()
    {
        if (_adSettings != null) { _adSettings.Window.Activate(); return; }
        if (!AdsOk()) return;
        _adSettings = new AdSettingsWindow(this, _ads, (p, t) => PrelistenFile(p, t));
        _adSettings.Window.Tag = OpLockedTag;
        _adSettings.Window.Closed += (_, _) => _adSettings = null;
        _adSettings.Window.Show();
    }

    /// <summary>The padlock was closed: the windows that change ads close too.</summary>
    private void CloseAdWindows()
    {
        foreach (var w in _adWindows.Values.ToList()) w.Window.Close();
        _adCompanies?.Window.Close();
        _adSettings?.Window.Close();
    }
}
