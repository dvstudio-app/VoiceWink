using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Audio;
using VoiceWink.Services.Licensing;
using VoiceWink.Services.System;
using VoiceWink.Services.Transcription;
using VoiceWink.ViewModels;

namespace VoiceWink.Views.Dialogs;

/// <summary>What the "Another version" form is doing.</summary>
internal enum AnotherVersionStep { Ready, Starting, Recording, Transcribing, Rewriting }

/// <summary>The provider and model a rewrite runs on, or why it cannot run.</summary>
internal readonly record struct RewriteTarget(string? Refusal, AIProvider Provider, string Model);

/// <summary>
/// ENH-50b: the form's state, free of UI. Speak records a request, transcribes it and rewrites the original with it;
/// nothing is pasted or saved, and only <see cref="CopyAsync"/> reaches the clipboard. Used on the UI thread.
/// </summary>
internal sealed class AnotherVersion : IDisposable
{
    private static ILogger Logger => Log.ForContext<AnotherVersion>();

    internal const string MaintenanceMessage = "Update in progress — please wait";
    internal const string MicrophoneBlockedMessage = "Windows is blocking the microphone.";
    internal const string MicrophoneUnavailableMessage = "Microphone unavailable — try again";
    internal const string CopyFailedMessage = "Couldn't copy the text. Try again.";
    internal const string FailedMessage = "Couldn't make the new version. Try again.";
    internal const string CopiedMessage = "Copied.";
    internal static readonly TimeSpan MaxRequest = TimeSpan.FromSeconds(60);

    private readonly SpokenRequestRecorder _recorder;
    private readonly Func<string, CancellationToken, Task<SpokenRequestText>> _transcribe;
    private readonly EnhancementTry _rewriter;
    private readonly Func<string?> _refusal;
    private readonly Func<RewriteTarget> _target;
    private readonly Func<string, Task<bool>> _copy;
    private readonly Func<bool> _isDictating;
    private readonly TimeSpan _maxRequest;
    private readonly Action _detach;

    private CancellationTokenSource? _take;
    private TaskCompletionSource? _stop;
    private bool _stoppedByDictation;
    private bool _spoke;
    private bool _closed;

    public AnotherVersion(SpokenRequestRecorder recorder, SpokenRequestTranscriber transcriber, EnhancementTry rewriter,
        EnhancementViewModel enhancementPage, AIEnhancementService enhancement, LicenseService license,
        ClipboardService clipboard, MainViewModel main)
        : this(recorder, transcriber.TranscribeAsync, rewriter,
            () => FirstRefusal(
                () => LicenseGate.Allows(license, out var refusal, out _) ? null : refusal,
                App.IsExclusiveMaintenanceActive,
                transcriber.Refusal),
            () => TargetOf(enhancementPage, enhancement),
            clipboard.SetClipboardAsync,
            () => main.RecordingState != RecordingState.Idle,
            main,
            MaxRequest)
    {
    }

    /// <summary>Test seam: every collaborator given; <paramref name="dictation"/> raises RecordingState changes.</summary>
    internal AnotherVersion(SpokenRequestRecorder recorder, Func<string, CancellationToken, Task<SpokenRequestText>> transcribe,
        EnhancementTry rewriter, Func<string?> refusal, Func<RewriteTarget> target, Func<string, Task<bool>> copy,
        Func<bool> isDictating, INotifyPropertyChanged dictation, TimeSpan maxRequest)
    {
        _recorder = recorder;
        _transcribe = transcribe;
        _rewriter = rewriter;
        _refusal = refusal;
        _target = target;
        _copy = copy;
        _isDictating = isDictating;
        _maxRequest = maxRequest;
        dictation.PropertyChanged += OnDictationChanged;
        _detach = () => dictation.PropertyChanged -= OnDictationChanged;
    }

    /// <summary>The dictation every version is made from.</summary>
    internal string Original { get; set; } = "";

    internal AnotherVersionStep Step { get; private set; }

