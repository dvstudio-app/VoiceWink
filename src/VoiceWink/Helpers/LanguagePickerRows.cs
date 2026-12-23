using Microsoft.UI.Xaml.Controls;
using VoiceWink.ViewModels;

namespace VoiceWink.Helpers;

/// <summary>The rows of the speech-language pickers on Models, App Mode and an AI prompt (LNG-1).</summary>
internal static class LanguagePickerRows
{
    /// <summary>The Models page's "My languages" row; a picker tag, never stored.</summary>
    internal const string MyLanguagesTag = "my-languages";

    /// <summary>Every single language, by display name.</summary>
    internal static IEnumerable<LanguageRow> Languages()
        => ModelManagementViewModel.SupportedLanguages
            .Where(c => c != EffectiveTranscriptionLanguage.Auto)
            .Select(c => new LanguageRow(c, ModelManagementViewModel.GetLanguageDisplayName(c)))
            .OrderBy(r => r.Display, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<LanguageRow> ForModelsPage(string? stored)
        => WithStored([Auto, new(MyLanguagesTag, "My languages"), .. Languages()], LanguageSet.IsSet(stored) ? null : stored);

    /// <summary>For a per-app or per-prompt override; <paramref name="myLanguages"/> is the remembered list, empty when there is none.</summary>
    internal static IReadOnlyList<LanguageRow> ForOverride(string? stored, string myLanguages)
    {
        LanguageRow[] list = LanguageSet.IsSet(myLanguages)
            ? [new(myLanguages, $"My languages: {ModelManagementViewModel.GetLanguageDisplayName(myLanguages)}")]
            : [];
        return WithStored([new("", "Use default"), Auto, .. list, .. Languages()], stored);
    }

    internal static int IndexOf(IReadOnlyList<LanguageRow> rows, string? code)
    {
        for (var i = 0; i < rows.Count; i++)
            if (string.Equals(rows[i].Code, code ?? "", StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    internal static void Fill(ComboBox combo, IReadOnlyList<LanguageRow> rows, string? selected)
    {
        foreach (var row in rows)
            combo.Items.Add(new ComboBoxItem { Content = row.Display, Tag = row.Code });
        combo.SelectedIndex = IndexOf(rows, selected);
    }

    private static LanguageRow Auto => new(EffectiveTranscriptionLanguage.Auto, "Auto-detect");

    /// <summary>Adds a stored value no row carries, so opening a picker and saving never drops it.</summary>
    private static IReadOnlyList<LanguageRow> WithStored(List<LanguageRow> rows, string? stored)
    {
        if (!string.IsNullOrWhiteSpace(stored) && IndexOf(rows, stored) < 0)
            rows.Add(new(stored, LanguageSet.IsSet(stored)
                ? ModelManagementViewModel.GetLanguageDisplayName(stored)
                : $"{stored} (imported)"));
        return rows;
    }
}
