using System.Windows;
using System.Windows.Controls;

namespace RadioPlayer;

/// <summary>
/// The on-air playlist as a tab of box 1 or box 2 (the ⋯ menu of a box, Settings › Layout, or a drag). Its title, its buttons
/// and its list move into the tab; the player box keeps the player, with a note and "Bring it back here" where the list was.
/// Unticked, the playlist is back in the player box: it is never hidden altogether.
/// </summary>
public partial class MainWindow
{
    private Grid _plTab = null!;
    private DockPanel _plTabHead = null!;
    private Grid _plTabBody = null!;
    private DockPanel? _plHomeHead;
    private Grid? _plHomeBody;
    private int _plTitleIndex, _plToolsIndex, _plAreaIndex;
    private bool _plAway;

    private TabPage MakePlaylistTab()
    {
        _plTab = new Grid { Margin = new Thickness(8) };
        _plTab.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _plTab.RowDefinitions.Add(new RowDefinition());
        _plTabHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _plTabBody = new Grid();
        Grid.SetRow(_plTabBody, 1);
        _plTab.Children.Add(_plTabHead);
        _plTab.Children.Add(_plTabBody);
        return new TabPage("playlist", "Playlist", _plTab);
    }

    /// <summary>Puts the playlist's title, buttons and list in its tab (when a box has it) or back in the player box.</summary>
    private void PlacePlaylist()
    {
        if (_plTab == null) return;
        _plHomeHead ??= (DockPanel)PlaylistTitleRow.Parent;
        _plHomeBody ??= (Grid)PlaylistArea.Parent;
        var box = BoxOfTab("playlist");
        if (box != null) PlaylistAwayText.Text = $"The on-air playlist is in {BoxName(box)}.";
        bool away = box != null;
        if (away == _plAway) return;
        _plAway = away;

        if (away)
        {
            _plTitleIndex = _plHomeHead.Children.IndexOf(PlaylistTitleRow);
            _plToolsIndex = _plHomeHead.Children.IndexOf(PlaylistToolbar);
            _plAreaIndex = _plHomeBody.Children.IndexOf(PlaylistArea);
            _plHomeHead.Children.Remove(PlaylistToolbar);
            _plHomeHead.Children.Remove(PlaylistTitleRow);
            _plHomeBody.Children.Remove(PlaylistArea);
            _plTabHead.Children.Add(PlaylistTitleRow);
            _plTabHead.Children.Add(PlaylistToolbar);
            _plTabBody.Children.Add(PlaylistArea);
        }
        else
        {
            _plTabHead.Children.Clear();
            _plTabBody.Children.Clear();
            _plHomeHead.Children.Insert(Math.Min(_plTitleIndex, _plHomeHead.Children.Count), PlaylistTitleRow);
            _plHomeHead.Children.Insert(Math.Min(_plToolsIndex, _plHomeHead.Children.Count), PlaylistToolbar);
            _plHomeBody.Children.Insert(Math.Min(_plAreaIndex, _plHomeBody.Children.Count), PlaylistArea);
        }
        PlayerOnlyTitle.Visibility = away ? Visibility.Visible : Visibility.Collapsed;
        PlaylistAway.Visibility = away ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlaylistBack_Click(object sender, RoutedEventArgs e) => MoveTab("playlist", null);
}
