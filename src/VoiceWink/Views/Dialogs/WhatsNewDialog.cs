using System.Text.RegularExpressions;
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
/// advance the last-seen marker (the auto-after-update path does; the Settings reopen does not).
/// All UI is built in code-behind, per the WinUI 3 constraints.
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
        AppDialog.ApplyStandard(this, BuildBody(entries, intro), 380);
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

    private Button ShowMeButton(SidebarLayout.Entry page)
    {
        var button = AppTheme.CreateCompactButton("Show me", onClick: (_, _) =>
        {
            _showMeTag = page.Tag;
            Hide();
        });
        AutomationProperties.SetName(button, $"Show me {page.Label}");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(20, 0, 0, 4); // under the bullet's text, not its dot
        return button;
    }

    private StackPanel BuildBody(IReadOnlyList<ChangelogEntry> entries, string? intro)
    {
        var panel = new StackPanel { Spacing = 10 };

        if (!string.IsNullOrWhiteSpace(intro))
        {
            panel.Children.Add(new TextBlock
            {
                Text = intro,
                Foreground = AppTheme.Brush(AppTheme.TextSecondary),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
            });
        }

        if (entries.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "No changelog entries are available.",
                Foreground = AppTheme.Brush(AppTheme.TextSecondary),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            foreach (var entry in entries)
            {
                panel.Children.Add(VersionHeader(entry));
                var showMe = entry.ShowMe();
                foreach (var section in entry.Sections)
                {
                    if (!string.IsNullOrWhiteSpace(section.Title))
                        panel.Children.Add(SectionLabel(section.Title));
                    foreach (var item in section.Items)
                    {
                        panel.Children.Add(Bullet(item));
                        if (showMe is { } offer && ReferenceEquals(item, offer.Bullet))
                            panel.Children.Add(ShowMeButton(offer.Page));
                    }
                }
            }
        }

        return panel;
    }

    private static TextBlock VersionHeader(ChangelogEntry e) => new TextBlock
    {
        Text = e.Date is null ? $"v{e.Version}" : $"v{e.Version} — {e.Date}",
        FontSize = 16,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = AppTheme.Brush(AppTheme.TextPrimary),
        Margin = new Thickness(0, 8, 0, 2),
    }.AsHeading(2);

    private static TextBlock SectionLabel(string title) => new TextBlock
    {
        Text = title,
        FontSize = 13,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = AppTheme.Brush(AppTheme.TextSecondary),
        Margin = new Thickness(0, 4, 0, 0),
    }.AsHeading(3);

    private static TextBlock Bullet(string text) => new()
    {
        Text = "•  " + StripMarkdown(text),
        FontSize = 13,
        Foreground = AppTheme.Brush(AppTheme.TextPrimary),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(8, 0, 0, 0),
    };

    private static readonly Regex MdLink = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);

    /// <summary>Render the small subset of inline markdown used in the changelog as plain text.</summary>
    private static string StripMarkdown(string s) =>
        MdLink.Replace(s, "$1").Replace("**", string.Empty).Replace("`", string.Empty);
}
