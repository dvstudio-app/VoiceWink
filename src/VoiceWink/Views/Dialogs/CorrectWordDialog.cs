using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models.Entities;
using VoiceWink.ViewModels;
using VoiceWink.Views.Pages;

namespace VoiceWink.Views.Dialogs;

/// <summary>DCT-13 "Correct a word", from Home and History: copies the one text corrected; a rule for every new transcript is a separate step.</summary>
public sealed class CorrectWordDialog : ContentDialog
{
    internal const string TitleText = "Correct a word";

    private static ILogger Logger => Log.ForContext<CorrectWordDialog>();

    private readonly DictationText _text;
    private readonly DictionaryViewModel _dictionary;
    private readonly Func<string, Task<bool>> _copy;
    private readonly TextBox _heard;
    private readonly TextBox _correct;
    private readonly TextBlock _status;
    private readonly Button _previewButton;
    private readonly StackPanel _previewPanel;
    private readonly TextBlock _before;
    private readonly TextBlock _after;
    private readonly TextBlock _unchanged;
    private readonly Button _undoButton;
    private (string Heard, string Correct) _previewed;
    private WordReplacement? _savedRule;
    private bool _busy;

    private CorrectWordDialog(DictationText text, string? selected, DictionaryViewModel dictionary, Func<string, Task<bool>> copy)
    {
        _text = text;
        _dictionary = dictionary;
        _copy = copy;

        Title = TitleText;
        CloseButtonText = AppDialog.CloseText;
        PrimaryButtonText = "Copy corrected text";
        DefaultButton = ContentDialogButton.Primary;

        _heard = new TextBox { Text = WordCorrection.Prefill(selected) };
        _correct = new TextBox();
        _status = AppDialog.Body("");
        _status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        _previewButton = AppTheme.CreateSecondaryButton("Always correct this word…", (_, _) => Guarded(ShowPreview));
        _before = AppDialog.Body("");
        _after = AppDialog.Body("");
        _unchanged = AppDialog.Body("");
        _previewPanel = new StackPanel
        {
            Spacing = 4,
            Visibility = Visibility.Collapsed,
            Children =
            {
                AppDialog.Body("Adds a replacement for every new transcript:"),
                _before, _after, _unchanged,
            },
        };
        if (!dictionary.IsDictionaryEnabled)
        {
            _previewPanel.Children.Add(AppDialog.Note("The Dictionary is off, so replacements don't run."));
            _previewPanel.Children.Add(AppTheme.CreateSettingLink(this, SettingsIndex.EnableDictionary));
        }
        var saveButton = AppTheme.CreateSecondaryButton("Save replacement", async (_, _) => await SaveRuleAsync());
        saveButton.HorizontalAlignment = HorizontalAlignment.Left;
        saveButton.Margin = new Thickness(0, AppDialog.LabelGap, 0, 0);
        _previewPanel.Children.Add(saveButton);
        _undoButton = AppTheme.CreateSecondaryButton("Undo replacement", async (_, _) => await UndoRuleAsync());
        _undoButton.Visibility = Visibility.Collapsed;
        foreach (var button in new[] { _previewButton, _undoButton }) button.HorizontalAlignment = HorizontalAlignment.Left;

        _heard.TextChanged += (_, _) => OnWordsChanged();
        _correct.TextChanged += (_, _) => OnWordsChanged();
        OnWordsChanged();
        // WinUI sets its own first focus when the layout loads, in no fixed order with Opened, so that move itself is redirected (DCT-18).
        GettingFocus += SendFirstFocusToTheWordToType;

        // Copying keeps the dialog open, so the same correction can still become a rule.
        PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await CopyAsync();
        };

