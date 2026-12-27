using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace VoiceWink.Helpers;

/// <summary>UI-37: the shared dialog standard — one content width, the app's blue main button, content in the shared scroller.</summary>
internal static class AppDialog
{
    /// <summary>The content width a standard dialog keeps in every state, so it does not resize.</summary>
    internal const double ContentWidth = 440;

    /// <summary>The gap between groups inside a dialog.</summary>
    internal const double GroupSpacing = 12;

    internal const double BodyFontSize = 13;
    internal const double NoteFontSize = 12;

    /// <summary>The one word for closing a dialog that only informs.</summary>
    internal const string CloseText = "Close";

    /// <summary>The one word for closing a dialog without doing its action.</summary>
    internal const string CancelText = "Cancel";

    /// <summary>The gap between a form field's label and its field.</summary>
    internal const double LabelGap = 6;

    /// <summary>The margin under a form field: the group gap, kept by the field so a collapsed row takes no space.</summary>
    internal static Thickness FieldGap => new(0, 0, 0, GroupSpacing);

    /// <summary>A dialog built to the standard; the caller adds its main button and shows it through DialogLease.</summary>
    internal static ContentDialog Create(string title, FrameworkElement? content, string closeText, XamlRoot xamlRoot)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content == null ? null : Wrap(content),
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
            RequestedTheme = AppTheme.ElementTheme,
        };
        UseAccent(dialog, AppTheme.AccentBlue, AppTheme.AccentBlueHover, AppTheme.TextPrimary);
        return dialog;
    }

    /// <summary>A dialog that only informs: a sentence and one centred Close button.</summary>
    internal static ContentDialog Message(string title, string text, XamlRoot xamlRoot)
    {
        var dialog = Create(title, Body(text), "", xamlRoot);
        dialog.PrimaryButtonText = CloseText;
        dialog.DefaultButton = ContentDialogButton.Primary;
        AppTheme.CentreCommandButton(dialog);
        return dialog;
    }

    /// <summary>
    /// A confirmation: the action on the main button, Cancel beside it. A destructive one (delete, reset)
    /// has a red action button and no default button, and focus never lands on the action unless the user moves it there.
    /// </summary>
    internal static ContentDialog Confirm(string title, string text, string action, bool destructive, XamlRoot xamlRoot)
    {
        var dialog = Create(title, Body(text), CancelText, xamlRoot);
        dialog.PrimaryButtonText = action;
        if (!destructive)
        {
            dialog.DefaultButton = ContentDialogButton.Primary;
            return dialog;
        }
        // No default button, so the accent resources reach only the action button the style below names.
        dialog.DefaultButton = ContentDialogButton.None;
        ColourPrimaryWithoutDefault(dialog);
        UseAccent(dialog, FromSwatch(ThemeSwatches.DangerFill), FromSwatch(ThemeSwatches.DangerFillHover), Colors.White);
        // UI-45: WinUI sets its initial focus after Opened, on the first command button (this action) when nothing else takes it.
        var guard = new InitialFocusGuard();
        dialog.GettingFocus += (sender, args) => KeepInitialFocusOffAction(sender, args, guard);
        return dialog;
    }

    /// <summary>The template part name of a ContentDialog's Close (Cancel) button.</summary>
    internal const string CancelPartName = "CloseButton";

    /// <summary>The template part name of a ContentDialog's main (action) button.</summary>
    internal const string ActionPartName = "PrimaryButton";

    /// <summary>UI-45: WinUI's initial focus on the action goes to Cancel, and the move is refused if Cancel cannot take it.</summary>
    private static void KeepInitialFocusOffAction(UIElement sender, Microsoft.UI.Xaml.Input.GettingFocusEventArgs args, InitialFocusGuard guard)
    {
        if (!guard.RedirectsToCancel(args.FocusState, (args.NewFocusedElement as FrameworkElement)?.Name)) return;
        if (AppTheme.FindDescendantByName(sender, CancelPartName) is not Control close || !args.TrySetNewFocusedElement(close))
            args.Cancel = true;
    }

    /// <summary>UI-45: redirects only the dialog's first programmatic focus on the action; later moves (Tab, a click, Narrator) are the user's.</summary>
    internal sealed class InitialFocusGuard
    {
        private bool _settled;

        /// <summary>Whether this focus move onto the dialog's element is sent to Cancel instead.</summary>
        internal bool RedirectsToCancel(FocusState state, string? targetName)
        {
            if (_settled) return false;
            if (state is FocusState.Keyboard or FocusState.Pointer)
            {
                _settled = true;
                return false;
            }
            if (state != FocusState.Programmatic || targetName != ActionPartName) return false;
            _settled = true;
            return true;
        }
    }

    /// <summary>Paints the main button in the dialog's accent without making it the default, so Enter never presses it (UI-44).</summary>
    internal static void ColourPrimaryWithoutDefault(ContentDialog dialog)
    {
        dialog.DefaultButton = ContentDialogButton.None;
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accent)
            dialog.PrimaryButtonStyle = accent;
    }

    /// <summary>Puts keyboard focus on the dialog's Close or Cancel button, so Enter closes it.</summary>
    internal static void FocusClose(ContentDialog dialog) =>
        (AppTheme.FindDescendantByName(dialog, "CloseButton") as Control)?.Focus(FocusState.Programmatic);

    /// <summary>Puts a dialog class (a ContentDialog subclass) on the standard: theme, blue main button, content in the shared scroller.</summary>
    internal static void ApplyStandard(ContentDialog dialog, FrameworkElement content)
    {
        dialog.Content = Wrap(content);
        ApplyStandard(dialog);
    }

    /// <summary>Puts a document dialog class on the standard at a fixed scroller height (UI-42).</summary>
    internal static void ApplyStandard(ContentDialog dialog, FrameworkElement content, double height)
    {
        content.Width = ContentWidth;
        dialog.Content = AppTheme.CreateDialogScroller(dialog, content, height, (string)dialog.Title);
        ApplyStandard(dialog);
    }

    /// <summary>Theme and the blue main button only, for a dialog that has no content or sizes its own (UI-42).</summary>
    internal static void ApplyStandard(ContentDialog dialog)
    {
        dialog.RequestedTheme = AppTheme.ElementTheme;
        UseAccent(dialog, AppTheme.AccentBlue, AppTheme.AccentBlueHover, AppTheme.TextPrimary);
    }

    /// <summary>A form: Save (or another action) as the default button, Cancel beside it (UI-39).</summary>
    internal static ContentDialog Form(string title, string action, XamlRoot xamlRoot)
    {
        var dialog = Create(title, null, CancelText, xamlRoot);
        dialog.PrimaryButtonText = action;
        dialog.DefaultButton = ContentDialogButton.Primary;
        return dialog;
    }

    /// <summary>Sets a standard dialog's content at the standard width, in the shared scroller.</summary>
    internal static void SetContent(ContentDialog dialog, FrameworkElement content) => dialog.Content = Wrap(content);

    /// <summary>Sets the content in the shared scroller with one line pinned below it, visible at every scroll position (UI-41).</summary>
    internal static void SetContent(ContentDialog dialog, FrameworkElement content, FrameworkElement? pinnedBelow)
    {
        if (pinnedBelow == null)
        {
            SetContent(dialog, content);
            return;
        }
        var scroller = Wrap(content);
        pinnedBelow.MaxWidth = ContentWidth;
        pinnedBelow.HorizontalAlignment = HorizontalAlignment.Left;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroller, 0);
        Grid.SetRow(pinnedBelow, 1);
        grid.Children.Add(scroller);
        grid.Children.Add(pinnedBelow);
        dialog.Content = grid;
    }

    /// <summary>Replaces a standard dialog's content with one sentence, as a dialog that reports its own result does.</summary>
    internal static void SetBody(ContentDialog dialog, string text) => SetContent(dialog, Body(text));

    /// <summary>A form field's label: 13 px grey, above its field. Narrator reads it as the field's name (UI-39).</summary>
    internal static TextBlock LabelFor(FrameworkElement field, string text)
    {
        var label = Label(text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(field, label);
        return label;
    }

    /// <summary>A label with no single field to name, such as a group's heading.</summary>
    internal static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = BodyFontSize,
        TextWrapping = TextWrapping.Wrap,
        Foreground = AppTheme.Brush(AppTheme.SubtleText),
        Margin = new Thickness(0, 0, 0, LabelGap),
    };

    /// <summary>A hint under a field: the note style, with the group gap below it.</summary>
    internal static TextBlock Hint(string text)
    {
        var hint = Note(text);
        hint.Margin = new Thickness(0, 0, 0, GroupSpacing);
        return hint;
    }

    /// <summary>Body text: 13 px, primary colour.</summary>
    internal static TextBlock Body(string text) => Text(text, BodyFontSize, AppTheme.TextPrimary);

    /// <summary>Selectable text that scrolls inside its own box, by keyboard too, so a long one leaves the rest of the dialog in view.</summary>
    internal static ScrollViewer ScrollingText(ContentDialog dialog, TextBlock text, string name)
    {
        text.IsTextSelectionEnabled = true;
        var scroller = AppTheme.CreateDialogScroller(text);
        scroller.MaxHeight = 140;
        AppTheme.LetKeyboardScroll(dialog, scroller, name);
        return scroller;
    }

    /// <summary>A note under the content: 12 px, the contrast-checked grey.</summary>
    internal static TextBlock Note(string text) => Text(text, NoteFontSize, AppTheme.SubtleText);

    /// <summary>Has Narrator read a status line that changed; LiveSetting alone announces nothing in WinUI 3.</summary>
    internal static void AnnounceLiveRegion(TextBlock target) =>
        (FrameworkElementAutomationPeer.FromElement(target) ?? FrameworkElementAutomationPeer.CreatePeerForElement(target))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    /// <summary>Scrolls a dialog to an element that was just shown or changed; it is measured first, because WinUI scrolls to the size it already has (REL-80).</summary>
    internal static void ScrollTo(UIElement target)
    {
        target.UpdateLayout();
        target.StartBringIntoView();
    }

    private static ScrollViewer Wrap(FrameworkElement content)
    {
        content.Width = ContentWidth;
        return AppTheme.CreateDialogScroller(content);
    }

    private static TextBlock Text(string text, double size, Windows.UI.Color colour) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Foreground = AppTheme.Brush(colour),
    };

    private static Windows.UI.Color FromSwatch(Rgb s) => ColorHelper.FromArgb(255, s.R, s.G, s.B);

    // The default button otherwise takes the Windows accent colour, which the user can set to anything.
    private static void UseAccent(ContentDialog dialog, Windows.UI.Color fill, Windows.UI.Color hover, Windows.UI.Color label)
    {
        var fillBrush = AppTheme.Brush(fill);
        var hoverBrush = AppTheme.Brush(hover);
        var labelBrush = AppTheme.Brush(label);
        dialog.Resources["AccentButtonBackground"] = fillBrush;
        dialog.Resources["AccentButtonBackgroundPointerOver"] = hoverBrush;
        dialog.Resources["AccentButtonBackgroundPressed"] = hoverBrush;
        dialog.Resources["AccentButtonForeground"] = labelBrush;
        dialog.Resources["AccentButtonForegroundPointerOver"] = labelBrush;
        dialog.Resources["AccentButtonForegroundPressed"] = labelBrush;
        foreach (var key in new[] { "AccentButtonBorderBrush", "AccentButtonBorderBrushPointerOver", "AccentButtonBorderBrushPressed" })
            dialog.Resources[key] = AppTheme.Brush(Colors.Transparent);
    }
}