    /// <summary>The request as transcribed, or null.</summary>
    internal string? Heard { get; private set; }

    /// <summary>The newest version, or null.</summary>
    internal string? Version { get; private set; }

    /// <summary>What went wrong or what was copied; null when there is nothing to say.</summary>
    internal string? Message { get; private set; }

    /// <summary>Raised on the UI thread after any property changed; never after <see cref="Close"/>.</summary>
    internal event Action? Changed;

    internal string PrimaryText => Step != AnotherVersionStep.Ready ? "Stop" : Version is not null ? "Copy" : _spoke ? "Speak again" : "Speak";
    /// <summary>The second button's text; empty hides it.</summary>
    internal string SecondaryText => Step == AnotherVersionStep.Ready && Version is not null ? "Speak again" : "";

    /// <summary>The main button: Speak, Stop or Copy, as <see cref="PrimaryText"/> says; ignored while the form works.</summary>
    internal Task PrimaryAsync()
    {
        if (Step == AnotherVersionStep.Recording) _stop?.TrySetResult();
        else if (Step == AnotherVersionStep.Ready) return Version is null ? SpeakAsync() : CopyAsync();
        return Task.CompletedTask;
    }

    /// <summary>One take, from the microphone to the new version; ignored while another runs.</summary>
    internal async Task SpeakAsync()
    {
        if (_closed || Step != AnotherVersionStep.Ready) return;
        if ((_isDictating() ? EnhancementTry.DictationRunningMessage : _refusal() ?? _target().Refusal) is { } refusal)
        {
            Show(AnotherVersionStep.Ready, refusal);
            return;
        }

        var take = _take = new CancellationTokenSource();
        var stop = _stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _stoppedByDictation = false;
        // Without a version, the request before this one has nothing left to explain (ENH-50b).
        if (Version is null) Heard = null;
        var shownRequest = Heard;
        string? wav = null, message = null;
        try
        {
            Show(AnotherVersionStep.Starting);
            await _recorder.StartAsync().WaitAsync(take.Token);
            // A dictation may have begun while the microphone started (ENH-50b).
            if (_isDictating()) StopForDictation();
            take.Token.ThrowIfCancellationRequested();

            _spoke = true;
            Show(AnotherVersionStep.Recording);
            try { await stop.Task.WaitAsync(_maxRequest, take.Token); }
            catch (TimeoutException) { }

            // A dictation or a hidden window can end the take in the same instant as Stop (ENH-50b).
            take.Token.ThrowIfCancellationRequested();
            Show(AnotherVersionStep.Transcribing);
            wav = await _recorder.StopAsync(take.Token);
            take.Token.ThrowIfCancellationRequested();
            var heard = await _transcribe(wav!, take.Token);
            // The words are out, so the audio does not wait for the rewrite (ENH-50b).
            SpokenRequestRecorder.Delete(wav!);
            take.Token.ThrowIfCancellationRequested();
            if (heard.Failed)
            {
                message = heard.Text;
                return;
            }

            // Read again: the model or Local only may have changed while the user spoke (ENH-50b).
            var target = _target();
            if (target.Refusal is not null)
            {
                message = target.Refusal;
                return;
            }
            Heard = heard.Text;
            Show(AnotherVersionStep.Rewriting);
            var result = await _rewriter.RunAsync(Original, AnotherVersionPrompt.For(heard.Text), target.Provider, target.Model);
            if (result is { Failed: false } made && !string.IsNullOrWhiteSpace(made.Text)) Version = made.Text;
            else
            {
                message = result is { Failed: true } failed ? failed.Text : FailedMessage;
                // The version still on offer belongs to the request before this one (ENH-50b).
                if (Version is not null) Heard = shownRequest;
            }
        }
        catch (Exception) when (take.IsCancellationRequested)
        {
            message = _stoppedByDictation ? EnhancementTry.StoppedByDictationMessage : null;
        }
        catch (AudioCaptureUnavailableException ex)
        {
            Logger.Warning("Spoken request not recorded: {Error}", ex.Message);
            message = ex.NoMicrophone ? MainViewModel.NoMicrophonePillMessage
                : ex.AccessDenied ? MicrophoneBlockedMessage : MicrophoneUnavailableMessage;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Another version failed");
            message = FailedMessage;
        }
        finally
        {
            Show(AnotherVersionStep.Ready, message);
            await _recorder.DiscardAsync();
            if (wav is not null) SpokenRequestRecorder.Delete(wav);
        }
    }

