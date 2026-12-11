using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer;

/// <summary>
/// YouTube live channels (BK Audio Player's): kept by the channel's live page (youtube.com/@name/live), so they always play what the channel
/// streams live now. Listed in Settings › YouTube (add, rename, move up, remove) and behind the YouTube tab's "Live channels" button
/// (Play now / Play next / Add to the playlist); they can be put in the Scheduler as well.
/// </summary>
public partial class MainWindow
{
    private bool _ytChannelBusy;

    private void YtChannelsUi()
    {
        YtChannelList.Children.Clear();
        var list = _settings.YouTubeChannels;
        if (list.Count == 0)
            YtChannelList.Children.Add(new TextBlock { Text = "No live channels yet — paste a channel’s live page below.", Style = (Style)FindResource("Help") });
        for (int i = 0; i < list.Count; i++)
        {
            var ch = list[i];
            int index = i;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(tools, Dock.Right);
            tools.Children.Add(IconBtn("top", "Move up", () =>
            {
                if (index == 0) return;
                (list[index - 1], list[index]) = (list[index], list[index - 1]);
                YtChannelsSave();
            }));
            tools.Children.Add(IconBtn("edit", "Rename", () => YtChannelRename(ch)));
            tools.Children.Add(IconBtn("trash", "Remove", () =>
            {
                Window owner = _settingsWindow is { IsVisible: true } w ? w : this;
                if (!Ui.Confirm(owner, $"Remove the live channel “{ch.Name}”?\n\nScheduled events and playlists that play it keep it.")) return;
                list.Remove(ch);
                YtChannelsSave();
            }));
            row.Children.Add(tools);
            var icon = new Icon { Kind = "rec", Width = 10, Height = 10, Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(RadioPlayer.Controls.Icon.ForegroundProperty, "MuteOnBrush");
            row.Children.Add(icon);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = ch.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var url = Muted(ch.Url);
            url.FontSize = 11;
            text.Children.Add(url);
            row.Children.Add(text);
            YtChannelList.Children.Add(row);
        }
        YtLiveButtonText.Text = list.Count > 0 ? $"Live channels ({list.Count})" : "Live channels";
    }

    private void YtChannelsSave()
    {
        _settings.Save();
        YtChannelsUi();
    }

    private void YtChannelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        YtChannelUrlHint.Visibility = YtChannelUrlBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        YtChannelNameHint.Visibility = YtChannelNameBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void YtChannelBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        YtChannelAdd_Click(sender, e);
    }

