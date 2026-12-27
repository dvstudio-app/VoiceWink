using VoiceWink.Models.Enums;

namespace VoiceWink.Helpers;

/// <summary>
/// What a MiniRecorder stop-button tap does. Public (like <c>MainViewModel.StopTapAction</c>)
/// so test theory rows can name members in InlineData; the router itself stays internal.
/// </summary>
public enum MiniRecorderStopAction
{
    /// <summary>Deliberately inert — Idle with nothing to cancel, or an unknown state.</summary>
    None,
    CancelImageJob,
    CancelPipeline,
    ToggleRecording
}

/// <summary>
/// Pure routing for the pill's stop-button tap — WHICH MainViewModel entry the tap invokes
/// (the Transcribing/Enhancing arm routes to <c>CancelPipeline</c>, whose skip-vs-full-cancel
/// refinement stays <c>MainViewModel.ClassifyStopTap</c>'s job). Extracted from the inline
/// Tapped handler after the 2026-07-18 phantom-recording incident: the handler's Idle
/// fall-through called ToggleRecord, so the instant a stop tap cancelled the background image
/// job (4 ms), the SAME button pixels flipped from "cancel the job" to "start a recording"
/// and the user's follow-up tap started one. At Idle the button now cancels the running image
/// job or is inert — and an unknown/future state is inert too, never a recording trigger.
/// Pinned by <c>MiniRecorderStopRoutingTests</c> incl. a RecordingState count pin so a new state gets a
/// conscious arm.
/// </summary>
internal static class MiniRecorderStopRouting
{
    public static MiniRecorderStopAction Decide(RecordingState state, bool isImageJobRunning)
        => state switch
        {
            RecordingState.Idle when isImageJobRunning => MiniRecorderStopAction.CancelImageJob,
            RecordingState.Idle => MiniRecorderStopAction.None,
            RecordingState.Starting or RecordingState.Recording => MiniRecorderStopAction.ToggleRecording,
            RecordingState.Transcribing or RecordingState.Enhancing => MiniRecorderStopAction.CancelPipeline,
            _ => MiniRecorderStopAction.None
        };

    internal const string KeepPlainTextLabel = "Keep the plain text";

    /// <summary>
    /// The stop button's tooltip and accessible name: what a tap does now, read off
    /// <see cref="Decide"/> so the label and the routing cannot disagree (2026-10-14 tooltip pass).
    /// <paramref name="skipsRewrite"/> (PILL-15) marks a text enhancement whose stop goes on with the plain
    /// transcript, pasted unless <paramref name="skipPastes"/> is false; any other Enhancing has nothing to fall back to, so a tap cancels the whole run
    /// (MainViewModel.ClassifyStopTap). Null when a tap does nothing.
    /// </summary>
    public static string? TooltipFor(RecordingState state, bool isImageJobRunning, bool skipsRewrite = false, bool skipPastes = true)
        => Decide(state, isImageJobRunning) switch
        {
            MiniRecorderStopAction.ToggleRecording => "Stop recording",
            MiniRecorderStopAction.CancelPipeline => state != RecordingState.Enhancing ? "Cancel transcription"
                : !skipsRewrite ? "Stop enhancing"
                : skipPastes ? "Paste without AI" : KeepPlainTextLabel,
            MiniRecorderStopAction.CancelImageJob => "Cancel image",
            _ => null
        };

    /// <summary>HKY-11: the pill's corner × cancels the recording (no transcription) only while recording.
    /// The window shows it from the same rule.</summary>
    public static bool DismissCancelsRecording(RecordingState state) => state == RecordingState.Recording;

    /// <summary>HKY-11: the corner ×'s tooltip and accessible name on a recording pill.</summary>
    public const string CancelRecordingLabel = "Cancel recording";
}
