using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.Licensing;
using VoiceWink.ViewModels;
using VoiceWink.Views.Dialogs;

namespace VoiceWink.Views.Pages;

/// <summary>
/// Home page, as it was before 2026-10-14 (title, mic, last transcription) with three additions the
/// owner chose that day after two other redesigns were rejected: the time saved as a small pill
/// under the title (opens Metrics), the status line directly under the mic, and under that
/// "Press [hotkey] in any app to dictate" with the hotkey in bold — a tester skipped setup and never
/// learned the hotkey. The last transcription's card carries a copy button. Also, when
/// they apply: the free trial's countdown or "has ended" line (LNC-11) and, once, the Microsoft
/// Store rating line (LNC-14, <see cref="StoreRatingPrompt"/>).
/// </summary>
public sealed class HomePage : Page
{
    private static ILogger Logger => Log.ForContext<HomePage>();

    private readonly MainViewModel _viewModel;
    private readonly LicenseService _license;
    private readonly TextBlock _statusBlock;
    // UI-53: what dictation still needs replaces the idle status, with one link that fixes or tests it.
    private readonly Services.DictationReadinessService _readiness;
    private readonly TextBlock _fixLink;
    private ReadinessFix _fix;
    private bool _readinessAttached;
    private readonly Services.System.AppRestartService _restart;
    private readonly TextBlock _transcriptionBlock;
    private readonly Button _copyButton;
    private readonly Button _correctButton;
    private string? _selectedText;
    // ENH-55: what the card shows, which is not always the last transcription.
    private string _cardText = "";
    private readonly TextBlock _changesLine;
    private readonly TextBlock _originalLink;
    private readonly TextBlock _withoutAiLink;
    private readonly StackPanel _changes;
    private readonly PropertyChangedEventHandler _vmPropertyChanged;
    private bool _vmAttached;
    // REL-68: the three facts about the last take, and what can be done while it is unresolved.
    private readonly TextBlock _takeFacts;
    private readonly StackPanel _takeActions;

    /// <summary>What the last-transcription card says before anything is dictated. It names no way
    /// to record: the hotkey line under the mic is that.</summary>
    internal const string NoTranscriptionText = "No transcriptions yet.";
    private const string ShowFinalText = "Show final text";

    /// <summary>The hotkey line: "Press", the hotkey in bold, "in any app to dictate" (owner's
    /// wording); the detail is its tooltip.</summary>
    internal const string HotkeyLead = "Press";
    internal const string HotkeyTail = "in any app to dictate";
    internal const string HotkeyLineTooltip = "Text appears at your cursor. Hold to talk, or tap to start and stop. To cancel a recording, press Esc twice, or once while holding. Click the hotkey to change it.";

    // LNC-11: the free-trial line under the title. Resolved by HomeTrialLine from three reads of
    // the licence state (no licensing write; the trial window's last-seen advances as on every
    // status read, exactly as the License page's tick does), on Loaded and then on a slow tick — every trial boundary
    // is computed at read time (licensing.md), so nothing raises an event when a day rolls over or
    // the window ends under an open Home page. 30 s keeps the minutes honest once the countdown is
    // below a day (the License page ticks at 5 s because it also re-projects command outcomes).
    private readonly StackPanel _trialPanel;

    // The model downloads running in the background (Express setup starts them after its last
    // screen), with Cancel, so the first page the user lands on says the app is not fully ready yet.
    private readonly DownloadsCard _downloadsCard;
    private readonly TextBlock _trialText;
    private readonly TextBlock _trialLink;
    private DispatcherTimer? _trialTimer;
    private static readonly TimeSpan TrialRefreshInterval = TimeSpan.FromSeconds(30);

    // LNC-14 (a): "Rate VoiceWink in the Microsoft Store", once, for a Store install after about a week
    // of use. The prompt is the WINDOW's (one per process), handed to every Home page it builds, so the
    // line survives a page switch within the session that saw it. The timer asks the
    // prompt, while the line is displayed and has not yet counted, whether the window has now been on
    // screen with it long enough to count as seen (StoreRatingPrompt explains why Loaded is too early).
    private readonly StoreRatingPrompt _storeRating;
    private readonly TextBlock _storeRatingLink;
    private DispatcherTimer? _storeRatingSeenTimer;
    // Every second while the line is on screen (the 3-second rule needs it); every 15 while the window is
    // hidden — the default tray session can last for days, and only the restore needs catching.
    private static readonly TimeSpan StoreRatingOnScreenPoll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StoreRatingHiddenPoll = TimeSpan.FromSeconds(15);

    // The time saved (owner, 2026-10-14: a constant reminder of the app's value): a pill under the
    // title in the app's badge style — clock, the figure, "saved with VoiceWink (estimate)", a chevron — that
    // opens Metrics. The Metrics page's number (TimeSavedEstimate), shown from the very start
    // (minutes, then hours), re-read on every arrival and whenever a dictation updates the totals.
    private readonly Services.Data.LifetimeMetricsService _metrics;
    private readonly Button _timeSavedPill;
    private readonly Run _timeSavedValue;
    private readonly Run _timeSavedLabel;
    private bool _metricsAttached;
    private long _timeSavedRefreshVersion;

    // AUD-51: the amber line under the pill once the microphone's recent dictations show cut-outs.
    private readonly Services.Audio.SpeechCutTracker _speechCuts;
    private readonly Func<Services.Audio.MicrophoneCheckRecorder> _microphoneCheck;
    private readonly Border _speechCutNotice;
    private readonly TextBlock _speechCutText;
    private bool _speechCutsAttached;

    // REL-67/REL-76: shown on the start after VoiceWink crashed or hung, until dismissed.
    private readonly Helpers.UnexpectedExitMarker _unexpectedExit;
    private readonly Func<string, Task<bool>> _copy;
    private readonly Border _unexpectedExitNotice;
    private const string UnexpectedExitText = "VoiceWink stopped working last time.";
    private const string UnexpectedExitAction = "Report a problem";
    private const string UnexpectedExitDismiss = "Dismiss";
    private const string UnexpectedExitReportSubject = "VoiceWink stopped working";

