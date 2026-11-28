using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;
using VoiceWink.Services.Audio;

namespace VoiceWink.Controls;

/// <summary>The microphone test's card, hosted by the setup wizard and the Settings dialog (AUD-50).</summary>
internal sealed class MicrophoneCheckPanel : StackPanel
{
    private readonly MicrophoneCheckRecorder _recorder;
    private readonly Border _card;
    private string? _microphoneName;
    private TextBlock? _listening;
    private ProgressBar? _progress;
    private int _lastTenths = -1;
    private bool _recording;
    private bool _closed;

    /// <summary>Raised on the UI thread when a test starts or ends.</summary>
    internal event Action<bool>? RecordingChanged;

    /// <summary>Raised on the UI thread when a result is on screen.</summary>
    internal event Action? ResultShown;

    internal MicrophoneCheckPanel(MicrophoneCheckRecorder recorder)
    {
        _recorder = recorder;
        Spacing = 8;
        _card = AppTheme.CreateCard(new StackPanel());
        Children.Add(_card);
        _recorder.SpeechSecondsChanged += OnSpeechSeconds;
        _recorder.Completed += OnCompleted;
        ShowIdle();
        _ = LoadMicrophoneNameAsync();
    }

    /// <summary>Drops a running test and detaches from the recorder; the host calls it when it goes away.</summary>
    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _recorder.SpeechSecondsChanged -= OnSpeechSeconds;
        _recorder.Completed -= OnCompleted;
        _recorder.Cancel();
        SetRecording(false);
    }

    private async Task LoadMicrophoneNameAsync()
    {
        var name = await _recorder.DescribeMicrophoneAsync();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            _microphoneName = name;
            if (!_recording && _listening == null && _card.Tag as string == "idle") ShowIdle();
        });
    }

    private void ShowIdle()
    {
        var content = NewContent("idle", warning: false);
        AddPassage(content);
        content.Children.Add(Small(MicrophoneCheckText.PrivacyNote));
        var start = AppTheme.CreateAccentButton(MicrophoneCheckText.Start, (_, _) => StartTest());
        content.Children.Add(Centered(start));
    }

    private void StartTest()
    {
        if (_closed) return;
        var content = NewContent("recording", warning: false);
        AddPassage(content);
        _progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = MicrophoneCheckVerdict.RequiredSpeechSeconds,
            Value = 0,
            Margin = new Thickness(0, 8, 0, 0),
        };
        AutomationProperties.SetName(_progress, "Speech heard");
        _listening = Small(MicrophoneCheckText.Listening(0));
        _listening.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(_progress);
        content.Children.Add(_listening);
        content.Children.Add(Centered(AppTheme.CreateSecondaryButton(MicrophoneCheckText.Stop, (_, _) => _recorder.Stop())));
        _lastTenths = -1;
        SetRecording(true);
        _ = _recorder.StartAsync();
    }

    // Capture thread: only a changed tenth of a second reaches the dispatcher.
    private void OnSpeechSeconds(double seconds)
    {
        var tenths = (int)(seconds * 10);
        if (Interlocked.Exchange(ref _lastTenths, tenths) == tenths) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || _progress == null || _listening == null) return;
            _progress.Value = Math.Min(seconds, MicrophoneCheckVerdict.RequiredSpeechSeconds);
            _listening.Text = MicrophoneCheckText.Listening(seconds);
        });
    }

    private void OnCompleted(MicrophoneCheckOutcome outcome) =>
        DispatcherQueue.TryEnqueue(() => { if (!_closed) ShowResult(outcome); });

    private void ShowResult(MicrophoneCheckOutcome outcome)
    {
        var kind = outcome.Result.Kind;
        var warning = MicrophoneCheckText.IsWarning(kind);
        if (!string.IsNullOrWhiteSpace(outcome.DeviceName)) _microphoneName = outcome.DeviceName;
        var content = NewContent("result", warning);

        var heading = new TextBlock
        {
            Text = (kind == MicrophoneCheckKind.NoCutsFound ? "✓ " : "") + MicrophoneCheckText.Heading(outcome.Result),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(warning ? AppTheme.WarningText
                : kind == MicrophoneCheckKind.NoCutsFound ? AppTheme.AccentGreenText : AppTheme.TextPrimary),
        };
        AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Polite);
        content.Children.Add(heading);

        if (MicrophoneCheckText.Body(kind) is { } body) content.Children.Add(Small(body));

        if (kind == MicrophoneCheckKind.SpeechCut)
        {
            var steps = MicrophoneCheckAdvice.StepsFor(outcome.Identity);
            var vendor = steps.Contains(MicrophoneCheckStep.LenovoVantage);
            foreach (var step in steps)
                content.Children.Add(Small("• " + MicrophoneCheckText.Step(step, vendor), primary: true));
        }

        if (kind == MicrophoneCheckKind.CaptureFailed && outcome.AccessDenied)
            content.Children.Add(SettingsLink(MicrophoneCheckText.OpenPrivacySettings, MicrophoneCheckText.PrivacySettingsUri));
        else if (kind is MicrophoneCheckKind.CaptureFailed or MicrophoneCheckKind.NoSound
                 or MicrophoneCheckKind.SpeechCut or MicrophoneCheckKind.Quiet)
            content.Children.Add(SettingsLink(MicrophoneCheckText.OpenSoundSettings, MicrophoneCheckText.SoundSettingsUri));

        if (kind == MicrophoneCheckKind.SpeechCut)
            content.Children.Add(SettingsLink(MicrophoneCheckText.HelpPage, VoiceWinkUrls.MicrophoneHelp, VoiceWinkUrls.MicrophoneHelp));

        var again = kind is MicrophoneCheckKind.NoCutsFound or MicrophoneCheckKind.Quiet
            ? AppTheme.CreateSecondaryButton(MicrophoneCheckText.TestAgain, (_, _) => StartTest())
            : AppTheme.CreateAccentButton(MicrophoneCheckText.TestAgain, (_, _) => StartTest());
        content.Children.Add(Centered(again));

        SetRecording(false);
        ResultShown?.Invoke();
        // LiveSetting alone announces nothing in WinUI 3; the peer has to raise the change.
        (FrameworkElementAutomationPeer.FromElement(heading) ?? FrameworkElementAutomationPeer.CreatePeerForElement(heading))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private StackPanel NewContent(string state, bool warning)
    {
        _progress = null;
        _listening = null;
        var content = new StackPanel { Spacing = 8 };
        _card.Child = content;
        _card.Tag = state;
        _card.BorderBrush = AppTheme.Brush(warning ? AppTheme.AccentAmber : AppTheme.CardBorderColor);
        _card.BorderThickness = new Thickness(1);
        return content;
    }

    private void AddPassage(StackPanel content)
    {
        if (_microphoneName != null) content.Children.Add(Small(MicrophoneCheckText.MicrophoneLine(_microphoneName)));
        content.Children.Add(new TextBlock
        {
            Text = MicrophoneCheckText.Passage,
            FontSize = 15,
            LineHeight = 24,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
        });
    }

    private void SetRecording(bool recording)
    {
        if (_recording == recording) return;
        _recording = recording;
        RecordingChanged?.Invoke(recording);
    }

    private static TextBlock Small(string text, bool primary = false) => new()
    {
        Text = text,
        FontSize = primary ? 13 : 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = AppTheme.Brush(primary ? AppTheme.TextPrimary : AppTheme.SubtleText),
    };

    private static FrameworkElement Centered(Button button)
    {
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Margin = new Thickness(0, 8, 0, 0);
        return button;
    }

    private static TextBlock SettingsLink(string text, string uri, string? tooltip = null) =>
        AppTheme.CreateActionLink(text, () => ShellLink.TryOpen(uri), tooltip);
}