        AppDialog.ApplyStandard(this, new StackPanel
        {
            Spacing = AppDialog.GroupSpacing,
            Children =
            {
                Texts(text),
                Field("Misheard word", _heard),
                Field("Correct word", _correct),
                _previewButton, _previewPanel, _status, _undoButton,
            },
        });
    }

    /// <summary>Shows the dialog for one text; never throws, since both callers are click handlers.</summary>
    internal static async Task OpenAsync(XamlRoot? xamlRoot, DictationText text, string? selected,
        DictionaryViewModel dictionary, Func<string, Task<bool>> copy)
    {
        if (xamlRoot is null || string.IsNullOrWhiteSpace(text.Shown)) return;
        try
        {
            await DialogLease.MainWindow.ShowAsync(new CorrectWordDialog(text, selected, dictionary, copy) { XamlRoot = xamlRoot }, TitleText);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Could not show the correction dialog");
        }
    }

    /// <summary>The text alone, or the original beside the rewrite, so the user sees which of the two got the word wrong.</summary>
    private FrameworkElement Texts(DictationText text)
    {
        if (text.Enhanced is null) return Boxed("Transcript", text.Plain);
        var grid = new Grid { ColumnSpacing = AppDialog.GroupSpacing };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var original = new StackPanel { Children = { AppDialog.Label("Original"), Boxed("Original", text.Plain) } };
        var enhanced = new StackPanel { Children = { AppDialog.Label("Enhanced"), Boxed("Enhanced", text.Enhanced) } };
        Grid.SetColumn(enhanced, 1);
        grid.Children.Add(original);
        grid.Children.Add(enhanced);
        return grid;
    }

    private ScrollViewer Boxed(string name, string text) => AppDialog.ScrollingText(this, AppDialog.Body(text), name);

    private static StackPanel Field(string label, TextBox box) => new() { Children = { AppDialog.LabelFor(box, label), box } };

    // Once only, and never a Tab or click: later moves are the user's.
    private void SendFirstFocusToTheWordToType(UIElement sender, GettingFocusEventArgs args)
    {
        GettingFocus -= SendFirstFocusToTheWordToType;
        if (args.FocusState == FocusState.Programmatic)
            args.TrySetNewFocusedElement(_heard.Text.Length > 0 ? _correct : _heard);
    }

    private void OnWordsChanged()
    {
        var ready = WordCorrection.IsReady(_heard.Text, _correct.Text);
        IsPrimaryButtonEnabled = ready;
        AppTheme.SetButtonEnabled(_previewButton, ready);
        // The preview belongs to the words it was made from; a changed word needs a new one before it can be saved.
        _previewPanel.Visibility = Visibility.Collapsed;
        ShowStatus("");
    }

    private async Task CopyAsync()
    {
        try
        {
            if (WordCorrection.CorrectedCopy(_text, _heard.Text, _correct.Text) is not { } corrected)
                ShowStatus(WordCorrection.NotInText(_heard.Text, _text.Enhanced is null ? "this text" : "the enhanced text"), problem: true);
            else if (await _copy(corrected.Text))
                ShowStatus(corrected.Places == 1 ? "Corrected text copied." : $"Corrected text copied, {corrected.Places} places changed.");
            else ShowStatus("Couldn't copy the text. Try again.", problem: true);
        }
        catch (Exception ex)
        {
            Fail(ex, "Copying the corrected text failed", "Couldn't copy the text. Try again.");
        }
    }

    private void ShowPreview()
    {
        var ruleInput = _dictionary.RuleInput(_text);
        if (WordCorrection.RuleRefusal(_text, ruleInput, _heard.Text) is { } refusal)
        {
            ShowStatus(refusal, problem: true);
            return;
        }
        var preview = WordCorrection.Preview(ruleInput, _heard.Text, _correct.Text);
        _previewed = (_heard.Text, _correct.Text);
        _before.Text = $"Before: {preview.Before}";
        _after.Text = $"After: {preview.After}";
        _unchanged.Text = $"Not changed: {preview.Unchanged}";
        ShowStatus("");
        _previewPanel.Visibility = Visibility.Visible;
    }

    private async Task SaveRuleAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var result = await _dictionary.AddCorrectionRuleAsync(_previewed.Heard, _previewed.Correct);
            if (result.Saved)
            {
                _savedRule = result.Rule;
                // Before the panel goes: focus would move from Save to Undo, and a second Enter would undo the save.
                _correct.Focus(FocusState.Programmatic);
                _undoButton.Visibility = Visibility.Visible;
                _previewPanel.Visibility = Visibility.Collapsed;
                ShowStatus($"Replacement saved: {DictionaryPage.DescribeRules([_savedRule!])}.");
            }
            else if (result.LoopsWith.Count > 0)
                ShowStatus($"Not saved: loops with {DictionaryPage.DescribeRules(result.LoopsWith)}.", problem: true);
            else if (result.Rule is { } stored)
                ShowStatus($"Not saved: the Dictionary already has {DictionaryPage.DescribeRules([stored])}{(stored.IsEnabled ? "" : ", switched off")}.", problem: true);
        }
        catch (Exception ex)
        {
            Fail(ex, "Saving a correction as a replacement failed", "Failed to add the replacement. Please try again.");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task UndoRuleAsync()
    {
        if (_busy || _savedRule is not { } rule) return;
        _busy = true;
        try
        {
            await _dictionary.DeleteReplacementAsync(rule);
            _savedRule = null;
            _undoButton.Visibility = Visibility.Collapsed;
            ShowStatus($"Replacement removed: {DictionaryPage.DescribeRules([rule])}.");
        }
        catch (Exception ex)
        {
            Fail(ex, "Removing a correction's replacement failed", "Couldn't remove the replacement. Try again.");
        }
        finally
        {
            _busy = false;
        }
    }

    // The matcher can time out, and an exception in a click handler would end the app.
    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception ex) { Fail(ex, "Previewing a correction failed", "Couldn't check this word. Try again."); }
    }

    private void Fail(Exception ex, string logged, string shown)
    {
        Logger.Error(ex, logged);
        ShowStatus(shown, problem: true);
    }

    private void ShowStatus(string text, bool problem = false)
    {
        _status.Text = text;
        _status.Foreground = AppTheme.Brush(problem ? AppTheme.WarningText : AppTheme.TextSecondary);
        _status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length == 0) return;
        AppDialog.AnnounceLiveRegion(_status);
        AppDialog.ScrollTo(_status); // the preview can push it below the fold
    }
}
