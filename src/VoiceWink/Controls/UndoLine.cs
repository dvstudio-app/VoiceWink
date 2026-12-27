using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VoiceWink.Helpers;

namespace VoiceWink.Controls;

/// <summary>HIS-26: the "Deleted. Undo" line floating over the bottom of a page while its <see cref="UndoOffer"/> is open.</summary>
internal static class UndoLine
{
    /// <summary>Puts the line over the page's content; call once, after the content is set.</summary>
    internal static void AttachTo(Page page, UndoOffer offer)
    {
        async Task UndoAsync()
        {
            try { await offer.UndoAsync(); }
            catch (Exception ex) { Log.ForContext(typeof(UndoLine)).Error(ex, "Undoing a delete failed"); }
        }

        var text = new TextBlock
        {
            Text = "Deleted.",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);

        var line = new Border
        {
            Background = AppTheme.Brush(AppTheme.CardBg),
            BorderBrush = AppTheme.Brush(AppTheme.CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 8, 8, 8),
            Margin = new Thickness(0, 0, 0, 24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { text, AppTheme.CreateCompactButton("Undo", onClick: async (_, _) => await UndoAsync()) }
            }
        };

        void Sync()
        {
            line.Visibility = offer.IsOpen ? Visibility.Visible : Visibility.Collapsed;
            // LiveSetting alone announces nothing in WinUI 3; the peer has to raise the change.
            if (offer.IsOpen)
                (FrameworkElementAutomationPeer.FromElement(text) ?? FrameworkElementAutomationPeer.CreatePeerForElement(text))
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        var content = page.Content;
        page.Content = null; // an element has one parent
        page.Content = new Grid { Children = { content, line } };

        void OnChanged() => page.EnqueueWhileLoaded(Detach, Sync);
        // Never ends the offer: a left-behind page would take the undo away from the live one (HIS-30).
        void Detach() => offer.Changed -= OnChanged;

        // HIS-26: a delete that finished after its page was left opened an offer no page was there to end.
        page.Loaded += (_, _) => { Detach(); _ = offer.EndAsync(); offer.Changed += OnChanged; Sync(); };
        // Leaving the page ends the offer, so nothing done on another page can be undone into.
        page.Unloaded += (_, _) => { Detach(); _ = offer.EndAsync(); };
        page.KeyDown += async (_, e) =>
        {
            // A text box keeps its own Ctrl+Z.
            if (e.Key != Windows.System.VirtualKey.Z || !offer.IsOpen || e.OriginalSource is TextBox
                || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                return;
            e.Handled = true;
            await UndoAsync();
        };
    }
}
