namespace VoiceWink.Helpers;

/// <summary>HIS-8: the sizes behind the History page's two layouts, list above the preview or beside it; no WinUI types, so they can be tested.</summary>
internal static class HistoryLayout
{
    /// <summary>The draggable strip between the panes, its height or its width.</summary>
    internal const double SplitterSize = 16;

    /// <summary>The narrowest list that still fits a row's time and four buttons on one line.</summary>
    internal const double ListMinWidth = 280;

    internal const double PreviewMinWidth = 300;

    /// <summary>The least height of the two panes side by side, the same as the stacked panes' two minimums and the splitter.</summary>
    internal const double SideBySideMinHeight = 236;

    /// <summary>Whether two usable panes fit beside each other in this content width.</summary>
    internal static bool FitsSideBySide(double width) => width >= ListMinWidth + SplitterSize + PreviewMinWidth;

    /// <summary>The tallest a generated image is shown: beside the list it may fill the pane, and still be seen whole.</summary>
    internal static double ImageMaxHeight(bool sideBySide, double paneHeight) => sideBySide ? Math.Max(400, paneHeight) : 400;

    /// <summary>The list's width beside the preview, for its share of a page this wide; both panes keep their minimum.</summary>
    internal static double ListWidth(double share, double width)
    {
        var both = width - SplitterSize;
        return Math.Clamp(share * both, ListMinWidth, Math.Max(ListMinWidth, both - PreviewMinWidth));
    }

    /// <summary>The row at the top of a scrolled list, and how far into it the view starts (0 to 1).</summary>
    internal static (int Row, double Into) TopRow(IReadOnlyList<double> heights, double spacing, double offset)
    {
        if (offset <= 0) return (0, 0);
        double top = 0;
        for (var i = 0; i < heights.Count; i++)
        {
            if (heights[i] > 0 && offset < top + heights[i])
                return (i, Math.Max(0, offset - top) / heights[i]);
            top += heights[i] + spacing;
        }
        return (heights.Count, 0);
    }

    /// <summary>The scroll offset that puts that row back at the top after the rows changed height.</summary>
    internal static double OffsetOf((int Row, double Into) place, IReadOnlyList<double> heights, double spacing)
    {
        double top = 0;
        for (var i = 0; i < place.Row && i < heights.Count; i++)
            top += heights[i] + spacing;
        return place.Row < heights.Count ? top + place.Into * heights[place.Row] : top;
    }
}
