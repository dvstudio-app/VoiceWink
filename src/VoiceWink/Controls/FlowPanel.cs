using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoiceWink.Controls;

/// <summary>
/// Simple wrap panel for WinUI 3 (which lacks a built-in WrapPanel).
/// Children flow left-to-right and wrap to the next row when they exceed the available width.
/// </summary>
public sealed class FlowPanel : Panel
{
    public double HorizontalSpacing { get; set; }
    public double VerticalSpacing { get; set; }

    /// <summary>UI-55: each row centred, and the panel only as wide as its widest row.</summary>
    public bool CenterRows { get; set; }

    /// <summary>UI-69: each child gets its row's full height, so its own VerticalAlignment places it, as in a StackPanel.</summary>
    public bool StretchItems { get; set; }

    /// <summary>UI-69: the first child stays at the left edge, everything after it goes to the right edge.</summary>
    public bool PushAfterFirst { get; set; }

    // Kept from Measure, so rounding in Arrange can never move a child to a row that has no height.
    private List<FlowRow> _rows = [];

    /// <summary>One row: its first child, how many it holds and its width without trailing space.</summary>
    internal readonly record struct FlowRow(int Start, int Count, double Width);

    /// <summary>Breaks children of these widths into rows; one wider than <paramref name="available"/> gets its own.</summary>
    internal static List<FlowRow> BreakRows(IReadOnlyList<double> widths, double available, double spacing)
    {
        var rows = new List<FlowRow>();
        var start = 0;
        double width = 0;
        for (var i = 0; i < widths.Count; i++)
        {
            var next = i == start ? widths[i] : width + spacing + widths[i];
            if (i > start && next > available)
            {
                rows.Add(new FlowRow(start, i - start, width));
                start = i;
                next = widths[i];
            }
            width = next;
        }
        if (widths.Count > start) rows.Add(new FlowRow(start, widths.Count - start, width));
        return rows;
    }

    /// <summary>The left, top and height of every child, for rows broken by <see cref="BreakRows"/>.</summary>
    internal static List<(double X, double Y, double Height)> Place(
        IReadOnlyList<FlowRow> rows, IReadOnlyList<(double Width, double Height)> sizes, double panelWidth,
        double horizontalSpacing, double verticalSpacing,
        bool centerRows = false, bool stretchItems = false, bool pushAfterFirst = false)
    {
        var places = new List<(double X, double Y, double Height)>(sizes.Count);
        double y = 0;
        foreach (var row in rows)
        {
            var spare = Math.Max(0, panelWidth - row.Width);
            var x = centerRows ? spare / 2 : pushAfterFirst ? spare : 0;
            var children = sizes.Skip(row.Start).Take(row.Count).ToList();
            var height = children.Max(c => c.Height);
            foreach (var child in children)
            {
                var left = pushAfterFirst && places.Count == 0 ? 0 : x;
                places.Add((left, y, stretchItems ? height : child.Height));
                x += child.Width + horizontalSpacing;
            }
            y += height + verticalSpacing;
        }
        return places;
    }

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
    {
        var widths = new double[Children.Count];
        for (var i = 0; i < widths.Length; i++)
        {
            Children[i].Measure(availableSize);
            widths[i] = Children[i].DesiredSize.Width;
        }
        _rows = BreakRows(widths, availableSize.Width, HorizontalSpacing);
        var height = RowsHeight();
        var width = CenterRows ? _rows.Select(r => r.Width).DefaultIfEmpty().Max() : availableSize.Width;
        return new Windows.Foundation.Size(width, height);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
    {
        var sizes = Children.Select(c => (c.DesiredSize.Width, c.DesiredSize.Height)).ToList();
        var places = Place(_rows, sizes, finalSize.Width, HorizontalSpacing, VerticalSpacing, CenterRows, StretchItems, PushAfterFirst);
        for (var i = 0; i < places.Count; i++)
            Children[i].Arrange(new Windows.Foundation.Rect(places[i].X, places[i].Y, sizes[i].Width, places[i].Height));
        return new Windows.Foundation.Size(finalSize.Width, RowsHeight());
    }

    private double RowsHeight() => _rows.Sum(RowHeight) + Math.Max(0, _rows.Count - 1) * VerticalSpacing;

    private double RowHeight(FlowRow row) => Children.Skip(row.Start).Take(row.Count).Max(c => c.DesiredSize.Height);
}