    // ENH-49: one line about AI enhancement for a user who dictates without it.
    private readonly AiRewritingHint _aiHint;
    private readonly Border _aiHintNotice;
    private readonly TextBlock _aiHintText;

    // APM-5: the one-time offer of App Mode's ready-made rules, and the rules its line names now.
    private readonly Services.AppMode.AppRulesOffer _appRules;
    private readonly Border _appRulesNotice;
    private readonly TextBlock _appRulesText;
    private string[] _offeredRules = [];

    // UI-55: speech model, language, microphone and AI, each a chip that opens its picker.
    private static readonly string[] ChipGlyphs = ["\uE8F1", "\uE774", "\uE720", "\uE945"];
    private readonly Func<NextDictationChip[]> _readNextDictation;
    private readonly Controls.FlowPanel _chipRow;
    private readonly List<(Button Button, TextBlock Text)> _chips = [];
    private NextDictationChip[] _nextDictation = [];

    // Spacing, top to bottom, as the owner tuned it on a local build (2026-10-14): more air above the
    // mic and between the status and the hotkey line, less between the hotkey line and the last
    // transcription (the section header adds its own 24 above itself).
    private const double TitleGapBelow = 8;
    private const double LineGapBelow = 16;      // under the pill, the trial line and the Store line
    private const double MicGapAbove = 28;
    private const double MicGapBelow = 12;
    private const double StatusGapBelow = 22;
    private const double HotkeyGapBelow = 14;
    private const double ChipsGapBelow = 24;

    /// <param name="recordingHotkey">The recording hotkey's canonical binding ("RightControl",
    /// "Ctrl+Space"), read by the window when it builds the page — Home is rebuilt on every
    /// navigation, so a change made in Settings shows on return.</param>
    internal HomePage(StoreRatingPrompt storeRating, Services.Data.LifetimeMetricsService metrics,
        Services.System.ClipboardService clipboard, string recordingHotkey,
        Services.Audio.SpeechCutTracker speechCuts, Func<Services.Audio.MicrophoneCheckRecorder> microphoneCheck,
        Services.DictationReadinessService readiness, Services.System.AppRestartService restart,
        Helpers.UnexpectedExitMarker unexpectedExit, Func<NextDictationChip[]> readNextDictation,
        DictionaryViewModel dictionary, AiRewritingHint aiHint, Services.AppMode.AppRulesOffer appRules)
    {
        _readNextDictation = readNextDictation;
        _aiHint = aiHint;
        _appRules = appRules;
        _unexpectedExit = unexpectedExit;
        _copy = clipboard.SetClipboardAsync;
        _readiness = readiness;
        _restart = restart;
        _storeRating = storeRating;
        _metrics = metrics;
        _speechCuts = speechCuts;
        _microphoneCheck = microphoneCheck;
        RequestedTheme = AppTheme.ElementTheme;
        Background = AppTheme.Brush(AppTheme.ContentBg);
        _viewModel = App.Services.GetRequiredService<MainViewModel>();
        _license = App.Services.GetRequiredService<LicenseService>();
        this.Unloaded += OnUnloaded;

        // ── Title ────────────────────────────────────────────────────
        var title = new TextBlock
        {
            Text = "VoiceWink",
            FontSize = 36,
            FontWeight = FontWeights.Bold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, TitleGapBelow)
        }.AsHeading(1);

