namespace VoiceWink.Models;

/// <summary>
/// Everything a failed transcription's retry needs to re-run the pipeline from the
/// retained WAV (REL-12). Captures the RECORDING-SCOPED inputs of the failed
/// attempt; everything else (API keys, globally selected model, vocabulary,
/// formatting settings) is deliberately re-read live at retry time so a fix-key /
/// switch-provider retry works. The App-Mode overrides are captured — NOT
/// re-resolved — matching what a fresh recording in the same target app resolves
/// (`GetService(modelOverride)` prefers the override unconditionally); editing the
/// App Mode config frees only NEW recordings (documented edge, plan v3 [R3]).
///
/// <para>TRN-17 added <c>UserModelPick</c> / <c>UserLanguagePick</c>, which OUTRANK those
/// captured App-Mode overrides — the user chose them against the failure they can see, having
/// been shown what the attempt would otherwise use, which is later evidence than a config
/// resolved at recording start. The precedence itself lives in
/// <see cref="Helpers.RetryAttemptResolution"/>, shared with the picker that pre-selects.</para>
/// </summary>
public sealed record TranscriptionRetryContext(
    string WavPath,                       // the failure-retained recording
    string? ModelOverride,                // App-Mode transient model override, if any
    string? LanguageOverride,             // App-Mode transient language override, if any
    string? LinkedEnhancementId,          // App-Mode linked enhancement, if any
    CustomPrompt? HotkeyPromptOverride,   // the hotkey prompt override the attempt consumed
    IntPtr TargetWindow,                  // original target (gates the fresh recapture, like redo)
    bool WasPushToTalk,                   // send-enter-after-paste must not read live hotkey state
    bool SkipEchoGate = false,            // PRM-4: retry armed FROM an echo block — the user's
                                          // explicit "I really said that"; the re-run bypasses
                                          // both echo gates so it can't loop into the same drop
    bool SkipNoSpeechGate = false,        // VAD gate sibling: retry armed FROM a no-speech block —
                                          // the user's explicit "I really spoke"; the re-run
                                          // bypasses the VAD gate (and its RMS fallback) entirely
    string? UserModelPick = null,         // TRN-17: the retry picker's per-run model choice.
                                          // OUTRANKS ModelOverride and the global setting
                                          // (RetryAttemptResolution). Deliberately a SEPARATE
                                          // field: ModelOverride means "what App Mode resolved
                                          // for the failed attempt", and overloading it would
                                          // rewrite that meaning on every re-arm. NEVER written
                                          // back to settings — this is per-run only (owner rule)
    string? UserLanguagePick = null,      // ditto for the recognition language
    uint TargetPid = 0,                   // PST-27: TargetWindow's process, so a recycled handle never reads as the original
    bool KeepText = false,                // PST-27: this run neither pastes nor copies; never carried by Build
    bool NoEnhancement = false)           // APM-7: the recording's app rule said no text enhancement
{
    /// <summary>
    /// The ONLY pipeline construction point for <see cref="TranscriptionRetryContext"/> —
    /// the gate-bypass carry rules live here so the no-speech block handler and the
    /// pipeline's retry candidate can never diverge. Both Skip flags CARRY from the
    /// consumed retry (PRM-4 round 4: a bypassing retry that fails at a LATER stage must
    /// re-arm still-bypassing, or the same audio gets re-blocked on the next Retry); a
    /// no-speech block additionally SETS its own bypass — the armed retry IS the user's
    /// explicit "I really spoke". internal for test pinning (InternalsVisibleTo).
    /// </summary>
    internal static TranscriptionRetryContext Build(
        string wavPath,
        string? modelOverride,
        string? languageOverride,
        string? linkedEnhancementId,
        bool noEnhancement,
        CustomPrompt? hotkeyPromptOverride,
        IntPtr targetWindow,
        uint targetPid,
        bool wasPushToTalk,
        TranscriptionRetryContext? consumedRetry,
        bool armFromNoSpeechBlock = false)
        => new(wavPath, modelOverride, languageOverride, linkedEnhancementId,
            hotkeyPromptOverride,
            // PST-27: a second failure still compares with the dictation's own window, not the last retry's.
            consumedRetry?.TargetWindow ?? targetWindow, wasPushToTalk,
            SkipEchoGate: consumedRetry?.SkipEchoGate ?? false,
            SkipNoSpeechGate: armFromNoSpeechBlock || (consumedRetry?.SkipNoSpeechGate ?? false),
            // TRN-17: the picks carry too, and for a reason the Skip flags do not share. They do not
            // change what the NEXT attempt does — the dialog always opens and always returns a fresh
            // pick — they are what that dialog PRE-SELECTS. Without the carry, a second failure
            // re-opens defaulted back to the global setting the user just chose against.
            UserModelPick: consumedRetry?.UserModelPick,
            UserLanguagePick: consumedRetry?.UserLanguagePick,
            TargetPid: consumedRetry?.TargetPid ?? targetPid,
            NoEnhancement: noEnhancement);
}