    /// <summary>Puts the newest version on the clipboard.</summary>
    internal async Task CopyAsync()
    {
        if (_closed || Step != AnotherVersionStep.Ready || Version is not { } version) return;
        var copied = false;
        try { copied = await _copy(version); }
        catch (Exception ex) { Logger.Error(ex, "Copying another version failed"); }
        if (Step == AnotherVersionStep.Ready) Show(AnotherVersionStep.Ready, copied ? CopiedMessage : CopyFailedMessage);
    }

    /// <summary>The window went out of sight: a request being recorded is thrown away, so the microphone never runs unseen.</summary>
    internal void HostHidden()
    {
        if (Step is AnotherVersionStep.Starting or AnotherVersionStep.Recording) StopTake();
    }

    /// <summary>The form closed: stops the microphone and the work, and drops a late reply. Safe to call twice.</summary>
    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _detach();
        StopTake();
        _rewriter.Close();
        // The container keeps every form until the app quits; it must not keep the dialog and the dictation too (ENH-50b).
        Changed = null;
        Original = "";
    }

    /// <summary>Quitting: the container runs this before it disposes the recorder, so a take in work lets go of its WAV first (ENH-50b).</summary>
    public void Dispose() => Close();

    /// <summary>The first reason a request cannot be recorded now, or null.</summary>
    internal static string? FirstRefusal(Func<string?> license, Func<bool> maintenance, Func<string?> speechModel) =>
        license() ?? (maintenance() ? MaintenanceMessage : null) ?? speechModel();

    /// <summary>The text provider and model on the AI Enhancement page, whichever enhancement is active and whether or not AI is on.</summary>
    internal static RewriteTarget TargetOf(EnhancementViewModel page, AIEnhancementService enhancement)
    {
        var (route, readiness, model) = page.TextModelCheck(AnotherVersionPrompt.For(""));
        var refusal = enhancement.IsBlockedByLocalOnly(route) ? DictationReadiness.LocalOnlyRewriteText
            : DictationReadiness.RewriteOf(readiness) switch
            {
                RewriteCheck.Ok when !string.IsNullOrWhiteSpace(model) => null,
                RewriteCheck.NeedsKey => DictationReadiness.RewriteKeyText,
                _ => DictationReadiness.RewriteText,
            };
        return new(refusal, enhancement.SelectedProvider, model ?? "");
    }

    // A dictation's own thread runs this, so it only signals (ENH-50b). The rewrite stops itself: see EnhancementTry.
    private void OnDictationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.RecordingState) && _isDictating()
            && Step is AnotherVersionStep.Starting or AnotherVersionStep.Recording or AnotherVersionStep.Transcribing)
            StopForDictation();
    }

    private void StopForDictation()
    {
        _stoppedByDictation = true;
        StopTake();
    }

    private void StopTake()
    {
        _ = _take?.CancelAsync();
        _ = _recorder.DiscardAsync();
    }

    private void Show(AnotherVersionStep step, string? message = null)
    {
        Message = message;
        Step = step;
        if (!_closed) Changed?.Invoke();
    }
}

/// <summary>ENH-50b: the tray's "Another version of the last dictation" form.</summary>
internal sealed class AnotherVersionDialog : ContentDialog
{
    private const double TextMaxHeight = 140;

    private readonly AnotherVersion _state;
    private readonly TextBlock _heard = Selectable();
    private readonly TextBlock _version = Selectable();
    private readonly StackPanel _heardArea;
    private readonly StackPanel _versionArea;
    private readonly TextBlock _status = AppDialog.Body("");
    private AnotherVersionStep _shownStep;

