using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VoiceWink.Helpers;
using VoiceWink.Services.Support;

namespace VoiceWink.Views.Dialogs;

/// <summary>
/// "What's new" changelog dialog (REL-4). It renders the supplied
/// <see cref="ChangelogEntry"/> list and does NOT persist anything. The caller decides whether to
/// advance the last-seen marker (the auto-after-update path does; the About page does not).
/// With an intro, all entries are one list (<see cref="ChangelogDigest"/>); without one they are the
/// history, the newest open. All UI is built in code-behind, per the WinUI 3 constraints.
/// </summary>
public sealed class WhatsNewDialog : ContentDialog
{
    private string? _showMeTag;

    public WhatsNewDialog(IReadOnlyList<ChangelogEntry> entries, string? intro = null)
    {
        Title = "What's new in VoiceWink";
        PrimaryButtonText = "Got it";
        DefaultButton = ContentDialogButton.Primary;
        // UI-42: the shared width and blue button; a fixed-height scroller, so the dialog does not grow with the list.
        // 480: six highlights and both closed rows fit at the default window size.
        AppDialog.ApplyStandard(this, BuildBody(entries, intro), 480);
        AppTheme.CentreCommandButton(this); // the lone button sits in the right half otherwise
        // UPD-20: WinUI's first focus goes to the first button in the list, which can scroll it and gives Enter to "Show me".
        GettingFocus += SendFirstFocusToGotIt;
        // UPD-20: the page opens only once the dialog is gone.
        Closed += (_, _) =>
        {
            if (_showMeTag is { } tag) App.MainWindowInstance?.NavigateToPage(tag);
        };
    }

    // Once only, and never a Tab or click: later moves are the user's.
    private void SendFirstFocusToGotIt(UIElement sender, GettingFocusEventArgs args)
    {
        GettingFocus -= SendFirstFocusToGotIt;
        if (args.FocusState == FocusState.Programmatic
            && AppTheme.FindDescendantByName(this, AppDialog.ActionPartName) is { } gotIt)
            args.TrySetNewFocusedElement(gotIt);
    }

    private StackPanel BuildBody(IReadOnlyList<ChangelogEntry> entries, string? intro)
    {
        var panel = new StackPanel();

        if (!string.IsNullOrWhiteSpace(intro))
        {
            var line = AppDialog.Body(intro);
            line.Foreground = AppTheme.Brush(AppTheme.TextSecondary);
            line.Margin = new Thickness(0, 0, 0, 12);
            panel.Children.Add(line);
        }

        if (entries.Count == 0)
        {
            panel.Children.Add(AppDialog.Body("No changelog entries are available."));
        }
        else if (intro is not null)
        {
            AddDigest(panel, ChangelogDigest.Build(entries));
        }
        else
        {
            panel.Children.Add(VersionHeader(entries[0]));
            AddDigest(panel, ChangelogDigest.Build([entries[0]]));
            foreach (var older in entries.Skip(1))
                panel.Children.Add(FoldRow(VersionText(older), body => AddDigest(body, ChangelogDigest.Build([older]))));
        }

        return panel;
    }

    private void AddDigest(StackPanel panel, ChangelogDigest digest)
    {
        foreach (var highlight in digest.Highlights)
            panel.Children.Add(Highlight(highlight));

        // Unsorted lines alone need no row to open first.
        var unsortedOnly = digest.Other.Count == digest.LineCount;
        AddGroup("Improved", "smaller improvement", "smaller improvements", digest.Improved);
        AddGroup("Fixed", "bug fix", "bug fixes", digest.Fixed);
        AddGroup(unsortedOnly ? null : "Other", "other change", "other changes", digest.Other);

        void AddGroup(string? title, string one, string many, IReadOnlyList<string> lines)
        {
            if (lines.Count == 0) return;
            if (!digest.IsShort && !unsortedOnly)
            {
                panel.Children.Add(FoldRow($"{lines.Count} {(lines.Count == 1 ? one : many)}", body => AddBullets(body, lines)));
                return;
            }
            if (title is not null && digest.LineCount > 1) panel.Children.Add(GroupLabel(title));
            AddBullets(panel, lines);
        }
    }

    private static TextBlock GroupLabel(string title)
    {
        var label = AppDialog.Label(title);
        label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return label.AsHeading(3);
    }

    private Grid Highlight(ChangelogHighlight highlight)
    {
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = highlight.Title,
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = AppTheme.Brush(AppTheme.TextPrimary),
                    TextWrapping = TextWrapping.Wrap,
                }.AsHeading(2),
            },
        };
        if (highlight.Text.Length > 0)
        {
            var sentence = AppDialog.Body(highlight.Text);
            sentence.Foreground = AppTheme.Brush(AppTheme.TextSecondary);
            text.Children.Add(sentence);
        }

        var grid = new Grid
        {
            ColumnSpacing = 12,
            Margin = new Thickness(0, 0, 0, 8),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { text },
        };
        if (highlight.Page is { } page)
        {
            var button = AppTheme.CreateCompactButton("Show me", onClick: (_, _) =>
            {
                _showMeTag = page.Tag;
                Hide();
            });
            AppTheme.SetButtonPalette(button, Tint(45), Tint(75), Tint(75));
            AutomationProperties.SetName(button, $"Show me {highlight.Title}");
            button.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);
        }
        return grid;
    }

    /// <summary>A closed row that opens on a click, as the sidebar's More group does; its body is built the first time.</summary>
    private static StackPanel FoldRow(string label, Action<StackPanel> build)
    {
        var chevron = new FontIcon
        {
            FontSize = 10,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(chevron, 1);
        var title = AppDialog.Body(label);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var body = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        var panel = new StackPanel
        {
            BorderBrush = AppTheme.Brush(Tint(80)),
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        var open = false;
        Button row = null!;
        row = AppTheme.CreatePlainButton(new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { title, chevron },
        }, new Thickness(8, 9, 8, 9), 6, (_, _) =>
        {
            open = !open;
            Apply();
            if (open) AppDialog.ScrollTo(panel); // not the body: a long one would push the clicked row out of view
        });
        AppTheme.SetButtonPalette(row, Microsoft.UI.Colors.Transparent, Tint(30), Tint(30));
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(row, label);
        Apply();
        panel.Children.Add(row);
        panel.Children.Add(body);
        return panel;

        void Apply()
        {
            if (open && body.Children.Count == 0) build(body);
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = open ? "\uE70E" : "\uE70D"; // ChevronUp / ChevronDown
            AutomationProperties.SetItemStatus(row, open ? "Expanded" : "Collapsed");
        }
    }

    // The card border and hover colours cannot be seen on a dialog's own background in the dark theme.
    private static Windows.UI.Color Tint(byte alpha) =>
        Microsoft.UI.ColorHelper.FromArgb(alpha, AppTheme.SubtleText.R, AppTheme.SubtleText.G, AppTheme.SubtleText.B);

    private static string VersionText(ChangelogEntry e) => e.Date is null ? $"v{e.Version}" : $"v{e.Version} — {e.Date}";

    private static TextBlock VersionHeader(ChangelogEntry e) => new TextBlock
    {
        Text = VersionText(e),
        FontSize = 16,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = AppTheme.Brush(AppTheme.TextPrimary),
        Margin = new Thickness(0, 0, 0, 10),
    }.AsHeading(2);

    private static void AddBullets(StackPanel panel, IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            var bullet = AppDialog.Body("•  " + line);
            bullet.Margin = new Thickness(8, 0, 8, 8);
            panel.Children.Add(bullet);
        }
    }
}
