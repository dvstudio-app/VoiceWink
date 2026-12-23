using CommunityToolkit.Mvvm.ComponentModel;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.Data;

namespace VoiceWink.Services.AIEnhancement;

/// <summary>
/// Owns the state of the two "act on the last attempt" affordances: the most recent
/// <see cref="RedoContext"/> (redo = re-run enhancement from a transcript) and the most recent
/// <see cref="TranscriptionRetryContext"/> (retry = re-run transcription from failure-retained
/// audio, REL-12), and what the pill shows for each — availability, tone, text and which one armed
/// most recently.
///
/// Dismiss TIMING is not here (ERR-PERSIST controller refactor, 2026-07-21): the single-owner
/// <see cref="VoiceWink.Views.MiniRecorderPresentationController"/> owns every pill's lifetime,
/// pause/resume, and dismissal.
///
/// The two teardowns are independent — <see cref="ClearRedo"/> is redo-only (History-page picker
/// cancel / redo start must never tear down an armed retry; retry teardown is the explicit
/// <see cref="ClearRetry"/>).
///
/// <c>MainViewModel</c> re-raises this class's <c>PropertyChanged</c> under the same property names,
/// because <c>App.xaml.cs</c> subscribes to the view model and translates the changes into
/// controller arm/retire calls (REL-51).
/// </summary>
public sealed class RedoCoordinator : ObservableObject
{
    private readonly ReferencePersistence _referencePersistence;

    public RedoCoordinator(ReferencePersistence referencePersistence)
        => _referencePersistence = referencePersistence;

    /// <summary>Snapshot of the most-recent enhancement, or null if redo is not armed.</summary>
    public RedoContext? LastContext { get; private set; }

    /// <summary>Snapshot of the most-recent failed transcription (retained WAV + the
    /// recording-scoped inputs needed to re-run it), or null if retry is not armed (REL-12).
    /// Deliberately NOT touched by <see cref="ClearRedo"/> — redo teardown paths (History-page
    /// picker cancel, redo start) must never tear down an armed retry.</summary>
    public TranscriptionRetryContext? LastRetryContext { get; private set; }

    /// <summary>Whether the redo affordance is armed. Flipped LAST in <see cref="ArmRedo"/> so the
    /// availability-triggered snapshot App reads is always internally consistent.</summary>
    public bool IsRedoAvailable
    {
        get => _isRedoAvailable;
        private set => SetProperty(ref _isRedoAvailable, value);
    }
    private bool _isRedoAvailable;

    /// <summary>
    /// Whether a failed transcription's retry affordance is armed (REL-12): a retained
    /// WAV + <see cref="TranscriptionRetryContext"/> exist here. Mirrors
    /// <see cref="IsRedoAvailable"/>'s role for App.xaml.cs's PropertyChanged-driven
    /// pill rendering. Flipped LAST in <see cref="ArmRetry"/> (after
    /// RetryStatusText / ArmedAffordance) so the availability-triggered snapshot is
    /// always internally consistent.
    /// </summary>
    public bool IsRetryAvailable
    {
        get => _isRetryAvailable;
        private set => SetProperty(ref _isRetryAvailable, value);
    }
    private bool _isRetryAvailable;

    /// <summary>
    /// Presentation tone of the armed redo pill: Success (green — everything worked),
    /// Warning (amber — the paste was declined but the content is safely on the clipboard),
    /// Error (red — the attempt actually failed). Set BEFORE <see cref="IsRedoAvailable"/> in
    /// <see cref="ArmRedo"/> so App.xaml.cs's IsRedoAvailable-triggered snapshot always reads
    /// a fresh tone; also raises its own PropertyChanged (App observes both — belt and braces
    /// per the Codex final check).
    /// </summary>
    public MiniRecorderTone RedoTone
    {
        get => _redoTone;
        private set => SetProperty(ref _redoTone, value);
    }
    private MiniRecorderTone _redoTone;

    /// <summary>
    /// Which affordance (redo/retry) armed MOST RECENTLY — the recency selector for
    /// both the pill (App reads it on each <c>AffordanceArmed</c> event to publish the winner to
    /// <c>MiniRecorderPresentationController</c>) and the redo-last hotkey routing when BOTH are
    /// armed (a History-page redo can arm redo while a failed dictation's retry stays armed; a fixed
    /// precedence is wrong in one direction or the other — Codex round-2/3). Plain property (no
    /// PropertyChanged): App reads it inside the AffordanceArmed handler.
    /// Written FIRST in each Arm method so an interior apply (affordance set,
    /// availability not yet flipped) falls through to the benign VisibleState/Hidden
    /// branches instead of rendering a half-armed pill.
    /// </summary>
    public ArmedAffordance ArmedAffordance { get; private set; }

