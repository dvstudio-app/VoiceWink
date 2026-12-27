using System;
using VoiceWink.Models.Enums;

namespace VoiceWink.Views;

// ERR-PERSIST controller refactor (2026-07-21): the SINGLE presentation model owned by
// MiniRecorderPresentationController. Replaces the cross-layer epoch/timer/kind machinery
// (PresentationEpochGuard, per-layer dismiss timers, MiniRecorderStateSnapshot/DecideRehydration,
// ShouldResurfaceAfterMessageClear), per the reviewed controller plan (2026-07-21).
//
// These types are public because they appear on MiniRecorderWindow's public IMiniRecorderRenderer
// surface (Render + the handle-carrying events). VoiceWink is an app assembly, not a shipped library,
// so public here is an accessibility formality, not an API-surface commitment.

/// <summary>
/// How long a pill stays on screen. EXPLICIT — never derived from tone (that conflation is what the
/// refactor removes). A pill's lifetime is fixed when it is published.
/// </summary>
public abstract record PillLifetime
{
    private PillLifetime() { }

    /// <summary>A live source owns it (recording pipeline, download, running image job): no dismiss ×,
    /// no expiry. It ends only when the owner withdraws the candidate. A Recording pipeline shows the
    /// same corner × as a CANCEL (HKY-11, <c>MiniRecorderStopRouting.DismissCancelsRecording</c>), not
    /// a dismiss.</summary>
    public sealed record WhileOwned : PillLifetime;

    /// <summary>Persists until the user dismisses it (corner ×) or a higher surface supersedes it.
    /// Error messages and Error-toned redo/retry actions. Shows the ×.</summary>
    public sealed record UntilDismissed : PillLifetime;

    /// <summary>Auto-dismiss after <paramref name="Duration"/> of VISIBLE time; the remaining
    /// duration PAUSES while masked by a higher surface (or while render is suspended/detached) and
    /// RESUMES — never restarts — when the pill becomes current again. Success/Warning action pills.</summary>
    public sealed record TimedVisible(TimeSpan Duration) : PillLifetime;

    /// <summary>Auto-dismiss at a wall-clock deadline regardless of masking. Warning messages
    /// (deadline = emit + the warning timing).</summary>
    public sealed record UntilUtc(DateTimeOffset DeadlineUtc) : PillLifetime;
}

/// <summary>The redo/retry affordance kind (an action pill's identity).</summary>
public enum AffordanceKind { Redo, Retry }

/// <summary>
/// The typed content of a pill. The content TYPE is the discriminator (no separate kind enum / no
/// optional-field bag), so illegal combinations (e.g. a download with a dismiss × and a redo button)
/// are unrepresentable. The renderer switches on the concrete type; <see cref="PillPresentation"/>
/// derives its affordances from content + lifetime.
/// </summary>
public abstract record PillContent
{
    private PillContent() { }

    /// <summary>Transient message pill (Error = persistent+×, Warning = timed).
    /// <paramref name="Action"/> is what a click on the body does (LNC-11) — <c>None</c> for every
    /// message but the license gate's refusal, which opens the License page.</summary>
    public sealed record Message(string Text, MiniRecorderTone Tone, PillMessageAction Action = PillMessageAction.None) : PillContent;

