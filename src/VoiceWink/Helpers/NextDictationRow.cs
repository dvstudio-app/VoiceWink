using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Audio;
using VoiceWink.ViewModels;
using SettingsService = VoiceWink.Services.System.SettingsService;

namespace VoiceWink.Helpers;

/// <summary>UI-55: the picker a chip opens.</summary>
internal enum NextDictationPicker { SpeechModel, Language, Microphone, Ai }

/// <summary>UI-55: one chip of Home's row; <see cref="Name"/> is what a screen reader says.</summary>
internal readonly record struct NextDictationChip(string Text, string Name, string Tooltip, NextDictationPicker Opens);

/// <summary>UI-55: what Home says the next dictation uses. The general settings only: App Mode picks its rule at the hotkey press.</summary>
internal static class NextDictationRow
{
    internal const string AppModeNote = " App Mode can change it per app.";
    internal const string LocalOnlyNote = " Blocked by Local only.";
    internal const string BlockedSuffix = " (blocked)";
    internal const string AiOff = "AI off";

    /// <summary>The four chips, in the order Home shows them.</summary>
    /// <param name="microphones">The last device list read, or null when none could be.</param>
    internal static NextDictationChip[] Read(
        SettingsService settings, AIEnhancementService enhancement, IReadOnlyList<AudioDeviceInfo>? microphones)
    {
        var model = settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel);
        var prompt = enhancement.IsEnabled ? enhancement.GetActivePrompt() : null;
        return
        [
            SpeechModel(model, LocalOnlyMode.IsOn(settings)),
            Language(model, prompt, settings.GetString(AppDefaults.SelectedLanguage, "auto")),
            Microphone(microphones, settings.GetString(AppDefaults.RecordingDeviceId, ""),
                settings.GetString(AppDefaults.RecordingDeviceName, "")),
            Ai(prompt, prompt is not null
                && enhancement.IsBlockedByLocalOnly(PromptThatWillRun.Route(enhancement, settings, viewModelIsEnabled: true))),
        ];
    }

    internal static NextDictationChip SpeechModel(string? modelName, bool localOnly)
    {
        var blocked = localOnly && CloudModels.IsCloudModel(modelName);
        var text = ModelDisplayName.Resolve(modelName) + (blocked ? BlockedSuffix : "");
        return new(text, $"Speech model: {text}", "Speech model." + (blocked ? LocalOnlyNote : AppModeNote), NextDictationPicker.SpeechModel);
    }

    /// <summary>The language the model will recognise with, which is not always the one picked.</summary>
    /// <param name="prompt">The prompt AI enhancement will run, or null while it runs none.</param>
    internal static NextDictationChip Language(string? modelName, CustomPrompt? prompt, string? globalLanguage)
    {
        var (asked, source) = TranscriptionLanguageResolver.Resolve(null, prompt, null, globalLanguage);
        var (used, constraint) = EffectiveTranscriptionLanguage.ForModelName(modelName, asked);
        var text = ModelManagementViewModel.GetLanguageDisplayName(used);
        // The prompt set it only when the model takes it: Parakeet detects whatever the prompt asks.
        // A list the model narrows or cannot use (LNG-1) still comes from the prompt.
        return source == LanguageSource.Prompt
            && (constraint == LanguageConstraint.ListNotHonoured || string.Equals(used, asked, StringComparison.OrdinalIgnoreCase))
            ? new(text, $"Language: {text}", "Language, set by the AI prompt." + AppModeNote, NextDictationPicker.Ai)
            : new(text, $"Language: {text}", "Language." + AppModeNote, NextDictationPicker.Language);
    }

    /// <summary>The device a recording would open; the stored choice while the device list cannot say.</summary>
    internal static NextDictationChip Microphone(IReadOnlyList<AudioDeviceInfo>? devices, string? pinnedId, string? pinnedName)
    {
        var fallback = devices?.FirstOrDefault(d => d.IsDefault && !string.IsNullOrWhiteSpace(d.Name))?.Name;
        var text = string.IsNullOrWhiteSpace(pinnedId)
            ? fallback ?? MicrophoneListBuilder.SystemDefaultDisplay
            : AudioDeviceManager.FindName(devices, pinnedId) ?? fallback
              ?? (string.IsNullOrWhiteSpace(pinnedName) ? "Selected microphone" : pinnedName);
        return new(text, $"Microphone: {text}", "Microphone", NextDictationPicker.Microphone);
    }

    /// <param name="prompt">The prompt AI enhancement will run; switched on without one, it runs nothing.</param>
    internal static NextDictationChip Ai(CustomPrompt? prompt, bool blocked)
    {
        var text = prompt is null ? AiOff
            : (string.IsNullOrWhiteSpace(prompt.Title) ? "AI on" : $"AI: {prompt.Title.Trim()}") + (blocked ? BlockedSuffix : "");
        return new(text, text, "AI enhancement." + (blocked ? LocalOnlyNote : AppModeNote), NextDictationPicker.Ai);
    }
}
