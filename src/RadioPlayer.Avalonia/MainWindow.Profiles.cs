using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Show / hide profiles: each person keeps their own view under their name (what they ticked in Show / hide, list columns too).
/// Picking a profile shows exactly what it has and hides the rest. They are made and changed at the top of Settings › Show / hide,
/// and switched from there or from the Show / hide button at the top right.
/// </summary>
public partial class MainWindow
{
    private const string NoProfile = "(no profile — as ticked below)";

    private ControlVisibility Views => _vis.Visibility;
    private Window DialogOwner => _settingsWindow is { IsVisible: true } w ? w : this;

    /// <summary>The profiles box at the top of Settings › Show / hide (the page is built again after every change).</summary>
    private void AddViewProfilesBox(Panel p)
    {
        p.Children.Add(Ui.Caption("PROFILES", topMargin: 16));
        p.Children.Add(Ui.Text("Each person can keep their own view under their name: tick what they need below, then press Save as a new profile. " +
                               "Picking a profile shows what it has and hides everything else. The Show / hide button at the top right switches profiles too.",
                               muted: true, size: 12));

        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var combo = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 0, 8, 6) };
        ToolTip.SetTip(combo, "Pick a profile: its parts are shown, the rest is hidden");
        combo.Items.Add(NoProfile);
        foreach (var prof in Views.Profiles) combo.Items.Add(prof.Name);
        var active = Views.ActiveProfile;
        combo.SelectedItem = active?.Name ?? NoProfile;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not string name) return;
            if (name == NoProfile) Views.LeaveProfile();
            else UseViewProfile(name);
        };
        row.Children.Add(combo);

        row.Children.Add(ProfileButton("Save as a new profile…", "Keep what is on screen now under a name of its own", SaveNewViewProfile, primary: active == null));
        if (active != null)
        {
            bool changed = Views.ActiveProfileChanged;
            row.Children.Add(ProfileButton($"Save to “{active.Name}”", $"Keep the ticks below in the profile “{active.Name}”", () =>
            {
                Views.SaveProfile(active.Name);
                SetStatus($"Profile “{active.Name}” saved.");
            }, primary: changed));
            row.Children.Add(ProfileButton("Rename…", $"Give “{active.Name}” another name", () => RenameViewProfile(active.Name)));
            var del = ProfileButton("Delete…", $"Delete the profile “{active.Name}” (what is on screen stays)", () => DeleteViewProfile(active.Name));
            del.SetResourceReference(Button.ForegroundProperty, "ResetBrush");
            row.Children.Add(del);
        }
        p.Children.Add(row);

        if (active != null)
        {
            var note = Ui.Text(Views.ActiveProfileChanged
                    ? $"“{active.Name}” is on screen, with changes that are not saved yet — Save to “{active.Name}” keeps them."
                    : $"“{active.Name}” is on screen.",
                muted: !Views.ActiveProfileChanged, size: 12);
            if (Views.ActiveProfileChanged) note.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            p.Children.Add(note);
        }
    }

    private static Button ProfileButton(string text, string tip, Action click, bool primary = false)
    {
        var b = Ui.Button(text, (_, _) => click(), primary);
        ToolTip.SetTip(b, tip);
        b.Margin = new Thickness(0, 0, 8, 6);
        return b;
    }

    private void UseViewProfile(string name)
    {
        if (Views.UseProfile(name)) SetStatus($"Profile “{name}”: its parts are shown, the rest is hidden.");
    }

    private void SaveNewViewProfile()
    {
        string? name = PromptWindow.Ask(DialogOwner, "Save as a profile", "The profile's name (for example the person's name):",
                                        Views.ActiveProfile == null ? "" : Views.ActiveProfile.Name + " 2");
        name = ControlVisibility.CleanName(name);
        if (name.Length == 0) return;
        if (Views.Find(name) is { } same && !Ui.Confirm(DialogOwner, $"There is already a profile “{same.Name}”. Replace it with what is on screen now?"))
            return;
        Views.SaveProfile(name);
        SetStatus($"Profile “{name}” saved. Pick it from Show / hide (or the button at the top right) to bring this view back.");
    }

    private void RenameViewProfile(string name)
    {
        string? to = ControlVisibility.CleanName(PromptWindow.Ask(DialogOwner, "Rename the profile", "New name:", name));
        if (to.Length == 0 || to == name) return;
        if (!Views.RenameProfile(name, to)) SetStatus($"There is already a profile “{to}”.", true);
    }

    private void DeleteViewProfile(string name)
    {
        if (!Ui.Confirm(DialogOwner, $"Delete the profile “{name}”?\n\nWhat is on screen now stays as it is.")) return;
        Views.DeleteProfile(name);
        SetStatus($"Profile “{name}” deleted.");
    }

    /// <summary>
    /// The Show / hide button at the top right: with profiles, a menu to switch between them (and the Show / hide page);
    /// without any, the Show / hide page as before.
    /// </summary>
    private void ShowHideButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!OpOk(OperatorArea.Settings, "Show / hide is locked. Type the PIN to open it.")) return;     // (the operator lock)
        if (Views.Profiles.Count == 0) { _vis.ShowOptions(); return; }
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuTitle("Profiles"));
        var active = Views.ActiveProfile;
        foreach (var prof in Views.Profiles)
        {
            var name = prof.Name;
            bool on = active == prof;
            var item = MenuAction(on && Views.ActiveProfileChanged ? $"{name}  (changed)" : name, true, () => UseViewProfile(name));
            item.ToggleType = MenuItemToggleType.None;      // (a tick for the profile on screen, but clicking picks it, never unticks it)
            item.IsChecked = on;
            if (on) { item.SetResourceReference(MenuItem.ForegroundProperty, "OnBrush"); item.FontWeight = FontWeight.SemiBold; }
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Save what is on screen as a profile…", true, SaveNewViewProfile));
        menu.Items.Add(MenuAction(Ui.KeyText("Show / hide settings…  (Ctrl+Shift+H)"), true, () => _vis.ShowOptions()));
        if (sender is Control target) menu.Open(target);
        else menu.Open(this);
    }
}
