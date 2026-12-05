namespace VoiceWink.Services.Transcription;

/// <summary>Why the selected local speech model is not ready for a dictation (TRN-109).</summary>
public enum SpeechModelNotReadyReason
{
    /// <summary>The user cancelled its download this session; only a Download button fetches it again.</summary>
    DownloadCancelled,

    /// <summary>Its download completed, yet the model would not load.</summary>
    NotLoadedAfterDownload,
}

/// <summary>The selected local speech model cannot serve this dictation; Message is the app-authored pill sentence (TRN-109).</summary>
public sealed class SpeechModelNotReadyException : InvalidOperationException
{
    internal const string DownloadCancelledMessage = "Model download cancelled — restart it on Models";
    internal const string NotLoadedMessage = "Model couldn't load — download it again on Models";

    public SpeechModelNotReadyException(SpeechModelNotReadyReason reason)
        : base(reason == SpeechModelNotReadyReason.DownloadCancelled ? DownloadCancelledMessage : NotLoadedMessage)
        => Reason = reason;

    public SpeechModelNotReadyReason Reason { get; }
}
