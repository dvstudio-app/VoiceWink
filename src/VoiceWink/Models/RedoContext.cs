using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Models;

/// <summary>
/// Captures all data needed to re-run an enhancement without re-recording.
/// </summary>
public sealed record RedoContext(
    string RawText,              // processed transcript (post text-pipeline, pre-enhancement)
    string? EnhancedText,        // the result from the first enhancement (for reference/logging)
    CustomPrompt? Prompt,        // prompt that was used (may be null for default)
    bool WasImageGeneration,     // true = GenerateImageAsync path, false = EnhanceAsync path
    IntPtr TargetWindow,         // handle of the window to paste into after redo
    bool WasPushToTalk,          // capture for correct send-enter-after-paste on redo
    string TranscriptionModelName, // original Whisper model used for transcription
    // The language the ORIGINAL transcription actually recognised with (TRN-1 step 3, PR A).
    // A redo re-runs ENHANCEMENT on existing text — it never re-transcribes — so its history row
    // must carry the original attempt's language. The two redo history writes previously
    // re-read the LIVE global setting, which is a different value the moment any override
    // applied, or the moment the user changed the setting between recording and redo.
    // The recognition language of the transcription this chain descends from. Null ONLY for a
    // chain with no transcription behind it (IMG-1 text-first entry) — and it stays null there
    // rather than falling back to the live setting, because inventing today's setting records
    // a fact that never happened.
    //
    // REQUIRED, deliberately un-defaulted. A default let a re-arm site omit it and compile
    // silently, so the first redo carried the language and the second dropped it back to the
    // live setting — the very bug this field exists to kill, one redo deeper. Required makes
    // every construction site state its answer, and a text-first chain says `null` out loud.
    string? TranscriptionLanguage,
    AIProvider? PreviousProvider = null,  // provider used in previous generation (for pre-selection)
    string? PreviousModel = null,         // model used in previous generation (for pre-selection)
    string? PreviousImageAspect = null,   // aspect ratio used in previous generation (for pre-selection)
    string? PreviousImageSizeTier = null, // size tier used in previous generation (for pre-selection)
    string? PreviousImageQuality = null,  // image quality used in previous generation (for pre-selection)
    int? PreviousImageCount = null,       // IMG-3: seeds the next dialog's Versions picker AND carries the confirmed run count back to dispatch (dialog-authoritative on confirm, like References); null = fresh chain, seed 1
    bool IsNewGeneration = false,         // IMG-1 text-first entry: no lineage — dialog says "Generate Image"/"Generate", not "Regenerate"/"Run"
    IReadOnlyList<ReferenceImageSelection>? References = null, // ENH-6/6f: reference images riding this generation, selection order (dialog is authoritative — its confirm overwrites this; ALWAYS an immutable snapshot, null ≡ empty)
    string? PreviousImageThinking = null, // image thinking level used in previous generation (for pre-selection)
    string? PreviousImageFormat = null,   // IMG-35: image output format used in previous generation (for pre-selection)
    bool RawTextIsUnprocessed = false,    // DCT-13: a History redo carries the stored transcript, from before the text pipeline
    string? SourceTake = null             // REL-68: the unconfirmed take's recording path; pasting this redo resolves that take
);
