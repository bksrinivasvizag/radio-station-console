using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The ad breaks of a day: what played and when, what was missed and why, and what is to come — which can be skipped or played now.
/// It opens on today, and any other day can be looked at.
/// </summary>
public sealed class AdBreaksWindow
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");
    private readonly AdService _ads;
    private readonly Func<bool> _mayChange;
    private readonly Action<Guid> _edit;
    private readonly TextBlock _day = Ui.Text("", size: 16, bold: true, wrap: false), _sum = AdUi.Colour(Ui.Text("", size: 12), "InfoBrush");
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(5) };
    private DateTime _shown = DateTime.Today;
    private string _sig = "";

    public Window Window { get; }

    /// <param name="mayChange">Asks the operator lock before something is skipped.</param>
    /// <param name="edit">Opens an ad.</param>
    public AdBreaksWindow(Window owner, AdService ads, Func<bool> mayChange, Action<Guid> edit)
    {
        _ads = ads;
        _mayChange = mayChange;
        _edit = edit;
        var top = new DockPanel { Margin = new Thickness(0, 0, 34, 8) };
        var go = AdUi.Line(AdUi.Small("‹", "The day before", () => Show(_shown.AddDays(-1))), AdUi.Small("Today", "The breaks of today", () => Show(DateTime.Today)), AdUi.Small("›", "The day after", () => Show(_shown.AddDays(1))));
        DockPanel.SetDock(go, Dock.Left);
        top.Children.Add(go);
        _day.Margin = new Thickness(8, 0, 14, 0);
        DockPanel.SetDock(_day, Dock.Left);
        top.Children.Add(_day);
        top.Children.Add(_sum);
        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_scroll);
        Window = AdUi.Win(owner, "Ad breaks", 780, 620, root, WindowHelp.AdBreaks);
        Window.MinWidth = 560;
        Window.MinHeight = 320;
        _ads.Changed += Refresh;
        _tick.Tick += (_, _) => Refresh();
        _tick.Start();
        Window.Closed += (_, _) => { _tick.Stop(); _ads.Changed -= Refresh; };
        Window.Loaded += (_, _) => ToNow();
        Refresh();
    }

    private void Show(DateTime day)
    {
        _shown = day.Date;
        _sig = "";
        Refresh();
        if (_shown == DateTime.Today) ToNow(); else _scroll.ScrollToHome();
    }

    /// <summary>Today opens where the day is now: the last break that is over stands at the top.</summary>
    private void ToNow()
    {
        if (_shown != DateTime.Today) return;
        Window.UpdateLayout();
        double y = 0, before = 0;
        foreach (FrameworkElement e in _list.Children)
        {
            if (e.Tag is AdDayBreak { Ahead: true }) break;
            before = y;
            y += e.ActualHeight + e.Margin.Top + e.Margin.Bottom;
        }
        _scroll.ScrollToVerticalOffset(before);
    }

    private void Refresh()
    {
        var now = DateTime.Now;
        var day = AdViews.Day(_ads, _shown, now);
        string sig = string.Join("|", day.Select(b => $"{b.At:HHmmss}{b.ByHand}{b.Seconds:0}" + string.Join(";", b.Lines.Select(l => l.Title + l.Words + l.Company)))) + _ads.Options.MaxMinutes;
        string name = _shown == now.Date ? "Today" : _shown == now.Date.AddDays(1) ? "Tomorrow" : _shown == now.Date.AddDays(-1) ? "Yesterday" : "";
        _day.Text = (name.Length > 0 ? name + ", " : "") + _shown.ToString("ddd d MMM", En);
        _sum.Text = AdViews.DaySum(day);
        if (sig == _sig) return;
        _sig = sig;
        _list.Children.Clear();
        if (day.Count == 0)
        {
            var none = AdUi.Colour(Ui.Text(_ads.Ads.Count == 0 ? "No ads yet. “New ad…” in the Ads tab makes one." : "No ad plays on this day."), "MutedBrush");
            none.HorizontalAlignment = HorizontalAlignment.Center;
            none.Margin = new Thickness(0, 40, 0, 0);
            _list.Children.Add(none);
        }
        foreach (var b in day) _list.Children.Add(BreakRow(b));
    }

    private FrameworkElement BreakRow(AdDayBreak b)
    {
        var g = new Grid();
        foreach (var w in new[] { new GridLength(74), new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });

        var when = new StackPanel();
        when.Children.Add(AdUi.Colour(Ui.Text(b.At.ToString("HH:mm"), size: 15, bold: true, wrap: false), b.Ahead ? "WarnBrush" : "TextBrush"));
        if (b.ByHand) when.Children.Add(AdUi.Colour(Ui.Text("by hand", size: 11, wrap: false), "MutedBrush"));
        else if (b.Seconds > 0)
        {
            bool tooLong = AdViews.TooLong(b.Seconds, _ads.Options);
            var length = AdUi.Colour(Ui.Text(AdReport.Length(b.Seconds), size: 11.5, wrap: false), tooLong ? "WarnBrush" : "MutedBrush");
            when.Children.Add(AdUi.Tip(length, tooLong ? $"Longer than the {_ads.Options.MaxMinutes}:00 allowed" : "How long the break is"));
        }
        g.Children.Add(when);

        var lines = new StackPanel();
        foreach (var l in b.Lines) lines.Children.Add(AdLine(l, alone: b.Ahead && b.Lines.Count == 1));
        Grid.SetColumn(lines, 1);
        g.Children.Add(lines);

        if (b.Ahead)
        {
            bool off = b.Lines.All(l => l.State == AdPlay.Skipped);
            var buttons = AdUi.Line(
                AdUi.Small("Play now", "This break plays now, after the playing song: it counts for its time", () => _ads.PlayNow(b.Lines.Where(l => l.Slot != null).Select(l => l.Slot!).ToList())),
                AdUi.Small(off ? "Undo" : "Skip", off ? "It plays at its time again" : "The whole break does not play this time", () => Skip(b.Lines, !off)));
            buttons.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(buttons, 2);
            g.Children.Add(buttons);
        }
        var box = new Border { Child = g, Padding = new Thickness(6, 7, 0, 7), BorderThickness = new Thickness(0, 0, 0, 1), Tag = b };
        AdUi.Edge(box, "BorderBrush");
        return box;
    }

    private void Skip(IEnumerable<AdDayLine> lines, bool skip)
    {
        if (!_mayChange()) return;
        foreach (var l in lines.Where(l => l.Slot != null)) _ads.Skip(l.Slot!, skip);
    }

    /// <param name="alone">The only ad of its break: the buttons of the break are enough.</param>
    private FrameworkElement AdLine(AdDayLine l, bool alone)
    {
        var (icon, brush) = l.State switch
        {
            AdPlay.Played => ("check", "AccentBrush"), AdPlay.Cut => ("x", "DangerBrush"), AdPlay.Missed => ("x", "DangerBrush"), AdPlay.Waiting => ("play", "WarnBrush"),
            AdPlay.Skipped => ("x", "MutedBrush"), _ => ("clock", "MutedBrush"),
        };
        var row = new DockPanel { Margin = new Thickness(0, 1, 10, 3) };
        var mark = AdUi.Colour(new Icon { Kind = icon, Width = 13, Height = 13, Margin = new Thickness(0, 3, 8, 0), VerticalAlignment = VerticalAlignment.Top }, brush);
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        var act = l.State switch
        {
            AdPlay.Coming => AdUi.Small("Skip", "Only this ad, only this time", () => Skip(new[] { l }, true)),
            AdPlay.Skipped => AdUi.Small("Undo", "It plays at its time again", () => Skip(new[] { l }, false)),
            AdPlay.Missed or AdPlay.Cut when l.Slot != null => AdUi.Small("Play now", "It plays after the playing song, and counts for its time", () => _ads.PlayNow(new[] { l.Slot! })),
            _ => null,
        };
        if (act != null && !alone)
        {
            act.Padding = new Thickness(8, 1, 8, 2);
            act.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(act, Dock.Right);
            row.Children.Add(act);
        }
        var words = new StackPanel();
        var title = new DockPanel();
        var name = Ui.Text(l.Title, wrap: false);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        AdUi.Hand(name);
        AdUi.Tip(name, "Click to open the ad");
        AdUi.OnClick(name, () => _edit(l.Id));
        var length = AdUi.Colour(AdUi.Word(AdReport.Length(l.Seconds)), "MutedBrush");
        DockPanel.SetDock(length, Dock.Right);
        title.Children.Add(length);
        title.Children.Add(name);
        words.Children.Add(title);
        var state = AdUi.Colour(Ui.Text((l.Company.Length > 0 ? l.Company + " · " : "") + l.Words, size: 11.5), l.State is AdPlay.Cut or AdPlay.Missed ? "DangerBrush" : l.State == AdPlay.Played ? "InfoBrush" : "MutedBrush");
        words.Children.Add(state);
        row.Children.Add(words);
        return row;
    }
}
