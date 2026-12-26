using RadioPlayer.Controls;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>The dialogs of the Jazler-style library: edit one track, change many, manage categories, import a folder.</summary>
public static class LibraryDialogs
{
    public static string KindName(TrackKind k) => k switch
    {
        TrackKind.Song => "Songs",
        TrackKind.Jingle => "Jingles",
        TrackKind.Sweeper => "Sweepers",
        TrackKind.VoiceTrack => "Voice tracks",
        _ => k.ToString()
    };

    private static readonly TrackKind[] Kinds = { TrackKind.Song, TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };

    // Settings › Show / hide (group "Library dialogs"). A hidden tickbox keeps its value: the track's own, or the default.
    public const string OptTrackAuto = "Edit track: AUTO may pick it";
    public const string OptTrackBookmark = "Edit track: Bookmarked";
    public const string OptMassAuto = "Change selected: AUTO may pick them";
    public const string OptMassBookmark = "Change selected: Bookmarked";
    public const string OptImportAuto = "Import: AUTO may pick them";
    public const string OptImportBookmark = "Import: Bookmark the new tracks";
    public const string OptImportSkip = "Import: Skip files already in the library";
    public static readonly string[] ShowHideOptions =
        { OptTrackAuto, OptTrackBookmark, OptMassAuto, OptMassBookmark, OptImportAuto, OptImportBookmark, OptImportSkip };
    /// <summary>True when the part with this label is hidden in Settings › Show / hide.</summary>
    public static Func<string, bool> Hidden { get; set; } = _ => false;

    private static TextBox Small(string text, double width = 64) => new() { Text = text, Width = width, HorizontalAlignment = HorizontalAlignment.Left };

    // ============================================================== one track

