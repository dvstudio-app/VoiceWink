using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.AIEnhancement.LocalEngine;

namespace VoiceWink.Helpers;

/// <summary>PILL-11: what a pill's text opens on click, read from its own app-authored wording.</summary>
internal static class PillPageLink
{
    /// <summary>The Models page for "… on Models" / "… the Models page", AI Enhancement for "… check AI Enhancement" and the reasons AI has no usable model or key (ENH-56), the microphone test for the three silence and cut-out texts (AUD-64), else <see cref="PillMessageAction.None"/>.</summary>
    internal static PillMessageAction ActionFor(string message)
    {
        // Case-sensitive: "AI enhancement unavailable" names no page and stays inert.
        if (message.Contains(" on Models", StringComparison.Ordinal)
            || message.Contains("the Models page", StringComparison.Ordinal))
            return PillMessageAction.OpenModelsPage;
        if (message.Contains("check AI Enhancement", StringComparison.Ordinal) || NamesAiSetupReason(message))
            return PillMessageAction.OpenEnhancementPage;
        // AUD-64: whole-text matches, so "No speech detected" and every other microphone message stay inert.
        if (message is AudioStallPolicy.StallMessage or AudioStallPolicy.RecorderDeadMessage
            or NoSpeechBlockAction.SilentCaptureStatusMessage)
            return PillMessageAction.OpenMicrophoneCheck;
        return PillMessageAction.None;
    }

    /// <summary>ENH-56: a redo pill shows the reason alone, a dictation's pill adds " — " and what happened to the text.</summary>
    private static bool NamesAiSetupReason(string message)
        => Reason(message) is AIEnhancementService.NoModelMessage or AIEnhancementService.ModelResetMessage
               or AIEnhancementService.ModelUnusableMessage or AIEnhancementService.NoKeyMessage or OnThisPcEngine.NotInstalledMessage
           // NoImageKeyMessage; an image batch puts its count in front of it.
           || message.Contains(AIEnhancementService.NoKeyMessage + " for ", StringComparison.Ordinal)
           // The bare words can be a transcription provider's own error text, so the key needs the added outcome.
           || message.StartsWith("Invalid API key — ", StringComparison.Ordinal);

    private static string Reason(string message)
        => message.IndexOf(" — ", StringComparison.Ordinal) is var end and >= 0 ? message[..end] : message;
}
