using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;

namespace VoiceWink.Views.Dialogs;

/// <summary>UI-40: one template choice — its icon (a hex code point), title, description, optional extra lines, and the value it stands for.</summary>
internal sealed record TemplateChoice<T>(string IconHex, string Title, string Description, UIElement? Extra, T Value);

/// <summary>UI-40: "Add from template" for App Mode and AI Enhancement — each template a real button, so Tab, Enter and Narrator reach it.</summary>
internal static class TemplatePickerDialog
{
    /// <summary>Shows the choices and returns the one picked, or null when the dialog was cancelled; the caller acts after it has closed.</summary>
    internal static async Task<T?> PickAsync<T>(XamlRoot xamlRoot, string emptyText, IReadOnlyList<TemplateChoice<T>> choices,
        string fallbackGlyph, string leaseName) where T : class
    {
        var list = new StackPanel { Spacing = 8 };
        var dialog = AppDialog.Create("Add from template", list, AppDialog.CancelText, xamlRoot);
        T? picked = null;

        if (choices.Count == 0)
            list.Children.Add(AppDialog.Body(emptyText));

        foreach (var choice in choices)
        {
            var captured = choice.Value;
            var button = AppTheme.CreateCardButton(Row(choice, fallbackGlyph), (_, _) =>
            {
                if (picked != null) return; // a second click while the dialog closes keeps the first choice
                picked = captured;
                dialog.Hide();
            });
            AutomationProperties.SetName(button, choice.Title);
            AutomationProperties.SetHelpText(button, choice.Description);
            list.Children.Add(button);
        }

        await DialogLease.MainWindow.ShowAsync(dialog, leaseName);
        return picked;
    }

    private static Grid Row<T>(TemplateChoice<T> choice, string fallbackGlyph)
    {
        var icon = new FontIcon
        {
            FontSize = 20,
            Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        };
        try { icon.Glyph = char.ConvertFromUtf32(Convert.ToInt32(choice.IconHex, 16)); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { icon.Glyph = fallbackGlyph; }

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock
        {
            Text = choice.Title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
        });
        text.Children.Add(AppDialog.Note(choice.Description));
        if (choice.Extra != null) text.Children.Add(choice.Extra);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        return grid;
    }
}
