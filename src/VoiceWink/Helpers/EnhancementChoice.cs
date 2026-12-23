using VoiceWink.Models;

namespace VoiceWink.Helpers;

/// <summary>The enhancements the "Run AI again" form offers for one run; choosing one changes no setting (ENH-50).</summary>
internal static class EnhancementChoice
{
    /// <summary>The text enhancements, with the one that ran selected; it keeps its row and its text even if it was deleted or edited since.</summary>
    internal static (IReadOnlyList<CustomPrompt> Rows, int Selected) For(CustomPrompt? ran, IEnumerable<CustomPrompt> prompts)
    {
        var rows = prompts.Where(p => !p.IsImageGeneration).ToList();
        // A run without a text enhancement used the clean-up one (AIEnhancementService's fallback).
        var selected = ran is { IsImageGeneration: false }
            ? ran
            : rows.FirstOrDefault(p => p.SeedKey == PromptTemplates.ImproveAccuracy.Key) ?? PredefinedPrompts.Default;
        var index = rows.FindIndex(p => p.Id == selected.Id);
        if (index >= 0) rows[index] = selected;
        else rows.Insert(index = 0, selected);
        return (rows, index);
    }
}
