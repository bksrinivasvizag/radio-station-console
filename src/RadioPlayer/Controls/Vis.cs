using System.Windows;

namespace RadioPlayer.Controls;

/// <summary>
/// Marks a control as one the user may hide: <c>c:Vis.Option="Transport|Stop button"</c> (group, then name).
/// The VisibilityManager collects every marked control; the key stored in the settings is built from the two parts.
/// </summary>
public static class Vis
{
    public static readonly DependencyProperty OptionProperty =
        DependencyProperty.RegisterAttached("Option", typeof(string), typeof(Vis));

    public static string? GetOption(DependencyObject d) => (string?)d.GetValue(OptionProperty);
    public static void SetOption(DependencyObject d, string? value) => d.SetValue(OptionProperty, value);

    public static (string Key, string Group, string Label)? Describe(DependencyObject d)
    {
        var raw = GetOption(d);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw.Split('|', 2, StringSplitOptions.TrimEntries);
        string group = parts[0];
        string label = parts.Length > 1 ? parts[1] : parts[0];
        return ($"{Slug(group)}.{Slug(label)}", group, label);
    }

    public static string Slug(string s)
        => new string(s.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
}
