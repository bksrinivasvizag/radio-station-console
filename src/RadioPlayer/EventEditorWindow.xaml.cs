using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer;

public partial class EventEditorWindow : Window
{
    private sealed record ActionChoice(ScheduleAction Value, string Text);

    private static readonly ActionChoice[] Choices =
    {
        new(ScheduleAction.PlayTrack,     "Play now (crossfade in)"),
        new(ScheduleAction.InsertNext,    "Play after the current track"),
        new(ScheduleAction.StartPlaylist, "Replace playlist and start"),
        new(ScheduleAction.OverlayCart,   "Jingle / ad over the music"),
        new(ScheduleAction.StopPlayback,  "Stop playback"),
    };

    public ScheduledEvent Result { get; }

    /// <summary>The YouTube live channels of Settings › YouTube (name, live page): set by the main window.</summary>
    public static Func<IReadOnlyList<(string Name, string Url)>>? LiveChannels { get; set; }

    public EventEditorWindow(ScheduledEvent ev)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        Result = ev;
        ActionCombo.ItemsSource = Choices;

        NameBox.Text = ev.Name;
        TimeBox.Text = ev.Time.ToString(@"hh\:mm\:ss");
        ActionCombo.SelectedValue = ev.Action;
        PathBox.Text = ev.Path;
        UntilBox.Text = ev.Until is { } u ? u.ToString(@"hh\:mm") : "";
        LiveButton.Visibility = (LiveChannels?.Invoke().Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (CheckBox cb in DaysPanel.Children)
            cb.IsChecked = ev.Days.HasFlag(Enum.Parse<DayFlags>((string)cb.Tag));
        if (ev.Date.HasValue)
        {
            OneOffCheck.IsChecked = true;
            DateBox.IsEnabled = true;
            DateBox.Text = ev.Date.Value.ToString("yyyy-MM-dd");
        }
        else
        {
            DateBox.Text = DateTime.Today.ToString("yyyy-MM-dd");
        }
    }

    private void OneOff_Click(object sender, RoutedEventArgs e) => DateBox.IsEnabled = OneOffCheck.IsChecked == true;

    private void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Audio and playlists|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma;*.m3u;*.m3u8|All files|*.*" };
        if (dlg.ShowDialog(this) == true) PathBox.Text = dlg.FileName;
    }

    private void LiveChannel_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LiveButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, url) in LiveChannels?.Invoke() ?? Array.Empty<(string, string)>())
        {
            var item = new MenuItem { Header = name + " — live", ToolTip = url };
            item.Click += (_, _) =>
            {
                PathBox.Text = url;
                if (string.IsNullOrWhiteSpace(NameBox.Text) || NameBox.Text == "New event") NameBox.Text = name + " — live";
                if (ActionCombo.SelectedValue is ScheduleAction.OverlayCart or ScheduleAction.StopPlayback) ActionCombo.SelectedValue = ScheduleAction.PlayTrack;
                ErrorText.Text = UntilBox.Text.Trim().Length == 0 ? "Give it an “until” time: a live stream never ends by itself." : "";
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog(this) == true) PathBox.Text = dlg.FolderName;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        if (!TimeSpan.TryParseExact(TimeBox.Text.Trim(), new[] { @"hh\:mm\:ss", @"h\:mm\:ss", @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out var time) || time >= TimeSpan.FromDays(1))
        {
            ErrorText.Text = "Time must look like 18:30:00.";
            return;
        }

        DateTime? date = null;
        DayFlags days = DayFlags.None;
        if (OneOffCheck.IsChecked == true)
        {
            if (!DateTime.TryParseExact(DateBox.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                ErrorText.Text = "Date must look like 2026-12-24.";
                return;
            }
            date = d.Date;
        }
        else
        {
            foreach (CheckBox cb in DaysPanel.Children)
                if (cb.IsChecked == true) days |= Enum.Parse<DayFlags>((string)cb.Tag);
            if (days == DayFlags.None)
            {
                ErrorText.Text = "Pick at least one day, or use a one-off date.";
                return;
            }
        }

        TimeSpan? until = null;
        if (UntilBox.Text.Trim().Length > 0)
        {
            if (!TimeSpan.TryParseExact(UntilBox.Text.Trim(), new[] { @"hh\:mm", @"h\:mm", @"hh\:mm\:ss", @"h\:mm\:ss" }, CultureInfo.InvariantCulture, out var u) || u >= TimeSpan.FromDays(1))
            {
                ErrorText.Text = "“Until” must look like 19:30 (or leave it empty).";
                return;
            }
            if (u == time) { ErrorText.Text = "The “until” time is the same as the start."; return; }
            until = u;
        }

        var action = (ScheduleAction)ActionCombo.SelectedValue;
        string path = PathBox.Text.Trim();
        var link = YouTubeUrl.FindAll(path).FirstOrDefault();
        if (link != null && action != ScheduleAction.StopPlayback && !File.Exists(path) && !Directory.Exists(path))
        {
            // a YouTube link: kept as the plain address rebuilt from its checked parts
            if (link.VideoId == null && link.ChannelPath == null) { ErrorText.Text = "A YouTube playlist can’t be scheduled — choose one video, or a channel’s live page."; return; }
            if (action == ScheduleAction.OverlayCart) { ErrorText.Text = "A YouTube link can’t be a jingle over the music."; return; }
            path = link.LiveUrl ?? link.VideoUrl!;
            if (link.ChannelPath != null && until == null) { ErrorText.Text = "A YouTube live needs an end time (“until”): a live stream never ends by itself."; return; }
        }
        else if (action != ScheduleAction.StopPlayback && !(File.Exists(path) || Directory.Exists(path)))
        {
            ErrorText.Text = "Choose an existing file, folder or playlist — or paste a YouTube link.";
            return;
        }

        Result.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Event" : NameBox.Text.Trim();
        Result.Time = time;
        Result.Action = action;
        Result.Path = path;
        Result.Until = until;
        Result.Date = date;
        Result.Days = days;
        DialogResult = true;
    }
}

