using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;
using VoiceWink.Services.TextProcessing;
using VoiceWink.Services.Transcription;

namespace VoiceWink.ViewModels;

/// <summary>The redo and retry flows, reaching the recording view model through <see cref="IRedoRetryHost"/> (REL-51).</summary>
internal sealed class RedoRetryController
{
    // REL-51: the flows log as the view model they moved out of, so log queries keep matching.
    private static ILogger Logger => Log.ForContext<MainViewModel>();

    private readonly IRedoRetryHost _host;
    private readonly RedoCoordinator _redoCoordinator;
    private readonly LastRecordingSlot _lastRecording;
    private readonly Helpers.PickerWaitCancellation _pickerWait;
    private readonly RedoFocusRetention _redoFocusRetention;
    private readonly CapturedFocusSlot _focusSlot;
    private readonly SettingsService _settings;
    private readonly Services.Data.ReferencePersistence _referencePersistence;
    private readonly AIEnhancementService _enhancement;
    private readonly TranscriptionHistoryWriter _historyWriter;
    private readonly Services.AIEnhancement.ImageGenerationJobService _imageJob;
    private readonly CustomVocabularyService _customVocabulary;
    private readonly UnresolvedTakeKeeper _takes;

    // REL-20: the open AI picker's ticket (one picker at a time — the host's dialog gate).
    private long _pickerGeneration;
    // IMG-46: set at the New image entries only; a later redo of that image still carries RedoContext.IsNewGeneration.
    private bool _pickerIsNewImage;

    /// <summary>IMG-46: true for every cause (a newer recording, the pill's ×, a History delete).</summary>
    internal const string StaleFormMessage = "Not run — the form was out of date";
    private bool _pickerFromChooser;

    public RedoRetryController(
        IRedoRetryHost host,
        RedoCoordinator redoCoordinator,
        LastRecordingSlot lastRecording,
        Helpers.PickerWaitCancellation pickerWait,
        RedoFocusRetention redoFocusRetention,
        CapturedFocusSlot focusSlot,
        SettingsService settings,
        Services.Data.ReferencePersistence referencePersistence,
        AIEnhancementService enhancement,
        TranscriptionHistoryWriter historyWriter,
        Services.AIEnhancement.ImageGenerationJobService imageJob,
        CustomVocabularyService customVocabulary,
        UnresolvedTakeKeeper takes)
    {
        _host = host;
        _redoCoordinator = redoCoordinator;
        _lastRecording = lastRecording;
        _pickerWait = pickerWait;
        _redoFocusRetention = redoFocusRetention;
        _focusSlot = focusSlot;
        _settings = settings;
        _referencePersistence = referencePersistence;
        _enhancement = enhancement;
        _historyWriter = historyWriter;
        _imageJob = imageJob;
        _customVocabulary = customVocabulary;
        _takes = takes;
    }

    /// <summary>
    /// Public wrapper for ClearRedoState. Called from App.xaml.cs when the model picker
    /// dialog is cancelled or cannot show models.
    /// </summary>
    public void ClearRedoStatePublic()
    {
        _host.ClearRedoState();
        // If the redo picker was cancelled after capturing UIA focus, there will be no
        // RedoEnhancementAsync finally block to release the borrowed element.
        _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
        // PST-11: same reasoning for the retained recording element — the redo was abandoned, so
        // its finally will never run. Note this is the PUBLIC wrapper (picker cancel / no models),
        // NOT ClearRedoState itself: that one runs at redo START, before the paste that needs the
        // element, and releasing there would ship the whole feature as a silent no-op.
        _redoFocusRetention.Release();
        // Zombie-pill guard (2026-07-11 incident): opening the picker STOPPED the redo
        // dismiss timer, so after a cancel nothing else will ever hide the pill — and
        // the rehydration decision maps visible+idle+unarmed to VisibleState, not
        // Hidden. The cancel itself must dismiss the pill when nothing owns it.
        if (ShouldHideOrphanedPill(_host.RecordingState, _redoCoordinator.ArmedAffordance, _host.IsMiniRecorderVisible))
            _host.IsMiniRecorderVisible = false;
    }

    /// <summary>REL-20: the AI picker's confirm; a redo whose request went stale stops with a notice, a new image goes on (IMG-46).</summary>
    public Task ConfirmModelPickerAsync(string modelId, AIProvider? providerOverride, RedoContext ctx)
    {
        _pickerWait.EndRedoPicker(); // UI-5d: the dialog has answered; a later trip must not reach the redo it starts
        if (!_pickerIsNewImage && !_redoCoordinator.IsCurrent(_pickerGeneration))
        {
            Logger.Information("AI picker confirmed after its request went stale — abandoning");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            _host.ShowPipelineNotice(StaleFormMessage);
            return Task.CompletedTask;
        }
        // The chooser's re-run arms a new redo; it stays paired with the held recording, so ↻ keeps the chooser.
        var heldWav = _pickerFromChooser ? _lastRecording.Current?.WavPath : null;
        return RedoEnhancementAsync(modelId, providerOverride, ctx, heldWav);
    }

    /// <summary>REL-20: pairs the redo just armed with the held recording it re-ran, if still held.</summary>
    private void PairChooserRedo(string? heldWav)
    {
        if (heldWav != null && _redoCoordinator.LastContext is { } redo)
            _lastRecording.PairIfHeld(heldWav, redo);
    }

    /// <summary>REL-20: the AI picker's cancel (or no root / no models / a fault). Backing out of the
    /// chooser's second step, or a stale picker, changes nothing but the captured target.</summary>
    public void CancelModelPicker()
    {
        _pickerWait.EndRedoPicker(); // UI-5d
        if (_pickerFromChooser || !_redoCoordinator.IsCurrent(_pickerGeneration))
        {
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }
        ClearRedoStatePublic();
    }

    /// <summary>
    /// Pure rule for the picker-cancel teardown: hide the pill iff it is visible with
    /// nothing left to own it — pipeline idle AND no armed affordance (a retry that
    /// took the surface over stays; an active pipeline's state always wins). The
    /// App-side transient error pill is unaffected by the resulting visibility flip:
    /// <c>MiniRecorderLifecycleState.DecideRehydration</c> checks ActiveError BEFORE
    /// visibility, so an unexpired error keeps rendering.
    /// (2026-07-11 zombie-pill incident №1: error redo pill → picker opened → timer
    /// stopped → cancel cleared state but nothing hid the window → a permanently
    /// visible, success-toned redo button with a null context.)
    /// The dead-redo-click sweep in <see cref="RequestModelPicker"/> deliberately does
    /// NOT use this predicate since zombie №2 (2026-07-11): the visibility conjunct
    /// reads the ViewModel flag, and that flag being desynced (false while the window
    /// shows) is exactly the state the click-time sweep must recover from — the click
    /// itself is the visibility evidence there.
    /// </summary>
    internal static bool ShouldHideOrphanedPill(
        RecordingState recordingState,
        ArmedAffordance armedAffordance,
        bool isMiniRecorderVisible)
        => recordingState == RecordingState.Idle
           && armedAffordance == ArmedAffordance.None
           && isMiniRecorderVisible;

    /// <summary>
    /// Re-run transcription from the failure-retained WAV (REL-12). Entered from the
    /// retry pill's button and from the redo-last hotkey (via
    /// <see cref="RedoOrRetryLastAsync"/>). Re-reads CURRENT settings (keys, global
    /// model, vocabulary) so fix-key / switch-provider works; the failed attempt's
    /// App-Mode overrides ride the context (matching what a fresh recording in the
    /// same target app would resolve). Guard order matters: the update-apply refusal
    /// leaves the retry ARMED (the user can retry after the update restart is
    /// declined... the retained WAV is drained at update-quit either way), while the
    /// missing-file case tears it down.
    ///
    /// <para><b>TRN-17: this now opens a picker first</b> — model + recognition language, for this
    /// re-run only. Three consequences worth stating here rather than only at the sites: the paste
    /// target and focus element are captured BEFORE the dialog (showing it foregrounds VoiceWink,
    /// and the capture is <c>GetForegroundWindow</c>); the volatile guards run TWICE, because the
    /// dialog is open for an unbounded time and a recording started under it deletes this WAV; and
    /// a CANCEL deliberately changes nothing at all.</para>
    /// </summary>
    public Task RetryTranscriptionAsync() => RetryTranscriptionAsync(RetrySource.Failure, targetAlreadyCaptured: false);

    /// <summary>REL-20: which retained recording a transcription re-run reads.</summary>
    internal enum RetrySource { Failure, LastRecording }

