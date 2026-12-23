using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement.Clients;
using VoiceWink.Services.AIEnhancement.LocalEngine;
using VoiceWink.Services.Data;
using VoiceWink.Services.Licensing;
using VoiceWink.ViewModels;
using VoiceWink.Views.Dialogs;

namespace VoiceWink.Services.AIEnhancement;

/// <summary>TRN-115: runs one of the user's enhancements on a file transcript, on their click only; the result becomes the transcript's second text.</summary>
public sealed class FileTranscriptEnhancer
{
    internal const string TranscriptTooLongMessage = "This transcript is too long for the model.";
    internal const string ResultTooLongMessage = "The result is too long for the model.";
    internal const string CancelledMessage = "Enhancement cancelled.";
    internal const string StillStoppingMessage = "The last enhancement is still stopping. Try again in a moment.";
    internal const string MaintenanceMessage = "Update in progress — please wait before enhancing";

    private static int _running;

    /// <summary>True until a run has really ended, a discarded one included; static because the maintenance gate asks from any thread.</summary>
    internal static bool IsRunning => Volatile.Read(ref _running) != 0;

    private readonly Func<EnhancementTry> _newRun;
    private readonly Func<IReadOnlyList<CustomPrompt>> _prompts;
    private readonly Func<CustomPrompt?> _activePrompt;
    private readonly Func<CustomPrompt, (AIProvider Provider, string Model)> _route;
    private readonly Func<CustomPrompt, string> _destination;
    private readonly Func<bool> _isMaintenanceActive;

    public FileTranscriptEnhancer(AIEnhancementService enhancement, CustomVocabularyService vocabulary, LicenseService license,
        MainViewModel main, EnhancementViewModel enhancementView)
        : this(
            () => new EnhancementTry(
                async (text, prompt, model, provider, ct) => await enhancement.EnhanceTranscriptAsync(text, prompt, model,
                    (await vocabulary.GetVocabularyContextAsync(ct)).Terms, provider, ct),
                () => LicenseGate.Allows(license, out var refusal, out _) ? null : refusal,
                () => enhancement.SelectedProvider,
                () => main.RecordingState != RecordingState.Idle,
                enhancement.SyncOnThisPcResidency,
                main),
            enhancement.GetPrompts,
            enhancement.GetActivePrompt,
            prompt => (enhancement.EffectiveTextProvider(prompt), enhancement.ResolveModelForPrompt(prompt)),
            prompt => DestinationLine(
                enhancement.IsBlockedByLocalOnly(new PromptRoute(IsImage: false, enhancement.EffectiveTextProvider(prompt), prompt.ModelOverride)),
                enhancement.EffectiveTextProvider(prompt), enhancement.ResolveModelForPrompt(prompt), enhancementView.LocalServerRemoteHost),
            App.IsExclusiveMaintenanceActive)
    {
    }

    /// <summary>Test seam: every collaborator a delegate.</summary>
    internal FileTranscriptEnhancer(Func<EnhancementTry> newRun, Func<IReadOnlyList<CustomPrompt>> prompts, Func<CustomPrompt?> activePrompt,
        Func<CustomPrompt, (AIProvider Provider, string Model)> route, Func<CustomPrompt, string> destination, Func<bool> isMaintenanceActive)
    {
        _newRun = newRun;
        _prompts = prompts;
        _activePrompt = activePrompt;
        _route = route;
        _destination = destination;
        _isMaintenanceActive = isMaintenanceActive;
    }

    /// <summary>The text enhancements, with the one last run on this transcript selected, else the active one.</summary>
    internal (IReadOnlyList<CustomPrompt> Rows, int Selected) Rows(FileTranscript? transcript)
    {
        var prompts = _prompts();
        // By Id, so an enhancement edited since runs with its text of now.
        var ran = transcript?.LastEnhancementId is { } id ? prompts.FirstOrDefault(p => p.Id == id) : null;
        return EnhancementChoice.For(ran ?? _activePrompt(), prompts);
    }

    /// <summary>Where this enhancement sends the transcript.</summary>
    internal string Destination(CustomPrompt prompt) => _destination(prompt);

    internal static string DestinationLine(bool blockedByLocalOnly, AIProvider provider, string model, string? localServerRemoteHost)
    {
        if (blockedByLocalOnly) return $"Blocked: {LocalOnlyMode.Reason}.";
        // Ollama on this PC runs a model with such a name on its own servers.
        var to = provider == AIProvider.LocalServer && localServerRemoteHost is null && LocalOnlyMode.IsForwardedName(model)
            ? "Ollama's cloud"
            : DataRouteTag.Text(new PromptRoute(IsImage: false, provider, model), TextReadiness.Ready, provider, localServerRemoteHost)?.SentTo;
        return to is null ? "Runs on this PC." : $"Sends the transcript to {to}.";
    }

    /// <summary>One run; returns the status line. A run that brings no text leaves an earlier result alone.</summary>
    internal async Task<string> RunAsync(FileTranscript transcript, CustomPrompt prompt)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return StillStoppingMessage;
        EnhancementTry? run = null;
        try
        {
            if (_isMaintenanceActive()) return MaintenanceMessage;
            var (provider, model) = _route(prompt);
            run = _newRun();
            transcript.StopEnhancing = run.Close;
            transcript.LastEnhancementId = prompt.Id;
            if (await run.RunAsync(transcript.Text, prompt, provider, model) is not { } result) return CancelledMessage;
            if (result.Failed) return Explain(result.Text);
            transcript.Enhanced = new FileTranscript.EnhancedText { Title = prompt.Title, Text = result.Text };
            return $"Done with {prompt.Title}";
        }
        finally
        {
            transcript.StopEnhancing = null;
            run?.Close();
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>The engines' own words speak of a dictation.</summary>
    private static string Explain(string failure) => failure switch
    {
        OnThisPcEngine.TooLongMessage => TranscriptTooLongMessage,
        OpenAICompatibleClient.TruncatedReason => ResultTooLongMessage,
        _ => failure,
    };
}