    /// <summary>Add: the channel's live page is checked; with no name typed, the channel's own name is used. It is added live or not.</summary>
    private async void YtChannelAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_ytChannelBusy) return;
        string text = YtChannelUrlBox.Text.Trim();
        if (text.Length == 0) { YtChannelNote.Text = "Paste the channel’s live page (youtube.com/@name/live)."; return; }
        var link = YouTubeUrl.FindAll(text).FirstOrDefault();
        if (link?.LiveUrl is not { } url)
        {
            YtChannelNote.Text = "That is not a channel’s live page — it looks like youtube.com/channel/UC…/live or youtube.com/@name/live.";
            return;
        }
        if (_settings.YouTubeChannels.Any(c => string.Equals(c.Url, url, StringComparison.OrdinalIgnoreCase)))
        {
            YtChannelNote.Text = "That channel is already in the list.";
            return;
        }
        string name = YtChannelNameBox.Text.Trim();
        _ytChannelBusy = true;
        YtChannelAddButton.Content = "Reading…";
        YtChannelAddButton.IsEnabled = false;
        string state;
        try
        {
            var v = await Yt().LiveNowAsync(url);
            if (name.Length == 0) name = v.Channel;
            state = v.IsLive ? "live now" : v.IsUpcoming ? "a live stream is coming" : "not live now; it plays when the channel is live";
        }
        catch (YouTubeException ex) when (ex.Kind is YouTubeErrorKind.Unavailable)
        {
            state = "not live now; it plays when the channel is live";
        }
        catch (YouTubeException ex)
        {
            state = $"it could not be checked now ({ex.Message.TrimEnd('.')})";
        }
        finally
        {
            _ytChannelBusy = false;
            YtChannelAddButton.Content = "Add";
            YtChannelAddButton.IsEnabled = true;
        }
        if (name.Length == 0) name = YouTubeUrl.ChannelLabel(url);
        _settings.YouTubeChannels.Add(new YouTubeChannel { Url = url, Name = name.Length > 80 ? name[..80] : name });
        YtChannelUrlBox.Text = YtChannelNameBox.Text = "";
        YtChannelNote.Text = $"Added the live channel “{name}” — {state}.";
        YtChannelsSave();
    }

    /// <summary>A live channel read from a pasted link is kept in the list.</summary>
    private void YtChannelKeep(string url, string name)
    {
        if (_settings.YouTubeChannels.Any(c => c.Url == url)) return;
        _settings.YouTubeChannels.Add(new YouTubeChannel { Url = url, Name = name.Length > 0 ? name : YouTubeUrl.ChannelLabel(url) });
        YtChannelsSave();
        SetStatus($"“{name}” is in the live channels (Settings › YouTube)");
    }

    private void YtChannelRename(YouTubeChannel ch)
    {
        Window owner = _settingsWindow is { IsVisible: true } w ? w : this;
        var name = PromptWindow.Ask(owner, "Rename the live channel", "Name", ch.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        ch.Name = name.Trim().Length > 80 ? name.Trim()[..80] : name.Trim();
        YtChannelsSave();
    }

    // =================================================================== the YouTube tab's "Live channels" button

    private void YtLive_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = YtLiveButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (_settings.YouTubeChannels.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No live channels yet — add them in Settings › YouTube", IsEnabled = false });
        foreach (var ch in _settings.YouTubeChannels)
        {
            var item = new MenuItem { Header = ch.Name, ToolTip = ch.Url };
            var c = ch;
            item.Items.Add(MenuAction("Play now", true, () => _ = YtPlayChannelAsync(c, now: true, next: true)));
            item.Items.Add(MenuAction("Play next", true, () => _ = YtPlayChannelAsync(c, now: false, next: true)));
            item.Items.Add(MenuAction("Add to the playlist", true, () => _ = YtPlayChannelAsync(c, now: false, next: false)));
            item.Items.Add(new Separator());
            item.Items.Add(MenuAction("Open on YouTube", true, () => YtOpenOnYouTube(c.Url)));
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Add / remove live channels…", true, () => OpenSettings("youtube")));
        menu.IsOpen = true;
    }

    /// <summary>The channel's live page into the playlist (it follows the channel's new broadcasts). It is checked first: not live = not added.</summary>
    private async Task YtPlayChannelAsync(YouTubeChannel ch, bool now, bool next)
    {
        if (Yt().Locator.FindFfmpeg() == null)
        {
            SetStatus("A YouTube live stream needs ffmpeg. Install ffmpeg yourself and put ffmpeg.exe in the tools folder (Settings › YouTube).", true);
            return;
        }
        SetStatus($"Looking at what “{ch.Name}” streams live now…");
        try
        {
            var v = await Yt().LiveNowAsync(ch.Url);
            if (!v.IsLive)
            {
                SetStatus($"“{ch.Name}” is not live now{(v.IsUpcoming ? " (a live stream is coming)" : "")}", true);
                return;
            }
            YtRememberTitle(ch.Url, ch.Name + " — live", v.Title.Length > 0 ? v.Title : "YouTube live");
            var track = new TrackInfo { Path = ch.Url, Title = ch.Name + " — live", Artist = v.Title.Length > 0 ? v.Title : "YouTube live", Album = "YouTube" };
            if (next)
            {
                var added = _playlist.InsertTracksAfterCurrent(new[] { track }, "YouTube live channel");
                if (now && added.Count > 0) _playlist.PlayItem(added[0]);
            }
            else _playlist.AddTracks(new[] { track }, "YouTube live channel");
            SetStatus($"“{ch.Name}” is live now (“{v.Title}”) — {(now ? "playing" : next ? "plays next" : "added to the playlist")}");
        }
        catch (YouTubeException ex) { SetStatus($"“{ch.Name}”: {ex.Message.TrimEnd('.')}", ex.Kind != YouTubeErrorKind.Cancelled); }
    }
}