    /// <summary>
    /// The redo pill's OWN status text, captured at <see cref="ArmRedo"/> time. The
    /// armed-affordance pill kinds must never render the shared <c>StatusText</c> —
    /// an older armed affordance re-surfacing after the newer one clears would wear
    /// whatever unrelated text was written since (Codex round-3). Plain property,
    /// written before the availability flip.
    /// </summary>
    public string? RedoStatusText { get; private set; }

    /// <summary>Retry counterpart of <see cref="RedoStatusText"/> — the error message
    /// captured at <see cref="ArmRetry"/> time.</summary>
    public string? RetryStatusText { get; private set; }

    /// <summary>Tone of the retry pill (PRM-4): Error for real failures (REL-12
    /// default), Warning for the echo-block retain — "possible echo" is a suspicion,
    /// not a failure, and must render amber (owner UAT 2026-07-18). Written BEFORE
    /// the <see cref="IsRetryAvailable"/> flip, like <see cref="RedoTone"/>.</summary>
    public MiniRecorderTone RetryTone { get; private set; } = MiniRecorderTone.Error;

    /// <summary>
    /// Arm the redo affordance: save the context and flip the observable availability flags.
    /// ORDER MATTERS: <see cref="RedoTone"/> is set BEFORE <see cref="IsRedoAvailable"/>
    /// so App.xaml.cs's availability-triggered snapshot never reads a stale tone.
    /// </summary>
    public void ArmRedo(RedoContext context, string? statusText, MiniRecorderTone tone)
    {
        // ENH-6e claim-before-publish: the armed live claims must exist before any
        // observer can reach the context — a history delete racing this arm would
        // otherwise delete a reference copy out from under the just-armed redo.
        _referencePersistence.SetArmedLiveReferences(PathsOf(context.References));
        LastContext = context;
        // Recency + per-slot text FIRST (plain properties, no PropertyChanged), then
        // tone, then availability — every interior apply the two observable writes
        // trigger sees either a not-yet-armed redo (benign fallthrough) or the fully
        // consistent final state (REL-12 / Codex round-3).
        ArmedAffordance = ArmedAffordance.Redo;
        RedoStatusText = statusText;
        RedoTone = tone;
        IsRedoAvailable = true;
    }

    /// <summary>The redo picker's silent arm: the context and its claims, and redo as the most recent intent — no pill change.</summary>
    public void AdoptRedoForPicker(RedoContext context)
    {
        _referencePersistence.SetArmedLiveReferences(PathsOf(context.References));
        LastContext = context;
        // Opening a redo picker IS the user's most recent intent (REL-12 recency):
        // without this, a stale armed retry would capture the redo-last hotkey while
        // the picker is open and launch an unrelated retry pipeline that then blocks
        // the picker's own redo. IsRedoAvailable stays false, so rendering is
        // unaffected (the affordance branch requires both); a picker cancel falls the
        // affordance back via ClearRedo (→ Retry if one is still armed).
        ArmedAffordance = ArmedAffordance.Redo;
    }

