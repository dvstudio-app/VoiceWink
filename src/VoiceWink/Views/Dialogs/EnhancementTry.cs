using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Data;
using VoiceWink.Services.Licensing;
using VoiceWink.ViewModels;

namespace VoiceWink.Views.Dialogs;

/// <summary>What one try shows: the enhanced text, or why there is none.</summary>
internal readonly record struct EnhancementTryResult(string Text, bool Failed);

/// <summary>
/// ENH-51: the "Run AI again" form opened from an enhancement card. Runs a sample inside the form and shows the
/// result there; it has no clipboard, paste, History or settings dependency, so a try leaves nothing behind.
/// </summary>
internal sealed class EnhancementTry
{
    private static ILogger Logger => Log.ForContext<EnhancementTry>();

    /// <summary>Made up, and spoken: a filler, a repeated word and a self-correction for the enhancement to work on.</summary>
    internal const string SampleText =
        "um hi Anna, can we move the meeting to Tuesday, no wait, Wednesday at three, and uh could you send me the the slides before then";

    internal const string DictationRunningMessage = "Wait for the dictation to finish.";
    internal const string StoppedByDictationMessage = "Stopped for a dictation. Run it again afterwards.";

    /// <summary>One enhancement call: text, enhancement, model id, provider.</summary>
    internal delegate Task<string> Enhance(string text, CustomPrompt prompt, string modelId, AIProvider provider, CancellationToken ct);

    private readonly Enhance _enhance;
    private readonly Func<string?> _licenseRefusal;
    private readonly Func<AIProvider> _selectedProvider;
    private readonly Func<bool> _isDictating;
    private readonly Action _restoreBuiltInModel;
    private readonly Action _detach;

    private CancellationTokenSource? _run;
    private bool _runIsLocal;
    private bool _stoppedByDictation;
    private bool _usedBuiltInModel;
    private bool _closed;

    private TextBlock? _status;
    private TextBlock? _resultLabel;
    private TextBox? _resultBox;

    public EnhancementTry(AIEnhancementService enhancement, CustomVocabularyService vocabulary, LicenseService license,
        MainViewModel main)
        : this(
            async (text, prompt, modelId, provider, ct) => await enhancement.EnhanceForTryAsync(text, prompt, modelId,
                (await vocabulary.GetVocabularyContextAsync(ct)).Terms, provider, ct),
            () => LicenseGate.Allows(license, out var refusal, out _) ? null : refusal,
            () => enhancement.SelectedProvider,
            () => main.RecordingState != RecordingState.Idle,
            enhancement.SyncOnThisPcResidency,
            main)
    {
    }

    /// <summary>Test seam: every collaborator a delegate; <paramref name="dictation"/> raises RecordingState changes.</summary>
    internal EnhancementTry(Enhance enhance, Func<string?> licenseRefusal, Func<AIProvider> selectedProvider,
        Func<bool> isDictating, Action restoreBuiltInModel, INotifyPropertyChanged dictation)
    {
        _enhance = enhance;
        _licenseRefusal = licenseRefusal;
        _selectedProvider = selectedProvider;
        _isDictating = isDictating;
        _restoreBuiltInModel = restoreBuiltInModel;
        dictation.PropertyChanged += OnDictationChanged;
        _detach = () => dictation.PropertyChanged -= OnDictationChanged;
    }

    /// <summary>What the form opens with: the sample, this enhancement, and the provider and model it runs on.</summary>
    internal RedoContext ContextFor(CustomPrompt prompt) => new(
        RawText: SampleText,
        EnhancedText: null,
        Prompt: prompt,
        WasImageGeneration: false,
        TargetWindow: IntPtr.Zero,
        WasPushToTalk: false,
        TranscriptionModelName: "",
        TranscriptionLanguage: null,
        PreviousProvider: Enum.TryParse<AIProvider>(prompt.ProviderOverride, out var own) ? own : _selectedProvider(),
        PreviousModel: prompt.ModelOverride);

