namespace VoiceWink.Helpers;

/// <summary>Every sentence the microphone test shows (AUD-50).</summary>
internal static class MicrophoneCheckText
{
    internal const string Title = "Test your microphone";
    internal const string Subtitle =
        "Read the text aloud. VoiceWink checks whether your microphone captures all of your speech.";
    internal const string Passage =
        "I'm testing my microphone. Today I want to send a note to the team, book a meeting for Thursday afternoon, " +
        "and buy coffee, bread and fresh tomatoes on the way home. After that, I'll call my sister and ask whether " +
        "she wants to join us for dinner on Saturday.";
    internal const string PrivacyNote = "Any language works. The test recording is not saved or sent.";
    internal const string Start = "Start test";
    internal const string Stop = "Stop";
    internal const string TestAgain = "Test again";
    internal const string OpenSoundSettings = "Open Sound settings";
    internal const string OpenPrivacySettings = "Open microphone privacy settings";
    internal const string HelpPage = "Where to find these settings";
    internal const string SoundSettingsUri = "ms-settings:sound";
    internal const string OpenMicrophoneSettings = "Open microphone settings";

    /// <summary>AUD-55: the tested microphone's own Settings page when its id is a capture endpoint id, else Sound settings.</summary>
    internal static string SoundSettingsUriFor(string? endpointId) =>
        IsCaptureEndpointId(endpointId) ? "ms-settings:sound-properties?endpointId=" + endpointId : SoundSettingsUri;

    /// <summary>AUD-55: the link text that matches <see cref="SoundSettingsUriFor"/>.</summary>
    internal static string SoundSettingsLinkFor(string? endpointId) =>
        IsCaptureEndpointId(endpointId) ? OpenMicrophoneSettings : OpenSoundSettings;

    // Only Windows' capture-endpoint shape reaches a shell launch; anything else falls back to Sound settings.
    private static bool IsCaptureEndpointId(string? endpointId) =>
        endpointId != null && CaptureEndpointIdShape.IsMatch(endpointId);

    private static readonly global::System.Text.RegularExpressions.Regex CaptureEndpointIdShape = new(
        @"\A\{0\.0\.1\.00000000\}\.\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}\z",
        global::System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    internal const string PrivacySettingsUri = "ms-settings:privacy-microphone";

    internal const string SettingsRowTitle = "Microphone check";
    internal const string SettingsRowDescription = "Tests whether noise cancellation cuts out your speech.";
    internal const string SettingsRowButton = "Test";

    internal const string CutBody = "Noise cancellation usually causes this. Turn it off, then test again:";

    internal static string MicrophoneLine(string name) => $"Microphone: {name}";

    internal static string Listening(double speechSeconds) =>
        $"Listening… {(int)Math.Min(speechSeconds, MicrophoneCheckVerdict.RequiredSpeechSeconds)} of " +
        $"{(int)MicrophoneCheckVerdict.RequiredSpeechSeconds} seconds of speech";

    internal static string Heading(MicrophoneCheckResult result) => result.Kind switch
    {
        MicrophoneCheckKind.CaptureFailed => "VoiceWink received no audio from the microphone",
        MicrophoneCheckKind.NoSound => "No sound reached VoiceWink",
        MicrophoneCheckKind.SpeechCut => result.CutRuns == 1
            ? "Your speech was cut out 1 time"
            : $"Your speech was cut out {result.CutRuns} times",
        MicrophoneCheckKind.NotEnoughSpeech => "VoiceWink heard too little speech",
        MicrophoneCheckKind.Quiet => "Your microphone is quiet",
        _ => "No cut-outs found",
    };

    /// <summary>The sentence under the heading; null where the heading says it all.</summary>
    internal static string? Body(MicrophoneCheckKind kind) => kind switch
    {
        MicrophoneCheckKind.NoSound => "Check that the microphone is on and not muted.",
        MicrophoneCheckKind.SpeechCut => CutBody,
        MicrophoneCheckKind.NotEnoughSpeech => "Read the whole text aloud, closer to the microphone.",
        MicrophoneCheckKind.Quiet => "Speak closer, or raise the input volume in Windows Sound settings.",
        _ => null,
    };

    internal static string Step(MicrophoneCheckStep step, bool vendorStepShown) => step switch
    {
        MicrophoneCheckStep.LenovoVantage =>
            "If cut-outs remain on this laptop's built-in microphone, turn off Smart Noise Cancellation in Lenovo Vantage.",
        MicrophoneCheckStep.NoiseCancellationApp => vendorStepShown
            ? "If cut-outs remain and your PC has another noise cancellation app, turn off noise cancellation in it."
            : "If cut-outs remain and your PC has a noise cancellation app, turn off noise cancellation in it.",
        _ => "In Windows Sound settings, turn off Audio enhancements for this microphone.",
    };

    /// <summary>AUD-51: the Home notice once a microphone's recent dictations show cut-outs.</summary>
    internal static string CutNotice(int cuts, int dictations) =>
        $"Your microphone cut out speech in {cuts} of your last {dictations} dictations.";

    internal const string CutNoticeAction = "Test microphone";
    internal const string CutNoticeHide = "Hide";

    /// <summary>True for the results that are shown in amber.</summary>
    internal static bool IsWarning(MicrophoneCheckKind kind) =>
        kind is MicrophoneCheckKind.CaptureFailed or MicrophoneCheckKind.NoSound or MicrophoneCheckKind.SpeechCut;
}
