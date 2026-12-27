using VoiceWink.Services.Transcription;

namespace VoiceWink.Helpers;

/// <summary>UI-53: the licence check; Unknown when the status could not be read.</summary>
internal enum LicenceCheck { Ok, Blocked, Unknown }

/// <summary>UI-53: the selected speech model's check; NoKey is a cloud model whose provider has no stored key, LocalOnly a cloud model while Local only is on (PRV-7), EngineUnavailable a local model whose engine cannot run in this build or on this processor (UI-68).</summary>
internal enum SpeechModelCheck { Ok, Downloading, NotDownloaded, NoKey, LocalOnly, EngineUnavailable, Unknown }

/// <summary>UI-53: whether Windows reports a capture device.</summary>
internal enum MicrophoneCheck { Ok, None, Unknown }

/// <summary>UI-53: whether the global hotkey hook is running; Dead (HKY-21) when it gave up or could not start.</summary>
internal enum ShortcutCheck { Ok, NotActive, Dead }

/// <summary>UI-53: the AI rewrite, judged only while it is switched on.</summary>
internal enum RewriteCheck { Off, Ok, NeedsModel, NeedsKey, LocalOnly, Unknown }

/// <summary>UI-53: the one click that fixes or tests what the status names.</summary>
internal enum ReadinessFix { None, License, Models, MicrophoneCheck, AiEnhancement, Restart }

/// <summary>UI-53: what dictation needs, each read on its own; <see cref="CloudProvider"/> names the provider when the speech model is a cloud one, <see cref="EngineCause"/> why its engine is unavailable when that is known.</summary>
internal readonly record struct DictationFacts(
    LicenceCheck Licence, SpeechModelCheck SpeechModel, string? CloudProvider,
    MicrophoneCheck Microphone, ShortcutCheck Shortcut, RewriteCheck Rewrite,
    ParakeetUnavailableCause? EngineCause = null);

/// <summary>UI-53: the status Home and the tray show: the first thing the user can fix, then what is still on its way, then what could not be checked.</summary>
internal sealed record DictationReadiness(bool IsReady, string Text, ReadinessFix Fix, string? FixLabel)
{
    internal static readonly DictationReadiness Ready = new(true, "Ready", ReadinessFix.None, null);

    internal const string HotkeyDeadText = "The hotkey is not working. Restart VoiceWink.";
    internal const string LicenceBlockedText = "Dictation needs a license.";
    internal const string NoModelText = "Download a speech model to dictate.";
    internal const string NoMicrophoneText = "No microphone found.";
    internal const string RewriteText = "AI enhancement needs a model.";
    internal const string RewriteKeyText = "AI enhancement needs an API key.";
    internal const string LocalOnlySpeechText = "Local only is on. Pick a local speech model.";
    internal const string LocalOnlyRewriteText = "Local only blocks the selected AI model.";
    internal const string DownloadingText = "Downloading the speech model…";
    internal const string ShortcutText = "The shortcut isn't active yet.";
    internal const string LicenceUnknownText = "Couldn't check the license.";
    internal const string ModelUnknownText = "Couldn't check the speech model.";
    internal const string MicrophoneUnknownText = "Couldn't check the microphone.";
    internal const string RewriteUnknownText = "Couldn't check AI enhancement.";

    internal static string NoKeyText(string? provider) =>
        string.IsNullOrWhiteSpace(provider) ? "Add an API key to dictate." : $"Add your {provider} API key to dictate.";

