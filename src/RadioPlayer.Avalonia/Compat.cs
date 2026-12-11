using Avalonia;
using Avalonia.Controls;

namespace RadioPlayer;

/// <summary>
/// The few WPF calls the code uses everywhere, with the same names, so the windows port line for line.
/// </summary>
public static class Compat
{
    /// <summary>
    /// WPF's <c>SetResourceReference</c>: <paramref name="property"/> follows the resource <paramref name="key"/> (a theme brush), and
    /// changes with it when the colour theme changes (XAML's <c>{DynamicResource key}</c>). Setting the property to a value later
    /// replaces the reference, as in WPF.
    /// </summary>
    public static void SetResourceReference(this StyledElement element, AvaloniaProperty property, object key)
        => element.Bind(property, element.GetResourceObservable(key));

    /// <summary>WPF's <c>TryFindResource(key)</c>: the resource seen from <paramref name="element"/> (its own, its window's, the app's), or null.</summary>
    public static object? TryFindResource(this StyledElement element, object key)
        => element.TryFindResource(key, element.ActualThemeVariant, out var value) ? value : null;
}
