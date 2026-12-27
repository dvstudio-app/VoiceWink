using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;
using VoiceWink.Services.Audio;

namespace VoiceWink.Controls;

/// <summary>The microphone test, hosted by the setup wizard (in a card, own buttons) and the dialog (flat, the dialog's buttons) — AUD-50, UI-37.</summary>
internal sealed class MicrophoneCheckPanel : StackPanel
{
    private readonly MicrophoneCheckRecorder _recorder;
    private readonly bool _inDialog;
    private readonly Border _host;
    private string? _microphoneName;
    private TextBlock? _listening;
    private ProgressBar? _progress;
    private Action? _action;
    private Button? _button;
    private FocusState _replacedFocus;
    private int _lastTenths = -1;
    private bool _recording;
    private bool _closed;

    /// <summary>Raised on the UI thread when a test starts or ends.</summary>
    internal event Action<bool>? RecordingChanged;

    /// <summary>Raised on the UI thread when a result is on screen.</summary>
    internal event Action? ResultShown;

    /// <summary>Dialog host: raised on the UI thread when the main action's label or weight changes.</summary>
    internal event Action? ActionChanged;

    /// <summary>Dialog host: the label of the action the dialog's main button runs.</summary>
    internal string ActionText { get; private set; } = MicrophoneCheckText.Start;

    /// <summary>Dialog host: true when the action is the dialog's default button, false when Close is.</summary>
    internal bool ActionIsMain { get; private set; } = true;

    internal MicrophoneCheckPanel(MicrophoneCheckRecorder recorder, bool inDialog = false)
    {
        _recorder = recorder;
        _inDialog = inDialog;
        Spacing = 8;
        // UI-37: the dialog is already a surface, so the dialog host draws no card.
        _host = inDialog ? new Border() : AppTheme.CreateCard(new StackPanel());
        Children.Add(_host);
        _recorder.SpeechSecondsChanged += OnSpeechSeconds;
        _recorder.Completed += OnCompleted;
        ShowIdle();
        _ = LoadMicrophoneNameAsync();
    }

    /// <summary>Dialog host: runs the action the dialog's main button shows.</summary>
    internal void InvokeAction()
    {
        if (!_closed) _action?.Invoke();
    }