    // HKY-21: a dead hotkey ranks first, since nothing records from the key until the restart.
    internal static DictationReadiness Decide(DictationFacts f) =>
        f.Shortcut == ShortcutCheck.Dead ? new(false, HotkeyDeadText, ReadinessFix.Restart, "Restart")
        : f.Licence == LicenceCheck.Blocked ? new(false, LicenceBlockedText, ReadinessFix.License, "Open License")
        : f.SpeechModel == SpeechModelCheck.EngineUnavailable ? new(false, EngineUnavailableMessage.For(f.EngineCause), ReadinessFix.Models, "Open Models")
        : f.SpeechModel == SpeechModelCheck.NotDownloaded ? new(false, NoModelText, ReadinessFix.Models, "Open Models")
        : f.SpeechModel == SpeechModelCheck.NoKey ? new(false, NoKeyText(f.CloudProvider), ReadinessFix.Models, "Open Models")
        : f.SpeechModel == SpeechModelCheck.LocalOnly ? new(false, LocalOnlySpeechText, ReadinessFix.Models, "Open Models")
        : f.Microphone == MicrophoneCheck.None ? new(false, NoMicrophoneText, ReadinessFix.MicrophoneCheck, "Test microphone")
        : f.Rewrite == RewriteCheck.NeedsModel ? new(false, RewriteText, ReadinessFix.AiEnhancement, "Open AI Enhancement")
        : f.Rewrite == RewriteCheck.NeedsKey ? new(false, RewriteKeyText, ReadinessFix.AiEnhancement, "Open AI Enhancement")
        : f.Rewrite == RewriteCheck.LocalOnly ? new(false, LocalOnlyRewriteText, ReadinessFix.AiEnhancement, "Open AI Enhancement")
        : f.SpeechModel == SpeechModelCheck.Downloading ? new(false, DownloadingText, ReadinessFix.None, null)
        : f.Shortcut == ShortcutCheck.NotActive ? new(false, ShortcutText, ReadinessFix.None, null)
        : f.Licence == LicenceCheck.Unknown ? new(false, LicenceUnknownText, ReadinessFix.License, "Open License")
        : f.SpeechModel == SpeechModelCheck.Unknown ? new(false, ModelUnknownText, ReadinessFix.Models, "Open Models")
        : f.Microphone == MicrophoneCheck.Unknown ? new(false, MicrophoneUnknownText, ReadinessFix.MicrophoneCheck, "Test microphone")
        : f.Rewrite == RewriteCheck.Unknown ? new(false, RewriteUnknownText, ReadinessFix.AiEnhancement, "Open AI Enhancement")
        : Ready;

    /// <summary>HKY-21: a running hook wins over the dead flag, which is cleared only after the start that raised HookEnabled.</summary>
    internal static ShortcutCheck ShortcutOf(bool running, bool dead) =>
        running ? ShortcutCheck.Ok : dead ? ShortcutCheck.Dead : ShortcutCheck.NotActive;

    /// <summary>UI-53: an empty device list is no microphone only when the enumeration did not throw.</summary>
    internal static MicrophoneCheck MicrophoneOf(int deviceCount, bool enumerationFailed) =>
        deviceCount > 0 ? MicrophoneCheck.Ok : enumerationFailed ? MicrophoneCheck.Unknown : MicrophoneCheck.None;

    /// <summary>UI-53: the AI rewrite's check from the text rule's verdict on the route dictation runs.</summary>
    internal static RewriteCheck RewriteOf(TextReadiness readiness) => readiness switch
    {
        TextReadiness.Ready => RewriteCheck.Ok,
        TextReadiness.NoKey or TextReadiness.BadKey => RewriteCheck.NeedsKey,
        _ => RewriteCheck.NeedsModel,
    };

    /// <summary>UI-53: a status known before the microphone is read is shown at once, unless the microphone could change it.</summary>
    internal static bool ShowsBeforeMicrophone(DictationReadiness early) =>
        !early.IsReady && early.Fix != ReadinessFix.MicrophoneCheck;

    /// <summary>UI-53: the tray tooltip — the hotkey line when ready, else the same text as Home.</summary>
    internal static string TrayToolTip(DictationReadiness readiness, string canonicalHotkey) =>
        readiness.IsReady ? TrayHideNotice.ToolTipFor(canonicalHotkey) : $"{TrayHideNotice.Title} — {readiness.Text}";

    /// <summary>UI-53: the one notification once the first speech model arrives.</summary>
    internal static string ReadyNotice(string canonicalHotkey) =>
        $"VoiceWink is ready. Press {HotkeyKeyDisplay.Describe(canonicalHotkey)} to dictate.";

    /// <summary>UI-53: the ready notice's next step for one check, given whether a missing speech model was seen since launch and whether any local speech model is on disk.</summary>
    internal static ReadyNoticeStep NextNoticeStep(bool armed, SpeechModelCheck model, bool ready, bool anyLocalModel) =>
        // A model was there before anything was seen missing: an existing install gets no notice.
        !armed && (anyLocalModel || model == SpeechModelCheck.Ok) ? ReadyNoticeStep.MarkShown
        : model is SpeechModelCheck.Downloading or SpeechModelCheck.NotDownloaded or SpeechModelCheck.EngineUnavailable ? ReadyNoticeStep.Arm
        : armed && ready ? ReadyNoticeStep.Show
        : ReadyNoticeStep.Wait;
}

/// <summary>UI-53: what the one ready notice does after a check.</summary>
internal enum ReadyNoticeStep { Wait, Arm, MarkShown, Show }
