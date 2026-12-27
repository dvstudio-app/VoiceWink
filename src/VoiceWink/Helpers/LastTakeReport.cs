namespace VoiceWink.Helpers;

/// <summary>REL-68: what the speech model made of a take.</summary>
public enum TakeHeard { Yes, Partly, NoSpeech, Unclear, Failed }

/// <summary>REL-68: whether the AI rewrite of a take ran.</summary>
public enum TakeRewrite { NotRun, Yes, Failed, Skipped, Image }

/// <summary>REL-68: where the text of a take ended up.</summary>
public enum TakePaste { No, Yes, Unconfirmed, OnClipboard }

/// <summary>REL-68: the separate facts about the last take, shown on Home and in the tray menu.</summary>
/// <param name="Language">LNG-5: the words from <see cref="UsedLanguage.Describe"/>; null when the language is not certain.</param>
public sealed record LastTakeReport(TakeHeard Heard, TakeRewrite Rewrite, TakePaste Paste, string? Language = null)
{
    /// <summary>One line per fact, in the order they happened.</summary>
    public IReadOnlyList<string> Lines =>
    [
        "Heard: " + Heard switch
        {
            TakeHeard.Yes => "yes",
            TakeHeard.Partly => "partly",
            TakeHeard.NoSpeech => "no speech",
            TakeHeard.Unclear => "unclear",
            _ => "transcription failed",
        },
        // LNG-5: a language detected in a take without words is a guess.
        .. Language is not null && Heard is TakeHeard.Yes or TakeHeard.Partly ? [$"Language: {Language}"] : Array.Empty<string>(),
        "Rewritten: " + Rewrite switch
        {
            TakeRewrite.Yes => "yes",
            TakeRewrite.Failed => "no, failed",
            TakeRewrite.Skipped => "no, skipped",
            TakeRewrite.Image => "no, image prompt",
            _ => "not run",
        },
        "Pasted: " + Paste switch
        {
            TakePaste.Yes => "yes",
            TakePaste.Unconfirmed => "not confirmed",
            TakePaste.OnClipboard => "no, on the clipboard",
            _ => "no",
        },
    ];

    /// <summary>Every declined paste leaves the text on the clipboard, except the three that never copied it.</summary>
    internal static TakePaste PasteFor(PasteAttemptOutcome outcome) => outcome switch
    {
        PasteAttemptOutcome.Pasted => TakePaste.Yes,
        PasteAttemptOutcome.PasteDeliveryUncertain => TakePaste.Unconfirmed,
        PasteAttemptOutcome.ClipboardSetFailed or PasteAttemptOutcome.Withheld or PasteAttemptOutcome.Kept => TakePaste.No,
        _ => TakePaste.OnClipboard,
    };
}