    /// <summary>
    /// Clear all REDO state: the context, its live claims, the observable flags.
    /// Deliberately redo-only (REL-12): History-page redo flows (picker cancel, redo
    /// start) route here and must never tear down an armed retry — retry teardown is
    /// <see cref="ClearRetry"/>.
    /// </summary>
    public void ClearRedo()
    {
        LastContext = null;
        // ENH-6e: the armed context is gone — release its live claims (the release
        // cleanup deletes a reference copy only when no row and no other claim —
        // e.g. an in-flight redo's lease — still references it).
        _referencePersistence.SetArmedLiveReferences(null);
        // Write order is load-bearing (zombie pill №2, 2026-07-11): each observable
        // write triggers an INLINE window re-render via App's PropertyChanged handler,
        // so the redo affordance must be retired BEFORE the tone resets — the old
        // order (RedoTone first) exposed a snapshot (IsRedoAvailable=true,
        // RedoTone=Success, stale RedoStatusText) that rendered a green pill still
        // wearing the previous failure's error text. Mirror of ArmRedo's deliberate
        // tone-BEFORE-availability order: arming reveals last, teardown retires first.
        if (ArmedAffordance == ArmedAffordance.Redo)
        {
            // Clearing redo re-exposes a still-armed retry as the recency winner (App's
            // RetireAffordance(Redo, fallback: retry) surfaces it on the controller); else None.
            ArmedAffordance = LastRetryContext != null
                ? ArmedAffordance.Retry
                : ArmedAffordance.None;
        }
        // IsRedoAvailable last: App observes the true→false transition and calls
        // controller.RetireAffordance(Redo, IsRetryAvailable ? retry-fallback : null).
        IsRedoAvailable = false;
        RedoStatusText = null;
        RedoTone = MiniRecorderTone.Success;
    }

    /// <summary>
    /// Arm the retry affordance (REL-12): a transcription-stage failure retained the
    /// WAV; the pill shows the error with a retry button. <paramref name="statusText"/> is the
    /// pill's own text, immune to later shared StatusText writes.
    /// <paramref name="restored"/>: an older take coming back (REL-68), which leaves an armed redo the most recent.
    /// </summary>
    public void ArmRetry(TranscriptionRetryContext context, MiniRecorderTone tone, string? statusText, bool restored = false)
    {
        LastRetryContext = context;
        if (!restored || !IsRedoAvailable) ArmedAffordance = ArmedAffordance.Retry;
        RetryTone = tone;           // BEFORE the availability flip — see RedoTone ordering
        RetryStatusText = statusText;
        IsRetryAvailable = true;
    }

    /// <summary>The retry picker opening is the user's most recent intent (REL-12 recency); the pill is unchanged.</summary>
    public void MarkRetryMostRecent() => ArmedAffordance = ArmedAffordance.Retry;

    /// <summary>Retry teardown (REL-12): clears the affordance, never the WAV — WAV-file
    /// deletion is the caller's job (<see cref="Helpers.RetainedWavLedger"/>).</summary>
    public void ClearRetry()
    {
        LastRetryContext = null;
        RetryStatusText = null;
        if (ArmedAffordance == ArmedAffordance.Retry)
            ArmedAffordance = LastContext != null
                ? ArmedAffordance.Redo
                : ArmedAffordance.None;
        IsRetryAvailable = false;
    }

    /// <summary>ENH-6f: project a reference-selection list to its paths for the claims registry.</summary>
    internal static IReadOnlyList<string?>? PathsOf(IReadOnlyList<ReferenceImageSelection>? references)
        => references?.Select(r => r.Path).ToArray();

    /// <summary>The scope-match rule, extracted pure so the matrix is test-pinned:
    /// "Delete images" must never retire an armed TEXT redo (and vice versa); an
    /// unknown/future scope retires nothing rather than something.</summary>
    internal static bool BulkDeleteScopeMatchesArmedRedo(
        TranscriptionHistoryService.BulkDeleteScope scope, bool armedWasImageGeneration)
        => scope switch
        {
            TranscriptionHistoryService.BulkDeleteScope.All => true,
            TranscriptionHistoryService.BulkDeleteScope.Images => armedWasImageGeneration,
            TranscriptionHistoryService.BulkDeleteScope.Text => !armedWasImageGeneration,
            _ => false,
        };

    internal static void CollectReferencePaths(
        ref List<string>? into, IReadOnlyList<ReferenceImageSelection>? references)
    {
        if (references == null) return;
        foreach (var reference in references)
        {
            if (!string.IsNullOrWhiteSpace(reference.Path))
                (into ??= new List<string>()).Add(reference.Path);
        }
    }

    private long _generation;

    /// <summary>REL-20: bumped only by <see cref="InvalidatePending"/> (recording start, explicit
    /// dismiss, a History delete covering the picker's content — UI-5d) — never by a re-arm, so an
    /// image job finishing cannot make an open picker stale.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>REL-20: makes every open AI-picker ticket stale.</summary>
    public void InvalidatePending() => Interlocked.Increment(ref _generation);

    /// <summary>REL-20: whether a picker opened at <paramref name="generation"/> may still act.</summary>
    public bool IsCurrent(long generation) => Generation == generation;
}
