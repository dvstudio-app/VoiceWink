namespace VoiceWink.Models;

/// <summary>
/// What the transcription-retry picker needs to render (TRN-17). Plain data, resolved before
/// the dialog opens, so the dialog itself resolves no services and locates nothing.
/// </summary>
/// <param name="Models">
/// The models that can run right now (<see cref="Helpers.RunnableTranscriptionModels"/>) —
/// NON-EMPTY by construction: the empty case is refused before the dialog slot is taken, since
/// an empty picker is a dead end the caller already knew about.
/// </param>
/// <param name="PreselectedModelName">
/// The catalogue name to select, or <c>null</c> when the attempt's model is no longer runnable.
/// Null leaves the combo UNSELECTED and the confirm button disabled — never index 0, which
/// would silently commit whatever presentation order puts at the top.
/// </param>
/// <param name="RequestedModelDisplayName">
/// What the attempt would otherwise have used, for the "can't run right now" line. Already
/// resolved through <see cref="Helpers.ModelDisplayName"/>, so no raw id can reach the dialog.
/// </param>
/// <param name="PreselectedLanguage">The language the attempt would request — an ISO code or <c>"auto"</c>.</param>
/// <param name="Destination">PST-27: the window the text can be pasted into; null = none, the text goes to the clipboard.</param>
public sealed record TranscriptionRetryPickerRequest(
    IReadOnlyList<TranscriptionModelInfo> Models,
    string? PreselectedModelName,
    string RequestedModelDisplayName,
    string PreselectedLanguage,
    Helpers.RetryDestination? Destination = null);

/// <summary>
/// The retry picker's result (TRN-17). Per-run only — it rides the retry context and is NEVER
/// written back to <c>selectedModelName</c> / <c>selectedLanguage</c> (owner decision).
///
/// <para><see cref="Language"/> is the user's ASK, not what the chosen model will recognise
/// with: a model that cannot offer the asked language clamps the combo's DISPLAY to Auto while
/// the ask survives, so switching to a model that CAN offer it restores it — across dialog
/// sessions as well as within one. <c>EffectiveTranscriptionLanguage</c> still clamps at the
/// wire, so committing the ask cannot make a run request something its model rejects.</para>
/// </summary>
/// <param name="KeepText">PST-27: neither paste nor copy; the text stays in VoiceWink.</param>
public sealed record TranscriptionRetrySelection(string ModelName, string Language, bool KeepText = false);
