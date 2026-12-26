using Avalonia.Controls;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>The Auto program in a window of its own (<see cref="AutoProgramView"/> is what stands in it).</summary>
public sealed class AutoProgramWindow : Window
{
    private readonly Window _owner;
    private readonly AutoProgramView _view;

    public AutoProgramWindow(Window owner, AutoProgramView view)
    {
        _owner = owner;
        _view = view;
        Title = "Auto program: clocks, week and day logs";
        Content = view;
        CornerHelp.Attach(this, WindowHelp.AutoProgram);
        Width = 1180;
        Height = 760;
        MinWidth = 980;
        MinHeight = 560;
        Ui.WindowLook(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DarkTitleBar.Apply(this);
        Closing += (_, _) => view.Save();
    }

    /// <summary>
    /// WPF gave the window its owner in the constructor; Avalonia gives it when the window is shown: this shows it above the
    /// window that made it (as <c>Show(owner)</c>).
    /// </summary>
    public new void Show()
    {
        if (_owner.IsVisible && !ReferenceEquals(_owner, this)) base.Show(_owner);
        else base.Show();
    }

    /// <summary>Its page (Day log, Database, Clocks…).</summary>
    public int Page { get => _view.Page; set => _view.Page = value; }

    /// <summary>The categories changed: the clock lines and rules show the new names.</summary>
    public void CategoriesChanged() => _view.CategoriesChanged();

    /// <param name="category">The category to show (0: all of them).</param>
    public void OpenDatabase(TrackKind kind = TrackKind.Song, int list = 1, int category = 0) => _view.OpenDatabase(kind, list, category);
}
