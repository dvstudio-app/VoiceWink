using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;
using VoiceWink.Services.System;

namespace VoiceWink.Controls;

/// <summary>SET-8: the line above every page while the settings file could not be read and changes are not saved.</summary>
internal static class SettingsUnreadableBanner
{
    internal const string Message = "Settings could not be read. Changes are not being saved.";

    /// <summary>The banner, or null while settings are saved normally.</summary>
    // No refresh: only the load at startup sets or clears the state in the running app (SET-8).
    internal static UIElement? CreateIfNeeded(SettingsService settings)
    {
        if (!settings.IsFileUnreadable) return null;

        var icon = new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);

        var text = new TextBlock
        {
            Text = Message,
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // Off the UI thread: a shell launch inside a link's Click crashed WinUI (see ShellLink).
        var link = AppTheme.CreateActionLink("Open folder",
            () => _ = Task.Run(() => ShellFolder.Open(Path.GetDirectoryName(settings.FilePath)!)), accessibleName: "Open settings folder");
        link.Margin = new Thickness(0);
        link.VerticalAlignment = VerticalAlignment.Center;

        var row = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { icon, text, link },
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(link, 2);

        var notice = AppTheme.CreateNoticeBox(AppTheme.AccentAmber, row, new Thickness(12, 8, 12, 8));
        AutomationProperties.SetName(notice, Message);

        // The notice tint is translucent and the window's outer grid has no background of its own.
        return new Border
        {
            Background = AppTheme.Brush(AppTheme.ContentBg),
            Padding = new Thickness(12, 4, 12, 8),
            Child = notice,
        };
    }
}
