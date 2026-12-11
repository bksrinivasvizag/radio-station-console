using System.Windows;
using System.Windows.Controls;
using RadioPlayer.Controls;

namespace RadioPlayer;

/// <summary>
/// The level meters and the on-air volume each go where the user likes (Settings › Layout): beside the playlist — the meters
/// standing tall and an upright volume fader under them, in a strip on the playlist's right — or in the player bar, as before.
/// Show / hide still decides whether they are shown at all, wherever they are. The two volume controls are one and the same.
/// </summary>
public partial class MainWindow
{
    private const string PlaceSide = "side", PlacePlayer = "player";
    private bool _levelPlaceLoading;

    private bool MetersBeside => _settings.MetersPlace != PlacePlayer;
    private bool VolumeBeside => _settings.VolumePlace != PlacePlayer;

    private void InitLevels()
    {
        foreach (var c in new[] { MetersPlaceCombo, VolumePlaceCombo })
        {
            c.DisplayMemberPath = nameof(ComboItem<string>.Text);
            c.Items.Add(new ComboItem<string>(PlaceSide, "Beside the playlist"));
            c.Items.Add(new ComboItem<string>(PlacePlayer, "In the player bar"));
        }
        // the upright fader is the same volume as the player bar's slider (that one keeps the value the rest of the code reads)
        SideVolumeBar.ValueChanged += v =>
        {
            VolumeBar.Value = v;
            ClearMute();                                 // sets the engine, both texts and both mute icons
        };
        SideVolumeBar.Committed += _ => _settings.Save();
        SideVolumeBar.MouseWheel += (_, e) => SetMasterVolume(VolumeBar.Value + (e.Delta > 0 ? 0.05 : -0.05));
        _vis.Visibility.Changed += ApplyLevelPlaces;
        SyncSideVolume();
        ShowLevelPlaces();
    }

    /// <summary>Puts the saved places in the Settings lists and lays the meters and the volume out.</summary>
    private void ShowLevelPlaces()
    {
        _levelPlaceLoading = true;
        MetersPlaceCombo.SelectedIndex = MetersBeside ? 0 : 1;
        VolumePlaceCombo.SelectedIndex = VolumeBeside ? 0 : 1;
        _levelPlaceLoading = false;
        ApplyLevelPlaces();
    }

    private void LevelPlace_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_levelPlaceLoading || MetersPlaceCombo == null || VolumePlaceCombo == null) return;
        _settings.MetersPlace = Ui.Picked<string>(MetersPlaceCombo) ?? PlaceSide;
        _settings.VolumePlace = Ui.Picked<string>(VolumePlaceCombo) ?? PlaceSide;
        _settings.Save();
        ApplyLevelPlaces();
    }

    private void ApplyLevelPlaces()
    {
        bool meters = MetersBeside, volume = VolumeBeside;
        PlayerMetersSpot.Visibility = meters ? Visibility.Collapsed : Visibility.Visible;
        SideMetersSpot.Visibility = meters ? Visibility.Visible : Visibility.Collapsed;
        PlayerVolumeSpot.Visibility = volume ? Visibility.Collapsed : Visibility.Visible;
        SideVolumeSpot.Visibility = volume ? Visibility.Visible : Visibility.Collapsed;

        // the strip is there only while something in it is shown (show / hide may have hidden both)
        var v = _vis.Visibility;
        bool metersShown = meters && !v.IsHidden(OptionKey("Levels|Level meters"));
        bool volumeShown = volume && !v.IsHidden(OptionKey("Levels|Volume slider"));
        SideLevels.Visibility = metersShown || volumeShown ? Visibility.Visible : Visibility.Collapsed;
        SideVolumeLine.Visibility = metersShown ? Visibility.Visible : Visibility.Collapsed;
        QueueFitPlayerControls();                       // the player bar lost or gained a part
    }

    /// <summary>The upright fader, its text and its mute icon follow the player bar's volume (called whenever that changes).</summary>
    private void SyncSideVolume()
    {
        if (!SideVolumeBar.IsScrubbing) SideVolumeBar.Value = VolumeBar.Value;
        SideVolumeText.Text = string.IsNullOrEmpty(VolumeText.Text) ? $"{(int)Math.Round(VolumeBar.Value * 100)}%" : VolumeText.Text;
        SideMuteIcon.Kind = MuteIcon.Kind;
    }
}
