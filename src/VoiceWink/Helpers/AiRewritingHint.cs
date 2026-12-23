using VoiceWink.Services.System;

namespace VoiceWink.Helpers;

/// <summary>ENH-49: Home's one line about AI enhancement, for a user who dictates without it.</summary>
/// <param name="runsOnThisPc">Whether AI enhancement, once turned on, would run on this PC; asked only when the line is due.</param>
public sealed class AiRewritingHint(SettingsService settings, Func<bool> runsOnThisPc)
{
    internal const int MinDictations = 5;

    internal const string Line = "Clean up your dictations with AI.";
    internal const string LineOnThisPc = Line + " Runs on this PC.";
    internal const string ExampleLink = "See an example";
    internal const string HideLabel = "Hide this line";

    internal const string ExampleTitle = "An example of AI enhancement";
    internal const string SpokenLabel = "What you say";
    internal const string PastedLabel = "What gets pasted";
    internal const string OpenPage = "Open AI Enhancement";

    // Bench case en-selfcorr-2 with the shipped prompt; fixed, so no model runs and no text of the user's leaves the PC.
    internal const string Spoken = "Send the invoice to Mark. Scratch that, send it to Sarah in accounting.";
    internal const string Pasted = "Send the invoice to Sarah in accounting.";

    /// <summary>The line to show after <paramref name="dictations"/> finished dictations, or null for none.</summary>
    internal string? TextFor(int dictations)
    {
        if (dictations < MinDictations
            || settings.GetBool(AppDefaults.AiRewritingHintHidden)
            || settings.GetBool(AppDefaults.AiEnhancementEnabled)
            // AI turns on by itself once this download is in.
            || settings.GetString(AppDefaults.ExpressBuiltInPending, "").Length > 0
            // Stored when AI is switched off on its own page with a prompt active: that user knows it. Other ways off still get the line, and its ✕.
            || settings.GetString(AppDefaults.LastActivePromptId, "").Length > 0)
            return null;
        return runsOnThisPc() ? LineOnThisPc : Line;
    }

    internal void Hide() => settings.SetBool(AppDefaults.AiRewritingHintHidden, true);
}