    /// <summary>The status line and the result under the form's fields; empty until the first run.</summary>
    internal FrameworkElement CreateResultArea()
    {
        _status = AppDialog.Note("");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _resultBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 160,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = AppDialog.BodyFontSize,
        };
        _resultLabel = AppDialog.LabelFor(_resultBox, "Result");
        AutomationProperties.SetLiveSetting(_resultLabel, AutomationLiveSetting.Polite);
        var area = new StackPanel();
        area.Children.Add(_status);
        area.Children.Add(_resultLabel);
        area.Children.Add(_resultBox);
        ShowStatus(null);
        return area;
    }

    /// <summary>The form's Run button: runs the choice and shows what came back.</summary>
    internal async Task RunAndShowAsync(string text, CustomPrompt prompt, AIProvider provider, string modelId)
    {
        try
        {
            if (_run is not null) return;
            ShowStatus("Enhancing...");
            if (await RunAsync(text, prompt, provider, modelId) is not { } result) return;
            if (result.Failed) ShowStatus(result.Text);
            else ShowResult(result.Text);
        }
        catch (Exception ex) { Logger.Error(ex, "Enhancement try could not show its result"); }
    }

    /// <summary>One run; null when another run is going or the form closed, so a late reply is dropped.</summary>
    internal async Task<EnhancementTryResult?> RunAsync(string text, CustomPrompt prompt, AIProvider provider, string modelId)
    {
        if (_closed || _run is not null) return null;
        if (_licenseRefusal() is { } refusal) return new(refusal, Failed: true);
        var local = ProviderListLayout.IsLocal(provider);
        // A local model serves one request at a time; a try must not hold up a dictation.
        if (local && _isDictating()) return new(DictationRunningMessage, Failed: true);

        using var run = new CancellationTokenSource();
        _run = run;
        _runIsLocal = local;
        _stoppedByDictation = false;
        _usedBuiltInModel |= provider == AIProvider.OnThisPc;
        var elapsed = Stopwatch.StartNew();
        try
        {
            var enhanced = await _enhance(text, prompt, modelId, provider, run.Token);
            LogRun(OperationTiming.Describe(null, run.Token));
            // The token, not only _closed: a provider can answer after it was told to stop.
            return run.IsCancellationRequested ? Stopped() : new EnhancementTryResult(enhanced, Failed: false);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            LogRun("cancelled");
            return Stopped();
        }
        catch (Exception ex)
        {
            LogRun(OperationTiming.Describe(ex, run.Token));
            if (ex is HttpRequestException or InvalidOperationException or TimeoutException or InvalidApiKeyFormatException)
                Logger.Warning("Enhancement try failed: {ErrorType}: {Error}", ex.GetType().Name, ex.Message);
            else
                Logger.Write(SessionErrorBudget.LevelFor("enhancement-try:" + ex.GetType().Name), ex, "Enhancement try failed");
            return run.IsCancellationRequested
                ? Stopped()
                : new EnhancementTryResult(MainViewModel.ProviderPillReasonForEnhancementFallback(ex).Text, Failed: true);
        }
        finally
        {
            _run = null;
        }

        EnhancementTryResult? Stopped() =>
            _closed || !_stoppedByDictation ? null : new EnhancementTryResult(StoppedByDictationMessage, Failed: true);

        // Not "AI enhancement timing:", which is a dictation's line and is read as one.
        void LogRun(string outcome) => Logger.Information("Enhancement try timing: {Provider:l} {Model} - {ElapsedMs} ms, {Outcome:l}",
            provider.ToString(), modelId, elapsed.ElapsedMilliseconds, outcome);
    }

    /// <summary>The form closed: stops the run, drops its reply, and gives dictation its built-in model back.</summary>
    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _detach();
        _run?.Cancel();
        if (_usedBuiltInModel) _restoreBuiltInModel();
    }

    private void OnDictationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.RecordingState) || !_isDictating()) return;
        if (_run is { IsCancellationRequested: false } run && _runIsLocal)
        {
            _stoppedByDictation = true;
            run.Cancel();
        }
        if (!_usedBuiltInModel) return;
        _usedBuiltInModel = false;
        _restoreBuiltInModel();
    }

    private void ShowStatus(string? text)
    {
        if (_status is null || _resultLabel is null || _resultBox is null) return;
        _status.Text = text ?? "";
        _status.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _resultLabel.Visibility = _resultBox.Visibility = Visibility.Collapsed;
        if (text is null) return;
        AppDialog.AnnounceLiveRegion(_status);
        _status.StartBringIntoView();
    }

    private void ShowResult(string text)
    {
        if (_status is null || _resultLabel is null || _resultBox is null) return;
        _status.Visibility = Visibility.Collapsed;
        _resultBox.Text = text;
        _resultLabel.Visibility = _resultBox.Visibility = Visibility.Visible;
        AppDialog.AnnounceLiveRegion(_resultLabel);
        _resultBox.StartBringIntoView();
    }
}
