using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VoiceWink.Controls;
using VoiceWink.Helpers;
using VoiceWink.Models.Entities;
using VoiceWink.Services.TextProcessing;

namespace VoiceWink.Views.Pages;

/// <summary>DCT-14: the Dictionary page's Snippets card; the boxes add a snippet, or edit the row whose pencil was pressed.</summary>
internal sealed class SnippetsCard
{
    private static ILogger Logger => Log.ForContext<SnippetsCard>();

    private readonly SnippetService _snippets;
    private readonly UndoOffer _undo;
    private readonly Action<string> _showStatus;
    private readonly Action _clearStatus;
    private readonly TextBox _triggerBox;
    private readonly TextBox _textBox;
    private readonly Button _submitButton;
    private readonly Button _cancelButton;
    private readonly StackPanel _list = new() { Spacing = 6 };
    private List<Snippet> _rows = [];
    private int? _editingId;
    private bool _submitPending;

    public SnippetsCard(SnippetService snippets, UndoOffer undo, Action<string> showStatus, Action clearStatus)
    {
        (_snippets, _undo, _showStatus, _clearStatus) = (snippets, undo, showStatus, clearStatus);

        _triggerBox = new TextBox
        {
            PlaceholderText = "Trigger phrase",
            Height = 34,
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _triggerBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            await SubmitAsync();
        };
        // Enter is a line break here, so this box never submits.
        _textBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Text to paste",
            FontSize = 13,
            MinHeight = 80,
            MaxHeight = 200,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_textBox, ScrollBarVisibility.Auto);
        // A placeholder is gone once text is typed, so a screen reader needs a name of its own.
        AutomationProperties.SetName(_triggerBox, "Trigger phrase");
        AutomationProperties.SetName(_textBox, "Text to paste");

        _submitButton = DictionaryPage.CreateCompactAccentButton("Add");
        _submitButton.Click += async (_, _) => await SubmitAsync();
        _cancelButton = AppTheme.CreateCompactButton("Cancel", onClick: (_, _) => EndEdit(clearBoxes: true));
        _cancelButton.Height = 34;
        AutomationProperties.SetName(_cancelButton, "Cancel editing snippet");
        ShowMode();