    /// <summary>A recording-pipeline state (Starting/Recording/Transcribing/Enhancing). Owns the
    /// pill while live; carries the stop-button routing inputs — <paramref name="State"/> plus
    /// <paramref name="CanSkipEnhancement"/>, which distinguishes an Enhancing whose stop SKIPS
    /// (main pipeline, raw transcript still pastes) from one whose stop FULL-CANCELS, and so
    /// drives the controller's stop-class handle rotation.
    /// <paramref name="Notice"/> is a transient pipeline-scoped message (AUD-1 mic-fallback)
    /// rendered as the status line INSIDE the pipeline pill — the stop button stays reachable,
    /// unlike a Message pill which would cover it (the same reasoning as ImageJob.Notice);
    /// the controller owns its expiry.
    /// <paramref name="WaitingForImageOptions"/> marks an Enhancing that is waiting on the image-options dialog (UI-5f).
    /// PILL-12: in Transcribing and Enhancing <paramref name="StartedAtUtc"/> is when that stage began,
    /// <paramref name="LongWait"/> says it has run long enough to show a clock, and
    /// <paramref name="DecodedFraction"/> is the share of the audio the engine reported (null = none reported).
    /// PILL-15: <paramref name="SkipPastes"/> is false when skipping the rewrite keeps or copies the text instead of pasting it.</summary>
    public sealed record Pipeline(
        RecordingState State,
        DateTime? StartedAtUtc,
        bool CanSkipEnhancement,
        string? Notice = null,
        bool WaitingForImageOptions = false,
        bool LongWait = false,
        double? DecodedFraction = null,
        bool SkipPastes = true) : PillContent
    {
        /// <summary>The Enhancing status line: the image-options wait names itself (UI-5f).</summary>
        public string EnhancingText => WaitingForImageOptions ? "Waiting for image options..." : "Enhancing...";

        /// <summary>PILL-12: VoiceWink is working and the user waits; the image-options dialog waits on the user instead.</summary>
        public bool IsWorking => State == RecordingState.Transcribing
            || (State == RecordingState.Enhancing && !WaitingForImageOptions);

        /// <summary>PILL-12: the status line carries the stage clock; a notice keeps the line to itself.</summary>
        public bool ShowsClock => LongWait && IsWorking && Notice == null;

        /// <summary>PILL-15: the stop button ends the rewrite only and the plain text carries on; false where a stop cancels everything.</summary>
        public bool StopSkipsRewrite => State == RecordingState.Enhancing && CanSkipEnhancement;

        /// <summary>PILL-12: a long rewrite that can be skipped offers the plain text.</summary>
        public bool OffersPlainText => ShowsClock && StopSkipsRewrite;

        /// <summary>PILL-12: the Transcribing or Enhancing status line at <paramref name="nowUtc"/>, worded as on Audio Transcribe.</summary>
        public string StatusLineAt(DateTime nowUtc)
        {
            if (Notice != null) return Notice;
            var stage = State == RecordingState.Enhancing ? EnhancingText : "Transcribing...";
            return ShowsClock && StartedAtUtc is { } started
                ? Helpers.FileTranscriptionStatus.Format(stage, nowUtc - started, DecodedFraction)
                : stage;
        }

        /// <summary>PILL-12: true when <paramref name="other"/> differs in the decoded share alone, so only the line needs an update.</summary>
        public bool DiffersOnlyInProgressFrom(Pipeline other)
            => this != other && this with { DecodedFraction = other.DecodedFraction } == other;
    }

    /// <summary>Model-download progress (owned by the live download). <paramref name="State"/> is the pipeline state it was shown in: the stop button's label and action both follow it (PILL-9).</summary>
    public sealed record Download(double Fraction, string ModelName, RecordingState State) : PillContent
    {
        /// <summary>In Transcribing a stop ends the whole transcription, not only the download.</summary>
        public string StopLabel => State == RecordingState.Transcribing
            ? Helpers.MiniRecorderStopRouting.TooltipFor(State, isImageJobRunning: false)!
            : "Cancel";
    }

    /// <summary>Background image-generation job (owned by the live job). <paramref name="Notice"/>
    /// is a transient job-scoped message rendered INSIDE the job pill (keeps the cancel button
    /// reachable); <paramref name="Progress"/> is the batch position ("Generating image 2 of 4…",
    /// IMG-3 — null for a single-image job). Render precedence: notice &gt; progress &gt; the plain
    /// "Generating image…" default.</summary>
    public sealed record ImageJob(string? Notice, string? Progress = null) : PillContent;

    /// <summary>A redo/retry affordance pill. Its retained CONTEXT lives in RedoCoordinator/VM; this
    /// is only the visible surface. <paramref name="DoneTake"/> (REL-68) is the unconfirmed take its Done button resolves; null = no button.</summary>
    public sealed record Affordance(AffordanceKind Kind, string Text, MiniRecorderTone Tone, PillMessageAction Action = PillMessageAction.None, string? DoneTake = null) : PillContent;
}

