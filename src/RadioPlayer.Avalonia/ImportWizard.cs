using RadioPlayer.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Import into the library, in four steps: the folder, the files found (new and already known), how each category list is set
/// for the new tracks (from the subfolder name, the same value for all, from the genre tag, or left empty), and a last look.
/// </summary>
public sealed class ImportWizard
{
    private static readonly TrackKind[] Kinds = { TrackKind.Song, TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };
    private static readonly string[] StepNames = { "Folder", "Files", "Categories", "Import" };
    private const int GenreSample = 400;

    private readonly LibraryService _lib;
    private readonly Window _win;
    private readonly StackPanel _stepsBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 14, 18, 6) };
    private readonly ContentControl _body = new() { Margin = new Thickness(18, 8, 18, 0) };
    private readonly Button _back, _next;
    private int _step = 1;

    // step 1
    private readonly TextBox _folder = new();
    private readonly ComboBox _kind = Ui.Combo(Kinds, TrackKind.Song, LibraryDialogs.KindName);

    // step 2
    private string _scannedFolder = "";
    private List<string> _newFiles = new();
    private int _knownFiles;
    private bool _scanning;
    private CancellationTokenSource? _scanCts;

    // step 3
    private sealed class ListRow
    {
        public int List;
        public string Name = "";
        public ComboBox How = null!;
        public ComboBox Value = null!;
        public TextBlock Preview = null!;
    }
    private readonly List<ListRow> _rows = new();
    private TrackKind _rowsKind = (TrackKind)(-1);
    private readonly CheckBox _auto = new() { Content = "AUTO may pick them", IsChecked = true, Margin = new Thickness(0, 4, 0, 0) };
    private readonly CheckBox _bookmark = new() { Content = "Bookmark the new tracks, to find them quickly", Margin = new Thickness(0, 6, 0, 0) };
    private readonly CheckBox _skip = new() { Content = "Skip files already in the library", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    private Dictionary<string, string>? _genres;          // file → genre tag (the first files only)
    private int _genreVersion;            // goes up when the files change, so a read for older files is dropped
    private int _genreReading = -1;       // the version being read now (-1 = none)

    public LibraryDialogs.ImportRequest? Result { get; private set; }

    private ImportWizard(Window owner, LibraryService lib, string? startFolder)
    {
        _lib = lib;
        _folder.Text = startFolder ?? "";
        ToolTip.SetTip(_skip, "Ticked: tracks already in the library stay exactly as they are. Not ticked: their tags are read again (their categories are kept).");
        _back = Ui.Button("Back", (_, _) => Go(_step - 1), minWidth: 80);
        _next = Ui.Button("Next", (_, _) => Next(), primary: true, minWidth: 90);
        _next.IsDefault = true;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;

        var bar = new DockPanel { Margin = new Thickness(18, 10, 18, 14), LastChildFill = false };
        DockPanel.SetDock(cancel, Dock.Left);
        bar.Children.Add(cancel);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_back);
        right.Children.Add(_next);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);

        var root = new DockPanel();
        DockPanel.SetDock(_stepsBar, Dock.Top);
        root.Children.Add(_stepsBar);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });

        _win = Ui.Dialog(owner, "Import into the library", 680, 600, root);
        CornerHelp.Attach(_win, WindowHelp.Import);
        _win.MinHeight = 420;
        _win.Closed += (_, _) => _scanCts?.Cancel();
        cancel.Click += (_, _) => _win.Close(false);       // (Avalonia's IsCancel only clicks the button on Esc)
        _kind.SelectionChanged += (_, _) => ForgetGenres();
        Go(1);
    }

    public static LibraryDialogs.ImportRequest? Show(Window owner, LibraryService lib, string? startFolder)
    {
        var w = new ImportWizard(owner, lib, startFolder);
        return Ui.ShowDialog(w._win, owner) == true ? w.Result : null;
    }

    private TrackKind Kind => Ui.Picked<TrackKind>(_kind);
    private string Folder => (_folder.Text ?? "").Trim();
    private string KindWord(int n) => Kind switch
    {
        TrackKind.Song => n == 1 ? "song" : "songs",
        TrackKind.Jingle => n == 1 ? "jingle" : "jingles",
        TrackKind.Sweeper => n == 1 ? "sweeper" : "sweepers",
        _ => n == 1 ? "voice track" : "voice tracks"
    };

    // ------------------------------------------------------------------ steps

    private void ShowSteps()
    {
        _stepsBar.Children.Clear();
        for (int i = 1; i <= StepNames.Length; i++)
        {
            bool done = i < _step, now = i == _step;
            var num = new TextBlock { Text = done ? "✓" : i.ToString(), FontSize = 11, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            num.SetResourceReference(TextBlock.ForegroundProperty, now ? "OnAccentBrush" : done ? "AccentBrush" : "MutedBrush");
            var circle = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Child = num, Margin = new Thickness(0, 0, 7, 0) };
            circle.SetResourceReference(Border.BackgroundProperty, now ? "AccentBrush" : "Panel2Brush");
            var name = CategoryUi.Text(StepNames[i - 1], muted: !now, bold: now, wrap: false);
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0) };
            item.Children.Add(circle);
            item.Children.Add(name);
            _stepsBar.Children.Add(item);
        }
    }

    private void Go(int step)
    {
        _step = Math.Clamp(step, 1, StepNames.Length);
        ShowSteps();
        _back.IsEnabled = _step > 1;
        _next.Content = _step == StepNames.Length ? "Import" : "Next";
        _next.IsEnabled = true;
        _body.Content = _step switch
        {
            1 => FolderStep(),
            2 => FilesStep(),
            3 => CategoriesStep(),
            _ => ImportStep()
        };
    }

    private void Next()
    {
        switch (_step)
        {
            case 1:
                if (!Directory.Exists(Folder)) { Ui.Warn(_win, "Choose a folder that exists."); return; }
                break;
            case 2:
                if (_scanning) return;
                break;
            case 3:
                foreach (var r in _rows)
                    if (Ui.Picked<CategorizeBy>(r.How) == CategorizeBy.Fixed && (r.Value.SelectedItem as ComboItem<int>)?.Value is null or <= 0)
                    { Ui.Warn(_win, $"Choose a value for “{r.Name}”, or pick “Leave empty”."); return; }
                break;
            case 4:
                Result = new LibraryDialogs.ImportRequest(Folder, BuildOptions());
                _win.Close(true);
                return;
        }
        Go(_step + 1);
    }

    // ------------------------------------------------------------------ 1: folder

    private Control FolderStep()
    {
        Detach(_folder, _kind);
        var p = new StackPanel();
        p.Children.Add(CategoryUi.Section("Folder", 4));
        Info.AddTo(p, "Adds the audio files of a folder and its subfolders to the library. Tracks already in the library keep their categories and settings.");
        var browse = Ui.Button("Browse…", (_, _) =>
        {
            if (Ui.PickFolder(_win, null, Directory.Exists(Folder) ? Folder : null) is { } picked) _folder.Text = picked;
        });
        browse.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_folder);
        p.Children.Add(row);
        p.Children.Add(CategoryUi.Section("What are these files?"));
        Info.AddTo(p, "Songs have four category lists (Settings › Categories); jingles, sweepers and voice tracks have one list each.");
        _kind.HorizontalAlignment = HorizontalAlignment.Left;
        _kind.MinWidth = 180;
        p.Children.Add(_kind);
        return p;
    }

    // ------------------------------------------------------------------ 2: files

    private Control FilesStep()
    {
        var p = new StackPanel();
        var text = CategoryUi.Text("", size: 13);
        var list = new ListBox { Height = 300, Margin = new Thickness(0, 10, 0, 0) };
        p.Children.Add(text);
        p.Children.Add(list);

        void Show()
        {
            int n = _newFiles.Count;
            text.Text = n == 0 && _knownFiles == 0
                ? "No audio files were found in this folder."
                : $"{n:N0} new {KindWord(n)} · {_knownFiles:N0} file{(_knownFiles == 1 ? "" : "s")} already in the library";
            list.Items.Clear();
            foreach (var f in _newFiles.Take(500)) list.Items.Add(Path.GetRelativePath(Folder, f));
            if (n > 500) list.Items.Add($"… and {n - 500:N0} more");
            if (n == 0 && _knownFiles > 0)
                p.Children.Add(CategoryUi.Help("Every file is already in the library. Untick “Skip files already in the library” in the next step to read their tags again, or go back."));
        }

        if (string.Equals(_scannedFolder, Folder, StringComparison.OrdinalIgnoreCase) && !_scanning) { Show(); return p; }

        text.Text = "Looking for audio files…";
        _scanning = true;
        _next.IsEnabled = false;
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        string folder = Folder;
        Task.Run(() =>
        {
            var known = new HashSet<string>(_lib.AllPaths(), StringComparer.OrdinalIgnoreCase);
            var fresh = new List<string>();
            int old = 0;
            foreach (var f in LibraryService.EnumerateAudio(folder))
            {
                cts.Token.ThrowIfCancellationRequested();
                if (known.Contains(f)) old++; else fresh.Add(f);
            }
            fresh.Sort(StringComparer.CurrentCultureIgnoreCase);
            return (fresh, old);
        }, cts.Token).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested) return;
            _scanning = false;
            if (t.IsFaulted)
            {
                text.Text = "The folder could not be read: " + (t.Exception?.InnerException?.Message ?? "unknown error");
                if (_step == 2) _next.IsEnabled = false;
                return;
            }
            (_newFiles, _knownFiles) = t.Result;
            _scannedFolder = folder;
            ForgetGenres();
            if (_step == 2) { _next.IsEnabled = true; Show(); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return p;
    }

    // ------------------------------------------------------------------ 3: categories

    private Control CategoriesStep()
    {
        var p = new StackPanel();
        int n = _newFiles.Count;
        var lists = _lib.GetCategoryLists();
        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap };
        intro.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        intro.Inlines = new InlineCollection
        {
            new Run(Kind == TrackKind.Song ? "Set the four lists for the " : "Set the categories for the "),
            new Run($"{n:N0} new {KindWord(n)}") { FontWeight = FontWeight.SemiBold },
            new Run(". Each list can take one value for all, a value from the folder or tag, or stay empty."),
        };
        p.Children.Add(intro);

        if (_rowsKind != Kind)
        {
            _rows.Clear();
            _rowsKind = Kind;
            var cats = _lib.GetCategories(Kind);
            foreach (int list in Kind == TrackKind.Song ? Enumerable.Range(1, CategoryList.Count) : new[] { 1 })
            {
                var values = cats.Where(c => (Kind == TrackKind.Song ? c.List : 1) == list).ToList();
                var def = values.FirstOrDefault(v => v.IsDefault);
                var row = new ListRow
                {
                    List = list,
                    Name = Kind == TrackKind.Song ? CategoryUi.ListName(lists, list) : "Categories",
                    How = Ui.Combo(new[] { CategorizeBy.SubfolderName, CategorizeBy.Fixed, CategorizeBy.GenreTag, CategorizeBy.Leave },
                                   def != null ? CategorizeBy.Fixed : CategorizeBy.Leave, HowText),
                    Value = new ComboBox { MinWidth = 150, Margin = new Thickness(8, 0, 0, 0) },
                    Preview = CategoryUi.Text("", muted: true, size: 12)
                };
                FillValues(row, def?.Id ?? 0);
                var r = row;
                row.How.SelectionChanged += (_, _) => { ShowRow(r); };
                row.Value.SelectionChanged += (_, _) =>
                {
                    // (the new value's name is asked once the drop-down has closed: a dialog opened inside its own selection
                    // change would leave the list changing under it)
                    if ((r.Value.SelectedItem as ComboItem<int>)?.Value == -1) Dispatcher.UIThread.Post(() => NewValue(r));
                    else ShowRow(r);
                };
                _rows.Add(row);
            }
        }

        foreach (var r in _rows)
        {
            Detach(r.How, r.Value, r.Preview);
            var card = new StackPanel();
            var line = new DockPanel();
            var label = CategoryUi.Text(r.Name, bold: true, wrap: false);
            label.Width = 110;
            DockPanel.SetDock(label, Dock.Left);
            line.Children.Add(label);
            var fields = new StackPanel { Orientation = Orientation.Horizontal };
            r.How.MinWidth = 200;
            fields.Children.Add(r.How);
            fields.Children.Add(r.Value);
            line.Children.Add(fields);
            card.Children.Add(line);
            r.Preview.Margin = new Thickness(110, 5, 0, 0);
            card.Children.Add(r.Preview);
            p.Children.Add(CategoryUi.Card(card, new Thickness(0, 12, 0, 0)));
            ShowRow(r);
        }

        p.Children.Add(new Border { Height = 10 });
        Detach(_auto, _bookmark, _skip);
        if (!LibraryDialogs.Hidden(LibraryDialogs.OptImportAuto))
        {
            _auto.Margin = new Thickness(0, 4, 0, 0);
            p.Children.Add(_auto);
            Info.AddTo(p, "Not ticked: AUTO and the clocks never pick the new tracks; they can be played by hand.");
        }
        if (!LibraryDialogs.Hidden(LibraryDialogs.OptImportBookmark)) p.Children.Add(_bookmark);
        if (!LibraryDialogs.Hidden(LibraryDialogs.OptImportSkip)) p.Children.Add(_skip);
        return p;
    }

    /// <summary>
    /// The page is built again on Back / Next: take the kept controls out of the old page first. (A control has one parent:
    /// a panel holds it among its children, a content control / presenter as its content, a decorator such as a border as its child.)
    /// </summary>
    private static void Detach(params Control[] items)
    {
        foreach (var e in items)
            switch (e.Parent)
            {
                case Panel panel: panel.Children.Remove(e); break;
                case ContentControl cc when ReferenceEquals(cc.Content, e): cc.Content = null; break;
                case Decorator d when ReferenceEquals(d.Child, e): d.Child = null; break;
                case ContentPresenter cp when ReferenceEquals(cp.Content, e): cp.Content = null; break;
            }
    }

    private static string HowText(CategorizeBy b) => b switch
    {
        CategorizeBy.SubfolderName => "From the subfolder name",
        CategorizeBy.Fixed => "Same for all",
        CategorizeBy.GenreTag => "From the genre tag",
        _ => "Leave empty"
    };

    private void FillValues(ListRow r, int select)
    {
        var values = _lib.GetCategoryTree(Kind).Rows.Where(c => (Kind == TrackKind.Song ? c.Category.List : 1) == r.List).ToList();
        CategoryUi.Long(r.Value);
        r.Value.Items.Clear();
        r.Value.DisplayMemberBinding = new Binding(nameof(ComboItem<int>.Text));
        r.Value.Items.Add(new ComboItem<int>(0, "(choose)"));
        foreach (var v in values) r.Value.Items.Add(new ComboItem<int>(v.Category.Id, v.Path));
        r.Value.Items.Add(new ComboItem<int>(-1, "+ New value…"));
        r.Value.SelectedItem = r.Value.Items.OfType<ComboItem<int>>().FirstOrDefault(i => i.Value == select) ?? r.Value.Items[0];
    }

    private void NewValue(ListRow r)
    {
        var name = CategoryUi.AskName(_win, _lib, "New value", $"New value for “{r.Name}”:", Kind, r.List);
        if (name == null) { r.Value.SelectedIndex = 0; return; }
        var siblings = _lib.GetCategories(Kind).Where(c => (Kind == TrackKind.Song ? c.List : 1) == r.List && c.ParentId == 0);
        var c = _lib.AddCategory(name, Kind, CategoryUi.NextColor(siblings), r.List);
        FillValues(r, c.Id);
        ShowRow(r);
    }

    private void ShowRow(ListRow r)
    {
        var how = Ui.Picked<CategorizeBy>(r.How);
        r.Value.IsVisible = how == CategorizeBy.Fixed;
        r.Preview.Text = how switch
        {
            CategorizeBy.SubfolderName => SubfolderPreview(r),
            CategorizeBy.GenreTag => GenrePreview(r),
            CategorizeBy.Fixed => (r.Value.SelectedItem as ComboItem<int>) is { Value: > 0 } v
                ? $"All {_newFiles.Count:N0} new {KindWord(_newFiles.Count)} get “{v.Text}”."
                : "Choose the value.",
            _ => "—"
        };
    }

    private Dictionary<string, Category> ValuesByName(ListRow r)
        => _lib.GetCategories(Kind).Where(c => (Kind == TrackKind.Song ? c.List : 1) == r.List).OrderBy(c => c.ParentId != 0)      // (a main category first)
               .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private string SubfolderPreview(ListRow r)
    {
        var names = new List<string>();
        int loose = 0;
        foreach (var f in _newFiles)
        {
            var n = LibraryService.FirstSubfolder(Folder, f);
            if (n == null) { loose++; continue; }
            if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        }
        if (names.Count == 0) return "The new files are not in subfolders, so this list stays empty.";
        var known = ValuesByName(r);
        string map = string.Join(" · ", names.Take(4).Select(n => $"{n} → {(known.TryGetValue(n, out var c) ? c.Name : n)}")) + (names.Count > 4 ? " · …" : "");
        var fresh = names.Where(n => !known.ContainsKey(n)).ToList();
        string add = fresh.Count == 0 ? "" : $"\n{fresh.Count} new value{(fresh.Count == 1 ? "" : "s")} will be added: " +
                     string.Join(", ", fresh.Take(5).Select(n => $"“{n}”")) + (fresh.Count > 5 ? $" and {fresh.Count - 5} more" : "");
        string rest = loose == 0 ? "" : $"\n{loose:N0} file{(loose == 1 ? "" : "s")} directly in the folder stay{(loose == 1 ? "s" : "")} empty.";
        return map + add + rest;
    }

    private string GenrePreview(ListRow r)
    {
        const string rule = "Tags that match no value are left empty.";
        if (_genres == null)
        {
            ReadGenres();
            return rule + " Reading the tags…";
        }
        var known = ValuesByName(r);
        int sample = _genres.Count, matched = 0;
        var shown = new List<string>();
        foreach (var g in _genres.Values)
        {
            if (LibraryService.GenreName(g) is not { } name) continue;
            if (known.TryGetValue(name, out var c))
            {
                matched++;
                if (shown.Count < 4 && !shown.Contains(name, StringComparer.OrdinalIgnoreCase)) shown.Add(c.Name);
            }
        }
        string of = sample < _newFiles.Count ? $" (of the first {sample:N0} files)" : "";
        return $"{rule} {matched:N0} of {sample:N0} files match a value{of}" + (shown.Count > 0 ? ": " + string.Join(", ", shown) : "") + ".";
    }

    private void ForgetGenres()
    {
        _genres = null;
        _genreVersion++;
    }

    private void ReadGenres()
    {
        if (_genreReading == _genreVersion) return;      // (already reading these files)
        int version = _genreReading = _genreVersion;
        var files = _newFiles.Take(GenreSample).ToList();
        Task.Run(() =>
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                try { map[f] = TrackInfo.Read(f).Genre ?? ""; }
                catch { map[f] = ""; }
            }
            return map;
        }).ContinueWith(t =>
        {
            if (version != _genreVersion) return;           // other files since: a newer read gives the answer
            _genreReading = -1;
            _genres = t.IsFaulted ? new Dictionary<string, string>() : t.Result;
            foreach (var r in _rows) if (Ui.Picked<CategorizeBy>(r.How) == CategorizeBy.GenreTag) ShowRow(r);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ------------------------------------------------------------------ 4: import

    private Control ImportStep()
    {
        var p = new StackPanel();
        int n = _newFiles.Count;
        p.Children.Add(CategoryUi.Text($"Ready to import from {Folder}", bold: true));
        p.Children.Add(new Border { Height = 8 });
        var lines = new List<string>
        {
            n == 0 ? $"No new {KindWord(2)} to add." : $"{n:N0} new {KindWord(n)} will be added.",
            _skip.IsChecked == true || _knownFiles == 0 ? "" : $"The tags of the {_knownFiles:N0} file{(_knownFiles == 1 ? "" : "s")} already in the library are read again (their categories stay)."
        };
        foreach (var r in _rows)
        {
            var how = Ui.Picked<CategorizeBy>(r.How);
            string what = how switch
            {
                CategorizeBy.SubfolderName => "from the subfolder name" + (SubfolderPreview(r).Contains("will be added") ? " (new values are added)" : ""),
                CategorizeBy.Fixed => $"“{(r.Value.SelectedItem as ComboItem<int>)?.Text}” for all",
                CategorizeBy.GenreTag => "from the genre tag (only tags that match a value)",
                _ => "left empty"
            };
            lines.Add($"{r.Name}: {what}");
        }
        lines.Add(_auto.IsChecked == true ? "AUTO may pick them." : "AUTO and the clocks will not pick them; they can be played by hand.");
        if (_bookmark.IsChecked == true) lines.Add("They are bookmarked.");
        foreach (var l in lines.Where(l => l.Length > 0))
        {
            var t = CategoryUi.Text("•  " + l, size: 13);
            t.Margin = new Thickness(0, 0, 0, 4);
            p.Children.Add(t);
        }
        p.Children.Add(CategoryUi.Help("The folder becomes a library folder if it is not one yet. The import runs in the background; the Library shows its progress.", 10));
        return p;
    }

    private ImportOptions BuildOptions()
    {
        var lists = new Dictionary<int, ListImport>();
        foreach (var r in _rows)
        {
            var how = Ui.Picked<CategorizeBy>(r.How);
            lists[r.List] = new ListImport
            {
                By = how,
                CategoryId = how == CategorizeBy.Fixed ? Math.Max(0, (r.Value.SelectedItem as ComboItem<int>)?.Value ?? 0) : 0,
                AddNewValues = how != CategorizeBy.GenreTag
            };
        }
        return new ImportOptions
        {
            Kind = Kind,
            Lists = lists,
            AutoPick = _auto.IsChecked == true,
            Bookmark = _bookmark.IsChecked == true,
            SkipKnown = _skip.IsChecked == true
        };
    }
}
