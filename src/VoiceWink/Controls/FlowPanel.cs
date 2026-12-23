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

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
    {
        var widths = new double[Children.Count];
        for (var i = 0; i < widths.Length; i++)
        {
            Children[i].Measure(availableSize);
            widths[i] = Children[i].DesiredSize.Width;
        }
        _rows = BreakRows(widths, availableSize.Width, HorizontalSpacing);
        var height = _rows.Sum(RowHeight) + Math.Max(0, _rows.Count - 1) * VerticalSpacing;
        var width = CenterRows ? _rows.Select(r => r.Width).DefaultIfEmpty().Max() : availableSize.Width;
        return new Windows.Foundation.Size(width, height);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
    {
        double y = 0;
        foreach (var row in _rows)
        {
            var x = CenterRows ? Math.Max(0, (finalSize.Width - row.Width) / 2) : 0;
            foreach (var child in Children.Skip(row.Start).Take(row.Count))
            {
                var size = child.DesiredSize;
                child.Arrange(new Windows.Foundation.Rect(x, y, size.Width, size.Height));
                x += size.Width + HorizontalSpacing;
            }
            y += RowHeight(row) + VerticalSpacing;
        }
        return new Windows.Foundation.Size(finalSize.Width, Math.Max(0, y - VerticalSpacing));
    }

    private double RowHeight(FlowRow row) => Children.Skip(row.Start).Take(row.Count).Max(c => c.DesiredSize.Height);
}
