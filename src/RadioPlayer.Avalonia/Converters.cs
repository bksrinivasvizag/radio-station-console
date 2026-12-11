using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace RadioPlayer;

// The value converters of the WPF window's resources. They are declared in App.axaml with the same keys as in WPF:
// Dur, Clock, FileName, HexBrush, Ago.

/// <summary>TimeSpan → "m:ss" (or "h:mm:ss" for long items).</summary>
public sealed class DurationConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TimeSpan t) return "";
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : t.ToString(@"m\:ss");
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>DateTime? → "HH:mm:ss" (blank when null).</summary>
public sealed class ClockConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DateTime d ? d.ToString("HH:mm:ss") : "";

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>File path → file name only (for compact grids).</summary>
public sealed class FileNameConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string s && s.Length > 0 ? System.IO.Path.GetFileName(s) : "";

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>"#5CC8B0" → a brush (transparent when empty or unreadable): category colours.</summary>
public sealed class HexBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => ConvertersHelpers.HexBrush(value as string) ?? Brushes.Transparent;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>DateTime? → "18 min ago", "Today 14:05", "Yesterday 21:10", "3 days ago", "Last week", "Never".</summary>
public sealed class AgoConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Ago(value as DateTime?);

    public static string Ago(DateTime? when)
    {
        if (when is not { } d) return "Never";
        var now = DateTime.Now;
        var span = now - d;
        if (span < TimeSpan.Zero) return d.ToString("d MMM HH:mm");
        if (span.TotalMinutes < 1) return "Just now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min ago";
        if (d.Date == now.Date) return $"Today {d:HH:mm}";
        if (d.Date == now.Date.AddDays(-1)) return $"Yesterday {d:HH:mm}";
        int days = (now.Date - d.Date).Days;
        if (days < 7) return $"{days} days ago";
        if (days < 14) return "Last week";
        return d.ToString(d.Year == now.Year ? "d MMM" : "d MMM yyyy");
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Private helpers of the converters. (WPF's HexBrushConverter calls CategoryUi.HexBrush; this file keeps its own copy so it does
/// not depend on how CategoryUi is ported.)
/// </summary>
internal static class ConvertersHelpers
{
    /// <summary>"#RGB", "#ARGB", "#RRGGBB", "#AARRGGBB" or a colour name → a brush that never changes; null when empty or unreadable.</summary>
    public static IBrush? HexBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        return Color.TryParse(hex.Trim(), out var c) ? new ImmutableSolidColorBrush(c) : null;
    }
}
