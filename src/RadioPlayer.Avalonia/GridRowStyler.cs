using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace RadioPlayer;

/// <summary>
/// Replaces WPF's DataGrid RowStyle DataTriggers: each row gets the style classes a function returns for its item
/// (App.axaml styles <c>DataGridRow.played</c>, <c>.missing</c>, <c>.current</c>…). Rows are reused for other items while the list
/// scrolls, so the classes are worked out again every time a row is shown; call <see cref="Refresh"/> after the items changed.
/// </summary>
public static class GridRowStyler
{
    private sealed class Styler
    {
        public Func<object?, IEnumerable<string>> ClassesFor = _ => Array.Empty<string>();
    }

    private static readonly ConditionalWeakTable<DataGrid, Styler> Grids = new();
    /// <summary>The classes this styler put on each row (only those are taken off again: others belong to the grid or the theme).</summary>
    private static readonly ConditionalWeakTable<DataGridRow, List<string>> Given = new();

    public static void Attach(DataGrid grid, Func<object?, IEnumerable<string>> classesFor)
    {
        if (Grids.TryGetValue(grid, out var styler))
            styler.ClassesFor = classesFor;          // (attached again: the new function, the same row hook)
        else
        {
            styler = new Styler { ClassesFor = classesFor };
            Grids.Add(grid, styler);
            grid.LoadingRow += (_, e) => Apply(styler, e.Row);
        }
        Refresh(grid);
    }

    /// <summary>Works out the classes again for the rows on screen now.</summary>
    public static void Refresh(DataGrid grid)
    {
        if (!Grids.TryGetValue(grid, out var styler)) return;
        foreach (var row in grid.GetVisualDescendants().OfType<DataGridRow>())
            if (ReferenceEquals(row.FindAncestorOfType<DataGrid>(), grid)) Apply(styler, row);
    }

    private static void Apply(Styler styler, DataGridRow row)
    {
        var want = new List<string>();
        try
        {
            foreach (var c in styler.ClassesFor(row.DataContext) ?? Array.Empty<string>())
                if (!string.IsNullOrWhiteSpace(c) && !want.Contains(c)) want.Add(c);
        }
        catch { /* a row whose item cannot say: plain */ }

        if (Given.TryGetValue(row, out var had))
        {
            foreach (var c in had)
                if (!want.Contains(c)) row.Classes.Remove(c);
            had.Clear();
            had.AddRange(want);
        }
        else
        {
            Given.Add(row, new List<string>(want));
            // the item of a reused row can change without LoadingRow: follow it
            row.DataContextChanged += (_, _) => Apply(styler, row);
        }
        foreach (var c in want)
            if (!row.Classes.Contains(c)) row.Classes.Add(c);
    }
}
