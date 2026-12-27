using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.ViewModels;
using SettingsService = VoiceWink.Services.System.SettingsService;

namespace VoiceWink.Helpers;

/// <summary>LNG-3: the hotkey that switches the transcription language to the next one under My languages.</summary>
internal sealed class LanguageShortcut(
    Func<RecordingState> recorderState,
    Func<bool> mayPrepare,
    SettingsService settings,
    Func<ModelManagementViewModel> models,
    Func<CustomPrompt?> activePrompt,
    Action<string, MiniRecorderTone, double> showNotice,
    Action refreshPage)
{
    /// <summary>LNG-3: "on Models" makes the pill open that page (PillPageLink).</summary>
    internal const string NoLanguagesNotice = "Set two languages under My languages on Models";

    private bool _preparePending;

    /// <summary>The language after <paramref name="selected"/>, the first one when it is not on the list, or null with fewer than two.</summary>
    internal static string? Next(string? myLanguages, string? selected)
    {
        var codes = LanguageSet.Codes(myLanguages).ToList();
        if (codes.Count < 2)
            return null;
        var current = codes.FindIndex(c => string.Equals(c, selected, StringComparison.OrdinalIgnoreCase));
        return codes[(current + 1) % codes.Count];
    }

    /// <summary>What the pill says after a switch: the language, or why the next dictation will not simply use it.</summary>
    internal static (string Text, MiniRecorderTone Tone) Notice(
        string language, bool recorderBusy, string? modelName, CustomPrompt? activePrompt)
    {
        var text = $"Language: {ModelManagementViewModel.GetLanguageDisplayName(language)}";

        // LNG-3: the model comes first, because one that detects the language ignores the prompt's as well.
        switch (EffectiveTranscriptionLanguage.ForModelName(modelName, language).Constraint)
        {
            case LanguageConstraint.None:
                break;
            case LanguageConstraint.LanguageNotSupported:
                return (text + " (not supported by this model)", MiniRecorderTone.Warning);
            case LanguageConstraint.EnglishOnlyModel:
                return (text + " (this model: English only)", MiniRecorderTone.Warning);
            default:
                return (text + " (this model auto-detects)", MiniRecorderTone.Warning);
        }

        var (asked, source) = TranscriptionLanguageResolver.Resolve(null, activePrompt, null, language);
        return source == LanguageSource.Prompt && !string.Equals(asked, language, StringComparison.OrdinalIgnoreCase)
            ? (text + " (the AI prompt sets another)", MiniRecorderTone.Warning)
            : (recorderBusy ? text + ", from the next dictation" : text, MiniRecorderTone.Success);
    }

    internal void Press()
    {
        var idle = recorderState() == RecordingState.Idle;
        var next = Next(
            settings.GetString(AppDefaults.MyLanguages, ""),
            settings.GetString(AppDefaults.SelectedLanguage, "auto"));
        if (next is null)
        {
            Show(NoLanguagesNotice, MiniRecorderTone.Warning, idle);
            return;
        }

        var viewModel = models();
        viewModel.SwitchLanguage(next, prepareNow: idle && mayPrepare());
        // LNG-3: a load now could replace the model the running dictation still needs.
        _preparePending |= !idle;

        var (text, tone) = Notice(next, !idle, viewModel.SelectedModelName, activePrompt());
        Show(text, tone, idle);
        refreshPage();
    }

    /// <summary>Loads the model for a language switched while the recorder was busy, once; does nothing while it still is.</summary>
    internal void OnRecorderIdle()
    {
        if (!_preparePending || recorderState() != RecordingState.Idle)
            return;
        _preparePending = false;
        // Read again: an import may have replaced the model or the language since the press.
        if (mayPrepare())
            models().SwitchLanguage(settings.GetString(AppDefaults.SelectedLanguage, "auto"), prepareNow: true);
    }

    private void Show(string text, MiniRecorderTone tone, bool idle)
        => showNotice(text, tone, (idle, tone) switch
        {
            (false, _) => MiniRecorderTimings.BusyPressSeconds,
            (true, MiniRecorderTone.Success) => MiniRecorderTimings.CancelledSeconds,
            _ => MiniRecorderTimings.AttentionSeconds,
        });
}
