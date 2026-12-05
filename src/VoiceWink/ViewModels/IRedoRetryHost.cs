using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.ViewModels;

/// <summary>What <see cref="RedoRetryController"/> needs from the recording view model; tests pass a fake (REL-51).</summary>
internal interface IRedoRetryHost
{
    RecordingState RecordingState { get; set; }
    string StatusText { set; }
    bool IsMiniRecorderVisible { get; set; }
    string LastTranscription { set; }
    IntPtr TargetWindowHandle { get; }
    int? LastTranscriptionHistoryId { set; }
    bool PasteSuppressedByPicker { set; }

    /// <summary>Null while nothing is subscribed; each flow decides what that means.</summary>
    Func<bool, RedoContext, CancellationToken, Task>? ShowModelPickerRequested { get; }
    Func<CancellationToken, Task<RedoChoice?>>? ShowRedoChoiceRequested { get; }
    Func<TranscriptionRetryPickerRequest, CancellationToken, Task<TranscriptionRetrySelection?>>? ShowTranscriptionRetryPickerRequested { get; }

    /// <summary>The one dialog gate, shared with the image-size dialog; false when a dialog holds it.</summary>
    bool TryEnterPickerDialogGate();
    void ExitPickerDialogGate();

    bool IsExclusiveMaintenanceActive();
    bool IsLicenseAllowingRecording(out string blockedMessage, out bool trialEnded);
    void EmitLicenseRefusalPill(string message);
    void EmitMiniRecorderError(string message, MiniRecorderTone tone);
    void MarkTerminalPresentation();

    void ArmRedo(RedoContext context, MiniRecorderTone tone);
    void ClearRedoState();
    void ClearRetryState();

    void ReleaseCapturedFocusedElement(CapturedFocusOwner? expectedOwner);
    void CapturePickerPasteTarget(IntPtr originalTarget);
    void ResetPasteTargetAppName();

    /// <summary>The transcription models a retry could run with right now; may throw (file system, catalogue).</summary>
    IReadOnlyList<TranscriptionModelInfo> ResolveRunnableTranscriptionModels(string attemptModel);
    Task StopAndTranscribeAsync(TranscriptionRetryContext? retry);

    /// <summary>Cancels the running transcription token and returns a fresh one.</summary>
    CancellationToken ResetTranscriptionCancellation();
    Task<PasteResult> PasteWithOptionalEnterAsync(string textToPaste, bool willSendEnter, IntPtr targetWindow,
        object? focusedElement, object? fallbackFocusedElement);
    Task<bool> SetClipboardForPasteAsync(string text);
    Task RecordLifetimeMetricsAsync(string metricsText, DateTime timestampUtc, CancellationToken ct);

    void RequestImageJobRefusalNotice();
    bool GateImageModelOrRefuse(ImageModelResolution resolution, AIProvider provider,
        ImageGenerationJobService.JobReservation reservation);
    AIProvider ResolvePromptProvider(CustomPrompt? prompt);
    Task RunImageGenerationJobAsync(MainViewModel.ImageGenJobRequest req, CancellationToken ct);
}
