using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using VoiceWink.Controls;
using VoiceWink.Helpers;

namespace VoiceWink.Views.Dialogs;

/// <summary>LNC-14 "Tell a friend": the editable share message, copied or handed to the shell; the app sends nothing itself.</summary>
public sealed class TellAFriendDialog : ContentDialog
{
    private const double TileWidth = 80;
    private const double BadgeSize = 40;

    // Brand marks (Simple Icons, CC0) on a 24×24 grid, arc flags spaced as WinUI's path syntax documents; LinkedIn's is its rounded-square logo.
    private const string WhatsAppMark = "M17.472 14.382c-.297-.149-1.758-.867-2.03-.967-.273-.099-.471-.148-.67.15-.197.297-.767.966-.94 1.164-.173.199-.347.223-.644.075-.297-.15-1.255-.463-2.39-1.475-.883-.788-1.48-1.761-1.653-2.059-.173-.297-.018-.458.13-.606.134-.133.298-.347.446-.52.149-.174.198-.298.298-.497.099-.198.05-.371-.025-.52-.075-.149-.669-1.612-.916-2.207-.242-.579-.487-.5-.669-.51-.173-.008-.371-.01-.57-.01-.198 0-.52.074-.792.372-.272.297-1.04 1.016-1.04 2.479 0 1.462 1.065 2.875 1.213 3.074.149.198 2.096 3.2 5.077 4.487.709.306 1.262.489 1.694.625.712.227 1.36.195 1.871.118.571-.085 1.758-.719 2.006-1.413.248-.694.248-1.289.173-1.413-.074-.124-.272-.198-.57-.347m-5.421 7.403h-.004a9.87 9.87 0 0 1-5.031-1.378l-.361-.214-3.741.982.998-3.648-.235-.374a9.86 9.86 0 0 1-1.51-5.26c.001-5.45 4.436-9.884 9.888-9.884 2.64 0 5.122 1.03 6.988 2.898a9.825 9.825 0 0 1 2.893 6.994c-.003 5.45-4.437 9.884-9.885 9.884m8.413-18.297A11.815 11.815 0 0 0 12.05 0C5.495 0 .16 5.335.157 11.892c0 2.096.547 4.142 1.588 5.945L.057 24l6.305-1.654a11.882 11.882 0 0 0 5.683 1.448h.005c6.554 0 11.89-5.335 11.893-11.893a11.821 11.821 0 0 0-3.48-8.413Z";
    private const string LinkedInMark = "M20.447 20.452h-3.554v-5.569c0-1.328-.027-3.037-1.852-3.037-1.853 0-2.136 1.445-2.136 2.939v5.667H9.351V9h3.414v1.561h.046c.477-.9 1.637-1.85 3.37-1.85 3.601 0 4.267 2.37 4.267 5.455v6.286zM5.337 7.433c-1.144 0-2.063-.926-2.063-2.065 0-1.138.92-2.063 2.063-2.063 1.14 0 2.064.925 2.064 2.063 0 1.139-.925 2.065-2.064 2.065zm1.782 13.019H3.555V9h3.564v11.452z";
    private const string XMark = "M18.901 1.153h3.68l-8.04 9.19L24 22.846h-7.406l-5.8-7.584-6.638 7.584H.474l8.6-9.83L0 1.154h7.594l5.243 6.932ZM17.61 20.644h2.039L6.486 3.24H4.298Z";
    private const string MailGlyph = "";
    private const string LinkGlyph = "";

    private static readonly Windows.UI.Color WhatsAppGreen = ColorHelper.FromArgb(255, 0x25, 0xD3, 0x66);
    private static readonly Windows.UI.Color LinkedInBlue = ColorHelper.FromArgb(255, 0x0A, 0x66, 0xC2);
    private static readonly Windows.UI.Color NeutralBadge = ColorHelper.FromArgb(255, 0x8E, 0x8E, 0x93);

    private readonly TextBox _message;
    private readonly TextBlock _status;
    private readonly Func<string, Task<bool>> _copy;

    /// <param name="message">The pre-filled message (<see cref="FeedbackLinks.ShareMessage"/>).</param>
    /// <param name="copy">Puts text on the clipboard; false when it could not.</param>
    public TellAFriendDialog(string message, Func<string, Task<bool>> copy)
    {
        _copy = copy;

        Title = FeedbackLinks.TellAFriendText;
        CloseButtonText = FeedbackLinks.CloseText;
        PrimaryButtonText = FeedbackLinks.CopyMessageText;
        DefaultButton = ContentDialogButton.Primary;

        _message = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            // Bounded so a long paste scrolls inside the box instead of pushing the buttons out of view.
            MaxHeight = 200,
            Text = message,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_message, FeedbackLinks.TellAFriendText);