    /// <summary>Drops a running test and detaches from the recorder; the host calls it when it goes away.</summary>
    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _action = null;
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
            if (!_recording && _listening == null && _host.Tag as string == "idle") ShowIdle();
        });
    }

    private void ShowIdle()
    {
        var content = NewContent("idle");
        AddPassage(content);
        content.Children.Add(AppDialog.Note(MicrophoneCheckText.PrivacyNote));
        SetAction(content, MicrophoneCheckText.Start, main: true, StartTest);
    }

    private void StartTest()
    {
        if (_closed) return;
        var content = NewContent("recording");
        AddPassage(content);
        _progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = MicrophoneCheckVerdict.RequiredSpeechSeconds,
            Value = 0,
            Margin = new Thickness(0, 4, 0, 0),
        };
        AutomationProperties.SetName(_progress, "Speech heard");
        _listening = AppDialog.Note(MicrophoneCheckText.Listening(0));
        _listening.HorizontalAlignment = _inDialog ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        content.Children.Add(_progress);
        content.Children.Add(_listening);
        // The setup card keeps Stop as a plain button; in the dialog it is the only action, so the main one.
        SetAction(content, MicrophoneCheckText.Stop, main: _inDialog, () => _recorder.Stop());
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
        if (!string.IsNullOrWhiteSpace(outcome.DeviceName)) _microphoneName = outcome.DeviceName;
        var content = NewContent("result");
        if (_microphoneName != null) content.Children.Add(MicrophoneRow(_microphoneName));

        var (notice, heading) = ResultNotice(kind, MicrophoneCheckText.Heading(outcome.Result), MicrophoneCheckText.Body(kind));
        content.Children.Add(notice);

        if (kind == MicrophoneCheckKind.SpeechCut)
        {
            var steps = MicrophoneCheckAdvice.StepsFor(outcome.Identity);
            var vendor = steps.Contains(MicrophoneCheckStep.LenovoVantage);
            var list = new StackPanel { Spacing = 8 };
            for (var i = 0; i < steps.Count; i++)
                list.Children.Add(StepRow(i + 1, MicrophoneCheckText.Step(steps[i], vendor)));
            content.Children.Add(list);
        }

        var links = new FlowPanel { HorizontalSpacing = 16, VerticalSpacing = 2 };
        if (kind == MicrophoneCheckKind.CaptureFailed && outcome.AccessDenied)
            links.Children.Add(SettingsLink(MicrophoneCheckText.OpenPrivacySettings, MicrophoneCheckText.PrivacySettingsUri));
        else if (kind == MicrophoneCheckKind.CaptureFailed)
            links.Children.Add(SettingsLink(MicrophoneCheckText.OpenSoundSettings, MicrophoneCheckText.SoundSettingsUri));
        else if (kind is MicrophoneCheckKind.NoSound or MicrophoneCheckKind.SpeechCut or MicrophoneCheckKind.Quiet)
            // AUD-55: a microphone that delivered audio gets its own Settings page; CaptureFailed keeps the overview.
            links.Children.Add(SettingsLink(MicrophoneCheckText.SoundSettingsLinkFor(outcome.EndpointId),
                MicrophoneCheckText.SoundSettingsUriFor(outcome.EndpointId)));
        if (kind == MicrophoneCheckKind.SpeechCut)
            links.Children.Add(SettingsLink(MicrophoneCheckText.HelpPage, VoiceWinkUrls.MicrophoneHelp, VoiceWinkUrls.MicrophoneHelp));
        if (links.Children.Count > 0) content.Children.Add(links);

        // A pass or a quiet microphone leaves nothing to do, so Test again is not the main action there.
        SetAction(content, MicrophoneCheckText.TestAgain,
            main: kind is not (MicrophoneCheckKind.NoCutsFound or MicrophoneCheckKind.Quiet), StartTest);

        SetRecording(false);
        ResultShown?.Invoke();
        // LiveSetting alone announces nothing in WinUI 3; the peer has to raise the change.
        (FrameworkElementAutomationPeer.FromElement(heading) ?? FrameworkElementAutomationPeer.CreatePeerForElement(heading))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // UI-37: the result as a notice box — amber for a problem, green for a pass, blue otherwise.
    private static (Border Notice, TextBlock Heading) ResultNotice(MicrophoneCheckKind kind, string headingText, string? bodyText)
    {
        var warning = MicrophoneCheckText.IsWarning(kind);
        var pass = kind == MicrophoneCheckKind.NoCutsFound;
        var accent = warning ? AppTheme.AccentAmber : pass ? AppTheme.AccentGreen : AppTheme.AccentBlue;
        var text = warning ? AppTheme.WarningText : pass ? AppTheme.AccentGreenText : AppTheme.TextPrimary;
        var iconColour = warning ? AppTheme.WarningText : pass ? AppTheme.AccentGreenText : AppTheme.AccentBlueText;

        var heading = new TextBlock
        {
            Text = headingText,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(text),
        };
        AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Polite);
        var words = new StackPanel { Spacing = 2, Children = { heading } };
        if (bodyText != null) words.Children.Add(AppDialog.Body(bodyText));

        var icon = new FontIcon
        {
            Glyph = warning ? "\uE7BA" : pass ? "\uE930" : "\uE946",
            FontSize = 16,
            Foreground = AppTheme.Brush(iconColour),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 0, 0),
        };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        grid.Children.Add(icon);
        grid.Children.Add(words);
        return (AppTheme.CreateNoticeBox(accent, grid, new Thickness(12, 10, 12, 10)), heading);
    }

    // A numbered step: the number in a small grey circle, the text wrapping beside it.
    private static Grid StepRow(int number, string text)
    {
        var subtle = AppTheme.SubtleText;
        var badge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = AppTheme.Brush(ColorHelper.FromArgb(56, subtle.R, subtle.G, subtle.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = number.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = AppTheme.Brush(AppTheme.TextPrimary),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var words = AppDialog.Body(text);
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        row.Children.Add(badge);
        row.Children.Add(words);
        AutomationProperties.SetName(row, $"Step {number}: {text}");
        return row;
    }

    private StackPanel NewContent(string state)
    {
        _progress = null;
        _listening = null;
        // A button replaced before it loaded passes on the focus it was waiting for.
        if (_button is not { IsLoaded: false })
            _replacedFocus = _button?.FocusState ?? FocusState.Unfocused;
        var content = new StackPanel { Spacing = _inDialog ? AppDialog.GroupSpacing : 8 };
        _host.Child = content;
        _host.Tag = state;
        return content;
    }

    private void AddPassage(StackPanel content)
    {
        // The setup step shows this sentence in its own header; the dialog has none.
        if (_inDialog) content.Children.Add(AppDialog.Body(MicrophoneCheckText.Subtitle));
        if (_microphoneName != null) content.Children.Add(MicrophoneRow(_microphoneName));
        var subtle = AppTheme.SubtleText;
        content.Children.Add(new Border
        {
            Background = AppTheme.Brush(ColorHelper.FromArgb(20, subtle.R, subtle.G, subtle.B)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            Child = new TextBlock
            {
                Text = MicrophoneCheckText.Passage,
                FontSize = 15,
                LineHeight = 24,
                TextWrapping = TextWrapping.Wrap,
                Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            },
        });
    }

    private static Grid MicrophoneRow(string name)
    {
        var colour = AppTheme.Brush(AppTheme.SubtleText);
        // A Grid, not a horizontal StackPanel: a long device name must wrap, and a StackPanel gives it infinite width.
        var label = new TextBlock { Text = name, FontSize = AppDialog.NoteFontSize, Foreground = colour, TextWrapping = TextWrapping.Wrap };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(label, 1);
        row.Children.Add(new FontIcon { Glyph = "\uE720", FontSize = 13, Foreground = colour, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) });
        row.Children.Add(label);
        AutomationProperties.SetName(row, MicrophoneCheckText.MicrophoneLine(name));
        return row;
    }

    // The dialog shows the action on its own button row; the setup card shows it as a centred button.
    private void SetAction(StackPanel content, string text, bool main, Action action)
    {
        _action = action;
        if (_inDialog)
        {
            ActionText = text;
            ActionIsMain = main;
            ActionChanged?.Invoke();
            return;
        }
        var button = main
            ? AppTheme.CreateAccentButton(text, (_, _) => action())
            : AppTheme.CreateSecondaryButton(text, (_, _) => action());
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Margin = new Thickness(0, 8, 0, 0);
        // ONB-24: the button this one replaces had the focus, which would otherwise go to Back or a download's Cancel.
        if (_replacedFocus != FocusState.Unfocused)
        {
            var focus = _replacedFocus;
            button.Loaded += (_, _) => button.Focus(focus);
        }
        _button = button;
        content.Children.Add(button);
    }

    private void SetRecording(bool recording)
    {
        if (_recording == recording) return;
        _recording = recording;
        RecordingChanged?.Invoke(recording);
    }

    private static TextBlock SettingsLink(string text, string uri, string? tooltip = null) =>
        AppTheme.CreateActionLink(text, () => _ = ShellLink.TryOpenAsync(uri), tooltip);
}