        // ── Time saved pill ──────────────────────────────────────────
        // A Button rather than a tapped Border, so it takes keyboard focus and Enter; its look is set
        // through the Button's own resource keys (the sidebar's pattern), the focus visual kept.
        // The badge style is the app's own (the "Active" marker: a tinted ground, small text).
        // The tint is the accent; the text and icons are its readable shade, which clears 4.5:1 on
        // the tint up to ThemeSwatches.TintAlphaMax — the pressed state's alpha.
        var accent = AppTheme.AccentBlue;
        var accentText = AppTheme.Brush(AppTheme.AccentBlueText);
        _timeSavedValue = new Run
        {
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
        };
        var timeSavedText = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        timeSavedText.Inlines.Add(_timeSavedValue);
        _timeSavedLabel = new Run { Foreground = accentText };
        timeSavedText.Inlines.Add(_timeSavedLabel);
        _timeSavedPill = new Button
        {
            Content = BuildPillRow("\uE823", timeSavedText, accentText),   // Clock - the glyph of the Metrics page's "Time Saved" card
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(10, 5, 12, 5),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0),
            Background = AppTheme.Brush(ColorHelper.FromArgb(36, accent.R, accent.G, accent.B)),
            Margin = new Thickness(0, 0, 0, LineGapBelow),
            Visibility = Visibility.Collapsed,
        };
        _timeSavedPill.Resources["ButtonBackgroundPointerOver"] = AppTheme.Brush(ColorHelper.FromArgb(44, accent.R, accent.G, accent.B));
        _timeSavedPill.Resources["ButtonBackgroundPressed"] = AppTheme.Brush(ColorHelper.FromArgb(ThemeSwatches.TintAlphaMax, accent.R, accent.G, accent.B));
        foreach (var key in new[] { "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" })
            _timeSavedPill.Resources[key] = AppTheme.TransparentBrush;
        _timeSavedPill.Click += (_, _) => App.MainWindowInstance?.NavigateToPage("metrics");

        // ── Unexpected-exit notice (REL-67) ──────────────────────────
        _unexpectedExitNotice = BuildNotice(out var unexpectedExitText, UnexpectedExitAction,
            () => _ = OpenUnexpectedExitReportAsync(), UnexpectedExitDismiss, DismissUnexpectedExitNotice);
        unexpectedExitText.Text = UnexpectedExitText;
        AutomationProperties.SetName(_unexpectedExitNotice, UnexpectedExitText);

        // ── Speech cut-out notice (AUD-51) ───────────────────────────
        _speechCutNotice = BuildNotice(out _speechCutText, MicrophoneCheckText.CutNoticeAction,
            () => _ = OpenMicrophoneCheckAsync(), MicrophoneCheckText.CutNoticeHide, () => _speechCuts.Dismiss());

        // ── AI enhancement line (ENH-49) ─────────────────────────────
        _aiHintNotice = BuildNotice(out _aiHintText, AiRewritingHint.ExampleLink,
            () => _ = OpenAiExampleAsync(), AiRewritingHint.HideLabel, HideAiHint, isTip: true);

        // ── App Mode offer (APM-5) ───────────────────────────────────
        _appRulesNotice = BuildNotice(out _appRulesText, Services.AppMode.AppRulesOffer.ActionLabel,
            TurnOnAppRules, AiRewritingHint.HideLabel, HideAppRules, isTip: true,
            actionName: Services.AppMode.AppRulesOffer.ActionName);
        _appRulesNotice.Margin = new Thickness(0, LineGapBelow, 0, LineGapBelow);

        // ── Free-trial line (LNC-11) ─────────────────────────────────
        // Countdown / ended line + a link to the License page, whose Buy-primary panel carries
        // the transaction. Collapsed unless the trial is running or has ended with no key.
        _trialText = new TextBlock
        {
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _trialLink = AppTheme.CreateActionLink(HomeTrialLine.CountdownLinkText,
            () => App.MainWindowInstance?.NavigateToPage("license"),
            "Open the License page", accessibleName: "Open the License page");
        _trialLink.HorizontalAlignment = HorizontalAlignment.Center;
        _trialLink.TextAlignment = TextAlignment.Center;
        _trialPanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, LineGapBelow),
            Visibility = Visibility.Collapsed,
            Children = { _trialText, _trialLink }
        };

        // ── Background downloads ─────────────────────────────────────
        _downloadsCard = new DownloadsCard("Downloads");
        _downloadsCard.Element.Margin = new Thickness(0, 0, 0, LineGapBelow);

        // ── Store rating line (LNC-14 a) ─────────────────────────────
        // One plain link, no question in front of it and no reward; collapsed unless the prompt says
        // it is due. Opens the listing in the Store app, or its web page where the Store cannot start.
        _storeRatingLink = AppTheme.CreateActionLink(FeedbackLinks.StoreRatingText, OnStoreRatingClicked, "Microsoft Store");
        _storeRatingLink.HorizontalAlignment = HorizontalAlignment.Center;
        _storeRatingLink.TextAlignment = TextAlignment.Center;
        _storeRatingLink.Margin = new Thickness(0, 0, 0, LineGapBelow);
        _storeRatingLink.Visibility = Visibility.Collapsed;

        // ── Record button glow (larger semi-transparent circle behind) ──
        var glowCircle = new Border
        {
            Width = 88,
            Height = 88,
            CornerRadius = new CornerRadius(44),
            Background = AppTheme.Brush(ColorHelper.FromArgb(40, 0, 122, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        // ── Record button (blue circle with microphone icon) ─────────
        var micIcon = new FontIcon
        {
            Glyph = "",
            FontSize = 26,
            // White in both themes (TextPrimary is black in Light, which read as black on blue).
            Foreground = AppTheme.Brush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        // A Button, so Tab and Space reach it (A11Y-8).
        var recordButton = AppTheme.CreatePlainButton(micIcon, new Thickness(0), 32,
            async (_, _) => await _viewModel.ToggleRecordAsync());
        AppTheme.SetButtonPalette(recordButton, AppTheme.AccentBlue, AppTheme.AccentBlueHover, AppTheme.AccentBlueHover);
        recordButton.Width = 64;
        recordButton.Height = 64;
        recordButton.HorizontalAlignment = HorizontalAlignment.Center;
        recordButton.VerticalAlignment = VerticalAlignment.Center;
        // Space only: the app's own Enter after a push-to-talk paste would start a new recording here.
        KeyEventHandler ignoreEnter = (_, e) => e.Handled = e.Key == Windows.System.VirtualKey.Enter;
        recordButton.PreviewKeyDown += ignoreEnter;
        recordButton.PreviewKeyUp += ignoreEnter;
        AutomationProperties.SetName(recordButton, "Record");
        ToolTipService.SetToolTip(recordButton, "Click to start/stop recording");

        // Stack glow + button via a Grid so they overlap concentrically
        var buttonContainer = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, MicGapAbove, 0, MicGapBelow)
        };
        buttonContainer.Children.Add(glowCircle);
        buttonContainer.Children.Add(recordButton);

        // ── Status, directly under the mic ──────────────────────────
        // Wraps: StatusText carries provider error prose (a rejected image prompt, a network
        // failure), which measures far wider than the column. Centered + NoWrap clipped such a
        // message on BOTH sides, so it started and ended mid-word.
        _statusBlock = new TextBlock
        {
            Text = _viewModel.StatusText,
            FontSize = 15,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _fixLink = AppTheme.CreateActionLink("", OnFixClicked);
        _fixLink.HorizontalAlignment = HorizontalAlignment.Center;
        _fixLink.TextAlignment = TextAlignment.Center;
        _fixLink.Margin = new Thickness(0, 4, 0, 0);
        _fixLink.Visibility = Visibility.Collapsed;
        var statusPanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, StatusGapBelow),
            Children = { _statusBlock, _fixLink },
        };

        // ── Hotkey line, under the status ───────────────────────────
        // One sentence, the hotkey in bold (owner: no key drawing, just make it stand out). One
        // TextBlock, so it wraps as text in a narrow window and Narrator reads it as it reads.
        var hotkeyLine = new TextBlock
        {
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, HotkeyGapBelow),
        };
        hotkeyLine.Inlines.Add(new Run { Text = HotkeyLead + " " });
        // The hotkey is a link to where it is changed (owner, 2026-10-14): Settings, scrolled to
        // Keyboard shortcuts. An inline Hyperlink — keyboard- and Narrator-reachable, the app's
        // idiom for a link inside a sentence — kept in the bold look the owner chose.
        var hotkeyLink = new Hyperlink
        {
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            UnderlineStyle = UnderlineStyle.None,
        };
        hotkeyLink.Inlines.Add(new Run { Text = HotkeyKeyDisplay.Describe(recordingHotkey) });
        hotkeyLink.Click += (_, _) => App.MainWindowInstance?.NavigateToHotkeySettings();
        hotkeyLine.Inlines.Add(hotkeyLink);
        hotkeyLine.Inlines.Add(new Run { Text = " " + HotkeyTail });
        ToolTipService.SetToolTip(hotkeyLine, HotkeyLineTooltip);
        AutomationProperties.SetHelpText(hotkeyLine, HotkeyLineTooltip);

        // ── What the next dictation uses (UI-55) ─────────────────────
        _chipRow = new Controls.FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            CenterRows = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, ChipsGapBelow),
        };
        for (var i = 0; i < ChipGlyphs.Length; i++)
        {
            var index = i;
            var chip = BuildChip(ChipGlyphs[i], () => App.MainWindowInstance?.NavigateToPicker(_nextDictation[index].Opens));
            _chips.Add(chip);
            _chipRow.Children.Add(chip.Button);
        }
        RefreshNextDictation();

        // ── Last Transcription section ───────────────────────────────
        var sectionHeader = AppTheme.CreateSectionHeader("Last transcription");
        sectionHeader.HorizontalAlignment = HorizontalAlignment.Center;
        sectionHeader.TextAlignment = TextAlignment.Center;

        _transcriptionBlock = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontSize = 14,
            IsTextSelectionEnabled = true,
            // Room on both sides for the two buttons at the right edge, so centred text stays centred
            // and never runs under them.
            Margin = new Thickness(52, 0, 52, 0),
        };
        // The copy button sits at the card's right edge, vertically centred (owner, 2026-10-14: copy
        // from Home as easily as from History) — History's own button, through the one shared helper.
        _copyButton = AppTheme.CreateCopyButton(
            "Copy text",
            HistoryImagePresentation.CopyFeedbackLabel(isImageItem: false),
            () => _cardText,
            clipboard.SetClipboardAsync);
        _copyButton.HorizontalAlignment = HorizontalAlignment.Right;
        _copyButton.VerticalAlignment = VerticalAlignment.Center;
        _copyButton.Margin = new Thickness(0, 0, -12, 0);
        // DCT-13: the last selection is kept, because a click elsewhere may drop it.
        _transcriptionBlock.SelectionChanged += (_, _) =>
        {
            if (_transcriptionBlock.SelectedText.Length > 0) _selectedText = _transcriptionBlock.SelectedText;
        };
        _correctButton = AppTheme.CreateIconButton("\uE70F", CorrectWordDialog.TitleText, async (_, _) =>
            await CorrectWordDialog.OpenAsync(XamlRoot,
                DictationText.ForShown(_viewModel.LastDictation, _viewModel.LastTranscription ?? ""),
                _selectedText, dictionary, clipboard.SetClipboardAsync));
        _correctButton.HorizontalAlignment = HorizontalAlignment.Right;
        _correctButton.Margin = new Thickness(0, 0, 12, 0);

        _changesLine = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        };
        _originalLink = AppTheme.CreateActionLink("", () => ToggleCardText(_viewModel.LastDictation?.Original));
        _withoutAiLink = AppTheme.CreateActionLink("", () => ToggleCardText(_viewModel.LastDictation?.WithoutAi));
        _changes = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                _changesLine,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { _originalLink, _withoutAiLink },
                },
            },
        };
        ShowLastTranscription();

        var transcriptionCard = AppTheme.CreateCard(new Grid
        {
            Children = { _transcriptionBlock, _correctButton, _copyButton }
        });
        transcriptionCard.MaxWidth = 560;
        transcriptionCard.HorizontalAlignment = HorizontalAlignment.Center;

        _takeFacts = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };
        _takeActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                AppTheme.CreateActionLink("Retry", () => _ = _viewModel.RetryTakeAsync()),
                AppTheme.CreateActionLink("Delete recording", () => _viewModel.ClearTake(_viewModel.Takes.Open?.Id)),
            }
        };

        // ── PropertyChanged handler ──────────────────────────────────
        _vmPropertyChanged = (_, e) =>
        {
            this.EnqueueWhileLoaded(Detach, () =>
            {
                if (e.PropertyName is nameof(MainViewModel.StatusText) or nameof(MainViewModel.RecordingState))
                    RenderStatus();
                else if (e.PropertyName is nameof(MainViewModel.LastTranscription) or nameof(MainViewModel.LastDictation))
                    ShowLastTranscription();
                // A press without a usable model can end in another one being selected.
                if (e.PropertyName == nameof(MainViewModel.RecordingState))
                    RefreshNextDictation();
                if (e.PropertyName is nameof(MainViewModel.LastTake) or nameof(MainViewModel.RecordingState)
                    or nameof(MainViewModel.IsRetryAvailable))
                    ShowLastTake();
            });
        };
        Loaded += (_, _) =>
        {
            // A missed Unloaded would otherwise subscribe twice.
            if (!_vmAttached)
            {
                _viewModel.PropertyChanged += _vmPropertyChanged;
                _vmAttached = true;
            }
            // LNC-11: re-read the trial line on every arrival (a key activated on the License page
            // hides it; a day rolled over on another page moves it) and keep it current while here.
            RefreshTrialLine();
            _trialTimer ??= new DispatcherTimer { Interval = TrialRefreshInterval };
            // Unsubscribe before subscribing: WinUI 3's Unloaded is not always delivered, so a second
            // Loaded would otherwise tick twice (the License page's own lesson, 2026-09-04).
            _trialTimer.Tick -= OnTrialTick;
            _trialTimer.Tick += OnTrialTick;
            _trialTimer.Start();
            _storeRating.LaunchEnded -= OnStoreRatingLaunchEnded;
            _storeRating.LaunchEnded += OnStoreRatingLaunchEnded;
            RefreshStoreRatingLine();
            // Once per arrival: the flag keeps a missed Unloaded from subscribing twice.
            if (!_metricsAttached)
            {
                _metrics.MetricsChanged += OnMetricsChanged;
                _metricsAttached = true;
            }
            _ = RefreshTimeSavedAsync();
            if (!_speechCutsAttached)
            {
                _speechCuts.Changed += OnSpeechCutsChanged;
                _speechCutsAttached = true;
            }
            RefreshSpeechCutNotice();
            RefreshUnexpectedExitNotice();
            if (!_readinessAttached)
            {
                _readiness.Changed += OnReadinessChanged;
                _readiness.MicrophonesRead += OnReadinessChanged;
                _readinessAttached = true;
            }
            RefreshNextDictation();
            RefreshAppRules();
            _ = _readiness.RefreshAsync(includeMicrophone: true);
            // Refresh with current values in case they changed while on another page
            RenderStatus();
            ShowLastTranscription();
            ShowLastTake();
        };

        // ── Hero layout ──────────────────────────────────────────────
        var heroPanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = 560,
            Margin = new Thickness(0, 60, 0, 0),
            Children =
            {
                title,
                _timeSavedPill,
                _unexpectedExitNotice,
                _speechCutNotice,
                _trialPanel,
                _downloadsCard.Element,
                _aiHintNotice,
                _storeRatingLink,
                buttonContainer,
                statusPanel,
                hotkeyLine,
                _chipRow,
                sectionHeader,
                transcriptionCard,
                _changes,
                _takeFacts,
                _takeActions,
                // Last, so it never moves the last-dictation report out of view.
                _appRulesNotice
            }
        };

        AppTheme.SetPageScrollContent(this, heroPanel);
    }

    private void ShowLastTake()
    {
        var take = _viewModel.LastTake;
        _takeFacts.Text = take == null ? "" : "Last dictation. " + string.Join(" · ", take.Lines);
        _takeFacts.Visibility = take == null ? Visibility.Collapsed : Visibility.Visible;
        _takeActions.Visibility = _viewModel.RecordingState == Models.Enums.RecordingState.Idle && _viewModel.Takes.Open != null
            ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="other">ENH-55: the original or the text without AI; null shows the final text.</param>
    private void ShowLastTranscription(string? other = null)
    {
        var dictation = _viewModel.LastDictation;
        _cardText = other ?? _viewModel.LastTranscription ?? "";
        var hasText = _cardText.Length > 0;
        _transcriptionBlock.Text = hasText ? _cardText : NoTranscriptionText;
        _transcriptionBlock.Foreground = AppTheme.Brush(hasText ? AppTheme.TextSecondary : AppTheme.SubtleText);
        _copyButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        // UI-70: no dictation behind the text means it is an image prompt.
        // ENH-55: a correction works on the final text, so it is offered only there.
        _correctButton.Visibility = hasText && other is null && dictation != null ? Visibility.Visible : Visibility.Collapsed;
        _selectedText = null;

        var (original, withoutAi) = (dictation?.Original, dictation?.WithoutAi);
        _changes.Visibility = original is null ? Visibility.Collapsed : Visibility.Visible;
        _changesLine.Text = dictation?.Changes?.Line ?? "";
        // The link stays and changes its words, so the keyboard focus stays on it.
        AppTheme.SetActionLinkText(_originalLink, other != null && other == original ? ShowFinalText : "Show original");
        AppTheme.SetActionLinkText(_withoutAiLink, other != null && other == withoutAi ? ShowFinalText : "Show text without AI");
        _withoutAiLink.Visibility = withoutAi is null ? Visibility.Collapsed : Visibility.Visible;
        AppTheme.SetIconLabel(_copyButton, other is null ? "Copy text" : other == original ? "Copy original" : "Copy text without AI");
    }

    private void ToggleCardText(string? text) => ShowLastTranscription(text == _cardText ? null : text);

    private void OnTrialTick(object? sender, object e)
    {
        if (!IsLoaded) { Detach(); return; } // Unloaded is not always delivered (HIS-30)
        RefreshTrialLine();
        // UI-55: a finished download can change the model or switch AI on, and settings raise nothing.
        RefreshNextDictation();
        RefreshAppRules();
        // REL-76: the crash lookup can end after Home is on screen.
        RefreshUnexpectedExitNotice();
    }

    /// <summary>UI-55: fail-soft like the trial line, so a read that throws hides the row and never the page.</summary>
    internal void RefreshNextDictation()
    {
        try
        {
            _nextDictation = _readNextDictation();
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home next-dictation row: a read failed — hiding the row");
            _chipRow.Visibility = Visibility.Collapsed;
            return;
        }
        for (var i = 0; i < _chips.Count; i++)
        {
            var (button, text) = _chips[i];
            text.Text = _nextDictation[i].Text;
            AutomationProperties.SetName(button, _nextDictation[i].Name);
            AutomationProperties.SetHelpText(button, _nextDictation[i].Tooltip);
            ToolTipService.SetToolTip(button, _nextDictation[i].Tooltip);
        }
        _chipRow.Visibility = Visibility.Visible;
    }

    /// <summary>UI-55: a small icon, the value and a chevron. The value wraps, so nothing is trimmed when one chip is wider than the page.</summary>
    private static (Button Button, TextBlock Text) BuildChip(string glyph, Action open)
    {
        var text = new TextBlock
        {
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = AppTheme.CreateCardButton(BuildPillRow(glyph, text, AppTheme.Brush(AppTheme.SubtleText)), (_, _) => open());
        button.Padding = new Thickness(10, 5, 12, 5);
        button.CornerRadius = new CornerRadius(14);
        return (button, text);
    }

    /// <summary>An icon, a text and a chevron in one row, for a chip or the time-saved pill; the text gets the width that is left, so it can wrap.</summary>
    private static Grid BuildPillRow(string glyph, TextBlock text, Brush iconBrush)
    {
        var grid = new Grid { ColumnSpacing = 7 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Add(new FontIcon { Glyph = glyph, FontSize = 13, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center }, 0);
        Add(text, 1);
        Add(new FontIcon { Glyph = "\uE76C", FontSize = 9, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center }, 2);
        return grid;

        void Add(FrameworkElement child, int column)
        {
            Grid.SetColumn(child, column);
            grid.Children.Add(child);
        }
    }

    /// <summary>UI-53: while idle, what dictation still needs and its fix; otherwise the pipeline's own status.</summary>
    private void RenderStatus()
    {
        var readiness = _readiness.Current;
        var showReadiness = !readiness.IsReady && _viewModel.RecordingState == Models.Enums.RecordingState.Idle;
        _statusBlock.Text = showReadiness ? readiness.Text : _viewModel.StatusText;
        _fix = showReadiness ? readiness.Fix : ReadinessFix.None;
        if (_fix != ReadinessFix.None && readiness.FixLabel is { } label)
        {
            AppTheme.SetActionLinkText(_fixLink, label);
            AutomationProperties.SetName(_fixLink, label);
            _fixLink.Visibility = Visibility.Visible;
        }
        else _fixLink.Visibility = Visibility.Collapsed;
    }

    /// <summary>Both events are raised on any thread; a page that left the tree drops them here.</summary>
    private void OnReadinessChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded)
        {
            _readiness.Changed -= OnReadinessChanged;
            _readiness.MicrophonesRead -= OnReadinessChanged;
            _readinessAttached = false;
            return;
        }
        RenderStatus();
        RefreshNextDictation();
    });

    private void OnFixClicked()
    {
        switch (_fix)
        {
            case ReadinessFix.License: App.MainWindowInstance?.NavigateToPage("license"); break;
            case ReadinessFix.Models: App.MainWindowInstance?.NavigateToPage("models"); break;
            case ReadinessFix.AiEnhancement: App.MainWindowInstance?.NavigateToPage("enhancement"); break;
            case ReadinessFix.MicrophoneCheck: _ = TestMicrophoneAsync(); break;
            case ReadinessFix.Restart: _ = OfferRestartAsync(); break;
        }
    }

    // HKY-21: the shared restart dialog, which says why when VoiceWink cannot restart now.
    private async Task OfferRestartAsync()
    {
        try
        {
            var dialog = new Dialogs.RestartToApplyDialog(_restart, Dialogs.RestartToApplyDialog.HotkeyNotWorkingBody,
                Services.System.AppRestartReason.HotkeyNotWorking) { XamlRoot = XamlRoot };
            await DialogLease.MainWindow.ShowAsync(dialog, "Dead hotkey restart offer");
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Could not offer the restart for the dead hotkey");
        }
    }

    private async Task TestMicrophoneAsync()
    {
        await OpenMicrophoneCheckAsync();
        await _readiness.RefreshAsync(includeMicrophone: true);
    }

    /// <summary>
    /// LNC-11: one snapshot read (LIC-14 — status, remaining and ended from one clock sample; it
    /// observes the trial window's last-seen, as every status read does), one pure decision, one
    /// render. Fail-soft — a settings read that throws
    /// hides the line rather than the page (the recording gate makes the same read and fails
    /// CLOSED there, because that one is a gate; this is a label).
    /// </summary>
    private void RefreshTrialLine()
    {
        HomeTrialLine line;
        try
        {
            var (status, remaining, ended) = _license.GetCachedSnapshot();
            line = HomeTrialLine.Resolve(status, remaining, ended);
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home trial line: license read failed — hiding the line");
            line = HomeTrialLine.Hidden;
        }
        RenderTrialLine(line);
    }

    private void RenderTrialLine(HomeTrialLine line)
    {
        if (!line.IsVisible)
        {
            _trialPanel.Visibility = Visibility.Collapsed;
            return;
        }
        // The emphasized countdown and the ended line are amber SENTENCES, so they take the
        // theme's WarningText swatch (WCAG-checked on the page ground), never the accent tint.
        var emphasized = line.Kind is HomeTrialLineKind.CountdownEmphasized or HomeTrialLineKind.Ended;
        _trialText.Text = line.Text;
        _trialText.Foreground = AppTheme.Brush(emphasized ? AppTheme.WarningText : AppTheme.SubtleText);
        _trialText.FontWeight = emphasized ? FontWeights.SemiBold : FontWeights.Normal;
        AppTheme.SetActionLinkText(_trialLink, line.LinkText); // Text = would remove the link
        _trialPanel.Visibility = Visibility.Visible;
    }

    private void OnStoreRatingLaunchEnded()
    {
        // The prompt outlives every Home page and Unloaded is not always delivered: drop here too.
        if (!IsLoaded)
        {
            _storeRating.LaunchEnded -= OnStoreRatingLaunchEnded;
            return;
        }
        RefreshStoreRatingLine();
    }

    /// <summary>
    /// LNC-14 (a): asked on every arrival. A displayed line that has not yet counted as seen starts the
    /// poll that records it once the window has been on screen with it (<see cref="StoreRatingPrompt"/>).
    /// Fail-soft like the trial line: a settings read that throws hides the line, never the page.
    /// </summary>
    private void RefreshStoreRatingLine()
    {
        bool show;
        try
        {
            show = _storeRating.ShouldDisplay();
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home Store rating line: settings read failed — hiding the line");
            show = false;
        }
        _storeRatingLink.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            StopStoreRatingSeenTimer();
            return;
        }

        _storeRating.BeginVisit(); // the on-screen time counts from this visit, never an earlier one
        _storeRatingSeenTimer ??= new DispatcherTimer();
        _storeRatingSeenTimer.Interval = StoreRatingOnScreenPoll;
        _storeRatingSeenTimer.Tick -= OnStoreRatingSeenTick;
        _storeRatingSeenTimer.Tick += OnStoreRatingSeenTick;
        _storeRatingSeenTimer.Start();
    }

    private void OnStoreRatingSeenTick(object? sender, object e)
    {
        // A poll left behind by a page that is no longer shown (WinUI 3 does not always deliver Unloaded)
        // must not count time the user spent elsewhere.
        if (!IsLoaded || _storeRatingSeenTimer is null)
        {
            StopStoreRatingSeenTimer();
            return;
        }

        StoreRatingObservation observation;
        try
        {
            observation = _storeRating.ObserveDisplayed(
                unobstructed: IsStoreRatingLineInViewport() && !IsCoveredByDialog());
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home Store rating line: recording it as seen failed");
            observation = StoreRatingObservation.Counted; // stop polling; it stays, uncounted, until the next visit
        }

        switch (observation)
        {
            case StoreRatingObservation.Counted:
                StopStoreRatingSeenTimer();
                break;
            case StoreRatingObservation.OnScreen:
                _storeRatingSeenTimer.Interval = StoreRatingOnScreenPoll;
                break;
            default:
                _storeRatingSeenTimer.Interval = StoreRatingHiddenPoll;
                break;
        }
    }

    /// <summary>
    /// A dialog over the window — the legal re-prompt or What's new at startup — hides Home behind it, so
    /// the line does not count as seen while one is open.
    /// </summary>
    private bool IsCoveredByDialog()
    {
        if (XamlRoot is not { } root) return true;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (popup.Child is ContentDialog) return true;
        }
        return false;
    }

    /// <summary>
    /// The line is inside the page's visible area — a long last transcription makes Home scroll, and a
    /// line scrolled out of view is not being seen (Codex diff round 1). The page content is the shared
    /// scroll wrapper (<see cref="AppTheme.SetPageScrollContent"/>).
    /// </summary>
    private bool IsStoreRatingLineInViewport()
    {
        if (Content is not ScrollViewer scroller
            || _storeRatingLink.Visibility != Visibility.Visible
            || _storeRatingLink.ActualWidth <= 0
            || _storeRatingLink.ActualHeight <= 0)
            return false;

        var bounds = _storeRatingLink.TransformToVisual(scroller)
            .TransformBounds(new global::Windows.Foundation.Rect(
                0, 0, _storeRatingLink.ActualWidth, _storeRatingLink.ActualHeight));
        return bounds.X >= 0 && bounds.Y >= 0
            && bounds.X + bounds.Width <= scroller.ViewportWidth
            && bounds.Y + bounds.Height <= scroller.ViewportHeight;
    }

    private async void OnStoreRatingClicked()
    {
        // It goes only once the Store (or its web page) actually opened, so a click that opened nothing
        // can be tried again.
        if (!await _storeRating.TryOpenStoreAsync(ShellLink.TryOpenStoreListingAsync)) return;
        StopStoreRatingSeenTimer();
        _storeRatingLink.Visibility = Visibility.Collapsed;
    }

    private void StopStoreRatingSeenTimer()
    {
        if (_storeRatingSeenTimer == null) return;
        _storeRatingSeenTimer.Stop();
        _storeRatingSeenTimer.Tick -= OnStoreRatingSeenTick;
    }

    /// <summary>
    /// MetricsChanged is raised on the recording pipeline's thread, so this hops to the UI thread
    /// first. A page that has left the tree drops its own subscription here: WinUI 3 does not always
    /// deliver Unloaded, and the service is a singleton that would otherwise keep every Home page it
    /// ever served (Codex diff r1, PR #1225).
    /// </summary>
    private void OnMetricsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded)
        {
            _metrics.MetricsChanged -= OnMetricsChanged;
            _metricsAttached = false;
            return;
        }
        _ = RefreshTimeSavedAsync();
    });

    /// <summary>
    /// Reads the lifetime totals and shows the pill. Fail-soft like the trial line: a read that
    /// throws hides the pill, never the page. Refreshes overlap (an arrival and a dictation), so each
    /// stamps a version and renders only while it is still the newest — an older read finishing last
    /// must not put back a smaller number (Codex diff r1, PR #1225).
    /// </summary>
    private async Task RefreshTimeSavedAsync()
    {
        var version = Interlocked.Increment(ref _timeSavedRefreshVersion);
        (string Value, string Label, string Tooltip)? pill;
        var dictations = 0;
        try
        {
            var stats = await _metrics.GetAggregateStatsAsync();
            dictations = stats.Total;
            pill = TimeSavedEstimate.HomePill(stats.TotalWords, stats.TotalCharacters, stats.Total);
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home time-saved pill: metrics read failed — hiding the pill");
            pill = null;
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (version != Volatile.Read(ref _timeSavedRefreshVersion)) return;
            _timeSavedPill.Visibility = pill is not null ? Visibility.Visible : Visibility.Collapsed;
            if (pill is (var value, var label, var tooltip))
            {
                _timeSavedValue.Text = value;
                _timeSavedLabel.Text = " " + label;
                ToolTipService.SetToolTip(_timeSavedPill, tooltip);
                AutomationProperties.SetName(_timeSavedPill, $"{value} {label}. Open Metrics.");
            }
            RefreshAiHint(dictations);
        });
    }

    /// <summary>ENH-49: re-decided with the totals, so the line comes with the fifth dictation; a read that throws hides it, never the page.</summary>
    private void RefreshAiHint(int dictations)
    {
        string? text;
        try
        {
            text = _aiHint.TextFor(dictations);
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home AI enhancement line: a read failed — hiding the line");
            text = null;
        }
        _aiHintText.Text = text ?? "";
        AutomationProperties.SetName(_aiHintNotice, text ?? "");
        _aiHintNotice.Visibility = text is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HideAiHint()
    {
        _aiHint.Hide();
        _aiHintNotice.Visibility = Visibility.Collapsed;
    }

    /// <summary>APM-5: re-decided on every arrival and tick, so the line comes once AI can run; a read that throws hides it, never the page.</summary>
    private void RefreshAppRules()
    {
        var text = "";
        try
        {
            var due = _appRules.Due();
            _offeredRules = due.Select(rule => rule.Id).ToArray();
            if (due.Count > 0) text = Services.AppMode.AppRulesOffer.Line(due);
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Home App Mode line: a read failed — hiding the line");
        }
        _appRulesText.Text = text;
        AutomationProperties.SetName(_appRulesNotice, text);
        _appRulesNotice.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TurnOnAppRules()
    {
        // The page's green "Active" cards are the confirmation; nothing turned on means the line was out of date.
        if (_appRules.TurnOn(_offeredRules)) App.MainWindowInstance?.NavigateToPage("appmode");
        else RefreshAppRules();
    }

    private void HideAppRules()
    {
        _appRules.Dismiss();
        _appRulesNotice.Visibility = Visibility.Collapsed;
    }

    private async Task OpenAiExampleAsync()
    {
        try
        {
            var dialog = AppDialog.Create(AiRewritingHint.ExampleTitle, new StackPanel
            {
                Children =
                {
                    AppDialog.Label(AiRewritingHint.SpokenLabel),
                    AppDialog.Body(AiRewritingHint.Spoken),
                    new Border { Height = AppDialog.GroupSpacing },
                    AppDialog.Label(AiRewritingHint.PastedLabel),
                    AppDialog.Body(AiRewritingHint.Pasted),
                },
            }, AppDialog.CloseText, XamlRoot);
            dialog.PrimaryButtonText = AiRewritingHint.OpenPage;
            dialog.DefaultButton = ContentDialogButton.Primary;
            if (await DialogLease.MainWindow.ShowAsync(dialog, "AI enhancement example") == ContentDialogResult.Primary)
                App.MainWindowInstance?.NavigateToPage("enhancement");
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Could not show the AI enhancement example");
        }
    }

    /// <summary>Changed is raised on the recording pipeline's thread; a page that left the tree drops it here.</summary>
    private void OnSpeechCutsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded)
        {
            _speechCuts.Changed -= OnSpeechCutsChanged;
            _speechCutsAttached = false;
            return;
        }
        RefreshSpeechCutNotice();
    });

    private void RefreshSpeechCutNotice()
    {
        if (_speechCuts.Current is { } notice)
        {
            var text = MicrophoneCheckText.CutNotice(notice.Cuts, notice.Dictations);
            _speechCutText.Text = text;
            AutomationProperties.SetName(_speechCutNotice, text);
            _speechCutNotice.Visibility = Visibility.Visible;
        }
        else _speechCutNotice.Visibility = Visibility.Collapsed;
    }

    private async Task OpenMicrophoneCheckAsync()
    {
        if (XamlRoot is { } root)
            await Dialogs.MicrophoneCheckDialog.OpenAsync(root, _microphoneCheck);
    }

    /// <summary>Home's notice: an icon, the text over an action link, and a hide button; an amber warning, or blue for a tip. Collapsed until shown.</summary>
    private static Border BuildNotice(out TextBlock text, string actionText, Action action, string hideLabel, Action hide, bool isTip = false, string? actionName = null)
    {
        var iconBrush = AppTheme.Brush(isTip ? AppTheme.AccentBlueText : AppTheme.WarningText);
        text = new TextBlock
        {
            FontSize = 13,
            Foreground = isTip ? AppTheme.Brush(AppTheme.TextPrimary) : iconBrush,
            TextWrapping = TextWrapping.Wrap,
        };
        var actionLink = AppTheme.CreateActionLink(actionText, action, accessibleName: actionName);
        actionLink.Margin = new Thickness(0, 2, 0, 0);
        var icon = new FontIcon { Glyph = isTip ? "\uE945" : "\uE7BA", FontSize = 14, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var hideButton = AppTheme.CreateIconButton("\uE711", hideLabel, (_, _) => hide());
        hideButton.VerticalAlignment = VerticalAlignment.Top;
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var textPanel = new StackPanel { Children = { text, actionLink } };
        Grid.SetColumn(textPanel, 1);
        Grid.SetColumn(hideButton, 2);
        grid.Children.Add(icon);
        grid.Children.Add(textPanel);
        grid.Children.Add(hideButton);
        var notice = AppTheme.CreateNoticeBox(isTip ? AppTheme.AccentBlue : AppTheme.AccentAmber, grid, new Thickness(12, 8, 6, 8));
        notice.Margin = new Thickness(0, 0, 0, LineGapBelow);
        notice.Visibility = Visibility.Collapsed;
        return notice;
    }

    private void RefreshUnexpectedExitNotice() =>
        _unexpectedExitNotice.Visibility = _unexpectedExit.HasPendingNotice ? Visibility.Visible : Visibility.Collapsed;

    // REL-67: the existing problem report, so the user still chooses what to attach and sends it themselves.
    private async Task OpenUnexpectedExitReportAsync()
    {
        try
        {
            var dialog = new Dialogs.ReportProblemDialog(_copy, UnexpectedExitReportSubject) { XamlRoot = this.XamlRoot };
            await DialogLease.MainWindow.ShowAsync(dialog, "Report a problem");
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to show Report a problem dialog");
        }
    }

    private void DismissUnexpectedExitNotice()
    {
        _unexpectedExit.DismissNotice();
        _unexpectedExitNotice.Visibility = Visibility.Collapsed;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    private void Detach()
    {
        _viewModel.PropertyChanged -= _vmPropertyChanged;
        _vmAttached = false;
        if (_readinessAttached)
        {
            _readiness.Changed -= OnReadinessChanged;
            _readiness.MicrophonesRead -= OnReadinessChanged;
            _readinessAttached = false;
        }
        if (_speechCutsAttached)
        {
            _speechCuts.Changed -= OnSpeechCutsChanged;
            _speechCutsAttached = false;
        }
        if (_metricsAttached)
        {
            _metrics.MetricsChanged -= OnMetricsChanged;
            _metricsAttached = false;
        }
        // Stopped AND unsubscribed: a DispatcherTimer holds a strong reference to its handler.
        if (_trialTimer != null)
        {
            _trialTimer.Stop();
            _trialTimer.Tick -= OnTrialTick;
        }
        _storeRating.LaunchEnded -= OnStoreRatingLaunchEnded;
        StopStoreRatingSeenTimer();
    }
}
