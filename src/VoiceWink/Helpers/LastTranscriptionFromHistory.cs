using VoiceWink.Services.AIEnhancement.LocalEngine;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;
using VoiceWink.Services.TextProcessing;

namespace VoiceWink.Helpers;

/// <summary>UI-63: the last transcription as History holds it, for a start that has none in memory yet.</summary>
internal static class LastTranscriptionFromHistory
{
    /// <summary>The newest text row, processed as a dictation is; null with History off or without such a row.</summary>
    internal static async Task<TakeText?> ReadAsync(
        TranscriptionHistoryService history, SettingsService settings, TextPipelineRunner pipeline)
    {
        // With History off, its newest row is not the last dictation.
        if (!settings.GetBool(AppDefaults.IsHistoryEnabled, true)) return null;
        var page = await history.GetPageAsync(0, 1, imagesOnly: false).ConfigureAwait(false);
        if (page is not [var row]) return null;

        // The row stores the raw transcript, and "auto" for every Parakeet take whatever language was asked for.
        var language = row.Language is null or EffectiveTranscriptionLanguage.Auto
            ? settings.GetString(AppDefaults.SelectedLanguage, EffectiveTranscriptionLanguage.Auto) : row.Language;
        // shortcut: a redo's row holds processed text, so a rule can apply twice, until rows record which text they hold.
        var plain = pipeline.Run(row.Text, language);
        if (string.IsNullOrWhiteSpace(plain)) plain = row.Text; // a rule added since can empty it

        var shown = !string.IsNullOrWhiteSpace(row.EnhancedText) && row.EnhancedText != FirstUseEnhancementFollowUp.FailedMarker
            ? row.EnhancedText : plain;
        return new(shown, DictationText.Create(plain, shown), row.Id);
    }
}
