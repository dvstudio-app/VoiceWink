using System.Diagnostics;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Audio;
using VoiceWink.Services.Data;
using VoiceWink.Services.TextProcessing;
using VoiceWink.ViewModels;
using SettingsService = VoiceWink.Services.System.SettingsService;

namespace VoiceWink.Services.Transcription;

/// <summary>What was heard, or why there is nothing.</summary>
internal readonly record struct SpokenRequestText(string Text, bool Failed);

/// <summary>ENH-50b: turns a recorded request into text with the selected speech model, as a dictation would, without a dictation's log lines or History.</summary>
internal sealed class SpokenRequestTranscriber
{
    private static ILogger Logger => Log.ForContext<SpokenRequestTranscriber>();

    private readonly SettingsService _settings;
    private readonly TranscriptionServiceRegistry _registry;
    private readonly LocalModelPreparer _localModels;
    private readonly ModelDownloadManager _downloads;
    private readonly VoiceActivityDetectionService _voiceActivity;
    private readonly AIEnhancementService _enhancement;
    private readonly CustomVocabularyService _vocabulary;
    private readonly TextPipelineRunner _textPipeline;

    public SpokenRequestTranscriber(SettingsService settings, TranscriptionServiceRegistry registry,
        LocalModelPreparer localModels, ModelDownloadManager downloads, VoiceActivityDetectionService voiceActivity,
        AIEnhancementService enhancement, CustomVocabularyService vocabulary, TextPipelineRunner textPipeline)
    {
        _settings = settings;
        _registry = registry;
        _localModels = localModels;
        _downloads = downloads;
        _voiceActivity = voiceActivity;
        _enhancement = enhancement;
        _vocabulary = vocabulary;
        _textPipeline = textPipeline;
    }

