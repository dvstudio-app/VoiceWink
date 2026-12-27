using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Helpers;

/// <summary>HIS-28: History's "On this PC", a privacy claim shown only on an entry that was provably made without sending its audio or text anywhere.</summary>
internal static class OnThisPcLabel
{
    internal const string Text = "On this PC";

    /// <summary>True when the speech model and any AI step ran on this PC; null when that is not certain, never false.</summary>
    /// <param name="isRetry">An earlier attempt may have uploaded the same recording, and the entry does not say so.</param>
    /// <param name="aiRan">Whether an AI step was started, a failed or skipped one included.</param>
    /// <param name="sentToModelLabel">The "Provider/model" the text was handed to. A Local server is not proof: it can be another computer or forward to a cloud.</param>
    // shortcut: a retry never gets the label, upgrade when the retry context says what earlier attempts sent.
    internal static bool? Prove(string? speechModel, bool isRetry, bool aiRan, string? sentToModelLabel)
        => !isRetry
           && PredefinedModels.RuntimeOf(speechModel) is not null
           && (!aiRan || ProviderModelLabel.Parse(sentToModelLabel).Provider == AIProvider.OnThisPc)
            ? true
            : null;
}