    /// <param name="targetAlreadyCaptured">The chooser captured the paste target before its own
    /// dialog; every return before the confirm then releases that capture (REL-20).</param>
    internal async Task RetryTranscriptionAsync(RetrySource source, bool targetAlreadyCaptured)
    {
        var fromFailure = source == RetrySource.Failure;
        void ReleaseChooserCapture()
        {
            if (targetAlreadyCaptured) _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
        }
        // REL-20: a failure retry gives up its slot; the last recording is discarded (the file is gone).
        void DropMissingRecording()
        {
            if (fromFailure) _host.ClearRetryState();
            else _lastRecording.Discard("missing");
        }

        var ctx = fromFailure ? _redoCoordinator.LastRetryContext : _lastRecording.Current;
        if (ctx == null)
        {
            Logger.Information(fromFailure
                ? "Retry requested but no retry context is armed"
                : "Transcribe-again requested but no recording is kept");
            ReleaseChooserCapture();
            return;
        }
        var held = ctx;

        if (_host.IsExclusiveMaintenanceActive())
        {
            const string updateMsg = "Update in progress — please wait";
            Logger.Information("Retry blocked: an update is being applied.");
            // A transient maintenance refusal, not a failure — a Warning auto-hides so it can't
            // linger indefinitely if the apply ends without another pill (Codex review 2026-07-20).
            ReleaseChooserCapture();
            _host.EmitMiniRecorderError(updateMsg, MiniRecorderTone.Warning);
            return;
        }

        if (_host.RecordingState != RecordingState.Idle)
        {
            Logger.Information("Retry blocked — pipeline is busy (state={State})", _host.RecordingState);
            ReleaseChooserCapture();
            return;
        }

        // LIC-42: a Retry is a transcription like a recording, so it passes the LIC-3 gate; the retry stays armed.
        if (!_host.IsLicenseAllowingRecording(out var blockedMessage, out _))
        {
            Logger.Information("Retry blocked by license gate: {Message}", blockedMessage);
            ReleaseChooserCapture();
            _host.EmitLicenseRefusalPill(blockedMessage);
            return;
        }

        // IMG-43: transcribing it as ordinary dictation would paste a picture request as text; the retry stays armed.
        if (ctx.HotkeyPromptOverride?.IsImageGeneration == true && RefusesImageWhileOff())
        {
            ReleaseChooserCapture();
            return;
        }

        // A retry is user work like a recording or an Audio Transcribe start: a speech speed check
        // for this retry's own model would otherwise hold the model while the retry queues behind
        // its decode (Kimi diff round). The prepare below offers the check again later.
        Services.Transcription.SpeechSpeedCheck.Current?.CancelForUserWork();

        // Moved AHEAD of ClearRetryState by TRN-17 (it used to sit just after). Same observable
        // outcome — torn down, Error pill — only earlier, because there is now a dialog in
        // between and opening one over a recording that no longer exists is a dead end.
        if (!File.Exists(ctx.WavPath))
        {
            Logger.Warning("Retry requested but the retained recording is gone");
            ReleaseChooserCapture();
            DropMissingRecording();
            _host.EmitMiniRecorderError("Recording no longer available", MiniRecorderTone.Error);
            return;
        }

        // NET-7: resolved here, ahead of the runnable list, because the list now offers this
        // model when it still has to download.
        var attemptModel = Helpers.RetryAttemptResolution.Model(
            userPick: ctx.UserModelPick,
            appModeOverride: ctx.ModelOverride,
            globalSelectedModel: _settings.GetString(
                AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel));

        // TRN-17: what this retry COULD run with, decided before the dialog slot is taken so a
        // refusal never holds it.
        //
        // In its own try because it is the one leg here that touches the filesystem
        // (GetDownloadedModels enumerates the Models directory) and the one that can throw from a
        // catalogue fault (TryResolve throws when two runtimes claim a name). This whole method is
        // fire-and-forget from the pill, so an escaping exception would be swallowed with nothing
        // logged and no pill (both diff reviewers).
        IReadOnlyList<TranscriptionModelInfo> runnable;
        try
        {
            runnable = _host.ResolveRunnableTranscriptionModels(attemptModel);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Could not determine which transcription models can run — retry stays armed");
            ReleaseChooserCapture();
            _host.EmitMiniRecorderError("Couldn't list transcription models", MiniRecorderTone.Warning);
            return;
        }

        if (runnable.Count == 0)
        {
            // A TRANSIENT refusal, so Warning — the house rule the maintenance refusal above
            // follows for the same reason. An Error pill PERSISTS until dismissed
            // (MiniRecorderTimings.DeadlineFor), and it would sit over the still-armed Retry
            // button, which is the user's route back once they add a key or download a model.
            // (An earlier revision used Error and claimed parity with the maintenance refusal —
            // which is Warning. Kimi caught the comment asserting the opposite of the code.)
            Logger.Warning("Retry blocked — no transcription model can run (nothing runnable, no API key)");
            ReleaseChooserCapture();
            _host.EmitMiniRecorderError("No transcription model available", MiniRecorderTone.Warning);
            return;
        }

        // One ContentDialog per XamlRoot, so this shares the enhancement picker's gate. Taken
        // BEFORE any state mutation, for the reason recorded at the field: by the time a
        // second entrant could be refused downstream it has already overwritten the focus and
        // target state the OPEN dialog still owns.
        if (!_host.TryEnterPickerDialogGate())
        {
            Logger.Information("Retry picker request ignored — another dialog is open");
            ReleaseChooserCapture();
            return;
        }

        TranscriptionRetrySelection? selection;
        PasteTargetSnapshot? target = null;
        var waitToken = _pickerWait.Begin(onLastRecording: !fromFailure);
        try
        {
            // Recency (REL-12): opening the retry picker IS the user's most recent intent, so the
            // redo-last hotkey routes here and then no-ops on the CAS above rather than launching
            // the OTHER affordance behind the open dialog. IsRetryAvailable stays true — unlike
            // the redo path, nothing here is hiding a pill. A last-recording re-run arms nothing.
            if (fromFailure) _redoCoordinator.MarkRetryMostRecent();

            // Capture BEFORE the dialog: showing it calls RestoreMainWindow(), and the capture is
            // GetForegroundWindow() (TRN-17). The chooser has already done this (REL-20).
            if (!targetAlreadyCaptured) _host.CapturePickerPasteTarget(ctx.TargetWindow);

            var attemptLanguage = Helpers.RetryAttemptResolution.Language(
                userPick: ctx.UserLanguagePick,
                capturedLanguage: ctx.LanguageOverride,
                globalLanguage: _settings.GetString(AppDefaults.SelectedLanguage, "auto"));

            var handler = _host.ShowTranscriptionRetryPickerRequested;
            if (handler == null)
            {
                // Unreachable in production (App subscribes at startup); reached by tests and by a
                // teardown race. Retrying with today's semantics beats a dead pill — the owner's
                // "always open the dialog" rule is about the shipped path, not about refusing to
                // work when the UI layer is gone.
                Logger.Warning("No retry picker handler — retrying with the current settings");
                selection = null;
            }
            else
            {
                // PST-27: read once, so the name, the default and the paste all describe one capture.
                target = _host.PasteTarget;
                var destination = target is null ? null : Helpers.RetryDestination.For(
                    target, ctx.TargetWindow, ctx.TargetPid, await _host.ReadPasteTargetNameAsync(target));
                if (waitToken.IsCancellationRequested)
                {
                    Logger.Information("Retry picker cancelled while its destination was read — retry superseded");
                    _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
                    return;
                }

                selection = await handler.Invoke(new TranscriptionRetryPickerRequest(
                    Models: runnable,
                    PreselectedModelName: Helpers.RunnableTranscriptionModels.Preselect(runnable, attemptModel),
                    RequestedModelDisplayName: Helpers.ModelDisplayName.Resolve(attemptModel),
                    PreselectedLanguage: attemptLanguage,
                    Destination: destination), waitToken);

                if (selection == null)
                {
                    // CANCEL DOES NOTHING, and that asymmetry with the redo picker's
                    // ClearRedoStatePublic() is deliberate — do not "fix" it by adding a teardown,
                    // which would destroy the user's only copy of the recording. The redo cancel
                    // exists because opening THAT picker stops the redo dismiss timer, so nothing
                    // else would ever hide its pill (the 2026-07-11 zombie-pill incident). This
                    // picker stops no timer: an Error-tone retry pill is UntilDismissed.
                    //
                    // Residual, same as the redo picker's: a WARNING-tone retry pill (echo block,
                    // no-speech block) is TimedVisible 10 s, so a dialog left open longer lets it
                    // auto-dismiss; the retry stays armed and reachable via the redo-last hotkey.
                    Logger.Information("Retry picker cancelled — retry stays armed");
                    _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            // The pill path is fire-and-forget (App discards the task), so an escaping exception
            // is a real surface. Treated as a cancel: armed, WAV intact, capture released.
            Logger.Error(ex, "Retry picker failed — retry stays armed");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }
        finally
        {
            _pickerWait.End(waitToken);
            _host.ExitPickerDialogGate();
        }

        // OWNERSHIP FIRST, ahead of every other post-dialog guard. The dialog was open for an
        // unbounded time; a recording started under it clears this retry and, if it fails, arms a
        // DIFFERENT one. Everything below acts on shared state — the retry slot, the paste target,
        // the focus slot — so a stale completion must touch none of it.
        //
        // File.Exists is NOT a freshness check and cannot stand in for this (Codex diff review):
        // ClearRetryState's delete is fire-and-forget on a thread pool task, so our WAV can still
        // be on disk while a newer retry owns the slot. Clearing then would retire the user's most
        // recent failed dictation, and proceeding would run our audio against the newer retry's
        // paste target. Identity, not value equality — a re-armed value-equal context is a
        // different arming.
        if (!(fromFailure
                ? ReferenceEquals(_redoCoordinator.LastRetryContext, held)
                : ReferenceEquals(_lastRecording.Current, held)))
        {
            Logger.Information("Retry picker completed for a superseded retry — abandoning");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }

        // Re-run the VOLATILE guards: all three can have changed while the dialog was open (the
        // RedoEnhancementAsync precedent). The File.Exists re-check is not redundant with the one
        // before the dialog — a recording started under it deletes this very WAV.
        if (_host.IsExclusiveMaintenanceActive())
        {
            Logger.Information("Retry blocked after the picker: an update is being applied.");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            _host.EmitMiniRecorderError("Update in progress — please wait", MiniRecorderTone.Warning);
            return;
        }

        if (_host.RecordingState != RecordingState.Idle)
        {
            Logger.Information("Retry blocked after the picker — pipeline is busy (state={State})", _host.RecordingState);
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }

        // LIC-42: the licence can end while the picker is open; the retry stays armed.
        if (!_host.IsLicenseAllowingRecording(out blockedMessage, out _))
        {
            Logger.Information("Retry blocked by license gate after the picker: {Message}", blockedMessage);
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            _host.EmitLicenseRefusalPill(blockedMessage);
            return;
        }

        // IMG-43: images can be switched off while the picker is open; the retry stays armed.
        if (ctx.HotkeyPromptOverride?.IsImageGeneration == true && RefusesImageWhileOff())
        {
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }

        if (!File.Exists(ctx.WavPath))
        {
            Logger.Warning("The retained recording went away while the retry picker was open");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            DropMissingRecording();
            _host.EmitMiniRecorderError("Recording no longer available", MiniRecorderTone.Error);
            return;
        }

        // REL-20: the slot hands the recording over only while it still holds this exact context
        // (read before the copy below); the run's own end-of-life disposition then decides its fate.
        if (!fromFailure && !_lastRecording.TryTake(held))
        {
            Logger.Information("Transcribe-again completed for a superseded recording — abandoning");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }

        if (selection != null)
            ctx = ctx with
            {
                UserModelPick = selection.ModelName, UserLanguagePick = selection.Language, KeepText = selection.KeepText
            };

        // PST-27: paste only into the window the form named; a recording started and ended meanwhile captures another.
        if (selection != null
            && (selection.KeepText || !Helpers.MiniRecorderTargetLabel.IsSameCapture(target, _host.PasteTarget)))
        {
            _host.CapturePickerPasteTarget(IntPtr.Zero);
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
        }

        // REL-20: a re-run of delivered text never sends Enter, like an AI redo (no second chat message).
        if (!fromFailure)
            ctx = ctx with { WasPushToTalk = false };

        // Hand the Redo-owned capture to the run that consumes it: the pipeline's finally does an
        // owner-scoped Release(Recording), which would not free a Redo-owned slot.
        _focusSlot.AdoptForRecording();

        // Double-invocation guard for the confirm→pipeline leg; the WAV's ownership transfers to
        // this pipeline run (the run's finally / catch decides its fate). The
        // dialog window itself is guarded by the CAS above, and _stopSingleFlight in
        // StopAndTranscribeAsync remains the backstop for overlapping stops.
        if (fromFailure) _host.ClearRetryState();

        // UI-7: a retry never runs StartRecordingAsync, so the latch would still carry the PREVIOUS
        // recording's answer. The retry decides its own target above (TRN-17 zeroes it when
        // VoiceWink is in front), and the outcome would be right either way — but the pill would
        // read "Dialog was open" about a dialog that closed minutes ago (Kimi round 3). The latch
        // describes one capture; a capture that did not happen owns no value.
        _host.PasteSuppressedByPicker = false;

        Logger.Information(fromFailure
            ? "Retrying transcription from retained recording"
            : "Transcribing the last recording again");
        await _host.StopAndTranscribeAsync(ctx);
    }

    /// <summary>
    /// Redo-last hotkey router (REL-12): recency-first with existence fallback.
    /// Whichever affordance armed LAST wins (a user who ignored a failure and then
    /// did History redos gets the hotkey back on their redo — an armed-forever retry
    /// must not capture the hotkey unboundedly); the other remains the fallback while
    /// it still exists.
    /// </summary>
    public async Task RedoOrRetryLastAsync()
    {
        var redo = _redoCoordinator.LastContext;
        var paired = _lastRecording.PairedRedo;
        var action = Helpers.RedoLastRouting.Decide(
            _redoCoordinator.ArmedAffordance,
            retryArmed: _redoCoordinator.LastRetryContext != null,
            redoArmed: redo != null,
            lastHeld: _lastRecording.Current != null,
            redoPairedWithHeld: redo != null && ReferenceEquals(redo, paired));

        switch (action)
        {
            case Helpers.RedoLastAction.Retry:
                await RetryTranscriptionAsync();
                break;
            case Helpers.RedoLastAction.RetranscribeLast:
                await RetryTranscriptionAsync(RetrySource.LastRecording, targetAlreadyCaptured: false);
                break;
            case Helpers.RedoLastAction.Chooser:
                await OpenRedoChoiceAsync();
                break;
            default:
                RequestModelPicker(); // logs "no recent enhancement" when nothing is armed
                break;
        }
    }

    /// <summary>
    /// REL-20: after a delivered dictation whose run armed a redo, ask which re-run the user wants.
    /// The paste target is captured once, before this dialog; the chosen entry inherits it and
    /// re-checks its own ownership, since a recording can start while the dialog is open.
    /// </summary>
    private async Task OpenRedoChoiceAsync()
    {
        var held = _lastRecording.Current;
        var pairedRedo = _lastRecording.PairedRedo;
        if (held == null) return;
        if (_host.IsExclusiveMaintenanceActive())
        {
            _host.EmitMiniRecorderError("Update in progress — please wait", MiniRecorderTone.Warning);
            return;
        }
        if (_host.RecordingState != RecordingState.Idle)
        {
            Logger.Information("Redo choice blocked — pipeline is busy (state={State})", _host.RecordingState);
            return;
        }
        if (!File.Exists(held.WavPath))
        {
            // The text re-run is still possible; only the audio choice is gone.
            _lastRecording.Discard("missing");
            RequestModelPicker();
            return;
        }
        var handler = _host.ShowRedoChoiceRequested;
        if (handler == null)
        {
            RequestModelPicker();
            return;
        }
        if (!_host.TryEnterPickerDialogGate())
        {
            Logger.Information("Redo choice ignored — another dialog is open");
            return;
        }

        Helpers.RedoChoice? choice;
        // UI-5d: a History delete that retires the paired redo leaves this chooser with a dead "Run AI again".
        var waitToken = pairedRedo != null ? _pickerWait.BeginRedoChoice(pairedRedo.WasImageGeneration) : _pickerWait.Begin(onLastRecording: true);
        try
        {
            _host.CapturePickerPasteTarget(held.TargetWindow);
            choice = await handler.Invoke(waitToken);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Redo choice dialog failed");
            choice = null;
        }
        finally
        {
            _pickerWait.End(waitToken);
            _host.ExitPickerDialogGate();
        }

        // A recording finished while the dialog was open replaces the slot and the redo.
        var stillHeld = ReferenceEquals(_lastRecording.Current, held);
        switch (choice)
        {
            case Helpers.RedoChoice.Transcribe when stillHeld:
                await RetryTranscriptionAsync(RetrySource.LastRecording, targetAlreadyCaptured: true);
                break;
            case Helpers.RedoChoice.Enhance when stillHeld
                && _redoCoordinator.LastContext is { } redo && ReferenceEquals(redo, pairedRedo):
                RequestModelPickerWithContext(redo, fromChooser: true, targetAlreadyCaptured: true);
                break;
            default:
                Logger.Information(choice == null
                    ? "Redo choice cancelled — both stay available"
                    : "Redo choice abandoned — a newer recording replaced it");
                _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
                break;
        }
    }

    /// <summary>REL-68: Home's Retry on the unresolved take, whichever slot holds it.</summary>
    public Task RetryTakeAsync() => _redoCoordinator.LastRetryContext != null
        ? RetryTranscriptionAsync()
        : RetryTranscriptionAsync(RetrySource.LastRecording, targetAlreadyCaptured: false);

    /// <summary>REL-68: the recording that held the take came to nothing, so the take is offered again.</summary>
    public void RestoreHeldTake(bool withText = true)
    {
        if (_takes.TakeBack() is { } take) _host.RestoreTake(take, withText);
    }

    /// <summary>REL-68: the end of a pipeline run decides what happens to the take kept from before it.</summary>
    public void SettleTake(TakeOutcome run)
    {
        var latestText = _redoCoordinator.RetryStatusText;
        switch (_takes.Settle(run))
        {
            case TakeSettlement.Restore:
                RestoreHeldTake(withText: run.Text == null);
                break;
            case TakeSettlement.RestoreAfterNoSpeech:
                Logger.Information("No speech in the new recording; the earlier one stays");
                RestoreHeldTake();
                if (latestText != null) _host.EmitMiniRecorderError(latestText, MiniRecorderTone.Warning);
                break;
            case TakeSettlement.HeldDeleted:
                Logger.Information("The earlier unresolved recording was replaced");
                _host.NotifyHeldRecordingDeleted();
                break;
            case TakeSettlement.Ask when _takes.Question is { } question:
                _ = AskWhichRecordingAsync(question);
                break;
        }
    }

    // A dialog that cannot open or is closed keeps the longer recording.
    private async Task AskWhichRecordingAsync(KeepQuestion question)
    {
        KeepChoice? choice = null;
        if (_host.ShowKeepRecordingRequested is { } show && _host.TryEnterPickerDialogGate())
        {
            var waitToken = _pickerWait.Begin();
            try
            {
                choice = await show(question, waitToken);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Keep-recording dialog failed");
            }
            finally
            {
                _pickerWait.End(waitToken);
                _host.ExitPickerDialogGate();
            }
        }
        var stillAsked = ReferenceEquals(_takes.Question, question); // a newer recording settles the question itself
        var earlier = _takes.Answer(question, choice);
        Logger.Information("Two failed recordings: chose {Choice}, the earlier one {Outcome}",
            choice?.ToString() ?? "none", !stillAsked ? "was already settled by a newer recording" : earlier != null ? "stays" : "goes");
        if (earlier != null) _host.RestoreTake(earlier, withText: true);
        else if (stillAsked && choice == null) _host.NotifyHeldRecordingDeleted();
    }

    /// <summary>REL-20: the pill's × on a success affordance — the kept recording goes, and an
    /// open AI picker can no longer act on it.</summary>
    public void DiscardLastRecording()
    {
        // REL-68: whichever pill was closed, an unconfirmed take goes only on Done, Delete recording or a delivery.
        if (_takes.Open is { Unconfirmed: true }) return;
        // Only the chooser's AI picker belongs to the dismissed recording; a History picker stays valid.
        if (_pickerFromChooser) _redoCoordinator.InvalidatePending();
        _lastRecording.Discard("dismissed");
        // UI-5e: a chooser, Retry or AI picker on the dismissed recording would still open once the dialog slot frees.
        if (_pickerWait.TripLastRecording())
            Logger.Information("Cancelled a picker on the dismissed recording");
    }

    /// <summary>The redo half of a bulk History delete: retires a covered armed redo and cancels a covered picker (REL-51).</summary>
    internal void RetireRedoForBulkHistoryDelete(
        Services.Data.TranscriptionHistoryService.BulkDeleteScope scope, ref List<string>? retired)
    {
        var armed = _redoCoordinator.LastContext;
        if (armed != null && RedoCoordinator.BulkDeleteScopeMatchesArmedRedo(scope, armed.WasImageGeneration))
        {
            var before = retired?.Count ?? 0;
            RedoCoordinator.CollectReferencePaths(ref retired, armed.References);
            _host.ClearRedoState();
            Logger.Information(
                "Retired the armed redo after a bulk history delete ({Scope}); released {Count} reference claim(s)",
                scope, (retired?.Count ?? 0) - before);
        }

        // UI-5d: a redo picker or chooser on History content this delete covers is stale, keyed on its own context.
        if (_pickerWait.TripRedoPicker(isImage => RedoCoordinator.BulkDeleteScopeMatchesArmedRedo(scope, isImage)))
        {
            _redoCoordinator.InvalidatePending();
            Logger.Information("Cancelled a redo picker or chooser after a bulk history delete ({Scope})", scope);
        }
    }

    /// <summary>
    /// Request the model picker dialog. Called from the pill's redo action (via App →
    /// <see cref="RedoOrRetryLastAsync"/>) and from the redo-last hotkey. The dialog is shown on the
    /// main window (which has XamlRoot).
    ///
    /// <para>The old "orphaned/zombie pill" recovery is gone with the ERR-PERSIST controller refactor:
    /// the redo button is visible only while the controller holds the affordance slot, which is
    /// armed iff <c>LastContext</c> is set — a dead redo click with nothing armed can no longer
    /// happen (button-visible ⟺ armed), so a null context is simply a hotkey no-op.</para>
    /// </summary>
    public void RequestModelPicker()
    {
        var ctx = _redoCoordinator.LastContext;
        if (ctx == null)
        {
            Logger.Information("Redo requested but no recent enhancement available");
            return;
        }

        RequestModelPickerWithContext(ctx);
    }

    /// <summary>
    /// IMG-1: open the image-generation dialog with an EMPTY prompt — the text-first
    /// entry point (tray menu, AI Enhancement page button, generate-image hotkey).
    /// Reuses the regenerate dialog + pipeline via a synthetic context: no lineage,
    /// zero TargetWindow (result goes to clipboard + Images + History, no paste
    /// attempt — same semantics as a History-page redo). Provider/model/options
    /// default to the current image-generation selections. All picker guards apply
    /// (pipeline-busy, one-dialog reentrancy, cancel teardown incl. the orphan hide).
    /// </summary>
    public void RequestNewImageGeneration()
    {
        RequestModelPickerWithContext(new RedoContext(
            RawText: "",
            EnhancedText: null,
            Prompt: null,
            WasImageGeneration: true,
            TargetWindow: IntPtr.Zero,
            WasPushToTalk: false,
            TranscriptionModelName: "",
            // IMG-1 text-first entry: no transcription behind this chain, so there is no
            // language to report. Stated explicitly rather than defaulted.
            TranscriptionLanguage: null,
            IsNewGeneration: true),
            fromChooser: false, targetAlreadyCaptured: false,
            // UI-5d: the only picker with no History content behind it, so no History delete cancels it.
            onHistory: false, newImage: true);
    }

    /// <summary>
    /// ENH-6: open the image-generation dialog pre-seeded with a reference image from
    /// the app's own Images folder (History page "Iterate" on a successful image row).
    /// Same synthetic-context semantics as <see cref="RequestNewImageGeneration"/> —
    /// empty prompt, no lineage, clipboard-only result. The path is validated HERE as
    /// an AppImages-origin selection (MediaPathPolicy containment + existence) so a
    /// stale or corrupt history row degrades to the plain no-reference dialog instead
    /// of carrying a dead path; the service re-validates at generation time either way.
    /// ENH-6d (2026-07-12): the source row's generation settings ride the synthetic
    /// context as Previous* so the dialog takes over the EXACT provider, model,
    /// aspect, size, and quality that produced the source image — "another one like
    /// this" must start from this one's settings, not the current defaults.
    /// </summary>
    public void RequestNewImageGenerationWithReference(
        string imagePath,
        AIProvider? previousProvider = null,
        string? previousModel = null,
        string? previousImageAspect = null,
        string? previousImageSizeTier = null,
        string? previousImageQuality = null,
        string? previousImageThinking = null,
        string? previousImageFormat = null)
    {
        IReadOnlyList<ReferenceImageSelection>? references = null;
        if (Helpers.ReferenceImagePolicy.IsUsableAppImagePath(imagePath, AppPaths.ImagesDir, out var fullPath))
        {
            references = new[] { new ReferenceImageSelection(fullPath, ReferenceImageOrigin.AppImages) };
        }
        else
        {
            Logger.Information("Iterate requested but the source image is unusable — opening without a reference");
        }

        RequestModelPickerWithContext(BuildNewGenerationContext(
            previousProvider, previousModel,
            previousImageAspect, previousImageSizeTier, previousImageQuality, previousImageThinking,
            references, previousImageFormat),
            fromChooser: false, targetAlreadyCaptured: false, newImage: true);
    }

    /// <summary>
    /// The prompt a History redo of an image row runs with: a CLONE carrying the row's own aspect,
    /// size, quality and thinking level, Auto (null) included. The redo dialog seeds each option row
    /// from <c>PreviousImageX ?? Prompt.ImageX</c>, so a row that ran on Auto under a prompt whose
    /// saved value is, say, High quality would otherwise redo at High — a value that row never used,
    /// and quality, size and thinking are billed (Codex diff r1, PR #1202, which fixed thinking alone).
    /// The saved prompt itself is never mutated. Text rows and a null prompt pass through unchanged.
    /// </summary>
    internal static CustomPrompt? PromptForHistoryRedo(
        CustomPrompt? prompt, bool isImageRow, Models.Entities.TranscriptionRecord row)
    {
        if (!isImageRow || prompt == null) return prompt;
        var copy = prompt.Clone();
        copy.ImageAspect = row.ImageAspect;
        copy.ImageSizeTier = row.ImageSizeTier;
        copy.ImageQuality = row.ImageQuality;
        copy.ImageThinking = row.ImageThinking;
        copy.ImageFormat = row.ImageFormat;
        return copy;
    }

    /// <summary>
    /// ENH-6d: the pure synthetic-context mapping for the reference-seeded new-image
    /// entry — internal static so a test can pin that EVERY source-row setting
    /// (provider, model, aspect, size, quality) and the references actually land on
    /// the context the dialog reads its Previous* seeds from. The reference list is
    /// SNAPSHOTTED here (ENH-6f boundary rule, Codex diff review): a caller-retained
    /// mutable list mutated later would desynchronize the armed live claims from what
    /// the generation reads and break index pairing.
    /// </summary>
    internal static RedoContext BuildNewGenerationContext(
        AIProvider? previousProvider,
        string? previousModel,
        string? previousImageAspect,
        string? previousImageSizeTier,
        string? previousImageQuality,
        string? previousImageThinking,
        IReadOnlyList<ReferenceImageSelection>? references,
        string? previousImageFormat = null)
        => new(
            RawText: "",
            EnhancedText: null,
            Prompt: null,
            WasImageGeneration: true,
            TargetWindow: IntPtr.Zero,
            WasPushToTalk: false,
            TranscriptionModelName: "",
            // IMG-1 text-first entry: no transcription behind this chain, so there is no
            // language to report. Stated explicitly rather than defaulted.
            TranscriptionLanguage: null,
            PreviousProvider: previousProvider,
            PreviousModel: previousModel,
            PreviousImageAspect: previousImageAspect,
            PreviousImageSizeTier: previousImageSizeTier,
            PreviousImageQuality: previousImageQuality,
            IsNewGeneration: true,
            References: references?.ToArray(),
            PreviousImageThinking: previousImageThinking,
            PreviousImageFormat: previousImageFormat);

    /// <summary>
    /// Which window a redo should paste into — the FRESHLY captured foreground, or nothing.
    ///
    /// <para><b>There is no historical fallback, and its removal is the point (UI-7, Codex round
    /// 4).</b> This used to substitute the redo context's stored <c>TargetWindow</c> when the fresh
    /// capture came back zero. But a zero capture also means <c>_pasteTargetSnapshot</c> is null,
    /// and <c>PasteTargetValidation</c> returns <c>NotApplicable</c> on a null snapshot — so the
    /// stored handle reached the paste path with the identity gate DISARMED. Shipped scenario: an
    /// enhanced dictation targets window A; A closes and Windows recycles its HWND to unrelated
    /// window B; the fresh capture fails; the fallback selects A's stale numeric handle; VoiceWink
    /// activates B and pastes private text into it.</para>
    ///
    /// <para>A test pinned that fallback, which is why an earlier revision of this card preserved
    /// it as "deliberate". It was pinning the fail-open, not making it safe — a distinction worth
    /// remembering the next time a test looks like permission.</para>
    ///
    /// <para>The picker-suppression case needs no special handling: suppression zeroes
    /// <c>_targetWindowHandle</c>, which IS <paramref name="capturedRedoTargetWindow"/>, so it
    /// takes the same clipboard-only answer as any other failed capture. The explicit flag this
    /// method carried for one round is gone with the branch that needed it.</para>
    /// </summary>
    internal static IntPtr ResolveRedoTargetWindow(IntPtr contextTargetWindow, IntPtr capturedRedoTargetWindow)
    {
        // History-page redo deliberately passes a zero context target and must remain
        // clipboard-only even though VoiceWink is foreground while the picker is open.
        if (contextTargetWindow == IntPtr.Zero)
            return IntPtr.Zero;

        // MiniRecorder/hotkey redo captures the current foreground before the picker activates the
        // main window. A zero here means we do not know where the user is; the honest answer is the
        // clipboard, never a handle remembered from before the dialog opened.
        return capturedRedoTargetWindow;
    }

    /// <summary>
    /// Open the model picker dialog with an explicit context.
    /// Used by History page redo to share the same dialog as MiniRecorder/hotkey redo.
    /// </summary>
    public void RequestModelPickerWithContext(RedoContext ctx)
        => RequestModelPickerWithContext(ctx, fromChooser: false, targetAlreadyCaptured: false);

    private void RequestModelPickerWithContext(RedoContext ctx, bool fromChooser, bool targetAlreadyCaptured, bool onHistory = true,
        bool newImage = false)
    {
        void ReleaseChooserCapture()
        {
            if (targetAlreadyCaptured) _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
        }

        // F19: redo / new-image generation writes SQLite rows, Images, and References —
        // refuse to START it while an exclusive maintenance op (update apply or data erasure)
        // is in flight, same as the recording/transcribe/model-download start paths.
        if (_host.IsExclusiveMaintenanceActive())
        {
            Logger.Information("Redo/new-image blocked — exclusive maintenance in progress");
            ReleaseChooserCapture();
            return;
        }

        // Don't open the picker while a pipeline is active — redo must not interrupt work
        if (_host.RecordingState != RecordingState.Idle)
        {
            Logger.Information("Redo blocked — pipeline is busy (state={State})", _host.RecordingState);
            ReleaseChooserCapture();
            return;
        }

        // LIC-42: every redo and new-image picker passes the LIC-3 gate (provider calls); after the busy check, so the refusal never covers a live pill.
        if (!_host.IsLicenseAllowingRecording(out var blockedMessage, out _))
        {
            Logger.Information("Redo/new-image blocked by license gate: {Message}", blockedMessage);
            ReleaseChooserCapture();
            _host.EmitLicenseRefusalPill(blockedMessage);
            return;
        }

        if (RefusesImage(ctx))
        {
            ReleaseChooserCapture();
            return;
        }

        // IMG-BG: one image job at a time (owner decision 2026-07-16). Refuse the IMAGE-
        // flavored picker while a job runs — text redo is never job-gated. Check-then-recheck:
        // DispatchImageRedo re-reserves at dispatch, so a job starting while the dialog
        // sits open is still refused there.
        if (ctx.WasImageGeneration && _imageJob.IsRunning)
        {
            ReleaseChooserCapture();
            _host.RequestImageJobRefusalNotice();
            return;
        }

        // Reentrancy gate BEFORE any state mutation (Codex review 2026-07-10): WinUI
        // allows one ContentDialog per XamlRoot, so a duplicate request while the picker
        // is open/opening must be a true no-op. A later (App-side) guard is not enough —
        // by then this method has already overwritten the redo context, target label,
        // and captured focus slot the OPEN dialog still owns, so a second retry click
        // could redirect the first dialog's paste. Released when the handler's dialog
        // task completes (any outcome), below.
        if (!_host.TryEnterPickerDialogGate())
        {
            Logger.Information("Model picker request ignored — another enhancement dialog is open");
            ReleaseChooserCapture();
            return;
        }

        // REL-20: the ticket the confirm and cancel are checked against (one picker at a time — the CAS above).
        _pickerGeneration = _redoCoordinator.Generation;
        _pickerFromChooser = fromChooser;
        _pickerIsNewImage = newImage;

        // Set context so RedoEnhancementAsync can use it. (The pill's own dismiss timing is the
        // controller's now — if the picker sits open past the affordance's TimedVisible window the
        // pill simply auto-dismisses; the captured context here still drives the redo either way.)
        // ENH-6e claim-before-publish, placed AFTER the reentrancy CAS above so a
        // rejected duplicate request stays a true no-op (it must not displace the
        // open dialog's armed claims).
        // The claims, the context and the recency (opening a redo picker IS the user's most
        // recent intent, REL-12) — RedoCoordinator.AdoptRedoForPicker, in that order.
        _redoCoordinator.AdoptRedoForPicker(ctx);

        // PILL-1 invariant: clear the target label BEFORE the conditional capture
        // below. A History-page redo passes a zero target, skips the capture, and
        // still shows the pill (Enhancing) — it must not wear the PREVIOUS
        // recording's app name. Redo-with-target re-resolves inside the capture;
        // the generation bump fences out any still-running resolver.
        // Capture fresh UIA focus at redo invocation time. Redo pastes wherever the
        // user is now; this avoids threading the original recording focus through
        // RedoContext and mirrors the normal recording-start capture. The chooser has
        // already captured, label included (REL-20).
        if (!targetAlreadyCaptured)
        {
            _host.ResetPasteTargetAppName();
            if (ctx.TargetWindow != IntPtr.Zero)
                _host.CapturePickerPasteTarget(ctx.TargetWindow);
        }

        // Fire-and-forget: handler has its own try/catch.
        var handler = _host.ShowModelPickerRequested;
        if (handler == null)
        {
            _host.ExitPickerDialogGate();
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }
        var waitToken = _pickerWait.BeginRedoPicker(ctx.WasImageGeneration, onHistory, fromChooser);
        try
        {
            var task = handler.Invoke(ctx.WasImageGeneration, ctx, waitToken);
            if (task == null)
            {
                _pickerWait.End(waitToken);
                _host.ExitPickerDialogGate();
            }
            else
            {
                // Release the picker gate when the dialog task completes — success,
                // cancel, or fault alike (fault keeps the pre-gate Error log).
                _ = task.ContinueWith(t =>
                {
                    _pickerWait.End(waitToken);
                    _host.ExitPickerDialogGate();
                    if (t.Exception != null)
                        Logger.Error(t.Exception, "Unhandled exception in ShowModelPickerRequested handler");
                }, TaskContinuationOptions.ExecuteSynchronously);
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "ShowModelPickerRequested handler threw synchronously");
            _pickerWait.End(waitToken);
            _host.ExitPickerDialogGate();
            // Same teardown as a picker cancel — clear + release + orphan-hide (the
            // dismiss timer was already stopped above, so this path would otherwise
            // leave the same zombie pill; Codex diff review 2026-07-11).
            ClearRedoStatePublic();
        }
    }

    /// <summary>PRV-7: every image provider is a cloud one, so an image is refused before its dialog, not after the choices are made.</summary>
    private bool RefusesImage(RedoContext ctx)
    {
        if (!ctx.WasImageGeneration) return false;
        if (RefusesImageWhileOff()) return true;
        if (!Helpers.LocalOnlyMode.IsOn(_settings)) return false;
        Logger.Information("Image redo/new-image blocked: Local only is on");
        if (!NoticeWhileBusy(Helpers.LocalOnlyMode.Reason)) _host.EmitLocalOnlyRefusalPill(Helpers.LocalOnlyMode.Reason);
        return true;
    }

    /// <summary>IMG-46: while a dictation runs, a refusal shows inside its pill; a message pill would cover its stop button.</summary>
    private bool NoticeWhileBusy(string message)
    {
        if (_host.RecordingState == RecordingState.Idle) return false;
        _host.ShowPipelineNotice(message);
        return true;
    }

    /// <summary>IMG-43: the one answer to an image request while image generation is off.</summary>
    private bool RefusesImageWhileOff()
    {
        if (ImageGenerationFeature.IsOn(_settings)) return false;
        Logger.Information("Image request blocked: image generation is off");
        if (!NoticeWhileBusy(ImageGenerationFeature.OffReason)) _host.EmitLocalOnlyRefusalPill(ImageGenerationFeature.OffReason);
        return true;
    }

    /// <summary>
    /// Re-run enhancement with a different model. Called from the model picker dialog.
    /// Accepts an optional captured context to avoid a timer race with the coordinator.
    /// </summary>
    public async Task RedoEnhancementAsync(string modelId, AIProvider? providerOverride = null, RedoContext? capturedContext = null,
        string? pairWithHeldWav = null)
    {
        var ctx = capturedContext ?? _redoCoordinator.LastContext;
        if (ctx == null)
        {
            Logger.Warning("Redo requested but no RedoContext available");
            return;
        }

        // Don't start redo if a pipeline is already active; a new image is a background job that runs beside it (IMG-46)
        if (!_pickerIsNewImage && _host.RecordingState != RecordingState.Idle)
        {
            Logger.Information("Redo blocked — pipeline is busy (state={State})", _host.RecordingState);
            return;
        }

        // F19: re-check exclusivity HERE, not only at the picker (RequestModelPickerWithContext).
        // The picker's check-then-await-dialog leaves a window where an erasure / update apply can
        // start before this executes — and this is where the DB/Images/References writes begin. The
        // redo context stays armed (no ClearRedoState yet) so the affordance survives the refusal.
        if (_host.IsExclusiveMaintenanceActive())
        {
            Logger.Information("Redo/new-image blocked — exclusive maintenance in progress");
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }

        // LIC-42: the licence can end while the picker is open (trial boundary, daily check); same armed-redo refusal as F19.
        if (!_host.IsLicenseAllowingRecording(out var blockedMessage, out _))
        {
            Logger.Information("Redo/new-image blocked by license gate after the picker: {Message}", blockedMessage);
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            if (!NoticeWhileBusy(blockedMessage)) _host.EmitLicenseRefusalPill(blockedMessage);
            return;
        }

        if (RefusesImage(ctx))
        {
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);
            return;
        }

        // IMG-BG: the image arm DISPATCHES to the background job instead of running inline —
        // a multi-minute regenerate must not hold RecordingState.Enhancing. A refusal inside
        // the dispatch (lost the reservation race) keeps the armed redo intact, mirroring the
        // F19 refusal above. Text redo continues below, unchanged and never job-gated.
        if (ctx.WasImageGeneration)
        {
            DispatchImageRedo(ctx, modelId, providerOverride, pairWithHeldWav);
            return;
        }

        // ENH-6e: hold ONE composite in-flight claim on the context's references for
        // the WHOLE run — taken BEFORE ClearRedoState releases the armed claims
        // (gapless handoff), spanning the CTS work and both catch handlers (the
        // ENH-6c failed-retention re-reads must still find the files after a mid-run
        // row delete), released at method exit. Fresh copies persisted during the run
        // arrive with their own claims (collected below, disposed in the finally).
        // (Text-redo contexts normally carry no references — the lease is a no-op then.)
        using var referenceLease = _referencePersistence.BeginInFlightLiveReferences(RedoCoordinator.PathsOf(ctx.References));
        var freshCopyClaims = new List<IDisposable>(2);

        // Clear redo state immediately to prevent double-invocation
        _host.ClearRedoState();

        // The token is hoisted ABOVE the try: the failure catch below needs it for
        // failed-attempt retention and for routing a retention OCE through the same
        // cancellation cleanup as the sibling catch (Codex final check R2/R3).
        var ct = _host.ResetTranscriptionCancellation();

        // Text-redo paste presentation. Hoisted ABOVE the try (PST-6, Codex round-4 C2)
        // so the cancellation catch can preserve a declined paste's warning instead of
        // replacing it with "Redo cancelled" — the post-paste bookkeeping is what got
        // cancelled, and the delivery warning is exactly what the user must still see.
        var redoTextPasteLanded = true;
        var redoPasted = false;
        string? redoClipboardFallback = null;
        // Tone rides WITH the fallback message (Codex final check): computed once at the
        // paste/copy site from the actual result, never re-derived downstream.
        var redoTextTone = MiniRecorderTone.Success;

        try
        {
            _host.RecordingState = RecordingState.Enhancing;
            _host.StatusText = "Re-enhancing...";
            _host.IsMiniRecorderVisible = true;

            // Resolve actual provider for logging/history
            var effectiveProvider = providerOverride ?? _enhancement.SelectedProvider;

            var redoTargetWindow = ResolveRedoTargetWindow(ctx.TargetWindow, _host.TargetWindowHandle);
            var focusedElement = await _focusSlot.ResolveAsync();
            // Back to "Done" (owner, 2026-08-10), reversing the 2026-07-25 artifact-naming
            // rename to "Text pasted": the success path is frequent and expected, so this is
            // a confirmation, not a report of what happened.
            //
            // THE RULE: "Done" means delivery is CERTAIN — the paste landed. Every outcome
            // that only reached the clipboard keeps naming the destination ("Text copied" in
            // the no-target branch below, "Image on clipboard"), because there the wording is
            // the user's only hint that a manual Ctrl+V is still needed. So exactly one arm
            // says "Done" — this one (a generated image is never pasted, so it never does).
            //
            // Keep this, the plain-success branch, and the ResolvePostPasteRedoPresentation
            // default in step.
            var redoTextSuccessStatus = "Done";

            var vocabularyTerms = (await _customVocabulary.GetVocabularyContextAsync(ct)).Terms;
            var enhanced = await _enhancement.EnhanceWithModelAsync(
                ctx.RawText, ctx.Prompt, modelId, vocabularyTerms, providerOverride, ct);

            // Whitespace check (redo path) — same reasoning as the main pipeline.
            if (string.IsNullOrWhiteSpace(enhanced))
                enhanced = ctx.RawText;

            _host.LastDictation = Helpers.DictationText.Create(ctx.RawText, enhanced)
                with { IsUnprocessed = ctx.RawTextIsUnprocessed, Language = ctx.TranscriptionLanguage };
            _host.LastTranscription = enhanced;

            if (redoTargetWindow != IntPtr.Zero)
            {
                // Paste at cursor (normal redo flow with valid target window)
                var appendSpace = _settings.GetBool(AppDefaults.AppendTrailingSpace, true);
                var textToPaste = Helpers.TrailingSpace.Append(enhanced, appendSpace);

                _host.IsMiniRecorderVisible = false;
                await Task.Delay(100);

                // PST-11 (owner decision, 2026-08-16): a redo NEVER sends Enter.
                //
                // The hazard is only reachable BECAUSE this card fixes the paste. Dictate into a
                // chat with push-to-talk + send-Enter, the message goes out with a flaw, redo — and
                // a rescued paste would now land in the composer and SEND A SECOND MESSAGE to the
                // recipient. Today's clipboard decline is what has been shielding the user from
                // that, so restoring the paste without this line would ship a new way to send
                // something nobody re-read.
                //
                // Chosen over "suppress only when the retained element was used": that would make
                // redo behave differently depending on an internal path the user cannot see. A
                // correction gets reviewed before it goes out — the one keystroke is cheap, an
                // unintended send is not.
                var redoPaste = await _host.PasteWithOptionalEnterAsync(
                    textToPaste, willSendEnter: false, redoTargetWindow, focusedElement,
                    fallbackFocusedElement: _redoFocusRetention.ElementFor(redoTargetWindow));
                redoPasted = redoPaste.Succeeded;
                if (!redoPaste.Succeeded)
                {
                    // PILL-3: don't early-return a short pill. Capture message + tone and
                    // fall through to arm an attention redo (which is also the retry
                    // affordance) — mirroring the main pipeline. Declines are amber
                    // warnings; a clipboard-set failure stays a red error.
                    redoTextPasteLanded = false;
                    (redoClipboardFallback, redoTextTone) = Helpers.PasteResultPresentation.Present(redoPaste);
                }
            }
            else
            {
                // No target window (e.g. history redo) — copy to clipboard only. Keeps naming
                // the destination: "Done" is reserved for a paste that actually LANDED (owner,
                // 2026-08-10), and nothing was pasted here. Same rule as "Image on clipboard".
                redoTextSuccessStatus = "Text copied";
                if (!await _host.SetClipboardForPasteAsync(enhanced))
                {
                    // Copy-only failure: the text is NOT on the clipboard — a real error.
                    // Shares the paste path's constant so the same failure never reads two ways.
                    redoTextPasteLanded = false;
                    redoClipboardFallback = Helpers.PasteResultPresentation.ClipboardFailedMessage;
                    redoTextTone = MiniRecorderTone.Error;
                }
            }

            // UI-61: no lifetime metrics here; the dictation was counted when it was first delivered.
            var completedAtUtc = DateTime.UtcNow;
            _host.LastTranscriptionHistoryId = await _historyWriter.TryWriteAsync(
                new Models.Entities.TranscriptionRecord
                {
                    Text = ctx.RawText,
                    EnhancedText = enhanced,
                    WasEnhanced = true,
                    PromptUsed = ctx.Prompt?.Id,
                    Timestamp = completedAtUtc,
                    ModelName = ctx.TranscriptionModelName,
                    EnhancementModelName = $"{effectiveProvider}/{modelId}",
                    // The ORIGINAL attempt's language. A redo re-runs enhancement on existing text
                    // and never re-transcribes, so re-reading the LIVE setting recorded a different
                    // value the moment any override applied — or the moment the user changed the
                    // setting between recording and redo.
                    Language = ctx.TranscriptionLanguage
                }, ct);

            // Ensure MiniRecorder is visible for the redo state. (Inert bookkeeping since the ERR-PERSIST
            // controller refactor — the redo pill actually appears when ArmRedo below fires
            // AffordanceArmed → the controller publishes the affordance; the pipeline was hidden pre-paste.)
            _host.IsMiniRecorderVisible = true;

            // Set up redo context so the user can redo again with a different model.
            // Present via the shared PILL-3 helper so a declined text paste is a
            // warning-toned attention redo, not a success-looking one (and a clipboard
            // failure stays a red error).
            var (redoStatus, redoToneResolved) =
                MainViewModel.ResolvePostPasteRedoPresentation(redoTextPasteLanded, redoClipboardFallback, redoTextTone, redoTextSuccessStatus);
            if (redoTextPasteLanded)
                (redoStatus, redoToneResolved) = Helpers.ChangedNumbers.Mark(
                    (redoStatus, redoToneResolved), ctx.Prompt, ctx.RawText, enhanced);
            _host.StatusText = redoStatus;
            if (redoPasted) _takes.Confirm(ctx.SourceTake); // REL-68: before Home re-reads on Idle and before the arm
            _host.RecordingState = RecordingState.Idle;

            _host.ArmRedo(new RedoContext(
                RawText: ctx.RawText,
                EnhancedText: enhanced,
                Prompt: ctx.Prompt,
                WasImageGeneration: false,
                TargetWindow: redoTargetWindow,
                WasPushToTalk: ctx.WasPushToTalk,
                TranscriptionModelName: ctx.TranscriptionModelName,
                TranscriptionLanguage: ctx.TranscriptionLanguage,
                PreviousProvider: providerOverride,
                PreviousModel: modelId,
                PreviousImageAspect: ctx.Prompt?.ImageAspect,
                PreviousImageSizeTier: ctx.Prompt?.ImageSizeTier,
                PreviousImageQuality: ctx.Prompt?.ImageQuality,
                References: ctx.References,
                PreviousImageThinking: ctx.Prompt?.ImageThinking,
                PreviousImageFormat: ctx.Prompt?.ImageFormat,
                RawTextIsUnprocessed: ctx.RawTextIsUnprocessed,
                SourceTake: ctx.SourceTake
            ), redoToneResolved);
            PairChooserRedo(pairWithHeldWav);
            Logger.Information("Redo enhancement completed with model {Model}", modelId);
        }
        catch (OperationCanceledException)
        {
            Logger.Information("Redo enhancement cancelled");
            _host.MarkTerminalPresentation(); // IMG-BG epoch fence
            _host.RecordingState = RecordingState.Idle;

            // PST-6 (Codex round-4 C2): same shield as the main pipeline — a paste that
            // already ran and was declined must keep its warning; only the post-paste
            // bookkeeping was cancelled.
            if (redoClipboardFallback != null)
            {
                _host.StatusText = redoClipboardFallback;
                _host.EmitMiniRecorderError(redoClipboardFallback, redoTextTone);
                _host.IsMiniRecorderVisible = true;
            }
            else
            {
                _host.StatusText = "Redo cancelled";
                _host.IsMiniRecorderVisible = false;
            }
        }
        catch (Exception ex)
        {
            try
            {
                // Cloud-API failures already logged the response body on the line above
                // (see HttpResponseExtensions / client error paths) — drop the redundant
                // stack trace for those, keep it for unexpected exceptions.
                // TimeoutException carries a self-explanatory message from the client and
                // would otherwise be lumped into the generic stack-trace branch below.
                // Warning for the provider-shaped branch: these are environmental (outages,
                // safety blocks, timeouts), fully handled with user-facing feedback, and the
                // Sentry sub-logger forwards Error+ — VOICEWINK-2 was 169 events of one 520
                // storm. Unexpected exceptions are Error once per type per run, so real bugs still reach Sentry (ENH-16).
                // The only enhancement-failure line: the service logs none (ENH-42).
                if (Helpers.ProviderFailure.IsNoise(ex))
                    Logger.Warning("Redo enhancement failed: {ErrorType}: {ErrorMessage}", ex.GetType().Name, ex.Message);
                else
                    Logger.Write(AIEnhancementService.UnexpectedFailureLevel(ex), ex, "Redo enhancement failed");

                // Save the failed attempt to history so the user can see it and retry.
                // (IMG-BG: this catch serves the TEXT arm only — the image arm dispatches to
                // the background job, whose PersistFailedImageJobAsync twin carries the
                // ENH-6/6f sanitation + ENH-6c reference retention. Text-redo contexts carry
                // no references, so retention routes through with null.)
                var failedPersist = await _referencePersistence.PersistFailedAttemptWithRowAsync(
                    null,
                    _settings.GetBool(AppDefaults.IsHistoryEnabled, true),
                    referencePath => _historyWriter.TryWriteAsync(
                        new Models.Entities.TranscriptionRecord
                        {
                            Text = ctx.RawText,
                            EnhancedText = "[Enhancement failed]",
                            WasEnhanced = true,
                            PromptUsed = ctx.Prompt?.Id,
                            Timestamp = DateTime.UtcNow,
                            ModelName = ctx.TranscriptionModelName,
                            EnhancementModelName = $"{providerOverride ?? _enhancement.SelectedProvider}/{modelId}",
                            // Same rule as the success path above: the original attempt's language.
                            Language = ctx.TranscriptionLanguage,
                            ReferenceImagePath = referencePath
                        }, ct), ct);
                // HIS-22: a failed redo leaves LastTranscription as it was, so it leaves its History id too.
                // ENH-6e: independent ownership per claim — a success-persist followed
                // by a presentation throw lands BOTH claims in the list (never
                // overwritten), and the finally releases both.
                if (failedPersist.FreshCopyClaim != null)
                    freshCopyClaims.Add(failedPersist.FreshCopyClaim);

                _host.RecordingState = RecordingState.Idle;

                // PILL-3: one attention surface, not two. The error-styled redo pill IS the
                // prominent error (Error-toned via ArmRedo → PERSISTS with a corner ×, ERR-PERSIST;
                // a reply the app refused is amber and timed instead — LAI-17, EnhancementFallbackTone)
                // AND the retry affordance — no separate ShowMiniRecorderError that would stack two
                // surfaces. ArmRedo sets the coordinator context, so the redo hotkey works immediately.
                // ENH-1: prefer the provider's structured error text over the status-only message — but
                // never a typed 401's body, which is credential prose (see ProviderPillSafeText).
                var redoMsg = MainViewModel.ProviderPillTextForRedo(ex);
                _host.StatusText = redoMsg;
                _host.IsMiniRecorderVisible = true;
                var rearmCtx = ctx with
                {
                    // Carry the JUST-ATTEMPTED provider/model (not ctx's prior selection) so the next
                    // redo dialog pre-selects what was tried — mirrors the success arm (F17 review).
                    PreviousProvider = providerOverride,
                    PreviousModel = modelId,
                };
                _host.ArmRedo(rearmCtx, MainViewModel.EnhancementFallbackTone(ex));
                PairChooserRedo(pairWithHeldWav);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Retention hit the (already-cancelled) token mid-failure-handling. An OCE
                // thrown from inside a catch block BYPASSES sibling catches — without this
                // route it would escape and strand RecordingState (Codex final check R2/R3).
                // Mirror the sibling cancellation catch's cleanup exactly.
                Logger.Information("Redo failure handling cancelled");
                _host.MarkTerminalPresentation(); // IMG-BG epoch fence
                _host.RecordingState = RecordingState.Idle;
                _host.StatusText = "Redo cancelled";
                _host.IsMiniRecorderVisible = false;
            }
        }
        finally
        {
            // ENH-6e: release the fresh-copy claims AFTER any re-arm above — the
            // release cleanup then finds the re-armed copy in the armed slot (or its
            // committed row) and retains it, while a copy whose row was deleted
            // mid-run is removed here, at its last pointer's release. The method-scoped
            // referenceLease disposes after this block, same rule.
            foreach (var claim in freshCopyClaims)
                claim.Dispose();
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);

            // PST-11: the retained element has had its one use. Releasing here rather than
            // carrying it into the re-armed redo above is deliberate — a redo CHAIN would
            // otherwise keep re-offering an ever-older element, compounding staleness, while the
            // next redo's own fresh capture is often perfectly good. Pinned by a test so the
            // choice reads as a decision rather than an omission.
            _redoFocusRetention.Release();
        }
    }