    public static bool EditTrack(Window owner, LibraryService lib, LibraryTrack t)
    {
        var title = new TextBox { Text = t.Title };
        var artist = new TextBox { Text = t.Artist };
        var album = new TextBox { Text = t.Album };
        var year = new TextBox { Text = t.Year == 0 ? "" : t.Year.ToString(), Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        var genre = new TextBox { Text = t.Genre };
        var kind = Ui.Combo(Kinds, t.Kind, KindName);
        var picker = new CategoryPicker(lib);
        IReadOnlyList<int> own = t.CategoryIds.Count > 0 ? t.CategoryIds : t.CategoryId != 0 ? new List<int> { t.CategoryId } : new List<int>();
        picker.Load(t.Kind, own);
        kind.SelectionChanged += (_, _) =>
        {
            var k = Ui.Picked<TrackKind>(kind);
            if (k != picker.Kind) picker.Load(k, k == t.Kind ? own : Array.Empty<int>());   // (back to its own kind: its own categories again)
        };

        var enabled = new CheckBox { Content = "Enabled", IsChecked = t.Enabled, FontWeight = FontWeight.SemiBold };
        var autoPick = new CheckBox { Content = "AUTO may pick it", IsChecked = t.AutoPick, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
        var bookmark = new CheckBox { Content = "Bookmarked", IsChecked = t.Bookmarked, Margin = new Thickness(0, 10, 0, 0) };
        var repHours = Small(t.RepeatHours.ToString());
        var repDays = Small(t.RepeatDays.ToString());
        var from = Small(t.AvailableFrom?.ToString("yyyy-MM-dd") ?? "", 110);
        var to = Small(t.AvailableTo?.ToString("yyyy-MM-dd") ?? "", 110);
        var comment = new TextBox { Text = t.Comment, AcceptsReturn = true, Height = 54, TextWrapping = TextWrapping.Wrap };
        var linked = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(t.Artist) ? "" : string.Join(", ", lib.GetLinkedArtists(t.Artist)),
        };
        ToolTip.SetTip(linked, "Artists that must not be played close to this one (for example a duo's solo careers), separated by commas");

        // time-slot blocking
        var blocks = new List<TimeBlock>(t.Blocks);
        var blockList = new ListBox { Height = 68 };
        void RefreshBlocks() { blockList.Items.Clear(); foreach (var b in blocks) blockList.Items.Add(b.ToString()); }
        RefreshBlocks();
        var dayBoxes = new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" }
            .Select((n, i) => new CheckBox { Content = n, Tag = (DayFlags)(1 << i), IsChecked = true, Margin = new Thickness(0, 0, 8, 0) }).ToList();
        var blockFrom = Small("0", 40);
        var blockTo = Small("24", 40);
        var addBlock = Ui.Button("Block", (_, _) =>
        {
            if (!int.TryParse(blockFrom.Text, out int f) || !int.TryParse(blockTo.Text, out int e) || f < 0 || f > 23 || e < 1 || e > 24)
            { Ui.Warn(owner, "Hours must be 0 to 23 for the start and 1 to 24 for the end."); return; }
            var days = dayBoxes.Where(c => c.IsChecked == true).Aggregate(DayFlags.None, (a, c) => a | (DayFlags)c.Tag!);
            if (days == DayFlags.None) { Ui.Warn(owner, "Tick at least one day."); return; }
            blocks.Add(new TimeBlock { Days = days, FromHour = f, ToHour = e });
            RefreshBlocks();
        });
        var removeBlock = Ui.Button("Remove", (_, _) =>
        {
            if (blockList.SelectedIndex >= 0) { blocks.RemoveAt(blockList.SelectedIndex); RefreshBlocks(); }
        });
        var dayRow = new WrapPanel();
        foreach (var d in dayBoxes) dayRow.Children.Add(d);
        var hourRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        hourRow.Children.Add(CategoryUi.Text("from hour ", muted: true));
        hourRow.Children.Add(blockFrom);
        hourRow.Children.Add(CategoryUi.Text("  to hour ", muted: true));
        hourRow.Children.Add(blockTo);
        hourRow.Children.Add(new Border { Width = 12 });
        hourRow.Children.Add(addBlock);
        hourRow.Children.Add(removeBlock);

        var form = new StackPanel { Margin = new Thickness(18) };
        string len = t.Duration > TimeSpan.Zero ? " · " + (t.Duration.TotalHours >= 1 ? t.Duration.ToString(@"h\:mm\:ss") : t.Duration.ToString(@"m\:ss")) : "";
        form.Children.Add(CornerHelp.Room(CategoryUi.Text(System.IO.Path.GetFileName(t.Path) + len, muted: true, size: 12)));
        form.Children.Add(Ui.Row("Title", title, 130));
        form.Children.Add(Ui.Row("Artist", artist, 130));
        form.Children.Add(Ui.Row("Album", album, 130));
        form.Children.Add(Ui.Row("Year", year, 130));
        form.Children.Add(Ui.Row("Genre", genre, 130));

        form.Children.Add(CategoryUi.Section("Categories", 12));
        form.Children.Add(Ui.Row("Kind", kind, 130));
        form.Children.Add(picker.Panel);

        form.Children.Add(CategoryUi.Section("Who may play it", 10));
        form.Children.Add(enabled);
        Info.AddTo(form, "Can be played by hand from the Library. Off = frozen: greyed, and never picked by AUTO.");
        if (!Hidden(OptTrackAuto))
        {
            form.Children.Add(autoPick);
            Info.AddTo(form, "Untick to keep it out of AUTO and the clocks, while it stays playable by hand.");
        }
        if (!Hidden(OptTrackBookmark)) form.Children.Add(bookmark);

        // rest and limits: a summary line; the fields open on "Change…"
        form.Children.Add(CategoryUi.Section("Rest and limits", 14));
        var summary = CategoryUi.Text(RestSummary(t), muted: true, size: 12);
        var change = CategoryUi.Small("Change…", (_, _) => { });
        change.Margin = new Thickness(10, 0, 0, 0);
        var sumRow = new DockPanel();
        DockPanel.SetDock(change, Dock.Right);
        sumRow.Children.Add(change);
        sumRow.Children.Add(summary);
        form.Children.Add(sumRow);
        var limits = new StackPanel { Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
        var rep = new StackPanel { Orientation = Orientation.Horizontal };
        rep.Children.Add(repHours); rep.Children.Add(CategoryUi.Text("  hours  ", muted: true));
        rep.Children.Add(repDays); rep.Children.Add(CategoryUi.Text("  days   (0 and 0 = automatic)", muted: true));
        limits.Children.Add(Ui.Row("Rest after playing", rep, 130));
        var avail = new StackPanel { Orientation = Orientation.Horizontal };
        avail.Children.Add(from); avail.Children.Add(CategoryUi.Text("   until   ", muted: true)); avail.Children.Add(to);
        limits.Children.Add(Ui.Row("Dates (yyyy-mm-dd)", avail, 130));
        limits.Children.Add(Ui.Row("Never at these times", blockList, 130));
        limits.Children.Add(Ui.Row("", dayRow, 130, bottom: 0));
        limits.Children.Add(Ui.Row("", hourRow, 130));
        limits.Children.Add(Ui.Row("Linked artists", linked, 130));
        limits.Children.Add(Ui.Row("Comment", comment, 130));
        form.Children.Add(limits);
        change.Click += (_, _) =>
        {
            bool open = !limits.IsVisible;
            limits.IsVisible = open;
            change.Content = open ? "Hide" : "Change…";
        };
        if (t.Comment.Length > 0 || lib.GetLinkedArtists(t.Artist).Count > 0) { limits.IsVisible = true; change.Content = "Hide"; }

        var ok = Ui.Button("Save", null, primary: true, minWidth: 90);
        ok.IsDefault = false;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;
        var root = new DockPanel { Margin = new Thickness(0) };
        var bar = Ui.ButtonBar(cancel, ok);
        bar.Margin = new Thickness(18, 8, 18, 14);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var win = Ui.Dialog(owner, "Edit track", 600, 780, root);
        CornerHelp.Attach(win, WindowHelp.EditTrack);
        cancel.Click += (_, _) => win.Close(false);        // (Avalonia's IsCancel only clicks the button on Esc)
        ok.Click += (_, _) =>
        {
            if (!int.TryParse(repHours.Text, out int rh) || !int.TryParse(repDays.Text, out int rd) || rh < 0 || rd < 0)
            { Ui.Warn(win, "Rest after playing needs whole numbers, 0 or more."); return; }
            if (!TryDate(from.Text, out var af) || !TryDate(to.Text, out var at))
            { Ui.Warn(win, "Dates are written yyyy-mm-dd, or left empty for no limit."); return; }
            uint y = 0;
            string yearText = (year.Text ?? "").Trim();
            if (yearText.Length > 0 && (!uint.TryParse(yearText, out y) || y > 9999))
            { Ui.Warn(win, "The year is a number such as 2019, or empty."); return; }

            t.Title = (title.Text ?? "").Trim();
            t.Artist = (artist.Text ?? "").Trim();
            t.Album = (album.Text ?? "").Trim();
            t.Year = y;
            t.Genre = (genre.Text ?? "").Trim();
            t.Kind = Ui.Picked<TrackKind>(kind);
            t.CategoryIds = picker.Selected;
            t.CategoryId = t.CategoryIds.FirstOrDefault();
            t.Enabled = enabled.IsChecked == true;
            t.AutoPick = autoPick.IsChecked == true;
            t.Bookmarked = bookmark.IsChecked == true;
            t.RepeatHours = rh;
            t.RepeatDays = rd;
            t.AvailableFrom = af;
            t.AvailableTo = at;
            t.Blocks = blocks;
            t.Comment = (comment.Text ?? "").Trim();
            win.Close(true);
        };
        if (Ui.ShowDialog(win, owner) != true) return false;

        lib.Update(t);
        if (!string.IsNullOrWhiteSpace(t.Artist))
        {
            var names = (linked.Text ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                           .Where(n => !n.Equals(t.Artist, StringComparison.OrdinalIgnoreCase));
            lib.SetLinkedArtists(t.Artist, names);
        }
        return true;
    }

    private static T Indent<T>(T e) where T : Control
    {
        e.Margin = new Thickness(22, e.Margin.Top, 0, 0);
        return e;
    }

    /// <summary>"Rest after playing: automatic · Blocked hours: none · Dates: no limit".</summary>
    private static string RestSummary(LibraryTrack t)
    {
        string rest = t.RepeatHours == 0 && t.RepeatDays == 0 ? "automatic"
            : string.Join(" ", new[] { t.RepeatDays > 0 ? $"{t.RepeatDays} day{(t.RepeatDays == 1 ? "" : "s")}" : "", t.RepeatHours > 0 ? $"{t.RepeatHours} h" : "" }.Where(s => s.Length > 0));
        string blocked = t.Blocks.Count == 0 ? "none" : t.Blocks.Count == 1 ? t.Blocks[0].ToString() : $"{t.Blocks.Count} blocks";
        string dates = t.AvailableFrom == null && t.AvailableTo == null ? "no limit"
            : $"{t.AvailableFrom?.ToString("d MMM yyyy") ?? "…"} to {t.AvailableTo?.ToString("d MMM yyyy") ?? "…"}";
        return $"Rest after playing: {rest} · Blocked hours: {blocked} · Dates: {dates}";
    }

    private static bool TryDate(string? text, out DateTime? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        value = d;
        return true;
    }

    // ============================================================== many tracks

    /// <param name="kind">The kind of the selected tracks (their categories are that kind's); null when the selection mixes kinds.</param>
    public static TrackPatch? MassChange(Window owner, LibraryService lib, int count, TrackKind? kind)
    {
        var kindOn = new CheckBox { Content = "Kind", VerticalAlignment = VerticalAlignment.Center };
        var kindBox = Ui.Combo(Kinds, kind ?? TrackKind.Song, KindName);
        var picker = new CategoryPicker(lib, ticks: true) { LabelWidth = 170 };
        picker.Load(kind ?? TrackKind.Song, Array.Empty<int>());
        kindBox.SelectionChanged += (_, _) => picker.Load(Ui.Picked<TrackKind>(kindBox), Array.Empty<int>());
        var enOn = new CheckBox { Content = "Enabled", VerticalAlignment = VerticalAlignment.Center };
        var en = Ui.Combo(new[] { true, false }, true, v => v ? "Yes, enabled" : "No, frozen");
        var autoOn = new CheckBox { Content = "AUTO may pick them", VerticalAlignment = VerticalAlignment.Center };
        var auto = Ui.Combo(new[] { true, false }, true, v => v ? "Yes" : "No: by hand only");
        var bmOn = new CheckBox { Content = "Bookmarked", VerticalAlignment = VerticalAlignment.Center };
        var bm = Ui.Combo(new[] { true, false }, true, v => v ? "Yes" : "No");
        var repOn = new CheckBox { Content = "Rest after playing", VerticalAlignment = VerticalAlignment.Center };
        var rh = Small("0", 50);
        var rd = Small("0", 50);
        var rep = new StackPanel { Orientation = Orientation.Horizontal };
        rep.Children.Add(rh); rep.Children.Add(CategoryUi.Text("  hours  ", muted: true));
        rep.Children.Add(rd); rep.Children.Add(CategoryUi.Text("  days", muted: true));
        void Tick(CheckBox on, SelectingItemsControl field) => field.SelectionChanged += (_, _) => on.IsChecked = true;
        Tick(kindOn, kindBox); Tick(enOn, en); Tick(autoOn, auto); Tick(bmOn, bm);
        // (Avalonia also says "changed" once for the first text, after the window is up: only another text counts)
        rh.TextChanged += (_, _) => { if (rh.Text != "0") repOn.IsChecked = true; };
        rd.TextChanged += (_, _) => { if (rd.Text != "0") repOn.IsChecked = true; };

        var form = new StackPanel { Margin = new Thickness(18) };
        form.Children.Add(CornerHelp.Room(CategoryUi.Text($"Change {count:N0} selected track{(count == 1 ? "" : "s")}. Only the ticked items are changed.", muted: true)));
        if (kind == null)
            form.Children.Add(CategoryUi.Warn("The selection has tracks of different kinds: categories are changed only if you also set the kind."));
        form.Children.Add(new Border { Height = 10 });
        void Add(CheckBox on, Control field)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(on);
            Grid.SetColumn(field, 1);
            g.Children.Add(field);
            form.Children.Add(g);
        }
        Add(kindOn, kindBox);
        form.Children.Add(picker.Panel);
        Add(enOn, en);
        if (!Hidden(OptMassAuto)) Add(autoOn, auto);
        if (!Hidden(OptMassBookmark)) Add(bmOn, bm);
        Add(repOn, rep);

        var ok = Ui.Button("Apply", null, primary: true, minWidth: 90);
        ok.IsDefault = true;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;
        form.Children.Add(Ui.ButtonBar(cancel, ok));

        var win = Ui.Dialog(owner, "Change selected tracks", 600, 420, new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, resizable: true);
        CornerHelp.Attach(win, WindowHelp.EditTracks);
        win.SizeToContent = SizeToContent.Height;
        win.MaxHeight = 760;
        cancel.Click += (_, _) => win.Close(false);
        TrackPatch? result = null;
        ok.Click += (_, _) =>
        {
            var p = new TrackPatch();
            if (kindOn.IsChecked == true) p.Kind = Ui.Picked<TrackKind>(kindBox);
            if (picker.AnyTicked)
            {
                if (kind == null && p.Kind == null) { Ui.Warn(win, "The selected tracks are of different kinds. Tick Kind too, so they all get the same kind and its categories."); return; }
                if (picker.Kind != (p.Kind ?? kind))
                { Ui.Warn(win, $"The categories ticked are those of {KindName(picker.Kind).ToLowerInvariant()}. Tick Kind as well, or set the kind back and choose the categories again."); return; }
                picker.FillPatch(p);
            }
            if (enOn.IsChecked == true) p.Enabled = Ui.Picked<bool>(en);
            if (autoOn.IsChecked == true) p.AutoPick = Ui.Picked<bool>(auto);
            if (bmOn.IsChecked == true) p.Bookmarked = Ui.Picked<bool>(bm);
            if (repOn.IsChecked == true)
            {
                if (!int.TryParse(rh.Text, out int h) || !int.TryParse(rd.Text, out int d) || h < 0 || d < 0)
                { Ui.Warn(win, "Rest after playing needs whole numbers, 0 or more."); return; }
                p.RepeatHours = h; p.RepeatDays = d;
            }
            // (a new kind drops the old kind's categories: LibraryService.MassUpdate does that per track)
            if (p.Kind == null && p.CategoryId == null && p.SetLists == null && p.AddCategories == null && p.Enabled == null && p.AutoPick == null
                && p.Bookmarked == null && p.RepeatHours == null)
            { Ui.Info(win, "Tick what you want to change."); return; }
            result = p;
            win.Close(true);
        };
        return Ui.ShowDialog(win, owner) == true ? result : null;
    }

    /// <summary>Right-click › Set Type… (or another list): one list for the selected songs.</summary>
    public static TrackPatch? SetList(Window owner, LibraryService lib, int list, int count)
    {
        var picker = new CategoryPicker(lib, ticks: true, onlyList: list) { LabelWidth = 110 };
        picker.Load(TrackKind.Song, Array.Empty<int>());
        string name = picker.NameOf(list);
        var form = new StackPanel { Margin = new Thickness(18) };
        form.Children.Add(CornerHelp.Room(CategoryUi.Text($"Set “{name}” for {count:N0} selected song{(count == 1 ? "" : "s")}. Leave it empty to clear it.", muted: true)));
        form.Children.Add(new Border { Height = 10 });
        form.Children.Add(picker.Panel);
        if (picker.MaxOf(list) > 1)
            form.Children.Add(CategoryUi.Help($"A song keeps at most {picker.MaxOf(list)} values of “{name}”; with “add to theirs”, the ones it has come first.", 0));
        var ok = Ui.Button("Apply", null, primary: true, minWidth: 90);
        ok.IsDefault = true;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;
        form.Children.Add(Ui.ButtonBar(cancel, ok));
        var win = Ui.Dialog(owner, $"Set {name}", 520, 260, form, resizable: false);
        CornerHelp.Attach(win, WindowHelp.SetList);
        win.SizeToContent = SizeToContent.Height;
        cancel.Click += (_, _) => win.Close(false);
        TrackPatch? result = null;
        ok.Click += (_, _) =>
        {
            var p = new TrackPatch();
            picker.FillPatch(p, all: true);     // (the one list is always applied, ticked or not)
            result = p;
            win.Close(true);
        };
        return Ui.ShowDialog(win, owner) == true ? result : null;
    }

    // ============================================================== import

    public sealed record ImportRequest(string Folder, ImportOptions Options);

    /// <summary>The import wizard: folder, files, categories, import.</summary>
    public static ImportRequest? Import(Window owner, LibraryService lib, string? startFolder = null)
        => ImportWizard.Show(owner, lib, startFolder);
}
