namespace VoiceWink.Services.Transcription;

/// <summary>Why the selected local speech model is not ready for a dictation (TRN-109).</summary>
public enum SpeechModelNotReadyReason
{
    /// <summary>The user cancelled its download this session; only a Download button fetches it again.</summary>
    DownloadCancelled,

    /// <summary>Its download completed, yet the model would not load.</summary>
    NotLoadedAfterDownload,

    /// <summary>The app at the press could not be checked against App Mode, and a rule names a local model (TRN-118).</summary>
    AppRuleUnknown,

    /// <summary>Its on-demand download failed on the network or the model source (TRN-118.1).</summary>
    DownloadFailed,

    /// <summary>Another model was loaded between a job's prepare and its decode (TRN-118, TRN-125).</summary>
    ModelChanged,
}

/// <summary>The selected local speech model cannot serve this dictation; Message is the app-authored pill sentence (TRN-109).</summary>
public sealed class SpeechModelNotReadyException : InvalidOperationException
{
    internal const string DownloadCancelledMessage = "Model download cancelled — restart it on Models";
    internal const string NotLoadedMessage = "Model couldn't load — download it again on Models";
    internal const string AppRuleUnknownMessage = "Couldn't identify the app — pick a model in Retry";
    internal const string DownloadFailedMessage = "Speech model download failed — check your connection";
    internal const string ModelChangedMessage = "Speech model changed — try again";

    public SpeechModelNotReadyException(SpeechModelNotReadyReason reason, Exception? inner = null)
        : base(reason switch
        {
            SpeechModelNotReadyReason.DownloadCancelled => DownloadCancelledMessage,
            SpeechModelNotReadyReason.AppRuleUnknown => AppRuleUnknownMessage,
            SpeechModelNotReadyReason.DownloadFailed => (inner as Http.NetworkFilterException)?.ModelDownloadPillMessage ?? DownloadFailedMessage,
            SpeechModelNotReadyReason.ModelChanged => ModelChangedMessage,
            _ => NotLoadedMessage,
        }, inner)
        => Reason = reason;

    public SpeechModelNotReadyReason Reason { get; }
}
