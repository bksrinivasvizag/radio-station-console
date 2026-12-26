using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>How the ads play, for the whole station: how a break comes in, its jingles, misses, the hours offered, the report, and the fields. A change counts at once.</summary>
public sealed class AdSettingsWindow
{
    private readonly AdService _ads;
    private readonly Action<string, string> _hear;
    private AdOptions O => _ads.Options;

    public Window Window { get; }

    public AdSettingsWindow(Window owner, AdService ads, Action<string, string> hear)
    {
        _ads = ads;
        _hear = hear;
        var left = new StackPanel { Width = 440, HorizontalAlignment = HorizontalAlignment.Left };

        left.Children.Add(Ui.Caption("How a break comes in", topMargin: 0));
        var wait = Number(O.WaitMinutes, 0, 120, v => O.WaitMinutes = v, "A very long song is cut then, and goes on after the ads. 0: always wait for its end");
        foreach (var (start, words, tip) in new[]
        {
            (AdStart.AfterSong, "After the playing song (recommended)", "The song plays to its end, then the ads, then the next song"),
            (AdStart.CutNext, "Exactly at its time, then the next song", "The song fades out at the time of the break"),
            (AdStart.CutResume, "Exactly at its time, then the same song goes on", "The song fades out, and goes on after the ads from where it was"),
        })
        {
            var r = AdUi.Radio(words, "adStart", tip, O.Start == start, () => { O.Start = start; wait.IsEnabled = start == AdStart.AfterSong; Save(); });
            r.Margin = new Thickness(0, 0, 0, 6);
            left.Children.Add(r);
            if (start == AdStart.AfterSong) left.Children.Add(Under(AdUi.Line(AdUi.Word("but wait no longer than", 24), wait, AdUi.Word("minutes"))));
        }
        wait.IsEnabled = O.Start == AdStart.AfterSong;
        left.Children.Add(Check("Ads also play while the player is stopped", "Off: a time that passes while it is stopped counts as missed", O.WhenStopped, on => O.WhenStopped = on));

        left.Children.Add(Ui.Caption("The sounds of a break"));
        left.Children.Add(Jingle("It opens with", () => O.OpenSound, (p, s) => (O.OpenSound, O.OpenSeconds) = (p, s)));
        left.Children.Add(Jingle("It closes with", () => O.CloseSound, (p, s) => (O.CloseSound, O.CloseSeconds) = (p, s)));
        left.Children.Add(Under(AdUi.Line(AdUi.Word("Mark a break longer than", 0), Number(O.MaxMinutes, 0, 60, v => O.MaxMinutes = v, "It plays all the same: you only see that it is long. 0: no limit"), AdUi.Word("minutes"))));

        left.Children.Add(Ui.Caption("When a play is missed"));
        left.Children.Add(Check("Play it later on the same day", "In another break of that day, or at a time of its own, well apart from the other plays of that ad", O.MakeUp, on => O.MakeUp = on));
        left.Children.Add(Under(AdUi.Line(AdUi.Word("The same ad not again within", 0), Number(O.ApartMinutes, 0, 120, v => O.ApartMinutes = v, "A late break and the next one: the ad does not play twice in a row"), AdUi.Word("minutes"))));

        left.Children.Add(Ui.Caption("The ad window and the list"));
        left.Children.Add(Under(AdUi.Line(AdUi.Word("Times to click from", 0), Number(O.FirstHour, 0, 23, v => O.FirstHour = v, "The first hour of the ad window"), AdUi.Word("to"),
            Number(O.LastHour, 1, 24, v => O.LastHour = v, "The hour where the times end (24: midnight). Any other time can still be typed"), AdUi.Word("o'clock"))));
        left.Children.Add(Under(AdUi.Line(AdUi.Word("Mark an ad when no more than", 0), Number(O.WarnDays, 0, 60, v => O.WarnDays = v, "It stands in amber in the list: “3 days left”"), AdUi.Word("days are left"))));

        left.Children.Add(Ui.Caption("The report"));
        var note = AdUi.Tip(AdUi.Box(O.ReportNote), "The line to sign, at the foot of the report for the company. Empty: none");
        Typed(note, () => O.ReportNote = (note.Text ?? "").Trim());
        left.Children.Add(Ui.Row("Under it", note, 90));
        left.Children.Add(AdUi.Colour(Ui.Text("The name and the logo of the station come from Settings › Station & look.", size: 11.5), "MutedBrush"));

        var right = new StackPanel { Margin = new Thickness(24, 0, 6, 0), Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        right.Children.Add(Ui.Caption("The fields of an ad", topMargin: 0));
        right.Children.Add(new AdFieldsPanel(ads, () => { }).Panel);

        var both = new WrapPanel();
        both.Children.Add(left);
        both.Children.Add(right);
        var bar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var close = Ui.Button("Close", (_, _) => Window!.Close(), minWidth: 90);
        close.Margin = new Thickness(0);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(AdUi.Colour(Ui.Text("Changes are saved by themselves.", size: 11.5), "MutedBrush"));
        var root = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = both, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 20, 0) });
        Window = AdUi.Win(owner, "Ads settings", 870, 730, root, WindowHelp.AdSettings);
        Window.MinWidth = 520;
        Window.MinHeight = 360;
        // (what is typed and not left yet counts too)
        Window.Closing += (_, _) => { foreach (var c in _commit) c(); };
    }

    private readonly List<Action> _commit = new();

    private void Save() => _ads.OptionsChanged();

    private static Control Under(Control e) { e.Margin = new Thickness(0, 0, 0, 8); return e; }

    private CheckBox Check(string text, string tip, bool on, Action<bool> set)
    {
        var c = AdUi.Check(text, tip, on, v => { set(v); Save(); });
        c.Margin = new Thickness(0, 2, 0, 8);
        return c;
    }

    /// <summary>What is typed counts when the box is left, at Enter, and when the window closes.</summary>
    private void Typed(TextBox box, Action take)
    {
        string last = box.Text ?? "";
        void Commit() { if ((box.Text ?? "") == last) return; take(); Save(); last = box.Text ?? ""; }
        box.LostFocus += (_, _) => Commit();
        AdUi.OnEnter(box, Commit);
        _commit.Add(Commit);
    }

    private TextBox Number(int now, int least, int most, Action<int> set, string tip)
    {
        var box = AdUi.Tip(AdUi.Short(now.ToString(), 48), tip);
        int kept = now;
        Typed(box, () => { kept = AdUi.Number(box, least, most, kept); set(kept); box.Text = kept.ToString(); });
        return box;
    }

    private Control Jingle(string label, Func<string> now, Action<string, double> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var word = AdUi.Word(label, 0);
        word.Width = 96;
        DockPanel.SetDock(word, Dock.Left);
        row.Children.Add(word);
        var name = Ui.Text("", wrap: false);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Button hear = null!, off = null!;
        void Show()
        {
            bool any = now().Length > 0;
            name.Text = any ? Path.GetFileNameWithoutExtension(now()) : "no sound";
            AdUi.Colour(name, any ? "TextBrush" : "MutedBrush");
            AdUi.Tip(name, now());
            hear.IsEnabled = off.IsEnabled = any;
        }
        hear = AdUi.IconBtn("headphones", "Pre-listen", () => _hear(now(), Path.GetFileNameWithoutExtension(now())));
        off = AdUi.IconBtn("x", "No sound here", () => { set("", 0); Save(); Show(); });
        var choose = AdUi.Small("Choose…", "A jingle or any other sound file: it plays at every break", async () =>
        {
            if (AdUi.OpenSounds(Window, label + "…", many: false).FirstOrDefault() is not { } path) return;
            set(path, await AdUi.LengthOf(path));
            Save();
            Show();
        });
        var buttons = AdUi.Line(choose, hear, off);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(name);
        Show();
        return row;
    }
}
