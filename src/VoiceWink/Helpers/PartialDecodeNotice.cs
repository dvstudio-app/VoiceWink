namespace VoiceWink.Helpers;

/// <summary>TRN-96b: what the pill says, and whether Retry is offered, when part of a delivered dictation decoded empty; it outranks the AI redo pill, failed or not, because Retry re-runs both steps.</summary>
public static class PartialDecodeNotice
{
    /// <summary>The pill sentence: the cause only, within the 55-unit pill budget.</summary>
    public const string Message = "Part of the recording wasn't transcribed";

    /// <summary>PST-26: the same notice when it also held back the Enter push-to-talk would have pressed.</summary>
    public const string NotSentMessage = "Not sent: part of the recording wasn't transcribed";

    /// <summary>REL-71: the same notice when the paste was declined and the text waits on the clipboard.</summary>
    public const string ClipboardMessage = "Part wasn't transcribed — the text is on the clipboard";

    /// <summary>PST-27: the same notice when the user chose to keep the text.</summary>
    public const string KeptMessage = "Part wasn't transcribed — the rest is on Home";

    /// <summary>TRN-120: the line on a finished file transcript.</summary>
    internal static string FileMessage(int lostChunks) => lostChunks == 1
        ? "1 part of the audio wasn't transcribed. Another speech model may transcribe it."
        : $"{lostChunks} parts of the audio weren't transcribed. Another speech model may transcribe them.";

    /// <summary>Offer Retry whenever the recording is still on disk, a failed copy included (REL-71); a withheld translation keeps its own pill and redo.</summary>
    internal static bool ShouldOfferRetry(int lostChunks, PasteAttemptOutcome outcome, bool wavStillExists)
        => lostChunks > 0 && wavStillExists && outcome is not PasteAttemptOutcome.Withheld;

    /// <summary>The pill for an offered Retry; null keeps the caller's own pill: "check first" for an unconfirmed paste (PST-16), the red error for a failed copy.</summary>
    internal static string? MessageFor(PasteAttemptOutcome outcome, bool pasteLanded, bool enterHeld)
        => outcome is PasteAttemptOutcome.PasteDeliveryUncertain or PasteAttemptOutcome.ClipboardSetFailed ? null
            : outcome is PasteAttemptOutcome.Kept ? KeptMessage
            : !pasteLanded ? ClipboardMessage
            : enterHeld ? NotSentMessage : Message;

    /// <summary>The Retry this notice arms: the recording already passed the no-speech gate, and a Retry never sends Enter (PST-26).</summary>
    public static Models.TranscriptionRetryContext RetryContextFor(
        Models.TranscriptionRetryContext candidate)
        => candidate with { SkipNoSpeechGate = true, WasPushToTalk = false };
}
