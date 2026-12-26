using RadioPlayer.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Folders in the playlist, as BK Audio Player: a folder dropped on the playlist (from Windows Explorer or the Library's folder
/// list) asks "Add as a folder — plays some songs in turn" or "Add all the songs". A folder row plays, when its turn comes, some
/// of its songs (Folder options…: how many, the order, rounds, what then), and the playlist goes on. Its songs go in right under
/// it while they play and leave the list when the music moves on. The defaults are in Settings › Folders.
/// The question is hideable: Settings › Show / hide › Playlist (then a dropped folder adds all its songs, as before).
/// </summary>
public partial class MainWindow
{
    /// <summary>A Library folder row being dragged: its folder (the songs go as the FileDrop).</summary>
    private const string LibraryFolderFormat = "RSC.Folder";
    private string _folderAskKey = "";

    private void InitFolderEntries()
    {
        _folderAskKey = _vis.AddExtra("Playlist", "Ask on a folder drop: as a folder, or all its songs");
        BuildFolderSettings();
    }

    private FolderEntryOptions FolderDefaults => (_settings.FolderDefaults ?? new FolderEntryOptions()).Clean();

    private static string FolderName(string folder) => Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : folder;

    /// <summary>"then the playlist goes on" / "then it plays again" / "then the music stops".</summary>
    private static string ThenWords(FolderEntryOptions o) => o.Then switch
    {
        "again" => "then the folder plays again",
        "stop" => "then the music stops",
        _ => "then the playlist goes on",
    };

    // =================================================================== the drop question

    /// <summary>
    /// Folders dropped on the playlist: asks how to add them, at the mouse (true: asked — the menu adds them; false: add as before).
    /// <paramref name="libraryFolder"/>: a folder row dragged from the Library (<paramref name="paths"/> are then its songs).
    /// </summary>
    private bool AskFolderDrop(string[] paths, int to, string source, string? libraryFolder)
    {
        if (_vis.Visibility.IsHidden(_folderAskKey)) return false;
        string[] folders = libraryFolder != null ? new[] { libraryFolder } : paths.Where(Directory.Exists).ToArray();
        if (folders.Length == 0) return false;
        int files = libraryFolder != null ? 0 : paths.Length - folders.Length;
        var o = FolderDefaults;

        // (WPF: at the mouse point; here at the pointer's last place over the window, which is where the drop happened)
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(PlItem(folders.Length == 1 ? $"“{FolderName(folders[0])}”" : $"{folders.Length} folders", "folder", () => { }, enabled: false));
        menu.Items.Add(new Separator());
        var asFolder = PlItem(folders.Length == 1 ? "Add as a folder — plays some songs in turn" : "Add as folders — each plays some songs in turn", "folder",
                              () => _ = AddFolderRows(libraryFolder != null ? folders : paths, to, source));
        asFolder.FontWeight = FontWeight.SemiBold;
        ToolTip.SetTip(asFolder, $"One row for {(folders.Length == 1 ? "the folder" : "each folder")}: when its turn comes, {o.Words()} play, {ThenWords(o)}.\n"
                                 + "Right-click the row for its own options. The defaults are in Settings › Folders.");
        menu.Items.Add(asFolder);
        // the same with a number of songs of its own, so that a playlist like "2 from here, 1 from there" is made in one go
        var some = PlItem(folders.Length == 1 ? "Add as a folder that plays…" : "Add as folders that each play…", "folder", () => { });
        foreach (int k in FolderNumbers)
        {
            var own = o.Copy();
            own.How = "count";
            own.N = k;
            some.Items.Add(PlItem($"{k} song{(k == 1 ? "" : "s")}", "", () => _ = AddFolderRows(libraryFolder != null ? folders : paths, to, source, own)));
        }
        menu.Items.Add(some);
        string all = libraryFolder != null ? $"Add all {paths.Length} song{(paths.Length == 1 ? "" : "s")}"
                   : files > 0 ? $"Add all the songs (and the {files} file{(files == 1 ? "" : "s")})" : "Add all the songs";
        var allItem = PlItem(all, "list", () => _ = AddPaths(paths, to, source));
        ToolTip.SetTip(allItem, "Every song of the folder goes into the playlist (with its subfolders), as before.");
        menu.Items.Add(allItem);
        menu.Open(PlaylistGrid);
        return true;
    }

    /// <summary>The numbers of songs that the menus offer (any other: Folder options…).</summary>
    private static readonly int[] FolderNumbers = { 1, 2, 3, 4, 5, 6, 8, 10 };

    /// <summary>A choice in a folder row's menu (ticked: as it is now): it gives the row options of its own.</summary>
    private MenuItem FolderChoice(PlaylistItem t, string text, bool now, Action<FolderEntryOptions> set)
    {
        return PlItem(text, now ? "check" : "", () =>
        {
            if (!_playlist.Items.Contains(t)) { SetStatus($"The {t.FolderCalled} is no longer in the playlist."); return; }
            var own = _playlist.OptionsOf(t).Copy();
            set(own);
            t.FolderOptions = own.Clean();
            _playlist.FolderChanged(t);
            SetStatus($"The {t.FolderCalled} plays {t.FolderOptions.Words()}, {ThenWords(t.FolderOptions)}.");
        });
    }

    /// <summary>A folder row for each folder among <paramref name="paths"/>; the files among them go in as songs, in the same order.</summary>
    private async Task AddFolderRows(IEnumerable<string> paths, int index, string source, FolderEntryOptions? own = null)
    {
        var list = paths.Select(p => Directory.Exists(p) ? FolderLine.Make(p, own) : p).ToList();
        var folders = paths.Where(Directory.Exists).ToList();
        try
        {
            int before = _playlist.Items.Count;
            await _playlist.AddAsync(list, index, source);
            int songs = _playlist.Items.Count - before - folders.Count;
            var o = own ?? FolderDefaults;
            string what = folders.Count == 1 ? $"the folder “{FolderName(folders[0])}”" : $"{folders.Count} folders";
            SetStatus($"Added {what}{(songs > 0 ? $" and {songs} song{(songs == 1 ? "" : "s")}" : "")} — when its turn comes, {o.Words()} play, {ThenWords(o)}. "
                      + "Right-click it to change how many songs it plays, and their order.");
        }
        catch (Exception ex) { SetStatus("Could not add the folder: " + ex.Message, true); }
    }

    /// <summary>Playlist › tools: "Add a folder (plays some songs in turn)…".</summary>
    private void AddFolderEntry_Click()
    {
        if (Ui.PickFolders(this, "Add a folder that plays some songs in turn") is { Length: > 0 } folders)
            _ = AddFolderRows(folders, -1, "Add a folder (plays some songs in turn)");
    }

    /// <summary>The playlist's database button: categories as rows that play some of their songs in turn (or all their songs, one by one).</summary>
    private async void AddFromDatabase_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var plan = LibraryChooser.FromDatabase(this, _library, "Add from the database to the playlist", FolderDefaults, () => { AutoProgram_Click(this, new RoutedEventArgs()); _autoWindow?.OpenDatabase(); });
            if (plan == null) return;
            var lines = plan.AllSongs ? plan.Sources.SelectMany(s => _library.SongsOfCategory(s) ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                                      : plan.Sources.Select(s => FolderLine.Make(s, plan.Options)).ToList();
            await _playlist.AddAsync(lines, -1, "Database");
            string names = plan.Sources.Count == 1 ? $"“{CategorySource.NameOf(plan.Sources[0])}”" : $"{plan.Sources.Count} categories";
            SetStatus(plan.AllSongs ? $"Added {lines.Count:N0} song{(lines.Count == 1 ? "" : "s")} of {names}."
                                    : $"Added {names} — when {(plan.Sources.Count == 1 ? "its" : "their")} turn comes, {plan.Options.Words()} play, {ThenWords(plan.Options)}. Right-click a row to change it.");
        }
        catch (Exception ex) { SetStatus("Could not add from the database: " + ex.Message, true); }
    }

    private void ShowInDatabase(string source)
    {
        if (CategorySource.Find(source, _library.GetCategoryTree()) is not { } c) { SetStatus($"The category “{CategorySource.NameOf(source)}” is not in the database.", true); return; }
        AutoProgram_Click(this, new RoutedEventArgs());
        _autoWindow?.OpenDatabase(c.Kind, c.List, c.Id);
    }

    // =================================================================== a folder row's menu

    private void FillFolderMenu(ContextMenu menu, PlaylistItem t)
    {
        int i = _playlist.Items.IndexOf(t), n = _playlist.Items.Count;
        var one = new List<PlaylistItem> { t };
        var o = _playlist.OptionsOf(t);
        string path = t.FolderPath!;
        bool Still() { if (_playlist.Items.Contains(t)) return true; SetStatus($"The {t.FolderCalled} is no longer in the playlist."); return false; }

        var play = PlItem("Play now", "playSmall", () => { if (Still()) _playlist.PlayItem(t); });
        ToolTip.SetTip(play, $"Plays {o.Words()} of the {CategorySource.Word(path)} now.");
        menu.Items.Add(play);
        menu.Items.Add(PlItem("Play next", "playNext", () => { if (Still() && _playlist.PlayNext(one) > 0) { SelectPlaylistItems(one); SetStatus($"The {t.FolderCalled} plays next."); } }));
        menu.Items.Add(PlItem("Move to top", "top", () => { if (Still()) MoveTo(one, 0); }, enabled: i > 0));
        menu.Items.Add(PlItem("Move to bottom", "bottom", () => { if (Still()) MoveTo(one, _playlist.Items.Count); }, enabled: i < n - 1));
        menu.Items.Add(new Separator());
        AddAtItems(menu, one);
        menu.Items.Add(new Separator());
        // how many songs, and their order: chosen here at once (everything else is in the options)
        var many = PlItem($"Songs each time: {(o.How == "all" ? "all" : o.How == "time" ? $"as many as fit in {o.Min} min" : o.N.ToString())}", "list", () => { });
        foreach (int k in FolderNumbers)
            many.Items.Add(FolderChoice(t, $"{k} song{(k == 1 ? "" : "s")}", o.How == "count" && o.N == k, x => { x.How = "count"; x.N = k; }));
        many.Items.Add(FolderChoice(t, "All its songs", o.How == "all", x => x.How = "all"));
        many.Items.Add(new Separator());
        many.Items.Add(PlItem("Another number, or minutes…", "gear", () => { if (Still()) OpenFolderOptions(t); }));
        menu.Items.Add(many);
        var order = PlItem($"Order: {(o.Order == "name" ? "by name" : "at random")}", "shuffle", () => { });
        order.Items.Add(FolderChoice(t, "At random", o.Order != "name", x => x.Order = "random"));
        order.Items.Add(FolderChoice(t, "By name (1, 2, 3…)", o.Order == "name", x => x.Order = "name"));
        menu.Items.Add(order);
        menu.Items.Add(PlItem("Folder options…", "gear", () => { if (Still()) OpenFolderOptions(t); }));
        if (t.FolderOptions != null)
            menu.Items.Add(PlItem("Use the defaults again", "undo", () =>
            {
                if (!Still()) return;
                t.FolderOptions = null;
                _playlist.FolderChanged(t);
                SetStatus($"The {t.FolderCalled} plays as the defaults say: {FolderDefaults.Words()}.");
            }, reset: true));
        menu.Items.Add(PlItem("Start its round again…", "undo", () => _ = FolderNewRound(t), enabled: o.Rep == "round"));
        menu.Items.Add(PlItem("Defaults for all folders (Settings)…", "gear", () => OpenSettings("folders")));
        menu.Items.Add(t.IsCategory ? PlItem("Show it in the database", "database", () => ShowInDatabase(path))
                                    : PlItem("Open the folder", "reveal", () => OpenFolder(path), enabled: Directory.Exists(path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Remove from the playlist", "x", () => { if (Still()) RemoveFromPlaylist(one); }, danger: true));
    }

    private async Task FolderNewRound(PlaylistItem t, Window? owner = null)
    {
        if (!Ui.Confirm(owner ?? this, $"Start the round of “{t.Title}” again?\n\nEvery song of the {CategorySource.Word(t.FolderPath)} can play again — also the ones that played in this round."))
            return;
        try
        {
            await _playlist.FolderNewRoundAsync(t);
            SetStatus($"“{t.Title}”: a new round — every song can play again.");
        }
        catch (Exception ex) { SetStatus("Could not start the round again: " + ex.Message, true); }
    }

    /// <summary>Opens the folder in Explorer (in Finder on a Mac).</summary>
    private void OpenFolder(string folder)
    {
        try { Ui.OpenPath(folder); }
        catch (Exception ex) { SetStatus("Could not open the folder: " + ex.Message, true); }
    }

    // =================================================================== Settings › Folders

    private FolderFields? _folderSet;
    private DispatcherTimer? _folderSetSave;

    /// <summary>Settings › Folders: how every folder row plays (unless it has options of its own), changed in place and kept at once.</summary>
    private void BuildFolderSettings()
    {
        _folderSet = new FolderFields();
        _folderSet.Fill(FolderDefaults);
        FolderSettingsHost.Children.Clear();
        FolderSettingsHost.Children.Add(_folderSet.Panel);
        FolderSettingsHost.Children.Add(_folderSet.NoteBox);
        _folderSetSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _folderSetSave.Tick += (_, _) => { _folderSetSave.Stop(); SaveFolderSettings(); };
        _folderSet.Changed += () => { _folderSetSave.Stop(); _folderSetSave.Start(); };

        FolderAskCheck.IsChecked = !_vis.Visibility.IsHidden(_folderAskKey);
        _vis.Visibility.Changed += () => FolderAskCheck.IsChecked = !_vis.Visibility.IsHidden(_folderAskKey);
    }

    private void SaveFolderSettings()
    {
        if (_folderSet == null) return;
        var o = _folderSet.Read(FolderDefaults);
        if (o.SameAs(FolderDefaults)) return;
        _settings.FolderDefaults = o;
        _settings.Save();
        _playlist.FolderDefaultsChanged();
    }

    private void FolderAsk_Click(object? sender, RoutedEventArgs e)
    {
        _vis.Visibility.SetHidden(_folderAskKey, FolderAskCheck.IsChecked != true);
        _vis.Apply();
        _settings.Save();
    }

    private void FolderDefaultsReset_Click(object? sender, RoutedEventArgs e)
    {
        if (_folderSet == null) return;
        _folderSetSave?.Stop();
        _folderSet.Fill(new FolderEntryOptions());
        _settings.FolderDefaults = null;
        _settings.Save();
        _playlist.FolderDefaultsChanged();
        SetStatus($"Folders in the playlist: back to the usual options — each plays {FolderDefaults.Words()}, {ThenWords(FolderDefaults)}.");
    }

    // =================================================================== a folder row's own options

    /// <summary>A folder row's own options, as BK Audio Player's Folder options ("Use the defaults" follows Settings › Folders).</summary>
    private void OpenFolderOptions(PlaylistItem folder)
    {
        _folderSetSave?.Stop();
        SaveFolderSettings();                                   // (a change being typed in Settings › Folders counts first)
        var own = (folder.FolderOptions ?? FolderDefaults).Clean();
        var root = new StackPanel { Margin = new Thickness(20, 14, 20, 16) };

        string word = CategorySource.Word(folder.FolderPath);
        var where = CornerHelp.Room(Ui.Text(folder.IsCategory ? $"Database: {folder.Title}" : folder.FolderPath!, size: 12));
        where.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        root.Children.Add(where);
        var useDef = new CheckBox { Content = "Use the defaults (Settings › Folders)", IsChecked = folder.FolderOptions == null, Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(useDef);

        var fields = new FolderFields { Margin = new Thickness(0, 10, 0, 0) };
        if (folder.IsCategory) fields.HideSubfolders();                  // (a category always counts with its subcategories)
        root.Children.Add(fields.Panel);
        root.Children.Add(fields.NoteBox);
        fields.Fill(folder.FolderOptions == null ? FolderDefaults : own);
        fields.Panel.IsEnabled = folder.FolderOptions != null;
        useDef.Click += (_, _) =>
        {
            if (useDef.IsChecked == true) { own = fields.Read(own); fields.Fill(FolderDefaults); }
            else fields.Fill(own);
            fields.Panel.IsEnabled = useDef.IsChecked != true;
        };

        // its round
        var roundText = Ui.Text("", size: 12);
        roundText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var roundBtn = Ui.Button("Start the round again…");
        roundBtn.Theme = Ui.Theme("SmallButton");
        roundBtn.Margin = new Thickness(10, 0, 0, 0);
        var dock = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
        DockPanel.SetDock(roundBtn, Dock.Right);
        dock.Children.Add(roundBtn);
        dock.Children.Add(roundText);
        root.Children.Add(dock);
        void ShowRound()
        {
            if (_playlist.Folders is not { } fq) return;
            var o = _playlist.OptionsOf(folder);
            string p = folder.FolderPath!;
            roundBtn.IsEnabled = o.Rep == "round";
            roundText.Text = $"Reading the {word}…";
            Task.Run(() => fq.Info(p, o)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (t.IsFaulted) { roundText.Text = $"The {word} can’t be read now."; return; }
                var r = t.Result;
                roundText.Text = !r.Ok ? $"The {word} {r.Error}."
                    : r.Total == 0 ? $"No songs in the {word}."
                    : o.Rep != "round" ? $"{r.Total} songs in the {word}."
                    : $"Round {r.Round}: {r.Played} of {r.Total} songs played{(r.Done ? " — every song has played" : "")}.";
            }), TaskScheduler.Default);
        }
        ShowRound();

        var defaultsLink = Ui.Button("Change the defaults…");
        defaultsLink.Theme = Ui.Theme("SmallButton");
        ToolTip.SetTip(defaultsLink, "Settings › Folders: how every folder row plays, unless it has options of its own");
        var save = Ui.Button("Save", primary: true, minWidth: 90);
        var cancel = Ui.Button("Cancel", minWidth: 80);
        var bar = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        var right = Ui.ButtonBar(save, cancel);
        right.Margin = new Thickness(0);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(defaultsLink);
        root.Children.Add(bar);

        var scroll = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var win = Ui.Dialog(this, $"Folder options — “{folder.Title}”", 660, 560, scroll);
        CornerHelp.Attach(win, WindowHelp.FolderOptions);
        win.SizeToContent = SizeToContent.Height;
        win.MaxHeight = FolderWorkAreaHeight() - 40;
        cancel.IsCancel = true;
        cancel.Click += (_, _) => win.Close();
        defaultsLink.Click += (_, _) => { win.Close(); OpenSettings("folders"); };
        roundBtn.Click += async (_, _) =>
        {
            if (!_playlist.Items.Contains(folder)) return;
            await FolderNewRound(folder, win);
            ShowRound();
        };
        save.Click += (_, _) =>
        {
            if (_playlist.Items.Contains(folder))
            {
                folder.FolderOptions = useDef.IsChecked == true ? null : fields.Read(own);
                _playlist.FolderChanged(folder);
                var used = _playlist.OptionsOf(folder);
                SetStatus($"The {folder.FolderCalled} plays {used.Words()}, {ThenWords(used)}{(folder.FolderOptions == null ? " (the defaults)" : "")}.");
            }
            win.Close();
        };
        Ui.ShowDialog(win, this);
    }

    /// <summary>The height of the screen the window is on, without the menu bar and the Dock / taskbar (WPF: SystemParameters.WorkArea).</summary>
    private double FolderWorkAreaHeight()
    {
        var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
        return screen == null ? 900 : screen.WorkingArea.Height / Math.Max(0.1, screen.Scaling);
    }

    // =================================================================== the fields (Settings › Folders and Folder options)

    /// <summary>The folder options as fields, with a note of what will happen (BK Audio Player's Folder options).</summary>
    private sealed class FolderFields
    {
        public StackPanel Panel { get; } = new();
        public Border NoteBox { get; }
        public event Action? Changed;
        public Thickness Margin { set => Panel.Margin = value; }

        private readonly ComboBox _how, _cut, _order, _rep, _newSongs, _done, _then;
        private readonly TextBox _n, _min, _cutMin;
        private readonly TextBlock _nUnit, _minUnit, _cutUnit, _note;
        private readonly CheckBox _sub;
        private readonly Grid _newRow, _doneRow;
        private bool _filling;

        public FolderFields()
        {
            _how = Combo(230, ("count", "A number of songs"), ("time", "As many as fit in a time"), ("all", "All its songs"));
            _n = Num();
            _nUnit = Unit("songs");
            _min = Num();
            _minUnit = Unit("min");
            Row("When its turn comes, it plays", Line(_how, _n, _nUnit, _min, _minUnit));

            _cut = Combo(230, ("whole", "Each song to its end"), ("cut", "Each song at most"));
            _cutMin = Num();
            _cutUnit = Unit("min, then it fades out");
            Row("Song length", Line(_cut, _cutMin, _cutUnit));

            _order = Combo(230, ("random", "At random"), ("name", "By name (1, 2, 3…)"));
            Row("Order", _order);
            _rep = Combo(320, ("round", "Each song once, round by round"), ("fresh", "Chosen afresh each time (a song may come again)"));
            Row("Songs that have played", _rep);
            _newSongs = Combo(230, ("join", "Join in the round"), ("first", "Play first"));
            _newRow = Row("Songs added to the folder later", _newSongs);
            _done = Combo(320, ("again", "A new round starts"), ("skip", "The folder is passed over (until its round starts again)"));
            _doneRow = Row("When every song has played", _done);
            _then = Combo(230, ("next", "The playlist goes on"), ("again", "This folder plays again"), ("stop", "The music stops"));
            Row("After its songs", _then);
            _sub = new CheckBox { Content = "With its subfolders" };
            Row("", _sub);

            _note = Ui.Text("", size: 12);
            _note.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            NoteBox = new Border { Child = _note, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0) };
            NoteBox.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
            NoteBox.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

            foreach (var c in new[] { _how, _cut, _order, _rep, _newSongs, _done, _then }) c.SelectionChanged += (_, _) => Update(true);
            foreach (var b in new[] { _n, _min, _cutMin }) b.TextChanged += (_, _) => Update(true);
            _sub.Click += (_, _) => Update(true);
        }

        public void HideSubfolders() => _sub.IsVisible = false;

        public void Fill(FolderEntryOptions o)
        {
            o = o.Clean();
            _filling = true;
            Pick(_how, o.How);
            _n.Text = o.N.ToString();
            _min.Text = o.Min.ToString();
            Pick(_cut, o.Cut);
            _cutMin.Text = o.CutMin.ToString();
            Pick(_order, o.Order);
            Pick(_rep, o.Rep);
            Pick(_newSongs, o.NewSongs);
            Pick(_done, o.Done);
            Pick(_then, o.Then);
            _sub.IsChecked = o.Sub;
            _filling = false;
            Update(false);
        }

        /// <summary>The options the fields show (a number box left empty or wrong: the one in <paramref name="fallback"/>).</summary>
        public FolderEntryOptions Read(FolderEntryOptions fallback) => new FolderEntryOptions
        {
            How = Val(_how), N = Int(_n, fallback.N), Min = Int(_min, fallback.Min), Cut = Val(_cut), CutMin = Int(_cutMin, fallback.CutMin),
            Order = Val(_order), Rep = Val(_rep), NewSongs = Val(_newSongs), Done = Val(_done), Then = Val(_then), Sub = _sub.IsChecked == true,
        }.Clean();

        private void Update(bool raise)
        {
            if (_filling) return;
            var o = Read(new FolderEntryOptions());
            _n.IsVisible = _nUnit.IsVisible = o.How == "count";
            _min.IsVisible = _minUnit.IsVisible = o.How == "time";
            _cutMin.IsVisible = _cutUnit.IsVisible = o.Cut == "cut";
            _newRow.IsEnabled = _doneRow.IsEnabled = o.Rep == "round";
            _note.Text = o.Note();
            if (raise) Changed?.Invoke();
        }

        private Grid Row(string label, Control field)
        {
            var r = Ui.Row(label, field, 200);
            if (r.Children[0] is TextBlock l) l.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Panel.Children.Add(r);
            return r;
        }

        private static ComboBox Combo(double width, params (string Value, string Text)[] items)
        {
            var c = new ComboBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var (v, t) in items) c.Items.Add(new ComboBoxItem { Content = t, Tag = v });
            return c;
        }
        private static void Pick(ComboBox c, string value) => c.SelectedItem = c.Items.OfType<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, value)) ?? c.Items[0];
        private static string Val(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        private static int Int(TextBox b, int fallback) => int.TryParse((b.Text ?? "").Trim(), out var v) && v > 0 ? v : fallback;
        private static TextBox Num() => new() { Width = 52, Margin = new Thickness(8, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        private static TextBlock Unit(string text)
        {
            var u = Ui.Text(text, wrap: false);
            u.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            return u;
        }
        private static StackPanel Line(params Control[] parts)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var x in parts) p.Children.Add(x);
            return p;
        }
    }
}