/// <summary>
/// Opaque identity of a specific presentation INSTANCE. Allocated by the controller on each explicit
/// lifecycle op (message emit, affordance arm, source begin, or a change of action/dismiss
/// semantics) — NEVER derived from content equality, so two identical "Recording failed" emissions
/// are distinct instances and the first's pending click is rejected. Replaces every epoch used for
/// UI-dismissal validation.
/// </summary>
public readonly record struct PillHandle(long Value)
{
    public static readonly PillHandle None = new(0);
    public bool IsNone => Value == 0;
}

/// <summary>
/// A fully-resolved pill to render (or the absence of one). Immutable; the controller produces it and
/// the renderer consumes it. Affordances are DERIVED, not free-set:
/// <list type="bullet">
/// <item><see cref="CanDismiss"/> ⇔ lifetime is <see cref="PillLifetime.UntilDismissed"/> (shows ×).</item>
/// <item>The stop button shows for a cancellable live source (Pipeline/ImageJob/Download).</item>
/// <item>The action button shows for an <see cref="PillContent.Affordance"/>.</item>
/// <item><see cref="MessageAction"/> is the body click of a message, an affordance (LNC-11, PILL-11) or a pipeline notice
/// (AUD-64) — <c>None</c> for every other live source and for text that carries no action.</item>
/// </list>
/// </summary>
public sealed record PillPresentation(PillHandle Handle, PillContent Content, PillLifetime Lifetime)
{
    public bool CanDismiss => Lifetime is PillLifetime.UntilDismissed;
    public bool ShowsActionButton => Content is PillContent.Affordance;
    public bool ShowsStopButton => Content is PillContent.Pipeline or PillContent.ImageJob or PillContent.Download;
    public PillMessageAction MessageAction => Content switch
    {
        PillContent.Message m => m.Action,
        PillContent.Affordance a => a.Action,
        PillContent.Pipeline { Notice: { } notice } => Helpers.PillPageLink.ActionFor(notice),
        _ => PillMessageAction.None,
    };
}

/// <summary>
/// The window as seen by the controller: a pure renderer with ONE entry point. The controller is the
/// only caller; App owns the window's create/warm/recreate/close lifecycle separately.
/// </summary>
public interface IMiniRecorderRenderer
{
    /// <summary>Render exactly this presentation, or hide when null. Idempotent; owns the
    /// Show-before-update ordering and stops incompatible mechanical activity. Must run on / marshal
    /// to the UI thread and preserve the inline FIFO render/hide ordering (zombie-pill №2).</summary>
    void Render(PillPresentation? presentation);

    /// <summary>Corner × tapped. Carries the handle captured at pointer-DOWN (ABA guard).</summary>
    event Action<PillHandle> DismissRequested;

    /// <summary>Redo/retry action button tapped. Handle captured at pointer-DOWN.</summary>
    event Action<PillHandle> ActionRequested;

    /// <summary>Stop button tapped (pipeline/download/image-job pills). Handle captured at
    /// pointer-DOWN; the controller routes it against the current content.</summary>
    event Action<PillHandle> StopRequested;

    /// <summary>PILL-12: "Keep the plain text" tapped during a long rewrite. Handle captured at pointer-DOWN.</summary>
    event Action<PillHandle> KeepPlainTextRequested;

    /// <summary>REL-68: "Done" tapped on an unconfirmed paste. Handle captured at pointer-DOWN.</summary>
    event Action<PillHandle> DoneRequested;

    /// <summary>Pill right-clicked to hide it while its owner keeps running (2026-07-30). Handle
    /// captured at pointer-DOWN (ABA guard) and consumed once per press.</summary>
    event Action<PillHandle> HideRequested;

    /// <summary>The body of a message pill was clicked — a left press on the background that was
    /// released WITHOUT crossing the drag threshold (LNC-11). Handle captured at pointer-DOWN (ABA
    /// guard); the controller answers what the message's action is for that handle, so a click on
    /// a plain message, a stale handle or a hidden pill resolves to <see cref="PillMessageAction.None"/>.</summary>
    event Action<PillHandle> MessageActionRequested;
}
