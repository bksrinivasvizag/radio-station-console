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

/// <summary>
/// The fields of the ad window: a tick for each one that is shown and for each one the report prints, their order, and new fields of
/// the user's own; the bin deletes one that is not needed. It stands in the ad window (Fields) and in the ads settings; a change counts at once, for every ad.
/// </summary>
public sealed class AdFieldsPanel
{
    private readonly AdService _ads;
    private readonly Action _changed;
    private readonly StackPanel _rows = new();
    private readonly DockPanel _gone = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _name = AdUi.Box("");
    private readonly ComboBox _kind = Ui.Combo(Enum.GetValues<AdFieldKind>(), AdFieldKind.Text, KindName);
    private readonly TextBox _choices = AdUi.Lines("", 56);
    private readonly StackPanel _choicePart = new() { Margin = new Thickness(0, 6, 0, 0) };

    public StackPanel Panel { get; } = new();

    public AdFieldsPanel(AdService ads, Action changed)
    {
        _ads = ads;
        _changed = changed;
        Panel.Children.Add(Row(Small("Tick what you need"), Small("Shown", centre: true), Small("Report", centre: true), null, null));
        Panel.Children.Add(_rows);
        Panel.Children.Add(_gone);
        var stay = Small("The title, sound files, dates and times always stay.");
        stay.Margin = new Thickness(0, 6, 0, 0);
        Panel.Children.Add(stay);

        Panel.Children.Add(Ui.Caption("Your own field", topMargin: 16));
        AdUi.Tip(_name, "Its name, as it stands in the ad window and on the report");
        AdUi.Tip(_kind, "What is typed in it");
        var add = AdUi.Small("Add", "Add this field to every ad", Add);
        add.Margin = new Thickness(6, 0, 0, 0);
        var line = new Grid();
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        _kind.Margin = new Thickness(6, 0, 0, 0);
        _kind.Width = 92;
        Grid.SetColumn(_kind, 1);
        Grid.SetColumn(add, 2);
        line.Children.Add(_name);
        line.Children.Add(_kind);
        line.Children.Add(add);
        Panel.Children.Add(line);
        _choicePart.Children.Add(Small("What can be chosen, one on each line"));
        _choicePart.Children.Add(_choices);
        Panel.Children.Add(_choicePart);
        _kind.SelectionChanged += (_, _) => KindUi();
        AdUi.OnEnter(_name, Add);
        KindUi();
        Render();
    }

    private void KindUi() => _choicePart.IsVisible = Ui.Picked<AdFieldKind>(_kind) == AdFieldKind.List;

    private static string KindName(AdFieldKind k) => k switch { AdFieldKind.YesNo => "Yes / no", AdFieldKind.Number => "Number", AdFieldKind.Date => "Date", AdFieldKind.List => "List", _ => "Text" };

    private static TextBlock Small(string text, bool centre = false)
    {
        var t = AdUi.Colour(Ui.Text(text, size: 11.5), "MutedBrush");
        if (centre) t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    private static Grid Row(Control name, Control shown, Control report, Control? more, Control? delete)
    {
        var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(46), new GridLength(46), new GridLength(26), new GridLength(26) }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        int i = 0;
        foreach (var e in new[] { name, shown, report, more, delete })
        {
            if (e != null) { Grid.SetColumn(e, i); g.Children.Add(e); }
            i++;
        }
        return g;
    }

    private void Render()
    {
        _rows.Children.Clear();
        foreach (var f in _ads.Options.Fields.Where(f => !f.Deleted))
        {
            var name = Ui.Text(f.Name, wrap: false);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            AdUi.Tip(name, f.IsOwn ? $"{f.Name} (your own field: {KindName(f.Kind).ToLowerInvariant()})" : f.Name);
            if (f.IsOwn) AdUi.Colour(name, "InfoBrush");
            var shown = AdUi.Check("", $"“{f.Name}” stands in the ad window", f.Shown, on => { f.Shown = on; Changed(); });
            var report = AdUi.Check("", $"“{f.Name}” is printed on the report", f.OnReport, on => { f.OnReport = on; Changed(); });
            shown.HorizontalAlignment = report.HorizontalAlignment = HorizontalAlignment.Center;
            Button more = null!;
            more = AdUi.IconBtn("more", "Move it up or down" + (f.IsOwn ? ", or rename it" : ""), () => Menu(more, f));
            Button delete = null!;
            delete = AdUi.IconBtn("trash", $"Delete the field “{f.Name}”", () => Delete(delete, f));
            _rows.Children.Add(Row(name, shown, report, more, delete));
        }

        var gone = _ads.Options.Fields.Where(f => f.Deleted).ToList();
        _gone.Children.Clear();
        _gone.IsVisible = gone.Count > 0;
        if (gone.Count == 0) return;
        Button back = null!;
        back = AdUi.Small("Put back…", "A deleted field stands in the ad window again", () => AdUi.Menu(back, gone.Select<AdField, (string, Action?)>(f => (f.Name, () => { _ads.PutBackField(f); _changed(); Render(); }))));
        DockPanel.SetDock(back, Dock.Right);
        back.Margin = new Thickness(6, 0, 0, 0);
        _gone.Children.Add(back);
        var names = Small("Deleted: " + string.Join(", ", gone.Select(f => f.Name)));
        names.VerticalAlignment = VerticalAlignment.Center;
        _gone.Children.Add(names);
    }