    private string SelectedModel() => CloudModels.Canonicalize(
        _settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel));

    private static TranscriptionModelInfo? CloudModel(string name) => CloudModels.Models.FirstOrDefault(m => m.Name == name);

    /// <summary>Why the selected speech model cannot run now, or null.</summary>
    internal string? Refusal()
    {
        var check = DictationReadinessService.ReadSpeechModel(_settings, _registry, _downloads, out var cloud, out var engineCause, out _);
        if (cloud is null && check != SpeechModelCheck.Unknown && _localModels.TryResolve(SelectedModel()) is null)
            return UnusableModelSelection.PillMessage;
        var readiness = DictationReadiness.Decide(new(LicenceCheck.Ok, check, cloud, MicrophoneCheck.Ok, ShortcutCheck.Ok, RewriteCheck.Off, engineCause));
        return readiness.IsReady ? null : readiness.Text;
    }

    /// <summary>LNG-3: the language chosen now; a take keeps the one it started with, because the language shortcut works while the form is open.</summary>
    internal string ChosenLanguage() => _settings.GetString(AppDefaults.SelectedLanguage, "auto");

    /// <summary>The words in <paramref name="wavPath"/>; throws only when <paramref name="ct"/> is cancelled.</summary>
    /// <param name="language"><see cref="ChosenLanguage"/> as the take started.</param>
    internal async Task<SpokenRequestText> TranscribeAsync(string wavPath, string language, CancellationToken ct)
    {
        // Again after the recording: Local only may have come on while the user spoke (ENH-50b).
        if (Refusal() is { } refusal) return new(refusal, Failed: true);
        GpuWarmup.Instance.Cancel(GpuWarmupCancelReason.AudioTranscribe);
        SpeechSpeedCheck.Current?.CancelForUserWork();

        var model = SelectedModel();
        var elapsed = Stopwatch.StartNew();
        try
        {
            var result = await RunAsync(model, wavPath, language, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            LogRun(OperationTiming.Describe(null, ct));
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            LogRun("cancelled");
            throw;
        }
        catch (Exception ex)
        {
            LogRun(OperationTiming.Describe(ex, ct));
            // HttpClient reports its own timeout as a cancellation (ENH-50b).
            var shown = ex is OperationCanceledException ? new TimeoutException() : ex;
            if (shown is HttpRequestException or TimeoutException or InvalidApiKeyFormatException or LocalOnlyException
                or GpuSelfTestRefusedException or LocalEngineUnavailableException or UnknownTranscriptionModelException
                or SpeechModelNotReadyException)
                Logger.Warning("Spoken request not transcribed: {ErrorType}: {Error}", shown.GetType().Name,
                    // That message carries the imported setting's text; never log it (ENH-50b).
                    shown is UnknownTranscriptionModelException ? UnusableModelSelection.PillMessage : shown.Message);
            else
                Logger.Write(SessionErrorBudget.LevelFor("spoken-request:" + shown.GetType().Name), shown, "Spoken request not transcribed");
            return new(MainViewModel.DescribeTranscriptionFailure(shown), Failed: true);
        }

        // Not "Transcription timing:", which is a dictation's line and is read as one.
        void LogRun(string outcome) => Logger.Information("Spoken request timing: {Model} - {ElapsedMs} ms, {Outcome:l}",
            model, elapsed.ElapsedMilliseconds, outcome);
    }

    private async Task<SpokenRequestText> RunAsync(string model, string wavPath, string language, CancellationToken ct)
    {
        // An instance of its own: the dictation's counts silent recordings in a row and keeps raw copies for debugging.
        var prepared = await new RecordingAudioPreparation { LogPrefix = SpokenRequestRecorder.LogPrefix }.PrepareAsync(wavPath, isRetry: false,
            () => NoSpeechGateRouting.ShouldBlockAsync(false, () => _voiceActivity.EvaluateAsync(wavPath, ct, SpokenRequestRecorder.LogPrefix),
                () => TranscriptionOutputFilter.IsSilentWav(wavPath, logPrefix: SpokenRequestRecorder.LogPrefix)), ct).ConfigureAwait(false);
        var nothingHeard = new SpokenRequestText(NoSpeechBlockAction.MessageFor(prepared.DigitallySilent), Failed: true);
        if (prepared.Blocked && !NoSpeechBlockPolicy.EngineDecides(model, prepared.DigitallySilent)) return nothingHeard;

        var (requested, effective) = AudioTranscribeLanguage.Resolve(model, _enhancement.IsEnabled,
            _enhancement.GetActivePrompt(), language);
        var prepareLanguage = effective == "auto" ? null : effective;
        var isCloud = CloudModel(model) is not null;
        if (!isCloud)
        {
            var report = await _localModels.PrepareWithReportAsync(model, prepareLanguage, ct).ConfigureAwait(false);
            var problem = report.Outcome switch
            {
                PrepareOutcome.NotDownloaded => DictationReadiness.NoModelText,
                PrepareOutcome.UnknownModel => UnusableModelSelection.PillMessage,
                PrepareOutcome.Unavailable => EngineUnavailableMessage.For(report.Report?.Cause),
                _ => null,
            };
            if (problem is not null) return new(problem, Failed: true);
        }

        var transcriber = _registry.GetService(model);
        // An engine that cannot say "nothing heard" would invent words here; the dictation refuses it too (ENH-50b).
        if (prepared.Blocked && transcriber is not INoSpeechAwareTranscriber) return nothingHeard;
        var hints = TranscriptionHints.FromTerms((await _vocabulary.GetVocabularyContextAsync(ct).ConfigureAwait(false)).Terms);
        Task<string> Decode(CancellationToken token) => prepared.Blocked && transcriber is INoSpeechAwareTranscriber aware
            ? aware.TranscribeSuspectedNoSpeechAsync(wavPath, effective, hints, token)
            : transcriber is IProgressReportingTranscriber local // TRN-125: this entry checks the model
                ? local.TranscribeAsync(wavPath, effective, hints, diarize: false, model, progress: null, token)
                : transcriber.TranscribeAsync(wavPath, effective, hints, false, token);
        var raw = await TranscriptionConnectRetry.ExecuteAsync(
            token => isCloud ? Decode(token) : _localModels.TranscribePreparedAsync(model, prepareLanguage, Decode, token),
            onRetrying: null, ct).ConfigureAwait(false);

        var text = _textPipeline.MachineClean(raw ?? "", requested);
        return TranscriptContent.IsEmpty(text) ? nothingHeard : new(text, Failed: false);
    }
}