        Element = AppTheme.CreateCard(new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = "Snippets",
                    FontSize = 17,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = AppTheme.Brush(AppTheme.TextPrimary),
                    Margin = new Thickness(0, 0, 0, 4),
                }.AsHeading(2),
                new TextBlock
                {
                    Text = "Say only the trigger phrase to paste the saved text.",
                    FontSize = 13,
                    Foreground = AppTheme.Brush(AppTheme.SubtleText),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 16),
                },
                new StackPanel
                {
                    Spacing = 8,
                    Margin = new Thickness(0, 0, 0, 16),
                    Children =
                    {
                        _triggerBox,
                        _textBox,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _submitButton, _cancelButton } },
                    },
                },
                _list,
            },
        });
    }

    public Border Element { get; }

    /// <summary>Set by the page, so a save that ends after the user left touches no control.</summary>
    public bool IsUnloaded { get; set; }

    /// <summary>Reads the list again; a failure is logged and shown and keeps the rows, so it never reports a finished import or save as failed.</summary>
    public async Task LoadAsync()
    {
        try
        {
            var rows = await _snippets.ListAsync();
            if (IsUnloaded) return;
            _rows = rows;
            Refresh();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Snippets could not be listed");
            if (!IsUnloaded) _showStatus("Snippets could not be loaded.");
        }
    }

    private async Task SubmitAsync()
    {
        if (_submitPending || IsUnloaded) return;
        _submitPending = true;
        var (editing, trigger, text) = (_editingId, _triggerBox.Text, _textBox.Text);
        try
        {
            var result = await _snippets.SaveAsync(editing, trigger, text);
            if (IsUnloaded) return;
            switch (result)
            {
                case SnippetSaveResult.Saved:
                    _clearStatus();
                    if (_editingId == editing) // a pencil pressed meanwhile has put its own row in the boxes
                    {
                        DictionaryPage.ClearIfUnchanged(_triggerBox, trigger);
                        DictionaryPage.ClearIfUnchanged(_textBox, text);
                        EndEdit(clearBoxes: false);
                    }
                    await LoadAsync();
                    break;
                case SnippetSaveResult.NoTrigger:
                    _showStatus("Enter a trigger phrase.");
                    break;
                case SnippetSaveResult.NoText:
                    _showStatus("Enter the text to paste.");
                    break;
                case SnippetSaveResult.TriggerTaken:
                    _showStatus("This trigger phrase is already in the list.");
                    break;
                case SnippetSaveResult.Gone:
                    if (_editingId == editing) EndEdit(clearBoxes: false);
                    await LoadAsync();
                    if (!IsUnloaded) _showStatus("That snippet no longer exists. Use Add to create it again.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Save snippet failed");
            if (!IsUnloaded) _showStatus("Failed to save the snippet. Please try again.");
        }
        finally
        {
            _submitPending = false;
        }
    }

    private async Task DeleteAsync(Snippet snippet)
    {
        try
        {
            await _snippets.DeleteAsync(snippet.Id);
            if (IsUnloaded) return;
            _clearStatus();
            _undo.Offer(async () =>
            {
                await _snippets.RestoreAsync(snippet);
                await LoadAsync();
            });
            if (_editingId == snippet.Id) EndEdit(clearBoxes: false); // the typing stays, in case it was the wrong click
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Delete snippet failed");
            if (!IsUnloaded) _showStatus("Failed to delete the snippet. Please try again.");
        }
    }

    private void BeginEdit(Snippet snippet)
    {
        _editingId = snippet.Id;
        (_triggerBox.Text, _textBox.Text) = (snippet.Trigger, snippet.Text);
        ShowMode();
        Refresh();
        _triggerBox.Focus(FocusState.Programmatic);
        _triggerBox.SelectionStart = _triggerBox.Text.Length;
    }

    private void EndEdit(bool clearBoxes)
    {
        _editingId = null;
        if (clearBoxes) (_triggerBox.Text, _textBox.Text) = ("", "");
        ShowMode();
        Refresh();
    }

    private void ShowMode()
    {
        var label = _editingId is null ? "Add" : "Save";
        ((TextBlock)_submitButton.Content).Text = label;
        AutomationProperties.SetName(_submitButton, $"{label} snippet");
        _cancelButton.Visibility = _editingId is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh()
    {
        _list.Children.Clear();
        if (_rows.Count == 0)
        {
            _list.Children.Add(new TextBlock
            {
                Text = "No snippets yet.",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                Margin = new Thickness(0, 4, 0, 4),
            });
            return;
        }
        foreach (var row in _rows) _list.Children.Add(CreateRow(row));
    }

    private Border CreateRow(Snippet snippet)
    {
        static TextBlock Label(string text, Windows.UI.Color color) => new()
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = AppTheme.Brush(color),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var preview = SnippetMatch.OneLine(snippet.Text);
        var texts = new ReplacementRowPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Label(snippet.Trigger, AppTheme.TextPrimary),
                new FontIcon
                {
                    Glyph = "\uE72A", // Forward arrow
                    FontSize = 12,
                    Foreground = AppTheme.Brush(AppTheme.SubtleText),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 10, 0),
                },
                Label(preview.Length > 200 ? preview[..(char.IsHighSurrogate(preview[199]) ? 199 : 200)] : preview, AppTheme.AccentBlueText),
            },
        };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children =
            {
                AppTheme.CreateIconButton("\uE70F", $"Edit snippet: {snippet.Trigger}", (_, _) => BeginEdit(snippet)),
                AppTheme.CreateIconButton("\uE74D", $"Delete snippet: {snippet.Trigger}", async (_, _) => await DeleteAsync(snippet)),
            },
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(controls, 1);
        grid.Children.Add(texts);
        grid.Children.Add(controls);

        // The outline of the row under edit comes out of the padding, so the row does not shift.
        var underEdit = _editingId == snippet.Id;
        return new Border
        {
            Background = AppTheme.Brush(AppTheme.RowBg),
            CornerRadius = new CornerRadius(8),
            Padding = underEdit ? new Thickness(13, 7, 9, 7) : new Thickness(14, 8, 10, 8),
            BorderBrush = underEdit ? AppTheme.Brush(AppTheme.AccentBlue) : null,
            BorderThickness = new Thickness(underEdit ? 1 : 0),
            Child = grid,
        };
    }
}
