using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;

namespace VoiceWink.Controls;

/// <summary>LNG-1: the pickers under "My languages" on the Models page, one per language, in the user's order.</summary>
internal sealed class MyLanguagesEditor
{
    private readonly ComboBox[] _pickers;
    private readonly IReadOnlyList<LanguageRow> _rows;
    private bool _loading;

    /// <param name="onChanged">Called with <see cref="Value"/> after each pick by the user.</param>
    internal MyLanguagesEditor(Action<string> onChanged)
    {
        _rows = [new("", "None"), .. LanguagePickerRows.Languages()];
        var panel = new FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        _pickers = new ComboBox[LanguageSet.MaxLanguages];
        for (var i = 0; i < _pickers.Length; i++)
        {
            var picker = new ComboBox { Width = 160 };
            AutomationProperties.SetName(picker, $"Language {i + 1}");
            AppTheme.AllowParentScroll(picker);
            LanguagePickerRows.Fill(picker, _rows, "");
            picker.SelectionChanged += (_, _) => { if (!_loading) onChanged(Value); };
            _pickers[i] = picker;
            panel.Children.Add(picker);
        }
        View = panel;
    }

    internal FlowPanel View { get; }

    /// <summary>What the pickers say now: a list, one language, or "auto" with none picked.</summary>
    internal string Value => LanguageSet.Normalize(string.Join(',', _pickers
        .Select(p => (p.SelectedItem as ComboBoxItem)?.Tag as string)
        .Where(c => !string.IsNullOrEmpty(c))));

    /// <summary>Shows <paramref name="language"/> without reporting it as a pick.</summary>
    internal void Show(string? language)
    {
        _loading = true;
        try
        {
            var codes = LanguageSet.Codes(language);
            for (var i = 0; i < _pickers.Length; i++)
                _pickers[i].SelectedIndex = LanguagePickerRows.IndexOf(_rows, i < codes.Count ? codes[i] : "");
        }
        finally { _loading = false; }
        View.Visibility = Visibility.Visible;
    }
}