    private void Changed()
    {
        _ads.OptionsChanged();
        _changed();
    }

    private void Delete(Button at, AdField f)
    {
        int used = _ads.UsedIn(f);
        string ads = used == 1 ? "1 ad" : $"{used} ads";
        string ask = f.IsOwn ? $"Delete your field “{f.Name}” from every ad?" + (used > 0 ? $"\n\nWhat was typed in it ({ads}) is deleted with it. This can't be undone." : "")
            : used == 0 ? ""                                      // (nothing is lost, and it can be put back)
            : $"Delete the field “{f.Name}”?\n\nIt is filled in for {ads}. " + (f.Key is "place" or "most" ? "What is set there still counts" : "What was typed there is kept") + ", and you can put the field back here.";
        if (ask.Length > 0 && !Ui.Confirm(AdUi.WindowOf(at), ask)) return;
        _ads.DeleteField(f);
        _changed();
        Render();
    }

    private void Menu(Button at, AdField f)
    {
        var list = _ads.Options.Fields;
        var seen = list.Where(x => !x.Deleted).ToList();
        int i = seen.IndexOf(f);
        void Move(AdField to) { int at = list.IndexOf(to); list.Remove(f); list.Insert(at, f); Changed(); Render(); }
        var items = new List<(string, Action?)> { ("Move up", i > 0 ? () => Move(seen[i - 1]) : null), ("Move down", i < seen.Count - 1 ? () => Move(seen[i + 1]) : null) };
        var choices = f.Key == "type" ? _ads.Options.Types : f.Key == "business" ? _ads.Options.Businesses : f is { IsOwn: true, Kind: AdFieldKind.List } ? f.Choices : null;
        if (choices != null)
            items.Add(("What can be chosen…", () =>
            {
                if (AskLines(at, $"“{f.Name}”: what can be chosen", choices) is not { } now) return;
                choices.Clear();
                choices.AddRange(now);
                Changed();
            }));
        if (f.IsOwn)
        {
            items.Add(("Rename…", () =>
            {
                if (PromptWindow.Ask(AdUi.WindowOf(at), "Rename the field", "New name:", f.Name)?.Trim() is not { Length: > 0 } name) return;
                f.Name = name;
                Changed();
                Render();
            }));
        }
        AdUi.Menu(at, items);
    }

    /// <summary>A list to change, one on each line; null: cancelled.</summary>
    private static List<string>? AskLines(Control at, string title, IEnumerable<string> now)
    {
        var box = AdUi.Lines(string.Join("\n", now), 180);
        box.Margin = new Thickness(0, 6, 0, 0);
        List<string>? result = null;
        Window win = null!;
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(Ui.Text("One on each line:"));
        root.Children.Add(box);
        root.Children.Add(Ui.ButtonBar(Ui.Button("Cancel", (_, _) => win.Close(), minWidth: 80), Ui.Button("Save", (_, _) =>
        {
            result = Split(box.Text ?? "");
            win.Close();
        }, primary: true, minWidth: 80)));
        win = AdUi.Win(AdUi.WindowOf(at), title, 400, 330, root, WindowHelp.Prompt);
        AdUi.ShowDialog(win);
        return result is { Count: > 0 } ? result : null;
    }

    private static List<string> Split(string text)
        => text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    private void Add()
    {
        string name = (_name.Text ?? "").Trim();
        var kind = Ui.Picked<AdFieldKind>(_kind);
        var choices = kind == AdFieldKind.List ? Split(_choices.Text ?? "") : new();
        string? wrong = name.Length == 0 ? "Type a name for the field first."
            : _ads.Options.Fields.Any(f => string.Equals(f.Name, name, StringComparison.CurrentCultureIgnoreCase)) ? $"There is a field “{name}” already."
            : kind == AdFieldKind.List && choices.Count == 0 ? "Type what can be chosen, one on each line." : null;
        if (wrong != null) { Ui.Info(AdUi.WindowOf(_name), wrong); return; }
        _ads.Options.Fields.Add(new AdField { Key = "own-" + Guid.NewGuid().ToString("N")[..8], Name = name, IsOwn = true, Kind = kind, Choices = choices, Shown = true });
        _name.Text = _choices.Text = "";
        Changed();
        Render();
    }
}
