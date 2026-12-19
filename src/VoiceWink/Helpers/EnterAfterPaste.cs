namespace VoiceWink.Helpers;

/// <summary>PST-26: why the dictation path held back the Enter it would otherwise press after its paste.</summary>
public enum EnterHold
{
    /// <summary>Nothing held: Enter is sent when the setting and push-to-talk ask for it.</summary>
    None,
    /// <summary>A Retry runs seconds or minutes later, when the cursor may be somewhere else.</summary>
    Retry,
    /// <summary>Part of the speech decoded empty, so the pasted text is incomplete.</summary>
    SpeechLost,
    /// <summary>The AI rewrite failed or was skipped, so the plain transcript was pasted instead.</summary>
    RewriteFailed,
}

/// <summary>PST-26: whether a dictation presses Enter after its paste, and whether it pastes at all.</summary>
public static class EnterAfterPaste
{
    /// <summary>What holds Enter back; <see cref="EnterHold.None"/> when Enter was not wanted or the take is clean.</summary>
    public static EnterHold Hold(bool wanted, bool isRetry, int lostChunks, bool enhancementFailed)
        => !wanted ? EnterHold.None
            : isRetry ? EnterHold.Retry
            : lostChunks > 0 ? EnterHold.SpeechLost
            : enhancementFailed ? EnterHold.RewriteFailed
            : EnterHold.None;

    /// <summary>A shipped translation prompt that failed pastes nothing: the original language in the target is wrong output. A user's skip pastes as asked.</summary>
    internal static bool WithholdPaste(bool enhancementFailed, bool skippedByUser, Models.CustomPrompt? prompt)
        => enhancementFailed && !skippedByUser && LocalPromptClassifier.TargetLanguage(prompt) != null;
}