    internal AnotherVersionDialog(AnotherVersion state)
    {
        _state = state;
        Title = "Another version";
        CloseButtonText = AppDialog.CloseText;
        DefaultButton = ContentDialogButton.Primary;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_version, AutomationLiveSetting.Polite);

        var original = Selectable();
        original.Text = state.Original;
        _heardArea = Area("Your request", _heard);
        _versionArea = Area("New version", _version);
        AppDialog.ApplyStandard(this, new StackPanel
        {
            Spacing = AppDialog.GroupSpacing,
            Children =
            {
                Area("Last dictation", original), _heardArea, _versionArea, _status,
                AppDialog.Note("The new version is not saved in History."),
            },
        });

        // Neither button closes the form.
        PrimaryButtonClick += (sender, args) => { args.Cancel = true; _ = state.PrimaryAsync(); };
        SecondaryButtonClick += (sender, args) => { args.Cancel = true; _ = state.SpeakAsync(); };
        Closing += (_, _) => state.Close();
        // Hiding to the tray raises no event here, so the form looks, as Home's Store rating line does (ENH-50b).
        var onScreen = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        onScreen.Tick += (_, _) => { if (App.MainWindowInstance?.IsOnScreen() == false) state.HostHidden(); };
        Opened += (_, _) => onScreen.Start();
        Closed += (_, _) => onScreen.Stop();
        state.Changed += Refresh;
        Refresh();
    }

    private static TextBlock Selectable()
    {
        var block = AppDialog.Body("");
        block.IsTextSelectionEnabled = true;
        return block;
    }

    private static StackPanel Area(string label, TextBlock text)
    {
        var scroller = AppTheme.CreateDialogScroller(text);
        scroller.MaxHeight = TextMaxHeight;
        return new StackPanel { Children = { AppDialog.Label(label), scroller } };
    }

    private void Refresh()
    {
        PrimaryButtonText = _state.PrimaryText;
        SecondaryButtonText = _state.SecondaryText;

        _heard.Text = _state.Heard ?? "";
        _heardArea.Visibility = _state.Heard is null ? Visibility.Collapsed : Visibility.Visible;
        _version.Text = _state.Version ?? "";
        // A version from the request before would read as this request's while the new one is made.
        _versionArea.Visibility = _state.Version is null || _state.Step == AnotherVersionStep.Rewriting
            ? Visibility.Collapsed : Visibility.Visible;

        var busy = _state.Step switch
        {
            AnotherVersionStep.Starting => "Starting the microphone...",
            AnotherVersionStep.Recording => "Recording, up to 60 seconds...",
            AnotherVersionStep.Transcribing => "Transcribing...",
            AnotherVersionStep.Rewriting => "Enhancing...",
            _ => null,
        };
        var status = busy ?? _state.Message ?? (_state.Version is null ? "Say how to change it, for example “make it shorter”." : "");
        var problem = busy is null && _state.Message is not null and not AnotherVersion.CopiedMessage;
        _status.Foreground = AppTheme.Brush(problem ? AppTheme.WarningText : AppTheme.TextSecondary);
        _status.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (status != _status.Text)
        {
            _status.Text = status;
            if (status.Length > 0) AppDialog.AnnounceLiveRegion(_status);
        }

        if (_shownStep == _state.Step) return;
        var finished = _state is { Step: AnotherVersionStep.Ready, Message: null, Version: not null };
        _shownStep = _state.Step;
        if (finished) AppDialog.AnnounceLiveRegion(_version);
        // A pressed Speak again goes away and would hand focus to Close, where the next Enter drops the request (ENH-50b).
        if (_shownStep == AnotherVersionStep.Starting)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                (AppTheme.FindDescendantByName(this, AppDialog.ActionPartName) as Control)?.Focus(FocusState.Programmatic));
    }
}
