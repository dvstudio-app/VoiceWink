using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;

namespace VoiceWink.Views;

/// <summary>A text button on the pill: "Keep the plain text" (PILL-12) and "Done" (REL-68).</summary>
internal sealed class PillTextButton
{
    private readonly TextBlock _text;
    private PillHandle _pressHandle;

    /// <param name="renderedHandle">The handle on screen, read at pointer-DOWN like every other pill button.</param>
    /// <param name="requested">Raised on tap with that handle.</param>
    internal PillTextButton(string label, Func<PillHandle> renderedHandle, Action<PillHandle> requested)
    {
        _text = new TextBlock
        {
            Text = label,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Element = new Border
        {
            CornerRadius = new CornerRadius(14),
            MinHeight = 28,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = _text,
        };
        AutomationProperties.SetName(Element, label);
        Element.PointerEntered += (_, _) =>
        {
            var a = AppTheme.AccentGreen;
            Element.Background = AppTheme.Brush(ColorHelper.FromArgb(80, a.R, a.G, a.B));
        };
        Element.PointerExited += (_, _) => Element.Background = MiniRecorderWindow.StopNormalBg();
        Element.PointerPressed += (_, _) => _pressHandle = renderedHandle();
        Element.Tapped += (_, _) => requested(_pressHandle);
        SetVisible(false);
    }

    internal Border Element { get; }

    /// <summary>Shows or hides the button and re-reads the theme, so a live theme switch and a stale hover tint both clear.</summary>
    internal void SetVisible(bool visible)
    {
        _text.Foreground = AppTheme.Brush(AppTheme.TextPrimary);
        Element.Background = MiniRecorderWindow.StopNormalBg();
        Element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
}