    /// <summary>
    /// IMG-BG: dispatch an image redo/regenerate/new-image to the background job. Order is
    /// load-bearing (Codex plan round 2): RESERVE first — a refusal leaves the armed redo and
    /// the focus slot untouched — then transfer resources (in-flight lease BEFORE
    /// ClearRedoState releases the armed claims, gapless ENH-6e handoff; any redo focus
    /// capture released owner-scoped — an image is never pasted), then Start. The job's own CTS replaces the old `_transcriptionCts`
    /// reset — a subsequent recording can no longer cancel/dispose the token under a running
    /// generation.
    /// </summary>
    private void DispatchImageRedo(RedoContext ctx, string modelId, AIProvider? providerOverride, string? pairWithHeldWav = null)
    {
        var reservation = _imageJob.TryReserve();
        if (reservation == null)
        {
            if (!NoticeWhileBusy(MainViewModel.ImageJobRunningNotice)) _host.RequestImageJobRefusalNotice();
            return;
        }

        // Gate the picker's model BEFORE any resource transfer, same as the voice twin. The model is
        // an explicit user choice here (PickerSelection), so a refusal never rewrites settings — it
        // just declines to spend a call on a model that cannot return an image.
        // No prompt record: ResolvePromptProvider(null) would answer with the TEXT provider.
        var redoProvider = providerOverride
            ?? (ctx.Prompt != null ? _host.ResolvePromptProvider(ctx.Prompt) : _enhancement.SelectedImageProvider);
        if (!_host.GateImageModelOrRefuse(
                new Helpers.ImageModelResolution(modelId, Helpers.ImageModelSource.PickerSelection),
                redoProvider,
                reservation))
            return;

        IDisposable? referenceLease = null;
        try
        {
            referenceLease = _referencePersistence.BeginInFlightLiveReferences(RedoCoordinator.PathsOf(ctx.References));
            // IMG-46: a dictation made while the form was open keeps its own redo.
            if (_redoCoordinator.IsCurrent(_pickerGeneration))
                _host.ClearRedoState();

            // IMG-3: the dialog wrote its confirmed count onto the context
            // (PreviousImageCount — dialog-authoritative, like References).
            var count = Helpers.ImageBatchPolicy.ClampCount(ctx.PreviousImageCount ?? 1);
            // A generated image is never pasted, so no focus element rides the job — release
            // any redo capture owner-scoped (a newer owner's capture is untouched).
            _host.ReleaseCapturedFocusedElement(CapturedFocusOwner.Redo);

            // Prompt snapshot + the dispatch-time route — see the voice dispatch twin. The
            // picker's modelId is nonblank by construction.
            var promptSnapshot = ctx.Prompt?.Clone();
            var request = new MainViewModel.ImageGenJobRequest(
                Text: ctx.RawText,
                Prompt: promptSnapshot,
                ResolvedProvider: redoProvider, // IMG-33: the provider the gate checked, never a second lookup
                ResolvedModel: modelId,
                References: ctx.References,
                TranscriptionModelName: ctx.TranscriptionModelName,
                // The ORIGINAL transcription's language, not the live setting. This is the image
                // sibling of the two text redo history writes: BuildImageRow persists req.Language,
                // and re-reading Settings here stamped a weeks-old record with whatever the user
                // has selected today. Null stays null for a text-first chain — no transcription
                // happened, so there is no language to report.
                Language: ctx.TranscriptionLanguage,
                WasPushToTalk: ctx.WasPushToTalk,
                IsNewGeneration: ctx.IsNewGeneration,
                Count: count,
                ReferenceLease: referenceLease,
                PairWithHeldWav: pairWithHeldWav,
                DurationSeconds: 0); // HIS-10: redo, regenerate and new image record nothing, so there is no recording length

            reservation.Start(jobCt => _host.RunImageGenerationJobAsync(request, jobCt));
            Logger.Information("Image redo dispatched to background job (model {Model})", modelId);
        }
        catch (Exception ex)
        {
            // Preparation failed — free the slot + every transferred resource (plan rule).
            reservation.Dispose();
            referenceLease?.Dispose();
            Logger.Error(ex, "Image redo dispatch failed");
            if (!NoticeWhileBusy("Image redo failed")) _host.EmitMiniRecorderError("Image redo failed", MiniRecorderTone.Error);
        }
    }
}