        _status = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontSize = AppDialog.BodyFontSize,
            TextWrapping = TextWrapping.Wrap,
        };

        // Copying keeps the dialog open, so the user can still share from it afterwards.
        PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (FeedbackLinks.ShareClipboardText(_message.Text) is not { } text) { Show(null, FeedbackLinks.ShareCopyFailure); return; }
            Show(await CopySafelyAsync(text) ? FeedbackLinks.ShareCopied : null, FeedbackLinks.ShareCopyFailure);
        };

        var xFill = AppTheme.IsDark ? Colors.White : Colors.Black;
        var xInk = AppTheme.IsDark ? Colors.Black : Colors.White;
        var tiles = new FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        tiles.Children.Add(Tile("Email", GlyphBadge(MailGlyph, NeutralBadge), (_, _) =>
            Open(FeedbackLinks.BuildShareMailto(_message.Text), FeedbackLinks.ShareMailFailure)));
        tiles.Children.Add(Tile("WhatsApp", MarkBadge(WhatsAppMark, WhatsAppGreen, Colors.White, "W"), (_, _) =>
            Open(FeedbackLinks.BuildWhatsAppShareUrl(_message.Text), FeedbackLinks.ShareBrowserFailure)));
        tiles.Children.Add(Tile("LinkedIn", LinkedInLogo(), (_, _) =>
            Open(FeedbackLinks.BuildLinkedInShareUrl(), FeedbackLinks.ShareBrowserFailure)));
        tiles.Children.Add(Tile("X", MarkBadge(XMark, xFill, xInk, "X"), (_, _) =>
            Open(FeedbackLinks.BuildXShareUrl(_message.Text), FeedbackLinks.ShareBrowserFailure)));
        tiles.Children.Add(Tile(FeedbackLinks.CopyLinkText, GlyphBadge(LinkGlyph, NeutralBadge), async (_, _) =>
            Show(await CopySafelyAsync(VoiceWinkUrls.Share) ? FeedbackLinks.ShareLinkCopied : null, FeedbackLinks.ShareLinkCopyFailure)));

        // UI-42: the shared width, scroller and theme.
        AppDialog.ApplyStandard(this, new StackPanel { Spacing = AppDialog.GroupSpacing, Children = { _message, tiles, _status } });
    }

    /// <summary>One share target: its badge above its name, as a keyboard-reachable card button.</summary>
    private static Button Tile(string label, FrameworkElement badge, RoutedEventHandler onClick)
    {
        var content = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(badge);
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = AppDialog.NoteFontSize,
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var button = AppTheme.CreateCardButton(content, onClick);
        button.Width = TileWidth;
        button.Padding = new Thickness(4, 12, 4, 10);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    private static Border Badge(Windows.UI.Color fill, UIElement child) => new()
    {
        Width = BadgeSize,
        Height = BadgeSize,
        CornerRadius = new CornerRadius(BadgeSize / 2),
        Background = new SolidColorBrush(fill),
        HorizontalAlignment = HorizontalAlignment.Center,
        Child = child,
    };

    // LinkedIn's logo is a rounded square with "in" filling it, never a circle (brand.linkedin.com).
    private static Border LinkedInLogo()
    {
        var logo = MarkBadge(LinkedInMark, LinkedInBlue, Colors.White, "in", markSize: BadgeSize);
        logo.CornerRadius = new CornerRadius(BadgeSize * 1.771 / 24);
        return logo;
    }

    private static Border GlyphBadge(string glyph, Windows.UI.Color fill) =>
        Badge(fill, new FontIcon { Glyph = glyph, FontSize = 18, Foreground = new SolidColorBrush(Colors.White) });

    /// <summary>A brand mark on its colour; the short name stands in should the mark not parse.</summary>
    private static Border MarkBadge(string pathData, Windows.UI.Color fill, Windows.UI.Color ink, string fallback, double markSize = 20)
    {
        UIElement child;
        try
        {
            var path = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), pathData),
                Fill = new SolidColorBrush(ink),
            };
            child = new Viewbox { Width = markSize, Height = markSize, Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
        }
        catch
        {
            child = new TextBlock
            {
                Text = fallback,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(ink),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return Badge(fill, child);
    }

    // The click handlers run inside WinUI's callback, where an exception would end the app.
    private async Task<bool> CopySafelyAsync(string text)
    {
        try { return await _copy(text); }
        catch { return false; }
    }

    private async void Open(string? url, string failure)
    {
        if (url is null) { Show(null, FeedbackLinks.ShareTooLong); return; }
        Show("", failure); // before the launch, so a late success cannot hide a newer line; a refusal is always shown
        if (!await ShellLink.TryOpenAsync(url)) Show(null, failure);
    }

    /// <summary>Shows <paramref name="success"/> (empty hides the line) or, when it is null, <paramref name="failure"/>.</summary>
    private void Show(string? success, string failure)
    {
        var text = success ?? failure;
        _status.Text = text;
        _status.Foreground = AppTheme.Brush(success is null ? AppTheme.WarningText : AppTheme.TextSecondary);
        _status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
