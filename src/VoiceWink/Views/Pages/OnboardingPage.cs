using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VoiceWink.Controls;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.Licensing;
using VoiceWink.Services.System;
using VoiceWink.Services.Transcription;
using VoiceWink.Services.Transcription.Clients;
using VoiceWink.ViewModels;

namespace VoiceWink.Views.Pages;

/// <summary>
/// Onboarding wizard — two paths since LNC-15 (2026-10-13), chosen on Welcome
/// (<see cref="OnboardingStepFlow.Steps"/>): Express shows welcome, legal, language, hotkeys,
/// license, help improve, updates and done, and fills in the speech model and AI clean-up itself;
/// Advanced also shows transcription choice, transcription config and AI enhancement. All UI
/// built in code to bypass PRI/XAML resource loading issues.
///
/// <para>The Legal step at index 1 (LGL-1) is the GDPR Art. 13 acceptance gate.
/// It runs before any preference write so the user is informed of controller
/// identity and processing purposes before any data — even local app preferences —
/// is collected.</para>
/// </summary>
public sealed class OnboardingPage : Page
{
    private static ILogger Logger => Log.ForContext<OnboardingPage>();

    private readonly SettingsService _settings;

    private readonly Services.Legal.LegalAcceptanceService _legal;
    private readonly ModelDownloadManager _downloader;
    private readonly ApiKeyManager _apiKeys;
    private readonly EnhancementViewModel _enhancementModels;
    private int _step;
    private readonly bool _parakeetAvailable;
    private StackPanel _contentPanel = null!;

    /// <summary>
    /// The speech step's recommended model row, watched while the step can show it: its download
    /// runs on the Models page's view model and outlives this page (owner, 2026-10-17), so the step
    /// rebuilds when the download starts, ends or fails rather than owning the transfer.
    /// </summary>
    private ModelItemViewModel? _watchedSpeechRow;

    /// <summary>
    /// The model selected before the speech step's Download selected the recommendation. A download
    /// that ends without the model (Cancel, a failure) gives this back, so "Skip download for now"
    /// still keeps a working selection (self-review, 2026-10-17); null once used or when there was none.
    /// </summary>
    private string? _selectionBeforeSpeechDownload;

    // Session state — preserved across Back/Forward navigation
    private string? _selectedHotkey;
    // ONB-18: the hotkey step's hold option, null until the step is first built.
    private bool? _holdSendsEnter;
    private string _selectedLanguage = "auto";
    /// <summary>LNG-4: the Windows display language this run preselected, or null when it preselected none.</summary>
    private readonly string? _windowsLanguage;
    private bool _useCloudTranscription;
    private List<Func<Task<bool>>>? _enhancementKeyValidators;
    // Bumped by any provider or key-box change in setup's key rows. A Continue whose key checks
    // saw a change while they ran does not move on, so the new choice is checked on the next
    // press (ONB-9).
    private int _keyInputGeneration;

    // Step panel cache — preserves user selections when navigating Back
    private readonly Dictionary<int, UIElement> _stepCache = new();

    // Which steps a run shows lives in OnboardingStepFlow (LNC-15: Express and Advanced). The step
    // indices are this page's switch cases and were NOT renumbered when Theme (2), Clipboard (8),
    // Startup (9) and Updates (12) left both paths; 8 is now the microphone test (AUD-50)
    // and 2 the early License step (ONB-20).
    private const int DoneStepIndex = OnboardingStepFlow.DoneStepIndex;

    private const int AiEnhancementStepIndex = 6;

    // Chosen on Welcome and re-chosen if the user goes Back there; not frozen (LNC-15). Express is
    // the card Welcome opens on.
    private SetupPath _path = SetupPath.Express;

    // ONB-20: Welcome's "Already have a license?" link moves the License step up to right after the terms.
    private bool _licenseFirst;

    // Express setup's AI enhancement switch on the Done step: off by default while it is the newest
    // and least tested core function (owner, 2026-10-17), and off skips the built-in AI model's
    // download. Kept for the run, so Back and forward again show the same answer; written only by
    // the finish click.
    private bool _expressAiOn;

    // ONB-15: the speech model download Express starts on its Language step.
    private readonly EarlySpeechDownload _earlySpeech;
    // Redraws what the current step says about the speech download; set by that step.
    private Action? _refreshSpeechDownload;
    // ONB-21: the installed model picked on the Done step after a Cancel; kept across Back, written at Finish.
    private string? _installedSpeechPick;

    // LNC-15: Express setup's built-in AI download, which must outlive this page, and the two
    // singletons its finish writes the speech model and the AI provider through.
    private readonly Services.AIEnhancement.LocalEngine.BuiltInModelAdoption _builtInAdoption;
    private readonly ModelManagementViewModel _speechModels;
    private readonly Services.AIEnhancement.AIEnhancementService _enhancement;

    // AUD-50: the microphone test's recorder, and the panel on screen while its step shows.
    private readonly Services.Audio.MicrophoneCheckRecorder _microphoneCheck;
    private Controls.MicrophoneCheckPanel? _microphonePanel;

    // ONB-17: the hotkey step's check line; switched here because its step is cached.
    private Controls.HotkeyCheckLine? _hotkeyCheck;
    private readonly Services.Input.HotkeyService _hotkeys;

    /// <summary>Raised when the user completes the onboarding wizard.</summary>
    public event Action? OnboardingCompleted;

    public OnboardingPage()
    {
        _settings = App.Services.GetRequiredService<SettingsService>();
        _legal = App.Services.GetRequiredService<Services.Legal.LegalAcceptanceService>();
        _skipLegal = new OnboardingStepFlow.FrozenDecision(
            () => OnboardingStepFlow.ShouldSkipLegal(_legal.BundleHealthy, _legal.RequiresPromptAtStartup()),
            ex => Logger.Warning("Could not evaluate the legal-step skip — showing the step: {ErrorType}",
                                 ex.GetType().Name));
        _downloader = App.Services.GetRequiredService<ModelDownloadManager>();
        _apiKeys = App.Services.GetRequiredService<ApiKeyManager>();
        // The AI step's built-in models (2026-10-04): the model store and the engine host, which
        // this view model already carries for the AI Enhancement page.
        _enhancementModels = App.Services.GetRequiredService<EnhancementViewModel>();
        // LNC-15: what Express setup's finish writes through — read here, with the page's other
        // dependencies, rather than inside the finish handler (the seam described below).
        _builtInAdoption = App.Services.GetRequiredService<Services.AIEnhancement.LocalEngine.BuiltInModelAdoption>();
        _speechModels = App.Services.GetRequiredService<ModelManagementViewModel>();
        _enhancement = App.Services.GetRequiredService<Services.AIEnhancement.AIEnhancementService>();
        _microphoneCheck = App.Services.GetRequiredService<Services.Audio.MicrophoneCheckRecorder>();
        _hotkeys = App.Services.GetRequiredService<Services.Input.HotkeyService>();
        _earlySpeech = new EarlySpeechDownload(
            start: name => SpeechRow(name) is { } found ? _speechModels.DownloadModelAsync(found) : Task.CompletedTask,
            // The attempt's own token: BackgroundDownloads.Cancel would record a Cancel the user never pressed.
            cancel: name => SpeechRow(name)?.DownloadCts?.Cancel(),
            isDownloading: name => SpeechRow(name) is { IsDownloading: true },
            wasCancelledByUser: Services.Transcription.BackgroundDownloads.Instance.WasCancelledByUser);
        // Read ONCE, here, with the page's other dependencies: a CPU/build-flag probe, not I/O.
        // Fail-soft — anything that stops us answering means "no", which lands on the Whisper
        // backstop rather than throwing during a flow that has no user to report to yet.
        try
        {
            // ParakeetTranscriptionService, NOT ParakeetLocalRuntime: the runtime is registered
            // ONLY as ILocalTranscriptionRuntime (App.xaml.cs), so resolving the concrete type
            // throws — and the fail-soft catch below would then have pinned the recommendation to
            // Whisper forever, with a green suite and nothing to see (Kimi, plan review). The
            // service IS concretely registered.
            //
            // A page-ctor App.Services read is this page's existing seam (SettingsService,
            // ModelDownloadManager and ApiKeyManager arrive the same way three lines up) rather
            // than a new locator scattered through the file; and the static shortcut is not
            // available, because ParakeetFeature.IsEnabled is composition-root-only by its own
            // documented rule.
            _parakeetAvailable = App.Services
                .GetRequiredService<Services.Transcription.ParakeetTranscriptionService>().IsAvailable;
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Could not determine Parakeet availability; recommending the Whisper default");
            _parakeetAvailable = false;
        }
        // Initialize from settings so re-running the wizard reflects current config.
        _selectedLanguage = _settings.GetString(AppDefaults.SelectedLanguage, "auto");
        // LNG-4: a first setup still on the default starts on the Windows language, shown on the language step.
        _windowsLanguage = WindowsLanguageSuggestion(
            !_settings.Contains(AppDefaults.HasCompletedOnboarding), _selectedLanguage,
            global::System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        if (_windowsLanguage is not null) _selectedLanguage = _windowsLanguage;
        _useCloudTranscription = InitialUseCloud(_settings.GetString(AppDefaults.SelectedModelName, ""));
        _step = 0;
        BuildUI();
        // Leaving setup stops watching; the download itself carries on (the Downloads card on Home).
        Unloaded += (_, _) => WatchSpeechRow(null);
        Unloaded += (_, _) => CloseMicrophonePanel();
        Unloaded += (_, _) => _hotkeyCheck?.SetActive(false);
        PreviewKeyDown += (_, e) => e.Handled |= _hotkeyCheck?.Takes(e.Key) == true;
        // ONB-24: a held Enter, or a second one inside the double-click hold, would press the next step's focused control too.
        PreviewKeyDown += (_, e) => e.Handled |= e.Key == global::Windows.System.VirtualKey.Enter
            && (e.KeyStatus.WasKeyDown || !_contentPanel.IsHitTestVisible);
        foreach (var row in _speechModels.Models)
            row.PropertyChanged += OnSpeechDownloadStateChanged;
        Unloaded += (_, _) =>
        {
            foreach (var row in _speechModels.Models)
                row.PropertyChanged -= OnSpeechDownloadStateChanged;
        };
    }

    private ModelItemViewModel? SpeechRow(string name)
        => _speechModels.Models.FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, name));

    // ONB-15: queued, so a step never redraws inside the view model's setter.
    private void OnSpeechDownloadStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ModelItemViewModel.IsDownloading) or nameof(ModelItemViewModel.IsDownloaded)
            or nameof(ModelItemViewModel.ErrorMessage))
        {
            DispatcherQueue.TryEnqueue(() => _refreshSpeechDownload?.Invoke());
        }
    }

    // AUD-50: a test never outlives its step; the panel's own Unloaded also fires on a reparent, so it is not used.
    private void CloseMicrophonePanel()
    {
        _microphonePanel?.Close();
        _microphonePanel = null;
    }

    private void WatchSpeechRow(ModelItemViewModel? row)
    {
        if (ReferenceEquals(row, _watchedSpeechRow))
            return;
        if (_watchedSpeechRow is not null)
            _watchedSpeechRow.PropertyChanged -= OnSpeechRowChanged;
        _watchedSpeechRow = row;
        if (row is not null)
            row.PropertyChanged += OnSpeechRowChanged;
    }

    // Progress reports are left to the Downloads card; only a start, an end or a failure changes
    // what the step says. Queued, so the step is never rebuilt inside the view model's setter.
    private void OnSpeechRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ModelItemViewModel.IsDownloading)
            or nameof(ModelItemViewModel.IsDownloaded) or nameof(ModelItemViewModel.ErrorMessage)))
        {
            return;
        }
        // A success sets IsDownloaded before it clears IsDownloading, so this is a Cancel or a failure.
        var endedWithoutModel = e.PropertyName == nameof(ModelItemViewModel.IsDownloading)
            && sender is ModelItemViewModel { IsDownloading: false, IsDownloaded: false };
        var row = sender as ModelItemViewModel;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (endedWithoutModel && row is not null)
                RestoreSelectionBeforeSpeechDownload(row);
            RebuildSpeechStep();
        });
    }

    private void RestoreSelectionBeforeSpeechDownload(ModelItemViewModel row)
    {
        var previous = _selectionBeforeSpeechDownload;
        _selectionBeforeSpeechDownload = null;
        if (string.IsNullOrEmpty(previous)
            || ModelDiskReconciliation.IsSameModel(previous, row.Name)
            || !ModelDiskReconciliation.IsSameModel(_speechModels.SelectedModelName, row.Name))
        {
            return;   // nothing to give back, or the user has chosen another model since
        }
        _speechModels.PersistSelectionWithoutLoading(previous);
        Logger.Information("Onboarding: speech model download ended without the model; previous selection kept");
    }

    private void RebuildSpeechStep()
    {
        _stepCache.Remove(SpeechStepIndex);
        if (_step == SpeechStepIndex && !_useCloudTranscription && _watchedSpeechRow is not null)
            ShowStep(SpeechStepIndex);
    }

    private const int SpeechStepIndex = 5;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pointerHoldTimer;

    /// <summary>UI-29: a double-click's second click would land on the step just shown, under the same pointer, so clicks wait out the user's double-click time.</summary>
    private void HoldPointerClicksForDoubleClick()
    {
        _contentPanel.IsHitTestVisible = false;
        if (_pointerHoldTimer is null)
        {
            _pointerHoldTimer = DispatcherQueue.CreateTimer();
            _pointerHoldTimer.IsRepeating = false;
            _pointerHoldTimer.Tick += (_, _) => _contentPanel.IsHitTestVisible = true;
        }
        _pointerHoldTimer.Stop();
        _pointerHoldTimer.Interval = ActionToggleCore.ArmingWindow(NativeInterop.GetDoubleClickTime());
        _pointerHoldTimer.Start();
    }

    private const string BackTag = "setup-back";

    // Set by a step whose first control Enter must not press; such a step is never cached.
    private Control? _stepFocus;

    /// <summary>ONB-24: each step takes the focus itself; WinUI otherwise hands it to the download card's Cancel when the old step's button goes away.</summary>
    private void FocusStepWhenShown()
    {
        var shown = (FrameworkElement)_contentPanel.Children[^1];
        shown.Loaded += OnLoaded;

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            shown.Loaded -= OnLoaded;
            var target = _stepFocus ?? FocusManager.FindFirstFocusableElement(_contentPanel);
            // The speech step shows its own download card above the buttons.
            var firstIsCancel = _step == SpeechStepIndex && !_useCloudTranscription && _watchedSpeechRow is { IsDownloading: true };
            if (_stepFocus is null && (firstIsCancel || target is Button { Tag: BackTag }))
                target = FocusManager.FindLastFocusableElement(_contentPanel);   // Continue
            // Two option cards: the chosen one, so Enter does not change the choice.
            else if (target is Button { Parent: Panel options })
                target = options.Children.OfType<Button>().FirstOrDefault(
                    card => Microsoft.UI.Xaml.Automation.AutomationProperties.GetItemStatus(card) == "Selected") ?? target;
            if (target is not null)
                _ = FocusManager.TryFocusAsync(target, FocusState.Programmatic);
        }
    }

    private void BuildUI()
    {
        _contentPanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 500,
            Spacing = 16,
            Padding = new Thickness(0, 20, 0, 20)
        };

        ShowStep(0);

        // ONB-15: outside the steps, so progress and Cancel stay on screen while setup goes on.
        var earlyDownload = new DownloadsCard(title: null,
            include: key => SpeechRow(key) is not null
                && (_path == SetupPath.Express
                    // Still running after a switch to Advanced on Welcome, until Get Started cancels it.
                    || ModelDiskReconciliation.IsSameModel(key, _earlySpeech.Current)),
            showStopped: false).Element;
        earlyDownload.MaxWidth = 500;
        // Follows the steps' UI-29 hold, so a double-clicked Continue cannot land on Cancel.
        _contentPanel.RegisterPropertyChangedCallback(IsHitTestVisibleProperty,
            (_, _) => earlyDownload.IsHitTestVisible = _contentPanel.IsHitTestVisible);

        var scrollViewer = new ScrollViewer
        {
            Content = new StackPanel { Children = { _contentPanel, earlyDownload } },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        Content = new Grid
        {
            Background = AppTheme.Brush(AppTheme.ContentBg),
            Padding = new Thickness(40, 20, 40, 20),
            Children = { scrollViewer }
        };
    }

    private void ShowStep(int step)
    {
        // ONB-2 + LNC-15: a step the run does not show — the legal step once acceptance is recorded
        // and the bundle is healthy, and the steps the chosen path leaves out — is passed over in
        // the direction of travel. Resolved here rather than at each caller so every entry point —
        // a Continue, a Back button's `_step - 1`, a re-show — goes through one rule.
        var steps = OnboardingStepFlow.Steps(_path, SkipLegalStep, _licenseFirst);
        var resolved = OnboardingStepFlow.Resolve(step, _step, steps);
        if (resolved != step)
        {
            ShowStep(resolved);
            return;
        }

        CloseMicrophonePanel();
        _hotkeyCheck?.SetActive(false);
        _refreshSpeechDownload = null;
        _stepFocus = null;
        _step = step;
        _contentPanel.Children.Clear();
        HoldPointerClicksForDoubleClick();

        // Welcome carries the path choice, so no total exists yet: no counter there.
        if (step != OnboardingStepFlow.WelcomeStepIndex)
        {
            _contentPanel.Children.Add(new TextBlock
            {
                Text = $"Step {OnboardingStepFlow.DisplayNumber(step, steps)} of {OnboardingStepFlow.Total(steps)}",
                FontSize = 14,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });
        }

        // Welcome (0), Legal (1), License (2 or 10), and Done (DoneStepIndex) are not
        // cached.
        //
        // Legal (step 1, LGL-1) is excluded so the checkbox + button-enabled
        // state are never desynced from the persisted hashes — a Back-then-Forward
        // re-evaluates RequiresAcceptance against fresh service state.
        //
        // License (step 10, or 2 on a license-first run) is excluded because its presentation depends on live
        // LicenseService state — after the user activates/starts-trial and clicks
        // Back, the cached Unlicensed panel would hide the now-Activated skip
        // screen. Rebuilding fresh is cheap.
        // The microphone test (AUD-50) is excluded because it owns a live recorder.
        // Language (step 3) is excluded because its download switch follows the path, the connection and the download (ONB-15).
        bool shouldCache = step != 0 && step != DoneStepIndex && step != 1 && step != 3
            && step != OnboardingStepFlow.LicenseStepIndex && step != OnboardingStepFlow.EarlyLicenseStepIndex
            && step != OnboardingStepFlow.MicrophoneStepIndex;

        // Return cached panel if already built (preserves user selections on Back)
        if (shouldCache && _stepCache.TryGetValue(step, out var cached))
        {
            _contentPanel.Children.Add(cached);
            FocusStepWhenShown();
            if (step == 7) _hotkeyCheck?.SetActive(true);
            return;
        }

        // Build fresh — the Build* methods add to _contentPanel and we cache the result
        int childCountBefore = _contentPanel.Children.Count;
        switch (step)
        {
            case 0: BuildWelcomeStep(); break;
            case 1: BuildLegalStep(); break;
            case 3: BuildLanguageStep(); break;
            case 4: BuildTranscriptionChoiceStep(); break;
            case 5: BuildTranscriptionConfigStep(); break;
            case AiEnhancementStepIndex: BuildAiEnhancementStep(); break;
            case 7: BuildHotkeyStep(); break;
            case OnboardingStepFlow.MicrophoneStepIndex: BuildMicrophoneStep(); break;
            case OnboardingStepFlow.EarlyLicenseStepIndex:
            case OnboardingStepFlow.LicenseStepIndex: BuildLicenseStep(); break;
            case 11: BuildCrashReportingStep(); break;
            case OnboardingStepFlow.UpdatesStepIndex: BuildUpdatesStep(); break;
            case DoneStepIndex: BuildDoneStep(); break;
        }

        // Wrap newly added children in a container for caching
        if (shouldCache && _contentPanel.Children.Count > childCountBefore)
        {
            var wrapper = new StackPanel { Spacing = 8 };
            while (_contentPanel.Children.Count > childCountBefore)
            {
                var child = _contentPanel.Children[childCountBefore];
                _contentPanel.Children.RemoveAt(childCountBefore);
                wrapper.Children.Add(child);
            }
            _stepCache[step] = wrapper;
            _contentPanel.Children.Add(wrapper);
        }
        FocusStepWhenShown();
    }

    // ────────────────────────────────────────────────────────────────
    // Step 0: Welcome
    // ────────────────────────────────────────────────────────────────

    private void BuildWelcomeStep()
    {
        AddStepHeader("Welcome to VoiceWink",
            "Voice-to-text for Windows. Record, transcribe, and paste at your cursor.",
            titleFontSize: 28, subtitleFontSize: 16);

        // LNC-15 (owner, 2026-10-13): two paths. Express asks the language and the hotkey and sets
        // up the rest; Advanced also asks the speech model and AI clean-up. Welcome is never cached,
        // so a Back to it shows the path this run last chose.
        var expressBorder = CreateSelectableOption(
            "",
            "Express setup",
            "Choose a language and a hotkey. Everything else is set up for you.",
            _path == SetupPath.Express);
        var advancedBorder = CreateSelectableOption(
            "",
            "Advanced setup",
            "Also choose the speech model and AI enhancement.",
            _path == SetupPath.Advanced);

        void Choose(SetupPath path)
        {
            _path = path;
            UpdateOptionStyle(expressBorder, path == SetupPath.Express);
            UpdateOptionStyle(advancedBorder, path == SetupPath.Advanced);
        }
        expressBorder.Click += (_, _) => Choose(SetupPath.Express);
        advancedBorder.Click += (_, _) => Choose(SetupPath.Advanced);
        _contentPanel.Children.Add(expressBorder);
        _contentPanel.Children.Add(advancedBorder);

        void Start(bool licenseFirst)
        {
            _licenseFirst = licenseFirst;
            // ONB-15: Advanced chooses its own model, so Express's early download ends here.
            if (_path == SetupPath.Advanced)
                _earlySpeech.Want(null);
            ShowStep(OnboardingStepFlow.LegalStepIndex);
        }
        var startBtn = AppTheme.CreateAccentButton("Get started");
        startBtn.Click += (_, _) => Start(licenseFirst: false);
        AddButtonRow(startBtn);

        var keyLink = AppTheme.CreateActionLink("Already have a license? Enter your key.", () => Start(licenseFirst: true));
        keyLink.HorizontalAlignment = HorizontalAlignment.Center;
        _contentPanel.Children.Add(keyLink);
    }

    // ────────────────────────────────────────────────────────────────
    // Step 1: Legal (LGL-1) — GDPR Art. 13 acceptance gate
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether the legal step is omitted from navigation, decided ONCE per wizard run (ONB-2).
    ///
    /// <para><b>Both conditions are load-bearing.</b> Acceptance recorded is the owner's request;
    /// bundle HEALTHY is the safety half — <see cref="BuildLegalStep"/>'s fail-closed branch
    /// (reinstall-or-exit) is the only surface that reports a broken EULA/Privacy bundle, so a build
    /// that cannot load its legal texts must still stop here rather than sail past.</para>
    ///
    /// <para><b>Frozen at first use, and that is a fix rather than an optimisation.</b> Re-evaluating
    /// per <c>ShowStep</c> made the COUNTER move under a new user: "Step 1 of 13", legal at
    /// "Step 2 of 13", then — the moment they accept — Theme as "Step 2 of 12". The total silently
    /// shrank mid-wizard (Codex diff review). A run's step count has to be a constant of that run.</para>
    ///
    /// <para><b>The trade, recorded because the two reviewers disagreed about it.</b> Kimi argued for
    /// per-call evaluation on the grounds that freezing resurrects the "Already accepted…" screen —
    /// the very screen this card exists to remove — for a fresh user who accepts and then navigates
    /// Back within the SAME run. That is true, and it is the accepted cost: a counter that changes
    /// under the user is a defect on every fresh install, while the hint screen is a narrow
    /// same-run-Back case that costs one extra click. The skip takes effect from the NEXT run, which
    /// is the case the card was actually about (existing installs re-running the wizard).</para>
    /// </summary>
    private bool SkipLegalStep => _skipLegal.Value;

    /// <summary>
    /// Decided at most once per page (= per wizard run), fail-closed on any error. Both the freeze
    /// and the predicate live in <see cref="OnboardingStepFlow"/> so they are testable — neither was,
    /// when they lived here as a nullable field plus a try/catch.
    /// </summary>
    private readonly OnboardingStepFlow.FrozenDecision _skipLegal;

    private void BuildLegalStep()
    {
        AddStepHeader("Terms and privacy",
            "Please review and accept the End User License Agreement and Privacy Policy to continue.");

        var legal = _legal;
        if (!legal.BundleHealthy)
        {
            // Fail-closed: cannot satisfy LGL-1 done-when criteria without a working bundle.
            _contentPanel.Children.Add(new TextBlock
            {
                Text = "We couldn't load the EULA and Privacy Policy from this build. " +
                       "Please reinstall VoiceWink — your settings, history, and license are preserved.",
                Foreground = AppTheme.Brush(AppTheme.WarningText),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });
            var exitBtn = AppTheme.CreateDangerButton("Exit");
            exitBtn.Click += (_, _) => Environment.Exit(0);
            var backBtn = CreateBackButton();
            _stepFocus = backBtn;   // Enter must not quit the app.
            AddButtonRow(backBtn, exitBtn);
            return;
        }

        // Skip-screen for users who already accepted the current hashes.
        //
        // ONB-2 narrowed what reaches here, and the remaining case is worth naming (Kimi diff
        // review). The existing-install re-run no longer arrives — navigation resolves that step
        // away before this builder runs. What DOES still arrive is a fresh user who accepted during
        // THIS run and then pressed Back: the skip decision is frozen per run, so the step is still
        // in their sequence. That is the accepted cost of a stable counter, not a leftover.
        if (!legal.RequiresPromptAtStartup())
        {
            _contentPanel.Children.Add(new TextBlock
            {
                Text = "Already accepted on this device. You can skip to the next step.",
                Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
            });
            var skipBtn = AppTheme.CreateAccentButton("Continue");
            skipBtn.Click += (_, _) => ShowStep(_step + 1);
            AddButtonRow(CreateBackButton(), skipBtn);
            return;
        }

        // ONB-12 (tester feedback, 2026-10-13): the checkbox sat below both full documents, a long
        // scroll away. Each document now sits behind its own link, folded until opened, so the
        // checkbox and buttons are right under the header. The documents still render inline in the
        // page's one scroll region when opened — the nested height-capped ScrollViewer an earlier
        // design used clipped the footer on small / HiDPI windows and gave a double scrollbar.
        // Not auto-scrolled or hidden: a link per document, with its version, opens the full text.
        // The terms text is unchanged, so nobody is re-prompted.
        _contentPanel.Children.Add(LegalDocumentToggle(
            $"the EULA (v{legal.Eula!.Version})", legal.Eula!.Body));
        _contentPanel.Children.Add(LegalDocumentToggle(
            $"the Privacy Policy (v{legal.Privacy!.Version})", legal.Privacy!.Body));

        var checkbox = new CheckBox
        {
            Content = "I have read and agree to the EULA and Privacy Policy.",
            // WinUI's default CheckBox.VerticalContentAlignment is Top with a 32px MinHeight, which
            // floats the single-line label up off the box's vertical center. Center the content and
            // drop the min-height slack so the box and text line up.
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 0,
            Margin = new Thickness(0, 8, 0, 0),
        };
        _contentPanel.Children.Add(checkbox);

        var errorText = new TextBlock
        {
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };
        _contentPanel.Children.Add(errorText);

        var continueBtn = AppTheme.CreateAccentButton("Accept and continue");
        AppTheme.SetButtonEnabled(continueBtn, false, "Accept and continue");
        checkbox.Checked += (_, _) => AppTheme.SetButtonEnabled(continueBtn, true, "Accept and continue");
        checkbox.Unchecked += (_, _) => AppTheme.SetButtonEnabled(continueBtn, false, "Accept and continue");

        continueBtn.Click += (_, _) =>
        {
            try
            {
                // A42 D1 + A45: every public build's installation report goes out once, right after the FIRST
                // acceptance is saved — read before Accept() records it, and fail closed (no report) if
                // the state cannot be read. A failed save throws past the send, so it sends nothing.
                bool firstAcceptance;
                try { firstAcceptance = legal.GetState().IsFirstAcceptance; }
                catch (Exception stateEx)
                {
                    Logger.Warning(stateEx, "Reading the legal acceptance state failed; no installation report");
                    firstAcceptance = false;
                }
                legal.Accept();
                if (firstAcceptance)
                    Services.Updates.WebsiteInstallReport.SendAfterFirstAcceptance();
                ShowStep(_step + 1);
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Persisting legal acceptance failed in onboarding");
                errorText.Text = "We couldn't save your acceptance. Please try again, or restart the app.";
                errorText.Visibility = Visibility.Visible;
                // Continue button stays enabled so the user can retry.
            }
        };

        var declineBtn = AppTheme.CreateSecondaryButton("Decline and exit");
        declineBtn.Click += (_, _) => Environment.Exit(0);

        AddButtonRow(CreateBackButton(), continueBtn, declineBtn);
    }

    /// <summary>
    /// ONB-12: a link that opens one legal document inline below it (rendered on first open) and
    /// folds it again. <paramref name="documentName"/> ("the EULA (v5)") names the document and its
    /// version; the link reads "Read …" while folded and "Hide …" while open.
    /// </summary>
    private static StackPanel LegalDocumentToggle(string documentName, IReadOnlyList<MarkdownBlock> body)
    {
        var host = new StackPanel { Spacing = 8 };
        var document = new StackPanel { Visibility = Visibility.Collapsed };
        host.Children.Add(DisclosureLink($"Read {documentName}", 13, text =>
        {
            if (document.Children.Count == 0)
                document.Children.Add(LegalMarkdownRenderer.Render(body));
            var open = document.Visibility != Visibility.Visible;
            document.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            text.Text = open ? $"Hide {documentName}" : $"Read {documentName}";
        }));
        host.Children.Add(document);
        return host;
    }

    /// <summary>
    /// A link that opens or folds something on this page: an inline <c>Hyperlink</c>, so it takes
    /// keyboard focus, answers Enter and reads as a link to a screen reader — the tap-only
    /// <see cref="AppTheme.CreateActionLink"/> does neither (Codex plan r1 advisory), and these
    /// links guard the legal texts and the consent details. <paramref name="onClick"/> gets the
    /// link's text run so it can relabel it.
    /// </summary>
    private static TextBlock DisclosureLink(string text, double fontSize, Action<Microsoft.UI.Xaml.Documents.Run> onClick)
    {
        var run = new Microsoft.UI.Xaml.Documents.Run { Text = text };
        var link = new Microsoft.UI.Xaml.Documents.Hyperlink
        {
            UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.None,
        };
        link.Inlines.Add(run);
        link.Click += (_, _) => onClick(run);
        var block = new TextBlock { FontSize = fontSize };
        block.Inlines.Add(link);
        return block;
    }

    // ────────────────────────────────────────────────────────────────
    // Step 3: Language
    // ────────────────────────────────────────────────────────────────

    private void BuildLanguageStep()
    {
        AddStepHeader("Choose your language",
            "Select the language you'll speak most often. You can change this later on the Models page.");

        // Build sorted language list: Auto-detect first, then alphabetical by display name
        var languages = ModelManagementViewModel.SupportedLanguages;
        var sortedLangs = languages
            .Where(l => l != "auto")
            .Select(l => (Code: l, Display: ModelManagementViewModel.GetLanguageDisplayName(l)))
            .OrderBy(l => l.Display, StringComparer.OrdinalIgnoreCase)
            .ToList();
        sortedLangs.Insert(0, (Code: "auto", Display: "Auto-detect"));

        var languageCombo = new ComboBox
        {
            Width = 300,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AppTheme.AllowParentScroll(languageCombo);

        // Find current selection — CASE-INSENSITIVELY, and canonicalize the state to match.
        //
        // A persisted value comes back however an import or a hand edit left it, and this compared
        // with `==`: an imported "JA" found no row, so the combo showed "Auto-detect" while
        // `_selectedLanguage` stayed "JA" — the screen said one thing and Continue persisted
        // another, with the download step then recommending a model and discussing Japanese
        // (Codex diff review r3). Every other language comparison in the app is already
        // case-insensitive, so this was the odd one out rather than a deliberate strictness.
        //
        // An UNLISTED code is kept AND shown, via a synthetic row carrying the code itself. Two
        // earlier versions were wrong in opposite directions: leaving the value alone while showing
        // "Auto-detect" made the screen lie (r8), and coercing it to "auto" ERASED a valid
        // preference — the picker's 99 are not the limit of what whisper.cpp accepts, which is why
        // SupportedCodesFor refuses to derive a negative claim from that list, and "yue" is the
        // repo's own worked example (r9). Showing it hides nothing and loses nothing.
        var resolved = ResolvePersistedLanguage(sortedLangs, _selectedLanguage);
        _selectedLanguage = resolved.Code;

        // ONE object owns what the combo SHOWS and what a selection MEANS — `sortedLangs` is never
        // read again below. See LanguageComboRows for why that is structural rather than tidiness.
        var comboRows = new LanguageComboRows(sortedLangs, resolved);

        foreach (var display in comboRows.Displays)
            languageCombo.Items.Add(display);

        // Selected and resolved BY INDEX, never by display string — two rows can render the same
        // text, and `SelectedItem = <display>` would land on whichever comes first (Codex r12).
        languageCombo.SelectedIndex = comboRows.ResolvedIndex;

        // LNG-4: where the preselection came from, or what Auto-detect will cover.
        var languageHint = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 300,
            Margin = new Thickness(0, 8, 0, 0),
        };
        void UpdateLanguageHint()
        {
            var hint = LanguageStepHint(_selectedLanguage, _windowsLanguage, _parakeetAvailable);
            languageHint.Text = hint ?? "";
            languageHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
        }
        UpdateLanguageHint();

        languageCombo.SelectionChanged += (_, _) =>
        {
            if (comboRows.CodeAt(languageCombo.SelectedIndex) is { } code)
                _selectedLanguage = code;
            UpdateLanguageHint();
            _refreshSpeechDownload?.Invoke();
        };

        _contentPanel.Children.Add(languageCombo);
        _contentPanel.Children.Add(languageHint);

        // ONB-15: Express's speech model download starts on Continue, unless the user switches it off.
        var downloadPanel = new StackPanel { Spacing = 4 };
        var downloadCard = AppTheme.CreateCard(downloadPanel);
        _contentPanel.Children.Add(downloadCard);
        var switchOn = false;
        void RefreshDownloadSwitch()
        {
            downloadPanel.Children.Clear();
            var row = ExpressSpeechModelToDownload();
            var model = row is { IsDownloading: false }
                ? PredefinedModels.Models.FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, row.Name))
                : null;
            downloadCard.Visibility = model is null ? Visibility.Collapsed : Visibility.Visible;
            if (row is null || model is null)
            {
                switchOn = false;
                return;
            }

            var cancelled = Services.Transcription.BackgroundDownloads.Instance.WasCancelledByUser(model.Name);
            var unrestricted = EarlySpeechDownload.ConnectionIsUnrestricted();
            switchOn = _earlySpeech.SwitchOn(row.Name, unrestricted);
            var note = new TextBlock
            {
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
            };
            void ShowNote()
            {
                var text = EarlySpeechDownload.OffNote(switchOn, cancelled, unrestricted);
                note.Text = text ?? "";
                note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
            }
            ShowNote();
            downloadPanel.Children.Add(CreateSummaryToggleRow("\uE896",
                EarlySpeechDownload.SwitchLabel(model.DisplayName, model.FileSizeBytes), switchOn, on =>
                {
                    _earlySpeech.SetSwitch(row.Name, switchOn = on);
                    ShowNote();
                }));
            downloadPanel.Children.Add(note);
        }
        RefreshDownloadSwitch();
        _refreshSpeechDownload = RefreshDownloadSwitch;

        // Continue button — saves language setting and advances
        var langContinueBtn = AppTheme.CreateAccentButton("Continue");
        langContinueBtn.Click += (_, _) =>
        {
            _settings.SetString(AppDefaults.SelectedLanguage, _selectedLanguage);
            // Sync the ViewModel singleton so the Models page shows the correct language
            App.Services.GetRequiredService<ModelManagementViewModel>().SelectedLanguage = _selectedLanguage;
            // Invalidate transcription config step — model selection depends on language
            _stepCache.Remove(5);
            // ONB-1: step 4 is cached, and its local card now prints a LANGUAGE-DERIVED size
            // (LocalOptionDescription). Without this, English → Continue → Back → Japanese →
            // Continue would serve the cached panel still showing Parakeet's 670 MB while step 5
            // recommends Whisper Small at 264 MB. Rebuilding also re-derives the card highlight
            // from _useCloudTranscription; the two Tapped handlers keep that field current, so
            // there is no desync today — this comment is here so an edit to either handler cannot
            // break that silently.
            //
            // Both numbers are ShowStep's switch ordinals (4 = transcription choice, 5 = its
            // config step). Inserting a step before either without fixing these invalidates the
            // wrong panel — it fails loudly (the wrong screen renders) rather than silently, which
            // is why the pre-existing Remove(5) got away with a bare literal.
            _stepCache.Remove(4);
            StartSpeechDownloadEarly(switchOn);
            ShowStep(4);
        };
        AddButtonRow(CreateBackButton(), langContinueBtn);
    }

    // ────────────────────────────────────────────────────────────────
    // Step 4: Transcription Choice (Cloud vs Local)
    // ────────────────────────────────────────────────────────────────

    private void BuildTranscriptionChoiceStep()
    {
        AddStepHeader("Choose transcription method",
            "Transcribe using a built-in model or a cloud API. You can change this later.");

        // ── Cloud option card ──
        var cloudBorder = CreateSelectableOption(
            "\uE753",
            // NEITHER card says "Recommended" (ONB-1): the ask was a default, not a ranking, and
            // the pre-selected highlight is what carries the default.
            "Cloud transcription",
            "Audio is sent to the provider you choose. Requires an API key.",
            _useCloudTranscription);

        // ── Local option card ──
        var localBorder = CreateSelectableOption(
            "\uE7F8",
            "Built-in transcription",
            // Size resolves from the same catalogue row step 5 prints, so the mode-choice card and
            // the download screen cannot disagree. This was a hardcoded "~260 MB" defended as
            // deliberately model-agnostic — defensible while the recommendation was Whisper Small
            // (264 MB), a 2.5x understatement once Parakeet (670 MB) became it.
            LocalOptionDescription(_parakeetAvailable, _selectedLanguage),
            !_useCloudTranscription);

        cloudBorder.Click += (_, _) =>
        {
            _useCloudTranscription = true;
            _stepCache.Remove(5); // Rebuild config step for cloud
            UpdateOptionStyle(cloudBorder, true);
            UpdateOptionStyle(localBorder, false);
        };

        localBorder.Click += (_, _) =>
        {
            _useCloudTranscription = false;
            _stepCache.Remove(5); // Rebuild config step for local
            UpdateOptionStyle(cloudBorder, false);
            UpdateOptionStyle(localBorder, true);
        };

        // LOCAL FIRST (ONB-1, owner 2026-08-05: "with Parakeet the game has changed"). The order
        // lives in ChoiceCardOrder as DATA so a test can pin it — reordering that array is the only
        // way to change what the user sees here, which is what makes the card's headline behaviour
        // an enforced fact rather than a line anyone can swap back (Codex diff review asked for a
        // seam; the alternative, constructing this Page in a test, is not possible).
        //
        // The construction order above is immaterial to what renders; what the handlers require is
        // only that both cards exist before either is attached.
        foreach (var card in ChoiceCardOrder)
        {
            _contentPanel.Children.Add(card == TranscriptionChoiceCard.Local ? localBorder : cloudBorder);
        }

        var choiceNextBtn = AppTheme.CreateAccentButton("Continue");
        choiceNextBtn.Click += (_, _) => ShowStep(5);
        AddButtonRow(CreateBackButton(), choiceNextBtn);
    }

    // ────────────────────────────────────────────────────────────────
    // Step 5: Transcription Configuration (Cloud setup or Local download)
    // ────────────────────────────────────────────────────────────────

    private void BuildTranscriptionConfigStep()
    {
        if (_useCloudTranscription)
        {
            AddStepHeader("Set up cloud transcription",
                "Choose a provider and enter your API key.\nGroq offers a generous free tier.");

            var cloudPanel = new StackPanel { Spacing = 10 };
            var selectBtn = BuildCloudDetailPanel(cloudPanel);
            _contentPanel.Children.Add(cloudPanel);
            AddButtonRow(CreateBackButton(), selectBtn);
        }
        else
        {
            AddStepHeader("Download built-in model");

            var localPanel = new StackPanel { Spacing = 10 };
            BuildLocalDetailPanel(localPanel);

            // The language the user picked at step 3 may be one this model cannot recognise.
            //
            // The note lives HERE and not beside the language picker deliberately: step 3 runs
            // BEFORE the cloud-vs-local choice, so at that point there is no model to speak about —
            // warning there would mean warning on the strength of a model the user has not chosen,
            // and it would fire for someone about to pick a cloud provider that handles their
            // language perfectly well. This branch is the first place the model is determinate AND
            // the audience has committed to local.
            //
            // It reads the PERSISTED selection, falling back to the recommendation. Using the
            // recommendation unconditionally made the note dead code AND wrong: the wizard can be
            // relaunched over an existing configuration, and "Skip download for now" below
            // deliberately preserves the current selection — so a user who already has Parakeet
            // selected with Chinese pinned, the exact case this exists for, would have seen
            // nothing (both diff reviewers).
            //
            // WHICH model the note describes depends on which branch the panel above rendered,
            // because the branches end the user on different models:
            //
            //   recommendation already downloaded -> Continue, persisting the RECOMMENDATION
            //   recommendation absent, others present -> "Skip download", keeping the PERSISTED one
            //   nothing present -> download the RECOMMENDATION
            //
            // Two wrong answers were shipped in review before this one. Reading settings named
            // Whisper Small on a fresh install (GetString returns the DEFAULT, not empty) while the
            // panel downloaded Parakeet; then reading the recommendation unconditionally left the
            // skip path silent — Parakeet selected, Chinese pinned, Small absent, recommendation
            // therefore Small, no warning, and Skip preserves the Parakeet the user cannot use.
            // Both found by Codex. The note has to follow the branch, so it asks the same resolver
            // the skip path relies on.
            var noteModel = _downloader.GetDownloadedModels()
                .Contains(RecommendedLocalModel.Name, ModelDiskReconciliation.NameComparer)
                    ? RecommendedLocalModel
                    : ResolveOnboardingLocalModel(
                        _settings.GetString(AppDefaults.SelectedModelName, ""),
                        _parakeetAvailable, _selectedLanguage);

            // ONB-5: the note JUDGES noteModel (the persisted selection, per the resolution above)
            // but may NAME the recommendation, so the amber line finally connects to the panel it
            // sits under instead of reading as a disconnected fact about an engine this screen is
            // actively replacing. ComposeLanguageNote drops the clause itself when the
            // recommendation is the same model or cannot recognise the language either.
            var languageNote = ModelLanguageSupport.ComposeLanguageNote(
                noteModel, _selectedLanguage, RecommendedLocalModel);
            if (languageNote is not null)
            {
                localPanel.Children.Add(new TextBlock
                {
                    Text = languageNote,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = AppTheme.Brush(AppTheme.WarningText),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                });
            }

            _contentPanel.Children.Add(localPanel);

            var downloaded = _downloader.GetDownloadedModels();
            // Same descriptor the panel above recommends and offers to download — this branch
            // decides whether that exact model is already present, so resolving it independently
            // is how the two answers drift (Codex diff review: changing only the download site
            // would send an already-downloaded q8 recommendation down the wrong branch).
            var modelName = RecommendedLocalModel.Name;
            if (downloaded.Contains(modelName, ModelDiskReconciliation.NameComparer))
            {
                var continueBtn = AppTheme.CreateAccentButton("Continue with built-in model");
                continueBtn.Click += (_, _) => ShowStep(6);
                AddButtonRow(CreateBackButton(), continueBtn);
            }
            else if (_watchedSpeechRow is { IsDownloading: true })
            {
                // The download carries on past this step (BuildLocalDetailPanel).
                var continueBtn = AppTheme.CreateAccentButton("Continue");
                continueBtn.Click += (_, _) => ShowStep(6);
                AddButtonRow(CreateBackButton(), continueBtn);
            }
            else if (InstalledCatalogModels.Known(downloaded).Count > 0
                     && PersistedLocalSelectionIsServiceable(
                            _settings.GetString(AppDefaults.SelectedModelName, ""),
                            _parakeetAvailable))
            {
                // The second condition is ONB-1's regression fix (Codex diff review round 2): Skip
                // only advances the wizard, so offering it while the persisted selection is
                // unserviceable would let onboarding COMPLETE on a dead name. Without it, the user
                // falls through to the Back-only row and must either Download the recommendation or
                // go back and pick cloud — both of which repair the selection.
                // Gated on CATALOG-KNOWN files, not on "any .bin present": an unknown file cannot be
                // served by LocalModelPreparer, so offering to use it is offering a dead end.
                //
                // The label is "Skip download for now", not "use existing model", because the button
                // does NOT select one: it only advances the wizard, so SelectedModelName keeps the
                // default — which in this branch is the one model that is NOT downloaded —
                // and the first recording starts a download of it. The old label promised otherwise.
                // An attempt to fix it here picked the first catalog entry, and catalog order is
                // PRESENTATION order — best-first since 2026-08-04, smallest-first before that — so
                // that pick tracks whatever the page happens to render at the top rather than what
                // suits this machine: today a user holding Tiny plus a larger model would be handed
                // the larger one, and before the reorder the same code handed them Tiny and could
                // downgrade an existing Large selection on a re-run. (The original example was
                // ggml-tiny.en, which was also English-only; that row is gone since 2026-08-03, but
                // the ordering hazard is not.)
                // Choosing correctly needs a real policy (prefer the current selection, then
                // language compatibility) behind a stale-file-aware seam. That is its own change.
                var skipBtn = AppTheme.CreateSecondaryButton("Skip download for now");
                skipBtn.Click += (_, _) => ShowStep(6);
                AddButtonRow(CreateBackButton(), skipBtn);
            }
            else
            {
                AddButtonRow(CreateBackButton());
            }
        }
    }

    private Button BuildCloudDetailPanel(StackPanel panel)
    {
        var providers = new[] { ModelProvider.Groq, ModelProvider.OpenAI, ModelProvider.Deepgram, ModelProvider.ElevenLabs };
        var providerLabels = new[] { "Groq", "OpenAI", "Deepgram", "ElevenLabs" };

        var signupUrls = new Dictionary<ModelProvider, string>
        {
            [ModelProvider.Groq] = "https://console.groq.com/keys",
            [ModelProvider.OpenAI] = "https://platform.openai.com/api-keys",
            [ModelProvider.Deepgram] = "https://console.deepgram.com",
            [ModelProvider.ElevenLabs] = "https://elevenlabs.io/app/settings/api-keys",
        };

        // ── All controls inside a single card ──
        var cardPanel = new StackPanel { Spacing = 12 };

        // Provider row
        var providerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AppTheme.AllowParentScroll(providerCombo);
        foreach (var label in providerLabels) providerCombo.Items.Add(label);
        providerCombo.SelectedIndex = 0;
        cardPanel.Children.Add(CreateLabeledRow("Provider", providerCombo));

        // Signup link
        var signupLink = new HyperlinkButton
        {
            // The same text a provider change shows (it read "free" only until the first change).
            Content = ApiKeyLinkText.For(ModelProvider.Groq.ToString()),
            NavigateUri = new Uri(signupUrls[ModelProvider.Groq]),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0)
        };
        cardPanel.Children.Add(WithKeyGuide(signupLink));

        // API key row
        var apiKeyBox = new PasswordBox { PlaceholderText = "Paste your API key", HorizontalAlignment = HorizontalAlignment.Stretch };
        var (keyStatusPanel, SetKeyStatus) = CreateKeyStatusPanel();
        var (lockProviderBox, unlockProviderBox) = CreateProviderBoxLock(providerCombo);
        var saveKeyBtn = AppTheme.CreateCompactButton("Save", isAccent: true);

        var apiKeyRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { AppTheme.WithClearButton(apiKeyBox, "Clear API key box"), saveKeyBtn }
        };
        // Make the password box stretch
        apiKeyBox.Width = 320;

        cardPanel.Children.Add(CreateLabeledRow("API key", apiKeyRow));
        cardPanel.Children.Add(keyStatusPanel);

        // Model row
        var modelCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AppTheme.AllowParentScroll(modelCombo);
        cardPanel.Children.Add(CreateLabeledRow("Model", modelCombo));

        panel.Children.Add(AppTheme.CreateCard(cardPanel));

        // ── Logic ──

        void UpdateSignupLink(ModelProvider provider)
        {
            if (signupUrls.TryGetValue(provider, out var url))
            {
                signupLink.Content = ApiKeyLinkText.For(provider.ToString());
                signupLink.NavigateUri = new Uri(url);
                signupLink.Visibility = Visibility.Visible;
            }
            else
            {
                signupLink.Visibility = Visibility.Collapsed;
            }
        }

        void PopulateModels(ModelProvider provider)
        {
            modelCombo.Items.Clear();
            var models = CloudModels.GetModelsForProvider(provider);
            foreach (var m in models) modelCombo.Items.Add(m.DisplayName);
            if (models.Length > 0) modelCombo.SelectedIndex = 0;

            var providerKey = provider.ToString().ToLowerInvariant();
            var existingKey = _apiKeys.GetApiKey(providerKey);
            if (!string.IsNullOrEmpty(existingKey))
            {
                apiKeyBox.Password = existingKey;
                SetKeyStatus("\uE73E", "Key saved", AppTheme.AccentGreenText, true);
            }
            else
            {
                apiKeyBox.Password = "";
                SetKeyStatus("", "", AppTheme.TextSecondary, false);
            }
        }

        // Shared save-and-validate logic for both Save button and Continue button.
        // Returns true if the key is valid/saved (OK to proceed), false if invalid.
        async Task<bool> SaveAndValidateKeyAsync()
        {
            // ENH-17 (Codex diff review): the catch-all below used to report a green "Key saved"
            // and return true for ANY throw, including one before anything was persisted — a
            // fail-open gate on the first-run path, where the user has no second surface to notice.
            // Declared outside the try so the catch can actually see it.
            var committed = false;
            try
            {
                var provider = providers[providerCombo.SelectedIndex];
                var providerKey = provider.ToString().ToLowerInvariant();
                var key = apiKeyBox.Password;
                // An empty box never deletes a saved key in setup (ONB-9): a box rebuilt while a
                // key check ran shows empty although the key was just saved. Keys are removed on
                // the Models page.
                if (string.IsNullOrWhiteSpace(key))
                    return true;
                var previousKey = _apiKeys.GetApiKey(providerKey) ?? "";
                if (key == previousKey)
                    return true; // already saved, no validation needed

                // ENH-17: claimed AFTER the idempotence check — a path that writes nothing must not
                // burn a generation and supersede a real in-flight save. apikey_{provider} is ONE
                // slot shared with the Enhancement page, which is why this surface claims at all.
                var transcriptionGeneration = _apiKeys.BeginKeyWrite(providerKey);

                SetKeyStatus("\uE946", "Validating...", AppTheme.TextSecondary, true);

                Helpers.ApiKeyCheckResult check;
                lockProviderBox();
                try
                {
                    var http = App.Services.GetRequiredService<IHttpClientFactory>().CreateClient("transcription");
                    check = await TranscriptionKeyCheck.RunAsync(http, providerKey, key);
                }
                finally { unlockProviderBox(); }
                var isValid = check.Outcome == Helpers.ApiKeyCheckOutcome.Valid;
                var couldNotValidate = check.Outcome == Helpers.ApiKeyCheckOutcome.Unverified;

                if (isValid)
                {
                    // A DPAPI save failure must not report success (F28/F44) —
                    // the key would silently evaporate at restart.
                    // ENH-15: InvalidFormat and EncryptionFailed are both refusals to persist,
                    // but only one of them is the device's fault \u2014 say which.
                    if (!_apiKeys.TryCommitApiKey(providerKey, key, transcriptionGeneration, out var saveResult))
                    {
                        Logger.Information("Onboarding transcription key save for {Provider} superseded", providerKey);
                        return false;
                    }
                    if (!saveResult.IsSuccess())
                    {
                        SetKeyStatus("\uE783", saveResult == Services.System.ApiKeySaveResult.InvalidFormat
                            ? Helpers.ApiKeyFormat.DescribeCandidate(key)
                            : "Could not save the key on this device", AppTheme.FailureText, true);
                        return false;
                    }
                    committed = true;
                    SetKeyStatus("\uE73E", "Key valid", AppTheme.AccentGreenText, true);
                    return true;
                }
                if (couldNotValidate)
                {
                    // ENH-15: InvalidFormat and EncryptionFailed are both refusals to persist,
                    // but only one of them is the device's fault \u2014 say which.
                    if (!_apiKeys.TryCommitApiKey(providerKey, key, transcriptionGeneration, out var saveResult))
                    {
                        Logger.Information("Onboarding transcription key save for {Provider} superseded", providerKey);
                        return false;
                    }
                    if (!saveResult.IsSuccess())
                    {
                        SetKeyStatus("\uE783", saveResult == Services.System.ApiKeySaveResult.InvalidFormat
                            ? Helpers.ApiKeyFormat.DescribeCandidate(key)
                            : "Could not save the key on this device", AppTheme.FailureText, true);
                        return false;
                    }
                    committed = true;
                    SetKeyStatus("\uE7BA", Helpers.ApiKeyCheck.KeySavedText(check.UserText), AppTheme.WarningText, true);
                    return true;
                }

                if (!_apiKeys.IsCurrentKeyWrite(providerKey, transcriptionGeneration))
                {
                    // ENH-17 (Codex round 3): a stale REJECTED validation must not repaint a row
                    // a newer save already owns. NOT cosmetic like the "Validating..." label:
                    // restoring the previous password can empty the box, and the next Continue
                    // press then takes the CLEAR branch and DELETES the newer save's good key.
                    Logger.Information("Onboarding transcription key rejection for {Provider} superseded", providerKey);
                    return false;
                }
                apiKeyBox.Password = previousKey;
                if (!string.IsNullOrEmpty(previousKey))
                    SetKeyStatus("\uE73E", "Invalid key rejected — previous key restored", AppTheme.AccentGreenText, true);
                else
                    SetKeyStatus("\uE783", "Invalid API key", AppTheme.FailureText, true);
                return false;
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Onboarding key validation failed");
                if (committed)
                {
                    SetKeyStatus("\uE7BA", "Key saved — models not loaded", AppTheme.WarningText, true);
                    return true;
                }
                SetKeyStatus("\uE783", "Could not save the key — try again", AppTheme.FailureText, true);
                return false;
            }
        }

        saveKeyBtn.Click += async (_, _) => await SaveAndValidateKeyAsync();

        PopulateModels(providers[0]);

        var warnedNoKey = false;
        providerCombo.SelectionChanged += (_, _) =>
        {
            if (providerCombo.SelectedIndex >= 0 && providerCombo.SelectedIndex < providers.Length)
            {
                var p = providers[providerCombo.SelectedIndex];
                PopulateModels(p);
                UpdateSignupLink(p);
                warnedNoKey = false;
            }
            _keyInputGeneration++;
        };
        apiKeyBox.PasswordChanged += (_, _) => _keyInputGeneration++;

        // Select button — returned to caller for button row layout
        var selectBtn = AppTheme.CreateAccentButton("Continue with cloud model");
        selectBtn.Click += async (_, _) =>
        {
            // Save and validate any key in the box (same logic as Save button)
            var inputAtStart = _keyInputGeneration;
            if (!await SaveAndValidateKeyAsync() || inputAtStart != _keyInputGeneration)
                return;

            var provider = providers[providerCombo.SelectedIndex];
            var providerKey = provider.ToString().ToLowerInvariant();

            // Warn once if no API key — block the first click, allow the second
            if (!_apiKeys.HasApiKey(providerKey) && !warnedNoKey)
            {
                SetKeyStatus("\uE7BA", "No API key — press Continue again to proceed without one.", AppTheme.WarningText, true);
                warnedNoKey = true;
                HoldPointerClicksForDoubleClick();   // UI-30: the double-click's second click must not pass the warning unread
                return;
            }

            var models = CloudModels.GetModelsForProvider(provider);
            if (modelCombo.SelectedIndex >= 0 && modelCombo.SelectedIndex < models.Length)
            {
                var chosen = models[modelCombo.SelectedIndex];
                App.Services.GetRequiredService<ModelManagementViewModel>().SelectCloudModel(chosen.Name);
                Logger.Information("Onboarding: selected cloud model {Provider}/{Model}", provider, chosen.Name);
                ShowStep(6);
            }
        };
        return selectBtn;
    }

    /// <summary>TRN-6: the ONE place onboarding decides which local model it recommends, and the
    /// only source of the size it prints. Both were previously literals repeated across five sites
    /// — two model names and three "466 MB" strings — which is how the q8 catalogue change would
    /// have shipped a recommendation for a model that no longer exists next to a size that was
    /// never true of it (caught at review).
    ///
    /// <para><b>The English/multilingual branch is gone (2026-08-03).</b> It read
    /// <c>_isEnglish ? "ggml-small.en-q8_0" : "ggml-small-q8_0"</c>, and dropping the English-only
    /// rows turned the first arm into a <c>.Single()</c> that THROWS during first-run onboarding for
    /// every user who picks English — the users with no persisted selection for
    /// <c>LocalModelMigration</c> to rewrite. Nothing in the gate battery caught it (there is no
    /// OnboardingPageTests, and the size-from-catalogue design above makes the SIZE drift-proof
    /// while leaving the NAME a literal). Caught by plan review.</para>
    ///
    /// <para>The name now lives on <see cref="RecommendedLocalModelName"/> so a test can pin it
    /// against the catalogue. Pinning it here would be circular — the test would assert a literal it
    /// owns.</para></summary>
    /// <summary>The recommendation for THIS user: their machine, and the language they picked at
    /// step 3 — which runs before this one, so the value is settled by the time it is read.</summary>
    private TranscriptionModelInfo RecommendedLocalModel =>
        RecommendedLocalModelFor(_parakeetAvailable, _selectedLanguage);

    /// <summary>Which mode step 4 opens on (ONB-1): the user's CURRENT configuration, never a
    /// constant.
    ///
    /// <para>A fresh install has the local Whisper default persisted
    /// (<see cref="AppDefaults.SelectedModelName"/>), so this answers <c>false</c> — local first,
    /// which is what ONB-1 asked for. The reason it reads the setting rather than hardcoding
    /// <c>false</c> is that the wizard is re-runnable and the two branches are NOT symmetric: the
    /// local branch CAN write <see cref="AppDefaults.SelectedModelName"/> as soon as step 5 is
    /// REACHED — when, and only when, the recommended model is already on disk. That write sits in
    /// <c>BuildLocalDetailPanel</c>, which runs during panel CONSTRUCTION, so in that case merely
    /// navigating there rewrites the setting with no tap at all. (If the recommendation is not
    /// downloaded, reaching step 5 writes nothing.) The cloud branch persists only when
    /// the user taps the dedicated "Continue with cloud model" button (see <c>SelectCloudModel</c>),
    /// and with no API key on file only on the SECOND tap, after a warning. So a hardcoded local
    /// default would silently convert a configured cloud user just by walking them to step 5; the old
    /// hardcoded cloud default could not do the reverse. Do NOT restate this as "writes on
    /// Continue" (both diff reviewers caught that wording): the Continue tap is not a guard point.</para>
    ///
    /// <para><b>An UNKNOWN name classifies as local, and this call does not repair it</b> — it only
    /// decides which card opens. An imported settings backup can carry one; see
    /// <see cref="PersistedLocalSelectionIsServiceable"/> for why that route is supported rather than
    /// hypothetical. What guarantees such a user cannot FINISH the wizard on a dead name is the
    /// serviceability gate on "Skip download for now": with Skip suppressed, only Download and
    /// Back-then-cloud remain, and both repair the selection. Outside the wizard the name is still
    /// unreconciled — that is ONB-6, which is no longer an onboarding completion path.</para>
    ///
    /// <para>Internal so a test can pin all three cases — the page itself is not
    /// unit-constructible (its ctor resolves four services and builds a WinUI Page).</para></summary>
    internal static bool InitialUseCloud(string? persistedModel) =>
        CloudModels.IsCloudModel(persistedModel);

    /// <summary>Is the persisted selection a LOCAL model this machine can actually run — i.e. would
    /// leaving the download step without choosing anything still end with the user on a working local
    /// model?
    ///
    /// <para>True for a local catalogue row whose runtime is available, downloaded or not: a
    /// catalogue name that is not on disk yet is fine, because the first recording downloads it (that
    /// is exactly what the comment above the Skip button describes). False for everything else —
    /// an unknown name (nothing to download, nothing to route to, and the user gets a generic
    /// "Recording failed" that never mentions the model), a row whose runtime is unavailable on this
    /// machine, and <b>a cloud model</b>.</para>
    ///
    /// <para><b>Why cloud is false here, which is not obvious:</b> this gate sits in the LOCAL branch
    /// of the download step. A user who deliberately chose Local must not finish onboarding with a
    /// cloud model still selected — Skip persists nothing, so treating a cloud selection as
    /// "serviceable" let that user complete the wizard and keep sending audio to a provider after
    /// asking for offline transcription (Codex diff review round 4; my earlier version returned true
    /// for cloud and a test enshrined it).</para>
    ///
    /// <para><b>This gates whether "Skip download for now" is offered at all</b> (ONB-1 diff review,
    /// Codex round 2). The state is reachable through the SUPPORTED settings-import path, not just
    /// hand edits: <c>SelectedModelName</c> is exported and imported verbatim, arbitrary strings pass
    /// validation, and import runs only <c>LocalModelMigration</c>, which rewrites retired LOCAL
    /// names — so an older backup carrying a retired CLOUD name survives it. Before ONB-1 such a
    /// rerun opened on the cloud card, where an explicit tap repaired the selection; opening on local
    /// made Skip the natural exit and would have carried the dead name to the end of the wizard.
    /// Suppressing Skip closes that without inventing the replacement-selection policy the Skip
    /// comment defers — the user still has Download in front of them and Back to choose cloud.</para>
    ///
    /// <para>Deliberately NOT a check for "is it downloaded": that is what the branch above already
    /// asks, and conflating the two would stop offering Skip to the users it exists for.</para>
    ///
    /// <para><b>Catalogue membership is not enough — the runtime has to be able to RUN it</b> (Codex
    /// diff review round 3). A Parakeet selection on a machine or build where sherpa-onnx is
    /// unavailable is exactly as dead as an unknown name: <c>ParakeetLocalRuntime</c> answers
    /// <c>PrepareOutcome.Unavailable</c> and the recording fails. Whisper rows are always serviceable
    /// (whisper.cpp ships with the app), so availability is asked of Parakeet rows only, keyed on the
    /// row's own <see cref="LocalRuntimeKind"/> rather than its name — the same rule the local-runtime
    /// seam uses, so a future non-Whisper engine has to opt in here rather than inherit a pass.</para></summary>
    internal static bool PersistedLocalSelectionIsServiceable(string? persistedModel, bool parakeetAvailable)
    {
        // Only LOCAL catalogue rows live in PredefinedModels, so a cloud name finds nothing here and
        // answers false. That is the point, not an oversight: the gate is in the LOCAL branch, so a
        // persisted cloud model must never authorize skipping local setup.
        var row = PredefinedModels.Models
            .FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, persistedModel));
        if (row is null)
            return false;

        // Explicit and FAIL-CLOSED per runtime. A `!= Parakeet` test would hand every FUTURE engine a
        // pass on the strength of not being Parakeet, which is the opposite of the opt-in this comment
        // claims (Codex diff review round 4 caught exactly that).
        return row.Runtime switch
        {
            LocalRuntimeKind.Whisper => true,          // whisper.cpp ships with the app
            LocalRuntimeKind.Parakeet => parakeetAvailable,
            _ => false,                                 // a new engine opts in HERE, deliberately
        };
    }

    /// <summary>Step 4's local-card description. Shares <see cref="RecommendedLocalModelFor"/> and
    /// <see cref="FormatSize"/> with step 5's <c>BuildLocalDetailPanel</c>, so the mode-choice card
    /// and the download screen cannot print different sizes — which is exactly what happened while
    /// this string carried a hardcoded "~260 MB" and the next screen offered Parakeet at 670 MB.
    ///
    /// <para>Internal for the same reason as <see cref="InitialUseCloud"/>: the test asserts the
    /// rendered sentence against the resolvers, so the pin is "both screens agree" rather than a
    /// re-implementation of the arithmetic.</para></summary>
    internal static string LocalOptionDescription(bool parakeetAvailable, string? selectedLanguage) =>
        "Audio stays on this PC. Downloads a model "
        + $"({FormatSize(RecommendedLocalModelFor(parakeetAvailable, selectedLanguage))}).";

    /// <summary>The two cards step 4 offers.</summary>
    internal enum TranscriptionChoiceCard
    {
        Local,
        Cloud
    }

    /// <summary>The order step 4 RENDERS its two cards in. Local first (ONB-1).
    ///
    /// <para>This is data rather than two literal <c>Children.Add</c> calls for one reason: the page
    /// cannot be constructed in a unit test, so without a seam the card's entire headline behaviour
    /// ("local first") was unpinned and a future edit could swap it back with the suite still green
    /// (Codex diff review). Reordering this array is now the only way to change what the user sees,
    /// and a test asserts what it says.</para></summary>
    internal static readonly TranscriptionChoiceCard[] ChoiceCardOrder =
        [TranscriptionChoiceCard.Local, TranscriptionChoiceCard.Cloud];

    /// <summary>
    /// Which local model the "Download Local Model" step is really about: the persisted selection
    /// when it names a local catalogue row, otherwise the recommendation.
    ///
    /// <para>Pure and <c>internal</c> so it is testable — Codex's second diff review noted the
    /// corrected resolution was unpinned, and it is the part that decides whether the language note
    /// fires at all.</para>
    ///
    /// <para>Exists because onboarding is not only a first-run flow: it can be relaunched over an
    /// existing configuration, and the "Skip download for now" path deliberately keeps whatever is
    /// already selected. Anything describing "the model you are about to use" therefore has to ask
    /// what IS selected, not what is recommended — otherwise a user already on Parakeet with
    /// Chinese pinned is told nothing.</para>
    ///
    /// <para>A CLOUD selection resolves to null and falls back, because this step only runs once the
    /// user has chosen local. Case-insensitive: the runtime seam resolves that way and a persisted
    /// value can carry any casing from an import or a hand edit.</para>
    /// </summary>
    internal static TranscriptionModelInfo ResolveOnboardingLocalModel(
        string? persistedSelection, bool parakeetAvailable, string? selectedLanguage)
    {
        var recommended = RecommendedLocalModelFor(parakeetAvailable, selectedLanguage);
        if (string.IsNullOrWhiteSpace(persistedSelection)) return recommended;

        return PredefinedModels.Models.FirstOrDefault(
            m => string.Equals(m.Name, persistedSelection, StringComparison.OrdinalIgnoreCase))
            ?? recommended;
    }

    /// <summary>
    /// The local model onboarding recommends — <b>Parakeet since 2026-08-04 (owner instruction),
    /// falling back to Whisper Small on a machine that cannot run it.</b>
    ///
    /// <para>No longer a const, and the reason is the fallback: Parakeet is unusable behind the
    /// <c>-p:ParakeetEnabled=false</c> build lever, below the SSE2 CPU floor, and in a NATIVE arm64
    /// process — which we do not ship, so ARM64 machines running the x64 build under emulation DO
    /// get Parakeet (see <c>DefaultLocalModel</c>).
    /// Recommending it there would download 670 MB and then fail to load, because
    /// <c>PrepareOutcome.Unavailable</c> only arrives after the bytes are on disk — which is
    /// precisely why <c>IsAvailable</c> exists as a question separate from <c>CanServe</c>, and why
    /// it is asked HERE rather than at prepare time.</para>
    ///
    /// <para>Availability is a PARAMETER, not a lookup: it is read once in the constructor (a
    /// CPU/build-flag probe, not I/O) and threaded through, which keeps these resolvers pure and
    /// lets a test drive both branches — including the unavailable one, which cannot be reproduced
    /// on the machine this is developed on.</para>
    ///
    /// <para>Internal so <c>ModelsPageTests</c> can pin BOTH branches against the catalogue: the
    /// resolver below uses <c>Single()</c>, so a name absent from the catalogue is a first-run
    /// crash rather than a fallback — which is exactly how the dropped <c>.en</c> rows nearly
    /// shipped a crash (recorded above).</para></summary>

    internal static string RecommendedLocalModelName(bool parakeetAvailable, string? selectedLanguage) =>
        DefaultLocalModel.Resolve(parakeetAvailable, selectedLanguage);

    /// <summary>
    /// Which picker row a PERSISTED language value selects, and what the combo should display.
    ///
    /// <para>Pure, and extracted for exactly one reason: reverting the case-insensitive comparison
    /// to <c>==</c> left every test green (Codex diff review r4). A WinUI page is not
    /// unit-constructible, so behaviour that lives only in <c>BuildLanguageStep</c> cannot be pinned
    /// at all — the same reason <c>ResolveOnboardingLocalModel</c> and
    /// <c>RecommendedLocalModelName</c> are already static helpers here.</para>
    ///
    /// <para>Case-INSENSITIVE because a persisted value comes back however an import or hand edit
    /// left it. The caller adopts the returned <c>Code</c> so the state matches what is displayed;
    /// an imported <c>"JA"</c> otherwise showed "Auto-detect" while the state kept <c>"JA"</c>, and
    /// Continue then persisted a language the screen never showed.</para>
    ///
    /// <para>An UNLISTED code is KEPT and SHOWN, as a synthetic row labelled with the code itself
    /// (<c>yue (imported)</c>). The value survives and the screen tells the truth about it.</para>
    ///
    /// <para><b>Two earlier versions were each wrong, in opposite directions, and both were caught.</b>
    /// The first returned <c>null</c> and left the value alone while displaying "Auto-detect" — the
    /// screen said one thing and Continue persisted another (r8). The second coerced it to
    /// <c>auto</c>, which agreed with the screen but ERASED a valid preference: the picker's 99 codes
    /// are not the limit of what whisper.cpp accepts, which is exactly why
    /// <c>ModelLanguageSupport.SupportedCodesFor</c> refuses to derive a negative claim from that
    /// list, and <c>yue</c> is the repo's own worked example (r9). Showing it resolves both: nothing
    /// is hidden and nothing is lost.</para>
    ///
    /// <para>The label is deliberately the raw code — we have no display name for something outside
    /// the catalogue, and inventing one would be a second fabrication.</para>
    /// </summary>
    internal static (string Code, string Display) ResolvePersistedLanguage(
        IReadOnlyList<(string Code, string Display)> languages, string? persisted)
    {
        foreach (var l in languages)
            if (string.Equals(l.Code, persisted, StringComparison.OrdinalIgnoreCase))
                return (l.Code, l.Display);

        // Nothing to preserve — a blank persisted value is genuinely "no choice", not a choice we
        // cannot render.
        if (string.IsNullOrWhiteSpace(persisted)) return ("auto", "Auto-detect");

        if (LanguageSet.IsSet(persisted)) // LNG-1: "My languages" chosen on Models
            return (LanguageSet.Normalize(persisted), ModelManagementViewModel.GetLanguageDisplayName(persisted));

        return (persisted, $"{persisted} (imported)");
    }

    /// <summary>
    /// The language picker's row set, and the ONLY way to turn a selected row INDEX back into a
    /// language code.
    ///
    /// <para><b>A type rather than two helpers, and that is the whole point.</b> The defect it closes
    /// was two lists: the synthetic <c>yue (imported)</c> row went straight into
    /// <c>ComboBox.Items</c> while <c>SelectionChanged</c> looked selections up in the CATALOGUE
    /// list, so reselecting the synthetic row found no match and <c>_selectedLanguage</c> silently
    /// kept the previous selection while the combo displayed the imported code (Codex diff review
    /// r10). Fixing that by passing the combined list to both sites left the same mistake one edit
    /// away — the catalogue list is still in scope at the call site, and a test that repeats the
    /// lookup itself cannot notice a handler that reverts to it (Codex r11, Kimi r11 independently).
    /// Owning both operations here means the population and the lookup CANNOT disagree, because
    /// neither caller gets to choose a list.</para>
    ///
    /// <para>Membership is decided on the CODE, not the display string (Kimi r11). The synthetic row
    /// exists precisely because the code is absent from the catalogue, so the code is what the
    /// question is about; two catalogue rows sharing a display name would otherwise suppress a
    /// genuinely unlisted code's row.</para>
    ///
    /// <para><b>Case-INSENSITIVE, and the reason is narrower than "to match
    /// <see cref="ResolvePersistedLanguage"/>" (Kimi r13 asked; the first answer was vaguer than the
    /// truth).</b> For a code the catalogue HAS, the resolver returns that row's own <c>Code</c>
    /// verbatim, so the comparison would match under any comparer. For a code it does NOT have,
    /// nothing matches under any comparer. The one branch where casing can actually differ is the
    /// BLANK one, which returns a hardcoded <c>"auto"</c> rather than a catalogue value — so a
    /// catalogue that ever spelled its auto-detect row <c>"Auto"</c> would, under an ordinal
    /// comparer, find no match and append a SECOND auto-detect row. Pinned by
    /// <c>ADifferentlyCasedAutoRow_IsNotDuplicated</c>.</para>
    /// </summary>
    internal sealed class LanguageComboRows
    {
        private readonly IReadOnlyList<(string Code, string Display)> _rows;

        internal LanguageComboRows(
            IReadOnlyList<(string Code, string Display)> languages, (string Code, string Display) resolved)
        {
            var existing = -1;
            for (var i = 0; i < languages.Count; i++)
                if (string.Equals(languages[i].Code, resolved.Code, StringComparison.OrdinalIgnoreCase))
                {
                    existing = i;
                    break;
                }

            if (existing >= 0)
            {
                _rows = languages;
                ResolvedIndex = existing;
            }
            else
            {
                _rows = [.. languages, resolved];
                ResolvedIndex = languages.Count;
            }
        }

        /// <summary>What the combo shows, in order. The population loop's only source.</summary>
        internal IEnumerable<string> Displays => _rows.Select(r => r.Display);

        /// <summary>Which row the persisted value resolved to — what the combo must start on.</summary>
        internal int ResolvedIndex { get; }

        /// <summary>
        /// The code behind the row at <paramref name="index"/>, or <c>null</c> when the index names no
        /// row — which a caller must treat as "leave the current selection alone", never as a code.
        ///
        /// <para><b>By INDEX, not by display string, and that distinction is a fixed defect rather
        /// than a preference.</b> The first version looked selections up by display text and returned
        /// the FIRST row carrying it — so with the very collision this class claims to support (a
        /// catalogue row rendering identically to the synthetic one), selecting the synthetic
        /// <c>yue (imported)</c> row returned the OTHER row's code. The row was present and
        /// unselectable, which is worse than the hidden-preference defect it was added to fix, and
        /// the collision test asserted only the row COUNT so it never noticed (Codex diff review
        /// r12).</para>
        ///
        /// <para>The combo is populated from <see cref="Displays"/> in order and holds plain strings,
        /// so its <c>SelectedIndex</c> IS this index. Deliberately not a data-object
        /// <c>ItemTemplate</c>, which would also carry identity: plain strings are what the repo's
        /// WinUI 3 rules push every ComboBox toward, and an index needs no template at all.</para>
        /// </summary>
        internal string? CodeAt(int index)
            => index >= 0 && index < _rows.Count ? _rows[index].Code : null;
    }

    internal static TranscriptionModelInfo RecommendedLocalModelFor(
        bool parakeetAvailable, string? selectedLanguage) =>
        PredefinedModels.Models.Single(
            m => m.Name == RecommendedLocalModelName(parakeetAvailable, selectedLanguage));

    /// <summary>LNG-4: the picker code for the Windows display language on a first setup still on the default "auto"; otherwise null.</summary>
    internal static string? WindowsLanguageSuggestion(bool firstSetup, string? persisted, string? windowsLanguage)
    {
        if (!firstSetup || !string.Equals(persisted, "auto", StringComparison.OrdinalIgnoreCase)) return null;
        // Windows names three picker languages differently (Whisper's codes).
        windowsLanguage = windowsLanguage?.ToLowerInvariant() switch
        {
            "nb" => "no",
            "fil" => "tl",
            "jv" => "jw",
            _ => windowsLanguage,
        };
        return ModelManagementViewModel.SupportedLanguages.FirstOrDefault(code =>
            !string.Equals(code, "auto", StringComparison.OrdinalIgnoreCase)
            && string.Equals(code, windowsLanguage, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>LNG-4: the line under the language picker, or null when there is nothing to say.</summary>
    internal static string? LanguageStepHint(string? selected, string? windowsLanguage, bool parakeetAvailable)
    {
        if (string.Equals(selected, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var model = RecommendedLocalModelFor(parakeetAvailable, "auto");
            var coverage = ModelRatings.LanguagesFor(model.Name);
            return coverage is null ? null : $"Auto-detect with {model.DisplayName} covers {coverage}.";
        }
        return windowsLanguage is not null && string.Equals(selected, windowsLanguage, StringComparison.OrdinalIgnoreCase)
            ? "Suggested from your Windows display language."
            : null;
    }

    /// <summary>
    /// Why this model is the recommendation — one clause, the same for both engines since ONB-4.
    ///
    /// <para><b>The Parakeet branch is gone by OWNER DECISION (2026-08-05, UAT §91.2), reversing the
    /// restriction this method existed to enforce.</b> It used to say "for its speed" for Parakeet and
    /// reserve "best balance of speed and accuracy" for Whisper Small, because <c>ModelRatings</c>
    /// measured Parakeet's accuracy on this hardware on 2026-08-30 (15.3% WER, best of any local
    /// model on the owner's own corpus), which agrees with what the owner already reported from
    /// use — the note below predates the measurement and is kept because it is what prompted it.
    /// Owner, from use: <i>"I've
    /// been using Parakeet now for a while and it is very accurate. We can absolutely say it's the
    /// best balance of speed and accuracy."</i> Their call to make.</para>
    ///
    /// <para><b>What the claim rests on, as of 2026-08-30: a measurement.</b> Parakeet scored
    /// 15.3% WER on the owner's own 56-clip corpus — the best of any LOCAL model, ahead of Whisper
    /// Medium's 17.0% and of four paid cloud rows — so the comparative claim against Whisper Small
    /// (19.9%) is measured rather than carried. It rested on an Open ASR Leaderboard judgement
    /// until that date, which is what the sentence above used to say. The measurement is of the
    /// GGUF bundle that ships by default; under the <c>PcppEnabled=false</c> kill switch the
    /// sherpa bundle ships instead and carries the star by the same-weights anchoring rule, not by
    /// its own measurement.</para>
    ///
    /// <para>"for your chosen language" is the second half of the same owner decision: the
    /// recommendation is already language-derived (<see cref="DefaultLocalModel.Resolve"/> falls back
    /// to Whisper where Parakeet lacks the language), so the sentence now says so instead of implying
    /// one model is best in general. The parameter stays for the shared signature and because a future
    /// per-engine clause would need it again.</para>
    /// </summary>
    /// <param name="selectedLanguage">
    /// The pinned language, so the clause can DROP its language half when nothing claims to support
    /// that value.
    ///
    /// <para><b>ONB-5 r3 (Codex):</b> the note was taught to refuse a download promise it could not
    /// back — <see cref="ModelLanguageSupport.CanRecognise"/> requires positive evidence — but this
    /// sentence, two lines above it on the same screen, still said "for your chosen language" for an
    /// imported <c>"made-up"</c>. The composer ended up stricter than the screen it sits on. Fixed
    /// here rather than deferred to a card, per the owner rule of 2026-08-06.</para>
    /// </param>
    /// <remarks>
    /// <paramref name="selectedLanguage"/> is deliberately NOT optional. A default made omission
    /// compile, so the language claim could silently return — and a source-text test is a weak guard
    /// against that compared with the compiler refusing it outright (Codex diff review r6).
    /// </remarks>
    internal static string RecommendationReason(
        TranscriptionModelInfo model, string? selectedLanguage)
        => ModelLanguageSupport.CanRecognise(model, selectedLanguage)
            ? "for the best balance of speed and accuracy for your chosen language"
            // No positive evidence for this language — the speed/accuracy half is still true and
            // sourced (TRN-3's stars), so only the language claim is dropped. Saying less is the
            // honest option; saying nothing would delete a defensible recommendation.
            : "for the best balance of speed and accuracy";

    /// <summary>Download size as onboarding prints it — MB, no decimals, matching the copy's tone.
    /// Derived from the catalogue's exact byte count so it cannot drift from what is downloaded.
    /// A no-break space keeps "MB" on the number's line when the text wraps (owner, 2026-10-13).</summary>
    private static string FormatSize(TranscriptionModelInfo model) =>
        $"{model.FileSizeBytes / 1_000_000} MB";

    private void BuildLocalDetailPanel(StackPanel panel)
    {
        var recommended = RecommendedLocalModel;
        var modelName = recommended.Name;
        var displayName = recommended.DisplayName;

        var infoText = new TextBlock
        {
            // The reason clause and what authorises it live on RecommendationReason (ONB-4). The size
            // sits beside the name, not at the end, where a wrap left "MB)." alone on a line.
            Text = $"{displayName} ({FormatSize(recommended)}) is recommended {RecommendationReason(recommended, _selectedLanguage)}.",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        panel.Children.Add(infoText);

        var downloaded = _downloader.GetDownloadedModels();
        // Case-insensitive: List.Contains is ordinal, so an on-disk "GGML-SMALL.bin" would read as
        // "not downloaded" and onboarding would offer to fetch a model that is already there.
        var hasRecommended = downloaded.Contains(modelName, ModelDiskReconciliation.NameComparer);

        if (hasRecommended)
        {
            panel.Children.Add(new TextBlock
            {
                // DISPLAY name, never the catalogue id (UI-2, owner rule 2026-08-05 §91.4: "we should
                // never use technical file names for the models ... Except for in the logs where it
                // matters"). This line and the inventory sentence ONB-4 deleted below were the two
                // live leaks; `displayName` is the same row's friendly name, already resolved above.
                Text = $"Model already downloaded: {displayName}",
                FontSize = 14,
                Foreground = AppTheme.Brush(AppTheme.AccentGreenText),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });

            // In place, never LoadModels: rebuilding the rows would orphan a row whose download is
            // running (the Downloads card and the stopped row find rows by name, the Models page
            // holds the instances).
            _speechModels.PersistSelectionWithoutLoading(modelName);
            _speechModels.RefreshDownloadedState();

            // Continue button added via AddButtonRow by caller
        }
        else
        {
            // ONB-4b DELETED the inventory sentence that stood here — "You have Parakeet but not
            // ggml-small-q8_0." Owner, UAT 2026-08-05: "the user doesn't care". It was also the second
            // of UI-2's two raw-id leaks, so removing it closed both at once. Do not reinstate it: the
            // user is being offered a download, and which OTHER models they happen to hold is not
            // information that helps them decide.
            //
            // The download runs on the Models page's view model, not on this page (owner, 2026-10-17):
            // it carries on when the user moves on or finishes setup, the Downloads card shows its
            // progress and Cancel here and on Home, and the step rebuilds when it starts, ends or
            // fails (WatchSpeechRow). The model is selected when its download starts, as Express does.
            var row = _speechModels.Models.FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, modelName));
            WatchSpeechRow(row);

            if (row is { IsDownloading: true })
            {
                var card = new DownloadsCard(title: null,
                    include: key => ModelDiskReconciliation.IsSameModel(key, modelName), showStopped: false);
                card.Element.Margin = new Thickness(0, 8, 0, 0);
                panel.Children.Add(card.Element);
                return;
            }

            var downloadBtn = AppTheme.CreateAccentButton($"Download {displayName} ({FormatSize(recommended)})");
            downloadBtn.HorizontalAlignment = HorizontalAlignment.Center;
            downloadBtn.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(downloadBtn);

            // The last attempt's failure, as the view model words it (a Cancel leaves none).
            if (!string.IsNullOrEmpty(row?.ErrorMessage))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = row.ErrorMessage,
                    Foreground = AppTheme.Brush(AppTheme.FailureText),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            downloadBtn.Click += (_, _) =>
            {
                if (row is null)
                {
                    Logger.Warning("Onboarding: no Models row for the recommended model; download not started");
                    return;
                }
                _selectionBeforeSpeechDownload = _settings.GetString(AppDefaults.SelectedModelName, "");
                _speechModels.PersistSelectionWithoutLoading(modelName);
                _ = _speechModels.DownloadModelAsync(row);
                // Refused before it started (an update being applied, a runtime that cannot run here):
                // no IsDownloading change will come, so the selection goes back now.
                if (row is { IsDownloading: false, IsDownloaded: false })
                    RestoreSelectionBeforeSpeechDownload(row);
                RebuildSpeechStep();
            };
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Step 6: AI Enhancement
    // ────────────────────────────────────────────────────────────────

    private void BuildAiEnhancementStep()
    {
        var enhancement = App.Services.GetRequiredService<Services.AIEnhancement.AIEnhancementService>();

        AddStepHeader("AI Enhancement (optional)",
            "Improve transcriptions with AI or generate images by voice.");

        // ── Provider config panel (shown when toggle is on) ──
        var configPanel = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        BuildEnhancementProviderPanel(configPanel, enhancement);

        // ── Toggle ──
        var currentEnabled = _settings.GetBool(AppDefaults.AiEnhancementEnabled, false);
        if (currentEnabled) configPanel.Visibility = Visibility.Visible;

        var toggleSetting = AppTheme.CreateToggleSetting(
            "Enable AI Enhancement",
            "Clean up transcriptions with AI. You can also set up image generation here.",
            currentEnabled,
            isOn =>
            {
                _settings.SetBool(AppDefaults.AiEnhancementEnabled, isOn);
                configPanel.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
            });
        _contentPanel.Children.Add(toggleSetting);
        _contentPanel.Children.Add(configPanel);

        // ── Buttons ──
        var continueBtn = AppTheme.CreateAccentButton("Continue");
        continueBtn.Click += async (_, _) =>
        {
            // Validate any unsaved keys before proceeding. Run ALL validators in one pass (don't
            // short-circuit on the first failure), so a key that fails validation on one provider
            // still lets the other provider's key be saved in the same click. (An EMPTY box with no
            // saved key passes straight through — see the validator: there is no "press again"
            // guard on this step any more; the cloud-transcription step keeps its own. This comment
            // described that guard until 2026-09-13, and the Done card's copy was written against it.)
            if (_enhancementKeyValidators != null)
            {
                var inputAtStart = _keyInputGeneration;
                bool allOk = true;
                foreach (var validate in _enhancementKeyValidators)
                {
                    if (!await validate())
                        allOk = false;
                }
                // A provider or key changed while the other row was checked: check it next press.
                if (!allOk || inputAtStart != _keyInputGeneration)
                    return; // a validator blocked (e.g. just-armed no-key warning) — don't proceed
            }
            ShowStep(7);
        };
        AddButtonRow(CreateBackButton(), continueBtn);
    }

    private void BuildEnhancementProviderPanel(StackPanel panel, Services.AIEnhancement.AIEnhancementService enhancement)
    {
        var allProviders = new[] {
            Services.AIEnhancement.AIProvider.OpenAI,
            Services.AIEnhancement.AIProvider.Anthropic,
            Services.AIEnhancement.AIProvider.Gemini,
            Services.AIEnhancement.AIProvider.Groq,
            Services.AIEnhancement.AIProvider.Mistral,
            Services.AIEnhancement.AIProvider.OpenRouter,
            Services.AIEnhancement.AIProvider.Cerebras
        };
        var imageProviders = new[] {
            Services.AIEnhancement.AIProvider.OpenAI,
            Services.AIEnhancement.AIProvider.Gemini,
            Services.AIEnhancement.AIProvider.OpenRouter
        };

        var signupUrls = new Dictionary<Services.AIEnhancement.AIProvider, string>
        {
            [Services.AIEnhancement.AIProvider.OpenAI] = "https://platform.openai.com/api-keys",
            [Services.AIEnhancement.AIProvider.Anthropic] = "https://console.anthropic.com/settings/keys",
            [Services.AIEnhancement.AIProvider.Gemini] = "https://aistudio.google.com/apikey",
            [Services.AIEnhancement.AIProvider.Groq] = "https://console.groq.com/keys",
            [Services.AIEnhancement.AIProvider.Mistral] = "https://console.mistral.ai/api-keys",
            [Services.AIEnhancement.AIProvider.OpenRouter] = "https://openrouter.ai/settings/keys",
            [Services.AIEnhancement.AIProvider.Cerebras] = "https://cloud.cerebras.ai",
        };

        // ── Text enhancement: the built-in models first, then a cloud provider (2026-10-04) ──
        // Which card is in use is read from the STORED provider: nothing stored (a new install)
        // marks neither, and setup's finish then starts the install on the built-in models.
        Services.AIEnhancement.AIProvider? StoredTextProvider()
            => Enum.TryParse<Services.AIEnhancement.AIProvider>(_settings.GetString(AppDefaults.AiProvider, ""), out var stored)
                ? stored : null;

        var builtInActive = AppTheme.CreateActiveBadge();
        var cloudActive = AppTheme.CreateActiveBadge();
        Action clearCloudChoice = () => { };
        Action refreshBuiltInRows = () => { };
        // What the cloud card's Provider box shows: the stored cloud provider at first, then each pick;
        // null once a built-in model empties it. The card is marked only while it shows what is in use.
        Services.AIEnhancement.AIProvider? shownCloud =
            StoredTextProvider() is { } initial && Array.IndexOf(allProviders, initial) >= 0 ? initial : null;
        void ApplyActive()
        {
            // What dictations use: the active prompt's provider override first (Codex diff r1).
            // Nothing stored marks neither card, and a cloud provider without a key is not marked.
            var inUse = StoredTextProvider() is null ? (Services.AIEnhancement.AIProvider?)null : enhancement.ActiveTextProvider();
            var card = ActiveTextCard.Resolve(inUse, shownCloud,
                requiresKey: inUse is { } r && enhancement.RequiresApiKey(r),
                hasKey: inUse is { } k && _apiKeys.HasApiKey(k.ToString().ToLowerInvariant()));
            builtInActive.Visibility = card == ActiveTextCardKind.BuiltIn ? Visibility.Visible : Visibility.Collapsed;
            cloudActive.Visibility = card == ActiveTextCardKind.Provider ? Visibility.Visible : Visibility.Collapsed;
        }

        if (Services.AIEnhancement.LocalEngine.OnThisPcAvailability.IsOffered && _enhancementModels.LocalModels is { } localModels)
        {
            void UseBuiltIn(string id)
            {
                enhancement.SelectedProvider = Services.AIEnhancement.AIProvider.OnThisPc;
                enhancement.SelectedModel = id;
                enhancement.SyncOnThisPcResidency();
                clearCloudChoice();
                shownCloud = null;
                ApplyActive();
                refreshBuiltInRows();
            }

            // Refresh only (the row then shows Select): this closure outlives Finish, which alone decides what setup ends on (ONB-14).
            void RefreshAfterDownload(string? downloadedId)
            {
                // The service directly, never the shared view model's refresh: setup writes the
                // service, so that view model can still hold an older provider and would heal its
                // model selection into whatever provider setup stored (self-review: a llama id
                // written as the cloud provider's model).
                enhancement.InvalidateModelLists(Services.AIEnhancement.AIProvider.OnThisPc);
                enhancement.SyncOnThisPcResidency();
                refreshBuiltInRows();
            }

            var rowsHost = new StackPanel();
            // Rebuilt while this step is the wizard's current one, read from the step itself (ONB-10):
            // ShowStep moves this step into its cache wrapper while it is already on screen, and that
            // move's Unloaded arrives after its Loaded, so a flag kept from the two ended false with
            // the rows showing and every rebuild was skipped. Off this step nothing rebuilds: a
            // finished setup leaves the page on its last step, so its rows stop re-watching
            // downloads started later on the AI page (a finished one would be taken into use here).
            // The user asked for the full list where setup had no model to offer (LAI-19).
            var showAllBuiltIn = false;
            void RebuildRows()
            {
                if (_step != AiEnhancementStepIndex) return;
                rowsHost.Children.Clear();
                // In use: the stored selection, or the active prompt's own model (Codex diff r1).
                bool InUse(string id) => (StoredTextProvider() == Services.AIEnhancement.AIProvider.OnThisPc
                                          && string.Equals(enhancement.SelectedModel, id, StringComparison.Ordinal))
                                         || string.Equals(enhancement.ActiveBuiltInModel(), id, StringComparison.Ordinal);
                rowsHost.Children.Add(LocalModelsSection.Build(localModels, LocalHardwareProfile.Read(),
                    id => StoredTextProvider() == Services.AIEnhancement.AIProvider.OnThisPc
                          && string.Equals(enhancement.SelectedModel, id, StringComparison.Ordinal),
                    UseBuiltIn,
                    _enhancementModels.OnThisPc,
                    RefreshAfterDownload,
                    () => DispatcherQueue.TryEnqueue(RebuildRows),
                    setupInUse: showAllBuiltIn ? null : InUse,
                    whenSetupOffersNothing: () => DisclosureLink("Show all models", 12, _ =>
                    {
                        showAllBuiltIn = true;
                        RebuildRows();
                    })));
            }
            refreshBuiltInRows = RebuildRows;
            rowsHost.Loaded += (_, _) => RebuildRows();

            var builtInCard = new StackPanel { Spacing = 12 };
            builtInCard.Children.Add(AppTheme.CreateCardTitle(Services.AIEnhancement.AIProviderDisplay.OnThisPcLabel, builtInActive));
            builtInCard.Children.Add(new TextBlock
            {
                Text = "Run on this PC. Your text stays here.",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap
            });
            builtInCard.Children.Add(rowsHost);
            // Every section has the same shape — title and one line OUTSIDE, the controls in a card
            // below — and the two text choices are split by an "or", which says they are
            // alternatives (owner, 2026-10-13: the built-in models sat bare while the cloud provider
            // sat in a card, and the image card read as a third choice). Each model row is already
            // its own card, as on the Models page.
            panel.Children.Add(builtInCard);
            panel.Children.Add(OrDivider());
        }

        var cloudSection = new StackPanel { Spacing = 12 };
        cloudSection.Children.Add(AppTheme.CreateCardTitle("Cloud provider", cloudActive));
        cloudSection.Children.Add(new TextBlock
        {
            Text = "Your text is sent to the provider you choose.",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap
        });
        var textCard = new StackPanel { Spacing = 10 };

        // Only pre-select a provider the user previously chose from this list.
        var textProviderInit = StoredTextProvider() is { } tp && Array.IndexOf(allProviders, tp) >= 0 ? tp : (Services.AIEnhancement.AIProvider?)null;

        // A cloud provider is stored only once it has a key — picked without one, it is shown so a
        // key can be entered, and whatever was in use stays in use (the AI Enhancement page's rule).
        // Storing it keyless marked it "Active" and kept a new install off the built-in models.
        void UseCloud(Services.AIEnhancement.AIProvider provider)
        {
            enhancement.SelectedProvider = provider;
            enhancement.SyncOnThisPcResidency();
            ApplyActive();
            refreshBuiltInRows();
        }
        var validateTextKey = BuildProviderKeyRow(textCard, allProviders, signupUrls, textProviderInit,
            provider =>
            {
                shownCloud = provider;
                if (_apiKeys.HasApiKey(provider.ToString().ToLowerInvariant()))
                    UseCloud(provider);
                else
                    ApplyActive(); // the box no longer shows the provider in use
            },
            out clearCloudChoice,
            isImageModels: false,
            onKeySaved: UseCloud);
        ApplyActive();
        cloudSection.Children.Add(AppTheme.CreateCard(textCard));
        panel.Children.Add(cloudSection);

        // ── Image generation: its own section, set apart from the text choice above ──
        var imageSection = new StackPanel { Spacing = 12, Margin = new Thickness(0, 24, 0, 0) };
        imageSection.Children.Add(new TextBlock
        {
            Text = "Image generation",
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary)
        }.AsHeading(2));
        imageSection.Children.Add(new TextBlock
        {
            Text = "Describe an image by voice. Images are placed on your clipboard.",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap
        });
        var imageCard = new StackPanel { Spacing = 10 };

        var rawImageProvider = _settings.GetString(AppDefaults.AiImageProvider, "");
        Services.AIEnhancement.AIProvider? imageProviderInit =
            !string.IsNullOrEmpty(rawImageProvider) && Enum.TryParse<Services.AIEnhancement.AIProvider>(rawImageProvider, out var ip) ? ip : null;

        // ENH-47: the image key has its own slot, so saving it leaves the text choice alone.
        var validateImageKey = BuildProviderKeyRow(imageCard, imageProviders, signupUrls, imageProviderInit,
            provider => enhancement.SelectedImageProvider = provider,
            out _,
            isImageModels: true);
        imageSection.Children.Add(AppTheme.CreateCard(imageCard));
        panel.Children.Add(imageSection);

        // Store validators so the Continue button can trigger them
        _enhancementKeyValidators = [validateTextKey, validateImageKey];
    }

    /// <summary>A thin rule with "or" in the middle: the two text-enhancement choices are alternatives.</summary>
    private static Grid OrDivider()
    {
        var grid = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Border Rule(int column)
        {
            var rule = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Background = AppTheme.Brush(AppTheme.CardBorderColor),
            };
            Grid.SetColumn(rule, column);
            return rule;
        }
        var label = new TextBlock
        {
            Text = "or",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(Rule(0));
        grid.Children.Add(label);
        grid.Children.Add(Rule(2));
        return grid;
    }

    /// <summary>
    /// Returns a validation function: saves any unsaved key, returns true if OK to proceed.
    /// <paramref name="clearSelection"/> empties the provider combo — the text card's, when a
    /// built-in model is chosen instead. <paramref name="onKeySaved"/> runs once a key is saved for
    /// the provider the row still shows.
    /// </summary>
    private Func<Task<bool>> BuildProviderKeyRow(
        StackPanel card,
        Services.AIEnhancement.AIProvider[] providers,
        Dictionary<Services.AIEnhancement.AIProvider, string> signupUrls,
        Services.AIEnhancement.AIProvider? currentProvider,
        Action<Services.AIEnhancement.AIProvider> onProviderChanged,
        out Action clearSelection,
        bool isImageModels = false,
        Action<Services.AIEnhancement.AIProvider>? onKeySaved = null)
    {
        // ENH-47: the image card reads and writes the image slot, the text card the shared one.
        string SlotFor(Services.AIEnhancement.AIProvider p) => Helpers.ApiKeySlots.For(p, isImageModels);

        var providerCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Select a provider"
        };
        AppTheme.AllowParentScroll(providerCombo);
        foreach (var p in providers) providerCombo.Items.Add(p.ToString());
        if (currentProvider.HasValue)
            providerCombo.SelectedItem = currentProvider.Value.ToString();
        card.Children.Add(CreateLabeledRow("Provider", providerCombo));

        // Key details panel — hidden until a provider is selected
        var keyDetailsPanel = new StackPanel
        {
            Spacing = 8,
            Visibility = currentProvider.HasValue ? Visibility.Visible : Visibility.Collapsed
        };
        clearSelection = () =>
        {
            providerCombo.SelectedIndex = -1;
            keyDetailsPanel.Visibility = Visibility.Collapsed;
        };

        var signupLink = new HyperlinkButton
        {
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0)
        };
        keyDetailsPanel.Children.Add(WithKeyGuide(signupLink));

        var apiKeyBox = new PasswordBox
        {
            PlaceholderText = "Paste your API key",
            Width = 320
        };
        var (eKeyStatusPanel, SetEnhKeyStatus) = CreateKeyStatusPanel();
        var (lockProviderBox, unlockProviderBox) = CreateProviderBoxLock(providerCombo);
        var saveKeyBtn = AppTheme.CreateCompactButton("Save", isAccent: true);

        var apiKeyRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { AppTheme.WithClearButton(apiKeyBox, isImageModels ? "Clear API key box (images)" : "Clear API key box (text)"), saveKeyBtn }
        };
        keyDetailsPanel.Children.Add(CreateLabeledRow("API key", apiKeyRow));
        keyDetailsPanel.Children.Add(eKeyStatusPanel);

        // ── Model selection ──
        var modelCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Save a valid API key first"
        };
        AppTheme.AllowParentScroll(modelCombo);
        var modelRow = CreateLabeledRow("Model", modelCombo);
        modelRow.Visibility = Visibility.Collapsed;
        keyDetailsPanel.Children.Add(modelRow);

        var enhancement = App.Services.GetRequiredService<Services.AIEnhancement.AIEnhancementService>();

        // Its rows change after a fetch: greyed out until the newest load's rows are in, a
        // superseded load touches nothing, and the rows never change under an open or closing
        // drop-down (ComboDropDownGate).
        var modelLoadGeneration = 0;
        var modelGate = ComboDropDownGate.For(modelCombo);

        void ShowModels(List<string>? models, int generation)
        {
            if (modelGate.TryDefer(() => { if (generation == modelLoadGeneration) ShowModels(models, generation); })) return;
            modelCombo.ItemsSource = models; // one swap; null empties it
            if (models is null) return;
            var currentModel = isImageModels ? enhancement.SelectedImageModel : enhancement.SelectedModel;
            if (!string.IsNullOrEmpty(currentModel) && models.Contains(currentModel))
                modelCombo.SelectedItem = currentModel;
        }

        async Task LoadModelsAsync(Services.AIEnhancement.AIProvider provider, List<string>? prefetchedModels = null)
        {
            var generation = ++modelLoadGeneration;
            modelCombo.IsEnabled = false;
            ShowModels(null, generation);
            modelCombo.PlaceholderText = "Loading models...";
            modelRow.Visibility = Visibility.Visible;
            try
            {
                // Display-ready from the service (modality catalog + provider curation + shared
                // preview/date policy). The prefetched list came from the same call.
                var models = prefetchedModels
                    ?? await enhancement.FetchAvailableModelsAsync(
                        isImageModels
                            ? global::VoiceWink.Services.AIEnhancement.Providers.ModelCatalogQuery.Image
                            : global::VoiceWink.Services.AIEnhancement.Providers.ModelCatalogQuery.Text,
                        showAll: false, providerOverride: provider);
                if (generation != modelLoadGeneration) return;
                ShowModels(models, generation);
                modelCombo.PlaceholderText = models.Count > 0 ? "Select a model" : "No models available";
            }
            catch (Helpers.InvalidApiKeyFormatException ex)
            {
                // ENH-15: a user returning to onboarding with a legacy malformed key otherwise
                // gets only "Failed to load models" — true but unactionable, and the one screen
                // where a stuck first-run user has nowhere else to look. Must precede the bare
                // catch below.
                Logger.Warning("Stored API key for {Provider} has an invalid format: {Verdict}",
                    ex.Provider, ex.Verdict);
                if (generation != modelLoadGeneration) return;
                SetEnhKeyStatus("\uE783", ex.UserMessage, AppTheme.FailureText, true);
                modelCombo.PlaceholderText = "Enter a valid API key";
            }
            catch
            {
                if (generation != modelLoadGeneration) return;
                modelCombo.PlaceholderText = "Failed to load models";
            }
            finally
            {
                if (generation == modelLoadGeneration) modelCombo.IsEnabled = true;
            }
        }

        modelCombo.SelectionChanged += (_, _) =>
        {
            if (modelCombo.SelectedItem is string selectedModel)
            {
                if (isImageModels)
                    enhancement.SelectedImageModel = selectedModel;
                else
                    enhancement.SelectedModel = selectedModel;
            }
        };

        card.Children.Add(keyDetailsPanel);

        void UpdateSignup(Services.AIEnhancement.AIProvider provider)
        {
            if (signupUrls.TryGetValue(provider, out var url))
            {
                signupLink.Content = ApiKeyLinkText.For(provider.ToString());
                signupLink.NavigateUri = new Uri(url);
                signupLink.Visibility = Visibility.Visible;
            }
            else
            {
                signupLink.Visibility = Visibility.Collapsed;
            }
        }

        void UpdateKeyStatus(Services.AIEnhancement.AIProvider provider)
        {
            var providerKey = SlotFor(provider);
            var existingKey = _apiKeys.GetApiKey(providerKey);
            if (!string.IsNullOrEmpty(existingKey))
            {
                apiKeyBox.Password = existingKey;
                SetEnhKeyStatus("\uE73E", "Key saved", AppTheme.AccentGreenText, true);
            }
            else
            {
                apiKeyBox.Password = "";
                SetEnhKeyStatus("", "", AppTheme.TextSecondary, false);
            }
        }

        // The Provider box is locked while a key is checked, but picking a built-in model empties
        // it (clearSelection), so a check can still finish on a row that no longer shows its
        // provider: the key stays that provider's, and the row's key box, status and model list
        // are left alone.
        bool RowShows(Services.AIEnhancement.AIProvider provider)
            => providerCombo.SelectedItem as string == provider.ToString();

        // Shared save-and-validate for both Save button and Continue validator.
        // Returns true if OK to proceed, false if invalid key.
        async Task<bool> SaveAndValidateEnhKeyAsync()
        {
            // ENH-17: declared OUTSIDE the try so the catch-all can tell whether anything was
            // actually written. Inside the try it would be out of scope exactly where it matters.
            var committed = false;
            try
            {
                if (providerCombo.SelectedItem is not string selectedName) return true;
                var idx = Array.FindIndex(providers, p => p.ToString() == selectedName);
                if (idx < 0) return true;
                var provider = providers[idx];
                var providerKey = SlotFor(provider);
                var key = apiKeyBox.Password;

                // An empty box never deletes a saved key in setup (ONB-9); keys are removed on the

                // AI Enhancement page.

                if (string.IsNullOrWhiteSpace(key))

                    return true;

                var previousKey = _apiKeys.GetApiKey(providerKey) ?? "";
                if (key == previousKey)
                {
                    // Already saved — idempotence, not a rollback. The provider is stored here too.
                    onKeySaved?.Invoke(provider);
                    return true;
                }

                // ENH-17: claim AFTER the idempotence check (Kimi review). A path that writes
                // nothing must not burn a generation — pressing Continue with an unchanged key
                // would otherwise supersede a genuinely in-flight cross-surface save, and then
                // commit nothing, so the real save is refused and neither write lands.
                var generation = _apiKeys.BeginKeyWrite(providerKey);

                // Format-check before any network call, matching the funnel's rule and its copy.
                var candidateVerdict = Helpers.ApiKeyFormat.Validate(Helpers.ApiKeyFormat.Normalize(key));
                if (candidateVerdict != Helpers.ApiKeyFormatVerdict.Ok)
                {
                    SetEnhKeyStatus("\uE783", Helpers.ApiKeyFormat.Describe(candidateVerdict), AppTheme.FailureText, true);
                    return false;
                }

                SetEnhKeyStatus("\uE946", "Validating...", AppTheme.TextSecondary, true);

                // ENH-17: nothing is written until validation passes, so there is no temp-save and
                // no rollback. `committed` (declared above the try) keeps the catch-all honest.
                bool isValid = false;
                bool couldNotValidate = false;
                string? uncheckedReason = null;
                List<string>? fetchedModels = null;
                lockProviderBox();
                try
                {
                    var svc = App.Services.GetRequiredService<Services.AIEnhancement.AIEnhancementService>();
                    // The modality query so the image card validates against (and reuses) the
                    // image catalog, not the chat one — otherwise the image combo would reuse a
                    // chat list and show "No models available".
                    var fetched = await svc.ValidateCandidateKeyAsync(
                        provider, key,
                        isImageModels
                            ? global::VoiceWink.Services.AIEnhancement.Providers.ModelCatalogQuery.Image
                            : global::VoiceWink.Services.AIEnhancement.Providers.ModelCatalogQuery.Text,
                        showAll: false, ct: default);
                    fetchedModels = fetched.Models;
                    // A NON-auth failure (geo-block, refused network, outage, timeout) must not read as a bad key —
                    // it previously did, because Error was ignored and RawCount is 0 on failure.
                    // Aligns onboarding with EnhancementViewModel's posture (Codex plan r2).
                    if (fetched.Error != null) { couldNotValidate = true; uncheckedReason = fetched.Error; }
                    else
                    // RawCount, not Models.Count: "the provider returned nothing" is what makes a
                    // key invalid. Judging it on the filtered list lets a filtering rule roll back
                    // a perfectly good key — e.g. a Mistral account whose whole catalog is
                    // curated away would have its key rejected here.
                    isValid = fetched.RawCount > 0;
                }
                catch (HttpRequestException ex) when (Helpers.ApiKeyCheck.IsKeyRefusal(ex.StatusCode))
                {
                    isValid = false;
                }
                catch (Exception) { couldNotValidate = true; }
                finally { unlockProviderBox(); }

                if (isValid || couldNotValidate)
                {
                    // couldNotValidate keeps its shipped posture — a network failure saves the key
                    // rather than punishing a flaky connection — but it is now a DELIBERATE write
                    // through the same commit check, so a clear during the window still wins.
                    if (!_apiKeys.TryCommitApiKey(providerKey, key, generation, out var commitResult))
                    {
                        // FALSE, not true (Codex ENH-17 verification). This is a wizard GATE: a
                        // superseded save knows nothing about whether the newer key is persisted or
                        // valid, so returning true advanced the user past the step on an unknown
                        // state. The newer save sets its own status when it lands; the user can
                        // press Continue again then.
                        Logger.Information("Onboarding key save for {Provider} superseded by a newer write", provider);
                        return false;
                    }
                    if (!commitResult.IsSuccess())
                    {
                        SetEnhKeyStatus("\uE783", "Could not save the key on this device", AppTheme.FailureText, true);
                        return false;
                    }
                    committed = true;
                    if (isImageModels)
                    {
                        // IMG-43: only a key typed here counts; a stored one may be ENH-47's copy of the text key.
                        Services.AIEnhancement.ImageGenerationFeature.Set(_settings, true);
                        ((App)App.Current).RegisterPromptHotkeys();
                    }
                    if (!RowShows(provider)) return true; // the row no longer shows this provider
                    onKeySaved?.Invoke(provider);

                    if (isValid)
                    {
                        SetEnhKeyStatus("\uE73E", "Key valid", AppTheme.AccentGreenText, true);
                        await LoadModelsAsync(provider, fetchedModels); // reuse already-fetched models
                    }
                    else
                    {
                        modelLoadGeneration++; // the shown models, or a load in flight, belong to the previous key
                        modelRow.Visibility = Visibility.Collapsed;
                        SetEnhKeyStatus("\uE7BA", Helpers.ApiKeyCheck.KeySavedText(uncheckedReason), AppTheme.WarningText, true);
                    }
                    return true;
                }

                // Invalid. Nothing was ever written, so there is nothing to restore — the stored
                // key is already whatever it was before this attempt.
                if (!_apiKeys.IsCurrentKeyWrite(providerKey, generation) || !RowShows(provider))
                {
                    // ENH-17 (Codex round 3): a stale REJECTED validation must not repaint a row
                    // a newer save already owns. NOT cosmetic like the "Validating..." label:
                    // restoring the previous password can empty the box, and the next Continue
                    // press then takes the CLEAR branch and DELETES the newer save's good key.
                    // The same holds for a row that no longer shows the checked provider (PR #1142).
                    Logger.Information("Onboarding key rejection for {Provider} superseded", providerKey);
                    return false;
                }
                apiKeyBox.Password = previousKey;
                SetEnhKeyStatus("\uE783",
                    string.IsNullOrEmpty(previousKey) ? "Invalid API key" : "Invalid key rejected — previous key kept",
                    AppTheme.FailureText, true);
                return false;
            }
            catch (Exception ex)
            {
                // ENH-17: this catch-all used to paint a green "Key saved" and return true. Under
                // write-then-validate that was mostly true, because the temp-save had usually
                // landed. With no temp-save it would be a FAIL-OPEN GATE — any stray throw would
                // wave a first-run user past this step with NO key stored (Kimi, ENH-17 plan
                // review). It now reports what actually happened.
                Logger.Warning(ex, "Onboarding enhancement key validation failed");
                if (committed)
                {
                    SetEnhKeyStatus("\uE7BA", "Key saved — models not loaded", AppTheme.WarningText, true);
                    return true;
                }
                SetEnhKeyStatus("\uE783", "Could not save the key — try again", AppTheme.FailureText, true);
                return false;
            }
        }

        saveKeyBtn.Click += async (_, _) => await SaveAndValidateEnhKeyAsync();

        apiKeyBox.PasswordChanged += (_, _) => _keyInputGeneration++;
        providerCombo.SelectionChanged += async (_, _) =>
        {
            _keyInputGeneration++;
            if (providerCombo.SelectedItem is string name &&
                Enum.TryParse<Services.AIEnhancement.AIProvider>(name, out var p))
            {
                onProviderChanged(p);
                UpdateSignup(p);
                UpdateKeyStatus(p);
                keyDetailsPanel.Visibility = Visibility.Visible;
                // Load models if key already exists
                var providerKey = SlotFor(p);
                if (!string.IsNullOrEmpty(_apiKeys.GetApiKey(providerKey)))
                    await LoadModelsAsync(p);
                else
                {
                    modelLoadGeneration++; // a load still in flight for the previous provider lands nowhere
                    modelRow.Visibility = Visibility.Collapsed;
                }
            }
        };

        if (currentProvider.HasValue)
        {
            UpdateSignup(currentProvider.Value);
            UpdateKeyStatus(currentProvider.Value);
            // Load models if key already exists on initial display
            var providerKey = SlotFor(currentProvider.Value);
            if (!string.IsNullOrEmpty(_apiKeys.GetApiKey(providerKey)))
                _ = LoadModelsAsync(currentProvider.Value);
        }

        // Return a validator: saves any entered key; an empty key proceeds immediately (no confirm).
        return async () =>
        {
            if (providerCombo.SelectedItem is not string selectedName)
                return true;

            if (!Enum.TryParse<Services.AIEnhancement.AIProvider>(selectedName, out var provider))
                return true;

            var pKey = SlotFor(provider);

            // Empty key + none saved: proceed immediately (no confirm). Adding a key later is a Settings task.
            if (string.IsNullOrWhiteSpace(apiKeyBox.Password) && !_apiKeys.HasApiKey(pKey))
                return true;

            var ok = await SaveAndValidateEnhKeyAsync();
            // A key already saved (an earlier visit) leaves the box empty and the save above returns
            // early: the provider shown here is stored all the same.
            if (ok && RowShows(provider) && _apiKeys.HasApiKey(pKey))
                onKeySaved?.Invoke(provider);
            return ok;
        };
    }

    // ────────────────────────────────────────────────────────────────
    // Step 7: Hotkeys
    // ────────────────────────────────────────────────────────────────

    private void BuildHotkeyStep()
    {
        // Only read from settings on first visit; preserve user's in-session choice on Back/Forward
        // HKY-4: an ABSENT setting means a first run that never chose — the one case that may seed
        // a layout-aware default (RightControl where RightAlt is AltGr). A PRESENT value passes
        // through verbatim, so an existing install — wizard relaunches included — is untouched:
        // completion always persists the selection, so anyone who finished the wizard has one.
        _selectedHotkey ??= HotkeyDefaultSeed.Resolve(
            _settings.Contains(AppDefaults.HotkeyModifier)
                ? _settings.GetString(AppDefaults.HotkeyModifier, "RightAlt")
                : null,
            KeyboardLayoutProfile.AnyInstalledLayoutNeedsAltGrForTyping());
        // The paste-last and redo-last hotkeys are set in Settings only (owner, 2026-10-13): setup
        // asks for the one key a first dictation needs.
        AddStepHeader("Choose your hotkey");

        // ── Warning text for conflict-prone keys (declared before selectors so lambdas can capture) ──
        var warningText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var warningWrapper = new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Child = warningText,
            Visibility = Visibility.Collapsed
        };

        // Parses the binding rather than substring-matching — the same fix SettingsPage's warning
        // took in diff round 3, applied here in round 6. The whole rule lives in HotkeyWarnings:
        // the bare-modifier switch since HKY-4, the shadow-vs-bare-key branch around it since
        // HKY-8 (this page and SettingsPage carried two hand-maintained copies, and the copy edit
        // that made them diverge is what forced the first extraction; the second is what stops a
        // wizard-bound Ctrl+C going unremarked now that the wizard can create one). The AltGr probe
        // result is captured once per step build — the NARROW essential-characters question, not
        // the hook's broad one (US-International must not warn).
        var anyAltGrLayout = KeyboardLayoutProfile.AnyInstalledLayoutNeedsAltGrForTyping();
        string? GetKeyWarning(string? key)
            => HotkeyBinding.TryParse(key, out var binding, out _)
                ? HotkeyWarnings.BindingWarning(binding, anyAltGrLayout)
                : null;

        // Set when the recording row REFUSES a choice (see its handler), cleared the moment it
        // accepts one. It rides the same amber block as the advisories because the alternative —
        // the row silently snapping back to its previous value — is a defect the owner has already
        // reported once, against the Settings modifier picker: "the control appeared broken"
        // (HotkeyBindingEditor's remarks). The recording row has no "None" to fall back to, so its
        // revert is otherwise indistinguishable from the picker ignoring the click.
        string? refusalNote = null;

        // The row label, named once because it is used twice — as the editor's title and inside
        // the row's HKY-10 note.
        const string recordingTitle = "Recording hotkey";

        // HKY-10: set by the row's IncompleteChanged handler while its pickers hold a modifier with
        // no key. A captured local for the same reason refusalNote is one — UpdateWarning is
        // declared BEFORE the editor, so it cannot reach it.
        string? recordingIncomplete = null;

        void UpdateWarning()
        {
            // Action notes first — they explain something the user just did — then the standing
            // hazard. The HKY-10 note joins the refusal in that first group rather than REPLACING
            // the hazard: while the row is incomplete its stored binding is untouched, so whatever
            // hazard that binding carries is still live and still has to be shown.
            var lines = new List<string?>();
            if (refusalNote != null) lines.Add(refusalNote);
            if (recordingIncomplete != null) lines.Add(recordingIncomplete);
            if (GetKeyWarning(_selectedHotkey) is { } hazard) lines.Add(hazard);

            if (lines.Count > 0)
            {
                warningText.Text = string.Join("\n", lines);
                warningWrapper.Visibility = Visibility.Visible;
            }
            else
            {
                warningWrapper.Visibility = Visibility.Collapsed;
            }
        }

        // ── Hotkey editors with conflict detection ──
        //
        // HKY-8 (2026-08-31): the same HotkeyBindingEditor the Settings rows use — modifier picker
        // plus key picker — replacing this page's own single-key ComboBox. The owner's call:
        // "Obviously, the onboarding wizard should have the same options as settings." That reverses
        // HKY-3's deliberate "onboarding stays a SINGLE-KEY surface" scope line, so the comment that
        // stated it is gone rather than softened. Reuse, not a second picker: the rules that make an
        // invalid pair unconstructible (typing keys need Ctrl, modifier keys vanish once a modifier
        // is selected, a partial edit never publishes) are already case-tabled against that control,
        // and a parallel implementation would have to re-derive every one of them.
        //
        // The pickers STACK here because _contentPanel caps at 500 px: side by side they would leave
        // ~150 px for the title and description. That is the only difference from Settings.

        // The wizard edits only the recording role, but it must SEE every binding that exists —
        // paste-last, redo-last and generate-image, which only Settings edits, and the prompt
        // hotkeys. The hand-written list an earlier version carried knew about none of the hidden
        // ones (Codex diff rounds 4 and 5). The snapshot is built from the live settings, so no
        // screen carries its own idea of which hotkeys exist.
        HotkeyBindingSnapshot ConflictSnapshot() =>
            HotkeyBindingSnapshot.FromSettings(_settings.GetString, HotkeyPrompts.Read())
                .With(HotkeyRole.Recording, _selectedHotkey);

        IReadOnlyList<HotkeyCollision> Clashes(string? binding) => string.IsNullOrEmpty(binding)
            ? []
            : HotkeyConflictScan.ForRole(ConflictSnapshot(), binding, HotkeyRole.Recording);
        static string Names(IEnumerable<HotkeyCollision> clashes)
            => string.Join(" and ", clashes.Select(c => c.Describe()).Distinct());

        // A stored or seeded key that ALREADY clashes (an imported settings file, a hotkey set in
        // Settings since) is never fixed by clearing the other binding — the step does not show it.
        // Continue waits for a key that clashes with nothing (Codex plan r1, B2: the finish used to
        // clear the other binding silently).
        var hotkeyNextBtn = AppTheme.CreateAccentButton("Continue");
        void UpdateContinue()
            => AppTheme.SetButtonEnabled(hotkeyNextBtn, Clashes(_selectedHotkey).Count == 0, "Continue");
        if (Clashes(_selectedHotkey) is { Count: > 0 } initialClashes)
        {
            refusalNote = $"{HotkeyKeyDisplay.Describe(_selectedHotkey)} clashes with {Names(initialClashes)}. "
                          + "Choose another key.";
        }

        // ONB-17: nothing to check while the pickers hold no key, or a key setup will not take.
        var hotkeyCheck = _hotkeyCheck = new Controls.HotkeyCheckLine(_hotkeys);
        void UpdateCheck() => hotkeyCheck.SetHotkey(
            recordingIncomplete != null || Clashes(_selectedHotkey).Count > 0 ? null : _selectedHotkey);

        var recordingEditor = new HotkeyBindingEditor(
            recordingTitle, includeNone: false, _selectedHotkey!,
            description: "Quick tap = hands-free • Hold = push-to-talk • Cancel = Esc twice, or once while holding", stackPickers: true);
        recordingEditor.IncompleteChanged += () =>
        {
            // This is the row Codex hit: Ctrl + C, modifier to "No modifier", key box blanks, and
            // the amber shadow-shortcut advisory stayed up describing a chord the box no longer
            // showed. It is still the chord this wizard will SAVE — nothing was written — so that
            // advisory is right, and this line is what makes the screen agree with it. (The
            // advisory's own words are deliberately not quoted here: TheAdvisory_ComesFromHotkeyWarnings
            // forbids this step carrying a local copy of them, and a comment is indistinguishable
            // from one to a source contract.)
            recordingIncomplete = recordingEditor.IsIncomplete
                ? HotkeyWarnings.IncompleteBindingNote(recordingTitle, _selectedHotkey)
                : null;
            UpdateWarning();
            UpdateCheck();
        };
        recordingEditor.ValueChanged += selected =>
        {
            // A choice that collides with any other binding is REFUSED, never cleared: every other
            // role is one this step does not show (paste-last and redo-last left it on 2026-10-13),
            // and Settings deliberately CONFIRMS before clearing a role rather than doing it
            // silently. Refusing matters beyond tidiness: a single-key recording binding always
            // wins the hook's press order, but a COMBO can LOSE — a bare modifier bound elsewhere
            // starts its own gesture on the modifier key-down and the active-gesture guard then
            // eats the trigger (`HotkeyBinding.BareModifierBlocksCombo`), so accepting it would
            // walk the user out of a completed wizard with RECORDING ITSELF inert (Kimi diff r1).
            if (Clashes(selected) is { Count: > 0 } blocked)
            {
                // _selectedHotkey still holds the previous value — the assignment below is what
                // commits a choice — so this restores the field, the display and Value together.
                // "Keeping" only when the previous key is itself free to keep.
                refusalNote =
                    $"{HotkeyKeyDisplay.Describe(selected)} can't be used: it clashes with {Names(blocked)}. "
                    + (Clashes(_selectedHotkey).Count > 0
                        ? "Choose another key."
                        : $"Keeping {HotkeyKeyDisplay.Describe(_selectedHotkey)}.");
                recordingEditor.SetValue(_selectedHotkey);
                UpdateWarning();
                return;
            }

            refusalNote = null;
            _selectedHotkey = selected;
            UpdateWarning();
            UpdateContinue();
            UpdateCheck();
        };

        _contentPanel.Children.Add(recordingEditor.Root);

        UpdateWarning();
        _contentPanel.Children.Add(warningWrapper);

        UpdateCheck();
        _contentPanel.Children.Add(hotkeyCheck.Root);
        hotkeyCheck.SetActive(true);

        // ONB-18: a hold also pressing Enter is chosen here, so a first test in a chat app is not sent unread.
        _holdSendsEnter ??= InitialHoldSendsEnter();
        var holdOnly = CreateSelectableOption("\uE720", "Hold to dictate", "Release to paste.", _holdSendsEnter == false);
        var holdEnter = CreateSelectableOption("\uE751", "Hold to dictate, then press Enter",
            "Release to paste and press Enter. In chat apps, this sends the message.", _holdSendsEnter == true);
        holdOnly.Margin = new Thickness(0, 12, 0, 0);
        void ChooseHold(bool sendsEnter)
        {
            _holdSendsEnter = sendsEnter;
            UpdateOptionStyle(holdOnly, !sendsEnter);
            UpdateOptionStyle(holdEnter, sendsEnter);
        }
        holdOnly.Click += (_, _) => ChooseHold(false);
        holdEnter.Click += (_, _) => ChooseHold(true);
        _contentPanel.Children.Add(holdOnly);
        _contentPanel.Children.Add(holdEnter);

        // Instant recording (AUD-6) is ON by default and the wizard never mentioned it (launch
        // defaults audit, 2026-09-13) — so the first thing a new user noticed after setup was the
        // Windows microphone-in-use indicator lit for good, with nothing having said why. This is
        // the step about the recording key, so the sentence sits under it; the wording follows
        // the Settings → Audio toggle's, which is where the switch lives. Read from the setting,
        // not static: a relaunched wizard on an install that switched it off must not assert it
        // is on (self-review, copy lens) — with it off there is nothing to explain, so no line.
        if (_settings.GetBoolDefaulted(AppDefaults.InstantRecordingEnabled))
        {
            _contentPanel.Children.Add(new TextBlock
            {
                // Shortened 2026-10-13 (owner: too much text); it still says why the indicator is lit.
                Text = "The microphone stays open for instant recording, so Windows shows it as in use. " +
                       "Change this in Settings → Audio.",
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0),
            });
        }

        UpdateContinue();
        hotkeyNextBtn.Click += (_, _) =>
        {
            if (Clashes(_selectedHotkey).Count > 0) return;
            ShowStep(OnboardingStepFlow.MicrophoneStepIndex);
        };
        AddButtonRow(CreateBackButton(), hotkeyNextBtn);
    }

    /// <summary>ONB-18: the hold option the hotkey step selects first — Contains first, as <see cref="SetupAiFinish"/> reads "first setup".</summary>
    private bool InitialHoldSendsEnter() => HoldEnterChoice.Initial(
        _settings.Contains(AppDefaults.SendEnterAfterPaste) ? _settings.GetBoolDefaulted(AppDefaults.SendEnterAfterPaste) : null,
        firstSetup: !_settings.Contains(AppDefaults.HasCompletedOnboarding),
        builtInDefault: AppDefaults.BoolDefault(AppDefaults.SendEnterAfterPaste));

    // ────────────────────────────────────────────────────────────────
    // Step 8: Microphone test (AUD-50)
    // ────────────────────────────────────────────────────────────────

    private void BuildMicrophoneStep()
    {
        AddStepHeader(MicrophoneCheckText.Title, MicrophoneCheckText.Subtitle);

        var panel = new Controls.MicrophoneCheckPanel(_microphoneCheck);
        _microphonePanel = panel;
        _contentPanel.Children.Add(panel);

        var back = CreateBackButton();
        var next = AppTheme.CreateSecondaryButton("Skip", (_, _) => ShowStep(OnboardingStepFlow.LicenseStepIndex));
        panel.RecordingChanged += recording =>
        {
            AppTheme.SetButtonEnabled(back, !recording);
            AppTheme.SetButtonEnabled(next, !recording);
        };
        panel.ResultShown += () => AppTheme.SetButtonEnabled(next, true, "Continue");
        AddButtonRow(back, next);
    }

    // ────────────────────────────────────────────────────────────────
    // Step 10: License (LIC-2; redesigned 2026-09-03 as two fixed-slot cards)
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The License step is TWO cards in two FIXED slots (2026-09-03 redesign; research basis in
    /// <c>docs/plans/2026-09-03-onb-license-step-v2/50-decision.md</c>). Slot 1 is the free trial —
    /// the PRIMARY action, because the fastest path to a first dictation is what converts. Since
    /// LIC-21 (owner decision 2026-09-06) it is the ONLY try path: the Lemon Squeezy trial key, which
    /// stayed reachable from slot 1 in every variant until then, is retired — a browser + email round
    /// trip in front of any value that the owner found confusing beside the key-free window three
    /// times over. Slot 2 is key entry for a purchased key, with "Buy a license" as a secondary
    /// button that becomes the step's accent once the trial has ended. A state change re-renders
    /// slot 1 IN PLACE (<see cref="OnboardingLicenseCard.Resolve"/>): coming Back from the next step
    /// after starting the trial must not insert, remove or reorder cards, and the header subtitle
    /// stays the same — a layout that moves cannot be learned (spatial memory; owner UAT 2026-09-03
    /// on the three-card layout that did exactly that).
    ///
    /// <para>The trial's length is never typed here: <see cref="LicenseViewModel.TryoutLengthDescription"/>
    /// derives it from <c>LicenseService.FirstRunGraceDuration</c> ("7 days" since LIC-21 PR A) and
    /// is null above the 60-day ceiling, in which case the sentence simply carries no length —
    /// never a false number.</para>
    ///
    /// <para><b>The key-free start is offered ONLY to a machine with no key at all</b>
    /// (<see cref="LicenseStatus.Unlicensed"/>) — the resolver's <c>StoredKey</c> arm carries the
    /// rationale: a stored-key status reached via Settings → "Relaunch setup wizard" would burn a
    /// trial the user never received. Every Continue on this step targets the step after it (Crash
    /// Reporting consent, or Language on a license-first run). A trial that has ENDED still continues —
    /// the wizard is not a licence gate; what the user may record is decided by <c>IsRecordingBlocked</c>, never this screen (Codex plan round,
    /// 2026-09-03).</para>
    ///
    /// <para>ONB-20: right after the terms, a machine that could still start the trial gets the key card alone; Skip brings the usual step back.</para>
    /// </summary>
    private void BuildLicenseStep()
    {
        var step = _step;
        var next = step + 1;
        var early = step == OnboardingStepFlow.EarlyLicenseStepIndex;

        // Reuse LicenseViewModel so onboarding gets the same activation / trial / buy
        // commands (including empty-key guards, error messages, busy gate, status
        // preservation on failure) as the License page, without duplicating logic.
        // VM is transient in DI — each entry to this step creates a fresh one with
        // Status seeded from GetCachedStatus.
        var vm = App.Services.GetRequiredService<LicenseViewModel>();
        vm.LinkBlocked += url => _ = Dialogs.BlockedLinkDialog.ShowAddressAsync(XamlRoot, url, vm.CopyTextAsync);

        // Early-return skip screen for already-activated users.
        if (vm.Status == LicenseStatus.Activated)
        {
            AddStepHeader("Start using VoiceWink");
            _contentPanel.Children.Add(new TextBlock
            {
                Text = "This machine is already activated. You can skip to the next step.",
                Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
            });
            var skipBtn = AppTheme.CreateAccentButton("Continue");
            skipBtn.Click += (_, _) => ShowStep(next);
            AddButtonRow(CreateBackButton(), skipBtn);
            return;
        }

        // Which slot-1 variant this entry renders — a pure, test-pinned decision (see the class doc
        // for why a stored-key status must never see the key-free start).
        var variant = OnboardingLicenseCard.Resolve(vm.Status, vm.TryoutEnded);
        var keyOnly = early && variant == OnboardingLicenseCardVariant.Start;

        // The header is STATIC for every variant: Start ↔ TryoutActive is the Back case and nothing
        // above the cards may change, and the state a machine is in belongs in slot 1, not in a
        // subtitle that would repeat the card beneath it (self-review lens B). The early step (ONB-20) has no
        // subtitle, for every variant alike.
        AddStepHeader("Start using VoiceWink", early ? null : "Every way in unlocks all features.");

        var trialLength = LicenseViewModel.TryoutLengthDescription;

        // ── Slot 1: the free-trial / status card, rendered in place per variant ──
        Border slot1;
        switch (variant)
        {
            case OnboardingLicenseCardVariant.TryoutActive:
            {
                var (card, content) = CreateLicenseOptionCard(
                    vm.TrialTimeRemainingDisplay,
                    "All features are unlocked. Activate a purchased key before the trial ends to keep recording.");
                var continueBtn = AppTheme.CreateAccentButton("Continue");
                continueBtn.HorizontalAlignment = HorizontalAlignment.Left;
                continueBtn.Click += (_, _) => ShowStep(next);
                content.Children.Add(continueBtn);
                slot1 = card;
                break;
            }
            case OnboardingLicenseCardVariant.TryoutEnded:
            {
                // The trial is spent, so Buy becomes the step's accent — in slot 2, beside the key
                // box, where the action lives; this card only says what happened. Continue below
                // still finishes the wizard — the recording gate is IsRecordingBlocked, never this
                // screen.
                var (card, _) = CreateLicenseOptionCard(
                    "Your free trial has ended on this device.",
                    "Enter a purchased license key below, or buy one.",
                    titleColor: AppTheme.WarningText); // 14 px text on the card: the accent reads 2.2:1 in the light theme (LIC-20)
                slot1 = card;
                break;
            }
            case OnboardingLicenseCardVariant.StoredKey:
            default:
            {
                // `default` shares the stored-key body so this switch fails the same way the
                // resolver does — toward the one variant that can never start a trial — rather
                // than toward the start card (self-review lens A, 2026-09-03).
                var (card, _) = CreateLicenseOptionCard(
                    "This machine already has a license key.",
                    "The License page shows its status. Enter a different key below, or buy a license.");
                slot1 = card;
                break;
            }
            case OnboardingLicenseCardVariant.Start:
            {
                // The body ends at "nothing to enter." (owner decision 2026-09-07, LIC-25): the
                // "When it ends, enter a license key or buy one." sentence that used to follow said
                // what the key card beneath already offers. The derived length ("for 7 days") is what
                // bounds the offer; the no-length branch is unreachable with the shipped 7-day window
                // and stays as the defence for a window above TryoutWindowCopy's ceiling.
                var (card, content) = CreateLicenseOptionCard(
                    "Free trial — no key needed",
                    trialLength is null
                        ? "Use everything free — no key, no email, nothing to enter."
                        : $"Use everything free for {trialLength} — no key, no email, nothing to enter.");
                var trialStatus = CreateLicenseStatusLine();
                var trialBtn = AppTheme.CreateAccentButton("Start free trial");
                trialBtn.HorizontalAlignment = HorizontalAlignment.Left;
                trialBtn.Click += (_, _) =>
                {
                    // Re-resolve at click time. A key activated in slot 2 moments ago can leave this
                    // card on screen while the machine now holds a STORED key — an expired key
                    // activates to Invalid, and an armed manifest's first activation lands on
                    // GraceExpired — and StartFirstRunGrace would then burn the trial on a machine
                    // that must never receive it. Re-render for the state the machine is actually in
                    // instead; this step is never cached, so ShowStep rebuilds it (self-review lens A).
                    //
                    // Resolve from the SERVICE's cached status, not the transient VM's, which can be
                    // older than a key stored elsewhere since it was built.
                    vm.ReconcileStatusFromCache();
                    if (OnboardingLicenseCard.Resolve(vm.Status, vm.TryoutEnded) != OnboardingLicenseCardVariant.Start)
                    {
                        ShowStep(step);
                        return;
                    }
                    vm.StartTrialCommand.Execute(null);
                    if (vm.Status == LicenseStatus.FirstRunGrace)
                    {
                        ShowStep(next);
                        return;
                    }
                    // Surface the VM's specific message when set (a trial that ended between entry
                    // and the click leaves the status Unlicensed and explains itself) rather than
                    // overwriting it with generic copy; the generic line is only for a failure
                    // StartTrial did not classify. OutcomeMessage puts a possibly-consumed seat ahead
                    // of a clean refusal — this line is the wizard's only surface for either (LIC-19).
                    // A click turned away by the busy gate (an activation from slot 2 still in
                    // flight) leaves no outcome and writes the busy notice on the activity line, so
                    // that is the second fallback: the user must see WHY the trial did not start.
                    ShowLicenseStatus(trialStatus,
                        vm.OutcomeMessage ?? vm.ActivityMessage ?? "Couldn't start the free trial — please try again, or enter a license key.",
                        AppTheme.WarningText);
                };
                content.Children.Add(trialBtn);
                content.Children.Add(trialStatus);
                slot1 = card;
                break;
            }
        }

        // ── Slot 2: I have a key ──
        var (keyCard, keyContent) = CreateLicenseOptionCard(
            "I have a key",
            "Paste your license key.");
        // Key entry — writes through to vm.LicenseKeyInput, which the Activate command reads. The
        // placeholder is the stored key, masked, when one is stored — the License page's rule
        // (LIC-28), so the two key boxes agree; the Text stays whatever the user types.
        var keyBox = new TextBox
        {
            PlaceholderText = LicenseKeyBoxPlaceholder.Resolve(vm.MaskedKey),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontFamily = new FontFamily("Consolas"),
        };
        keyBox.TextChanged += (_, _) => vm.LicenseKeyInput = keyBox.Text;
        if (variant == OnboardingLicenseCardVariant.Start)
            _stepFocus = keyBox;   // Enter must not start the free trial.
        var keyStatus = CreateLicenseStatusLine();
        // Exactly one control leads the step. Buy is the accent the moment the free path is gone
        // and value has been felt — the trial ended on this device, or the stored key expired —
        // which are two of the three cases LicensePanelPlan promotes Buy on for the License page
        // (its used-up-trial key box and its Invalid panel's expired-key branch). The third is the
        // running trial's panel (LIC-53), where the wizard's accent is slot 1's "Continue" instead.
        // LIC-21; until then the trial KEY took the ended-trial slot. Everywhere else Activate leads
        // and Buy is quiet: the research basis puts the purchase prompt after felt value.
        var buyLeads = variant == OnboardingLicenseCardVariant.TryoutEnded
            || (vm.Status == LicenseStatus.Invalid && vm.StoredKeyExpired);
        var activateBtn = buyLeads
            ? AppTheme.CreateSecondaryButton("Activate")
            : AppTheme.CreateAccentButton("Activate");
        var skipKeyBtn = keyOnly
            ? AppTheme.CreateSecondaryButton("Skip", (_, _) =>
            {
                _licenseFirst = false;
                ShowStep(next);
            })
            : null;
        activateBtn.Click += async (_, _) =>
        {
            AppTheme.SetButtonEnabled(activateBtn, false, "Activating...");
            // Skip leads to the trial offer, which must not start under a key about to land.
            if (skipKeyBtn is not null) AppTheme.SetButtonEnabled(skipKeyBtn, false);
            try
            {
                await vm.ActivateCommand.ExecuteAsync(null);
                if (vm.Status == LicenseStatus.Activated)
                {
                    // Back during a slow activation: stay where the user went.
                    if (_step == step) ShowStep(next);
                    return;
                }
                // OutcomeMessage: a possibly-consumed seat ahead of a clean refusal (LIC-19).
                ShowLicenseStatus(keyStatus, vm.OutcomeMessage ?? "Activation failed.", AppTheme.WarningText);
            }
            finally
            {
                AppTheme.SetButtonEnabled(activateBtn, true, "Activate");
                if (skipKeyBtn is not null) AppTheme.SetButtonEnabled(skipKeyBtn, true);
            }
        };
        // Buy is a real button (the same control the License page uses); see `buyLeads` above for
        // when it is the accent.
        var buyBtn = buyLeads
            ? AppTheme.CreateAccentButton("Buy a license", (_, _) => vm.BuyCommand.Execute(null))
            : AppTheme.CreateSecondaryButton("Buy a license", (_, _) => vm.BuyCommand.Execute(null));
        ToolTipService.SetToolTip(buyBtn, VoiceWinkUrls.Buy);
        // The License page's key-form shape (LIC-19): a full-width key box, then ONE row holding both
        // actions, then the status line, then the recovery link. Activate used to sit beside the box
        // with Buy alone under the link, so the two actions read as unrelated and the status line had
        // only the width left beside the button — which wrapped the key-not-found refusal onto two
        // lines and pushed the step past the viewport (owner UAT 2026-09-06, Phase A). A FlowPanel so
        // a narrow window wraps the row instead of clipping it.
        var actionRow = new FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        actionRow.Children.Add(activateBtn);
        actionRow.Children.Add(buyBtn);
        keyContent.Children.Add(keyBox);
        keyContent.Children.Add(actionRow);
        keyContent.Children.Add(keyStatus);
        // The tooltip names the destination before the click, as on the License page.
        keyContent.Children.Add(AppTheme.CreateActionLink("Lost your key? Recover it from your Lemon Squeezy orders.", () => vm.ForgotKeyCommand.Execute(null), VoiceWinkUrls.LostKey));

        // Two slots, fixed order, whatever the variant; the key card alone where keyOnly says so (ONB-20).
        if (!keyOnly) _contentPanel.Children.Add(slot1);
        _contentPanel.Children.Add(keyCard);

        // Back only while slot 1 carries the forward action (Start, TryoutActive); the key card alone
        // (ONB-20) gets Skip beside it. A stored-key
        // machine and an ended trial get Continue as well: the wizard's remaining steps are harmless
        // to finish, and what the user may or may not record is decided by IsRecordingBlocked, never
        // by this screen (Codex plan round, 2026-09-03: a wizard that will not advance is a licence
        // gate in disguise).
        if (variant is OnboardingLicenseCardVariant.StoredKey or OnboardingLicenseCardVariant.TryoutEnded)
        {
            // Whenever Buy leads (ended trial, or an expired stored key — `buyLeads` is the same
            // predicate as slot 2's Buy/Activate weighting) Continue is secondary, otherwise the
            // loudest control on the page is the skip (self-review lens B; the expired-key arm was
            // missed at first and Grok's diff round caught the second accent).
            var continueBtn = buyLeads
                ? AppTheme.CreateSecondaryButton("Continue")
                : AppTheme.CreateAccentButton("Continue");
            continueBtn.Click += (_, _) => ShowStep(next);
            AddButtonRow(CreateBackButton(), continueBtn);
        }
        else if (skipKeyBtn is not null)
        {
            AddButtonRow(CreateBackButton(), skipKeyBtn);
        }
        else
        {
            AddButtonRow(CreateBackButton());
        }
    }

    /// <summary>
    /// One option card of the License step — a title, a one-sentence body, and whatever the caller
    /// appends to the returned content panel (a button, the key row, a status line).
    /// </summary>
    private static (Border Card, StackPanel Content) CreateLicenseOptionCard(string title, string body, Windows.UI.Color? titleColor = null)
    {
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(titleColor ?? AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
        }.AsHeading(2));
        content.Children.Add(new TextBlock
        {
            Text = body,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
        });
        return (AppTheme.CreateCard(content, padding: 16), content);
    }

    /// <summary>A per-card status line, collapsed until <see cref="ShowLicenseStatus"/> fills it.</summary>
    private static TextBlock CreateLicenseStatusLine() => new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    private static void ShowLicenseStatus(TextBlock line, string text, Windows.UI.Color color)
    {
        line.Text = text;
        line.Foreground = AppTheme.Brush(color);
        line.Visibility = Visibility.Visible;
    }

    // ────────────────────────────────────────────────────────────────
    // Step 11: Crash Reporting consent (REL-1a)
    // ────────────────────────────────────────────────────────────────

    private void BuildCrashReportingStep()
    {
        // Two separate choices (owner, 2026-10-14, reversing the 2026-09-13 one-answer design):
        // the question is crash reports; the prompt log is its own opt-in switch, OFF unless the
        // user turns it on — a combined answer read as "VoiceWink records my prompts", and users
        // assume the publisher can read them. Each choice is stated before it is made. The header
        // names who receives the crash reports: since ONB-12 the privacy policy, which identifies
        // the controller, is folded on the terms step (Codex plan r2 B3, PR #1216). The full lists
        // sit one click away under "What's included", unchanged and still pinned.
        AddStepHeader("Help improve VoiceWink",
            "Send crash reports to DV Studio. You can change this later in Settings.");

        // The switch writes nothing by itself: both choices are written when an answer button is
        // pressed, and Back writes nothing. A re-run of setup shows the stored value.
        var keepPromptLog = _settings.GetBoolDefaulted(AppDefaults.PromptTraceLoggingOptIn);
        const string promptLogTitle = "Keep a prompt log on this PC (optional)";
        _contentPanel.Children.Add(AppTheme.CreateToggleSetting(
            promptLogTitle,
            // Owner 2026-10-14: say outright that the log is not part of the crash reports above and
            // is never sent by itself — true by construction: the trace never rides the main log or
            // the Sentry pipeline (diagnostics.md, REL-17), and a problem report attaches the raw file
            // only on an explicit per-report choice. No "only if": the data export (Settings → Your
            // data, logs ticked) includes the raw file too (Codex + GLM diff r1, PR #1222).
            "Your prompts, dictated text and AI results, for 7 days. " +
            "Never sent automatically or with crash reports; you can attach it to a problem report.",
            keepPromptLog,
            isOn => keepPromptLog = isOn));

        var details = new StackPanel { Visibility = Visibility.Collapsed };
        var detailsLink = DisclosureLink("What's included", 12, text =>
        {
            var show = details.Visibility != Visibility.Visible;
            details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            text.Text = show ? "Hide details" : "What's included";
        });
        detailsLink.HorizontalAlignment = HorizontalAlignment.Center;
        detailsLink.Margin = new Thickness(0, 0, 0, 8);
        _contentPanel.Children.Add(detailsLink);
        _contentPanel.Children.Add(details);

        details.Children.Add(new TextBlock
        {
            // The CONSENT surface (Art. 6(1)(a)), shared with Settings → "Send crash reports": one
            // constant, written by category (A42 D6). CrashReportConsentCopyTests pins it.
            Text = CrashReportingConsent.ConsentText,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });

        details.Children.Add(new TextBlock
        {
            // What the prompt-log switch above keeps: the RAW prompt trace, which never leaves the
            // PC by itself. Named here because this step is a consent surface for it — privacy-v5 (now v6 §2)
            // §2 calls it "the optional prompt-trace logging (off by default)". The redacted
            // summary sentence is a statement of fact, not a consent: that file is always kept.
            // PromptTraceAlwaysKeptTests pins the file name and the retention.
            Text = HelpImproveKeptLocallyText,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });

        // The buttons answer the crash-report question; either one also saves the prompt-log
        // switch as set, so the local log can be kept without sending crash reports. The next
        // step is Updates, on both paths since A42 (owner, 2026-10-19).
        var yesBtn = AppTheme.CreateAccentButton("Yes, send crash reports");
        yesBtn.Click += (_, _) =>
        {
            ApplyHelpImproveConsent(crashReports: true, promptLog: keepPromptLog);
            ShowStep(OnboardingStepFlow.UpdatesStepIndex);
        };

        var noBtn = AppTheme.CreateSecondaryButton("No thanks");
        noBtn.Click += (_, _) =>
        {
            ApplyHelpImproveConsent(crashReports: false, promptLog: keepPromptLog);
            ShowStep(OnboardingStepFlow.UpdatesStepIndex);
        };

        AddButtonRow(CreateBackButton(), yesBtn, noBtn);
    }

    /// <summary>
    /// What the step's prompt-log switch keeps ON THIS PC: the raw prompt trace. One const so the
    /// wizard's consent surface and its copy test read the same words.
    /// </summary>
    internal const string HelpImproveKeptLocallyText =
        "Kept on this PC, never sent by itself: a full log of your prompts, the text you dictate and " +
        "the AI results (prompts-*.log), deleted after 7 days. You can attach it to a problem report. " +
        "A redacted summary with the text replaced by its length is always kept.";

    /// <summary>
    /// The "Help improve VoiceWink" step's two choices, applied when an answer button is pressed
    /// (separate since 2026-10-14; one answer set both from 2026-09-13): crash reporting from the
    /// button, the way the Settings toggle applies it (<see cref="CrashReportingConsent"/> — a
    /// DURABLE write that fails OFF, the SDK started or stopped to match, the Sentry log sink
    /// attached or detached in THIS session), and the RAW prompt-trace opt-in from the step's switch
    /// through the same durable fail-OFF rule (<see cref="DiagnosticsConsent"/>). The two writes are
    /// INDEPENDENT — each in its own try, so a failure in one never skips the other (Codex plan
    /// round) — and the image-prompt sub-option is deliberately untouched: it stays the separate
    /// Settings-only opt-in REL-21 made it. Never advance-blocking: the step moves on whatever
    /// happened, because Settings → Diagnostics remains available for a re-confirm on a healthier
    /// day, and a choice that could not be saved is OFF — the privacy-safe direction.
    /// </summary>
    private void ApplyHelpImproveConsent(bool crashReports, bool promptLog)
    {
        try
        {
            var result = CrashReportingConsent.Apply(_settings, crashReports, App.ReattachLogSinks);
            if (!result.Persisted)
                Logger.Warning("Could not persist crash reporting consent ({Requested}) during onboarding; forced to {Effective}",
                    crashReports, result.Effective);
        }
        catch (Exception ex)
        {
            // Apply is fail-safe internally; this catches a settings service that throws on the
            // in-memory write itself, or a type-init failure bubbling out of the SDK.
            Logger.Warning(ex, "Applying crash reporting consent ({Requested}) failed during onboarding", crashReports);
        }

        try
        {
            var result = DiagnosticsConsent.Apply(_settings, AppDefaults.PromptTraceLoggingOptIn, promptLog);
            if (!result.Persisted)
                Logger.Warning("Could not persist the prompt-log consent ({Requested}) during onboarding; forced to {Effective}",
                    promptLog, result.Effective);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Applying the prompt-log consent ({Requested}) failed during onboarding", promptLog);
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Step 12: Updates (UPD-4b; Advanced only from LNC-15, both paths since A42)
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The two update choices, on both paths: Advanced only from 2026-10-13, and on Express too since
    /// A42 (owner, 2026-10-19), so every setup offers the automatic-update-check choice.
    ///
    /// <para>Both seeds use <c>GetBoolDefaulted</c>, never a literal — the ONB-3 rule, so the
    /// wizard and the Settings → Updates page cannot disagree about what the shipped default is,
    /// and a corrupt settings file resolves identically on both.</para>
    ///
    /// <para>Both writes go through <see cref="DiagnosticsConsent.Apply"/>, so a preference that
    /// cannot reach disk ends up OFF and SAYS so, instead of leaving a switch showing a state the
    /// app is not in.</para>
    /// </summary>
    private void BuildUpdatesStep()
    {
        AddStepHeader("Updates");

        var warning = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };

        // Declared before the callbacks so each can correct the OTHER control; assigned by the
        // out-parameters below, which run before any callback can (a callback needs a user tap).
        ToggleSwitch? checkSwitch = null;
        ToggleSwitch? installSwitch = null;

        // A failed enable is corrected by setting the switch back OFF, and setting IsOn raises
        // Toggled again. Without this guard that second callback writes OFF, succeeds, and hides
        // the warning the failed enable had just shown (Codex diff r1). UpdateViewModel's
        // _suppressTogglePersist guards the same corrective write on the Updates page.
        var correcting = false;
        void Correct(ToggleSwitch? sw, bool effective)
        {
            if (sw is null || sw.IsOn == effective) return;
            correcting = true;
            try { sw.IsOn = effective; }
            finally { correcting = false; }
        }

        var checkOn = _settings.GetBoolDefaulted(AppDefaults.AutomaticUpdateCheckEnabled);
        _contentPanel.Children.Add(AppTheme.CreateToggleSetting(
            "Check for updates automatically",
            // The Settings → Updates wording: one option, one wording.
            "Automatically check for new VoiceWink versions in the background.",
            checkOn,
            isOn =>
            {
                if (correcting) return;
                // No scheduler notify here: App's OnboardingCompleted handler reconciles the check
                // setting (UpdateRuntimeCoordinator.ReconcileCheckSetting), and a first run's
                // scheduler starts from the persisted setting at the gated start.
                var effective = ApplyOnboardingToggle(AppDefaults.AutomaticUpdateCheckEnabled, isOn, warning);
                Correct(checkSwitch, effective);
                // Installing is only ever triggered by a background check, so the install choice
                // is meaningless without it. Grey the CONTROL, never the stored value.
                if (installSwitch is { } inst) inst.IsEnabled = effective;
            },
            out checkSwitch));

        var installOn = _settings.GetBoolDefaulted(AppDefaults.AutomaticUpdateInstallEnabled);
        _contentPanel.Children.Add(AppTheme.CreateToggleSetting(
            "Install updates automatically",
            UpdatesPage.InstallToggleDescription,
            installOn,
            isOn =>
            {
                if (correcting) return;
                var effective = ApplyOnboardingToggle(AppDefaults.AutomaticUpdateInstallEnabled, isOn, warning);
                Correct(installSwitch, effective);
            },
            out installSwitch));

        installSwitch.IsEnabled = checkOn;

        _contentPanel.Children.Add(warning);

        var continueBtn = AppTheme.CreateAccentButton("Continue");
        continueBtn.Click += (_, _) => ShowStep(DoneStepIndex);
        AddButtonRow(CreateBackButton(), continueBtn);
    }

    /// <summary>
    /// One durable onboarding toggle write (UPD-4b). Returns the value actually in effect and
    /// surfaces a warning when it could not be persisted.
    ///
    /// <para>A plain <c>SetBool</c> would not do: <c>SettingsService</c> debounces writes and its
    /// <c>Save()</c> swallows failures, so a try/catch around the call detects a throw from the
    /// CALL, not a failure of the WRITE. <see cref="DiagnosticsConsent.Apply"/> flushes and
    /// reports, failing OFF in both directions.</para>
    /// </summary>
    private bool ApplyOnboardingToggle(string key, bool requested, TextBlock warning)
    {
        DiagnosticsConsent.ConsentApplyResult result;
        try
        {
            result = DiagnosticsConsent.Apply(_settings, key, requested);
        }
        catch (Exception ex)
        {
            // Apply is already fail-safe internally; this catches a settings service that throws
            // on the in-memory write itself. Never advance-blocking.
            Logger.Warning(ex, "Persisting update preference {Key} failed during onboarding", key);
            warning.Text = "Couldn't save this setting. You can set it later in Updates.";
            warning.Visibility = Visibility.Visible;
            return false;
        }

        if (result.Persisted)
        {
            warning.Visibility = Visibility.Collapsed;
            return result.Effective;
        }

        Logger.Warning("Could not persist update preference {Key} during onboarding; forced to {Effective}",
            key, result.Effective);
        warning.Text = "Couldn't save this setting, so it's turned off for now. You can set it later in Updates.";
        warning.Visibility = Visibility.Visible;
        return result.Effective;
    }

    // ────────────────────────────────────────────────────────────────
    // Step 13: Done
    // ────────────────────────────────────────────────────────────────

    private void BuildDoneStep()
    {
        AddStepHeader("You're all set!",
            "VoiceWink is ready. Here's what was configured:",
            titleFontSize: 28);

        // LNC-15: Express fills in what the Advanced path asks. The card shows that decision; the
        // finish click carries it out, so going Back to change the language has written nothing.
        ExpressSetupPlan? express = _path == SetupPath.Express ? WithInstalledPick(DecideExpress()) : null;

        // ── Configuration summary card ──
        var summaryPanel = new StackPanel { Spacing = 4 };

        // Transcription model
        var modelName = express?.Decision.SpeechModel
                        ?? _settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel);
        var modelDisplay = ModelDisplayName.Resolve(modelName);
        summaryPanel.Children.Add(CreateSummaryRow("\uE8D6", "Transcription", modelDisplay));

        // Language
        var langDisplay = ModelManagementViewModel.GetLanguageDisplayName(_selectedLanguage);
        summaryPanel.Children.Add(CreateSummaryRow("\uE774", "Language", langDisplay));

        // Express: the built-in model is a switch here, so a user on a small disk or a metered
        // connection can skip its download (owner, 2026-10-16). The line under the card follows it.
        TextBlock? downloadNote = null;
        var stoppedActions = new FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            CenterRows = true,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        void RefreshDownloadNote()
        {
            if (downloadNote is null || express is not { } current) return;
            var text = ExpressDownloadNote(current, _expressAiOn);
            downloadNote.Text = text ?? "";
            downloadNote.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
            FillStoppedDownloadActions(stoppedActions, current.Decision);
        }
        if (express is { } offer && offer.Decision.Ai != ExpressAiAction.LeaveAlone && offer.BuiltInModelId is not null)
        {
            summaryPanel.Children.Add(CreateSummaryToggleRow("\uE945", "AI enhancement", _expressAiOn, on =>
            {
                _expressAiOn = on;
                RefreshDownloadNote();
            }));
        }
        else
        {
            // The line Finish will make true: the same decision the finish click applies (ONB-14).
            summaryPanel.Children.Add(CreateSummaryRow("\uE945", "AI enhancement", SetupAiFinish.Decide(ReadSetupAiState()).DoneText));
        }

        // Recording Hotkey \u2014 the fields hold canonical strings; the summary speaks display names,
        // like every other surface (the seeded first-run default reads "Right Ctrl" here, not
        // "RightControl" \u2014 all three self-review lenses caught the mismatch).
        var hotkeyDisplay = HotkeyKeyDisplay.Describe(_selectedHotkey ?? "RightAlt");
        // ONB-18: the hold choice rides the hotkey row, read from the field the finish stores.
        if (_holdSendsEnter ?? InitialHoldSendsEnter()) hotkeyDisplay += " · presses Enter after a hold";
        summaryPanel.Children.Add(CreateSummaryRow("\uE765", "Recording hotkey", hotkeyDisplay));

        // Startup. LNC-15 dropped the Startup screen, so this row is the one place setup says the app
        // now starts with Windows; the other dropped screens' settings live only in Settings.
        var launchLogin = _settings.GetBool(AppDefaults.LaunchAtLogin, true);
        summaryPanel.Children.Add(CreateSummaryRow("", "Launch at login", launchLogin ? "ON" : "OFF"));
        // AUD-60: the default mute also silences a call on the same device, so setup names it and lets it be turned off.
        summaryPanel.Children.Add(CreateSummaryToggleRow("\uE74F", "Mute PC sound, calls included",
            _settings.GetBoolDefaulted(AppDefaults.IsSystemMuteEnabled),
            on => _settings.SetBool(AppDefaults.IsSystemMuteEnabled, on)));
        // Updates: the row repeats what the Updates step set (shown on both paths since A42).
        summaryPanel.Children.Add(CreateSummaryRow("\uE895", "Updates", UpdatesSummary(
            _settings.GetBoolDefaulted(AppDefaults.AutomaticUpdateCheckEnabled),
            _settings.GetBoolDefaulted(AppDefaults.AutomaticUpdateInstallEnabled))));
        // One row for the "Help improve VoiceWink" answer, reading the TWO flags it set (a user can
        // diverge them in Settings before re-running the wizard, so the row reads the flags, never
        // the answer). Prompt logs = the RAW trace opt-in; the redacted summary is always kept.
        var crashReports = _settings.GetBoolDefaulted(AppDefaults.CrashReportingOptIn);
        var promptLogs = _settings.GetBoolDefaulted(AppDefaults.PromptTraceLoggingOptIn);
        summaryPanel.Children.Add(CreateSummaryRow("", "Help improve VoiceWink", HelpImproveSummary(crashReports, promptLogs)));

        _contentPanel.Children.Add(AppTheme.CreateCard(summaryPanel));

        if (express is not null)
        {
            downloadNote = new TextBlock
            {
                FontSize = 14,
                Foreground = AppTheme.Brush(AppTheme.TextPrimary),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            _contentPanel.Children.Add(downloadNote);
            _contentPanel.Children.Add(stoppedActions);
            RefreshDownloadNote();
            _refreshSpeechDownload = RefreshDownloadNote;
        }

        var finishBtn = AppTheme.CreateAccentButton("Start using VoiceWink");
        finishBtn.Click += (_, _) =>
        {
            // First, before ANY write: the recording hotkey must clash with nothing. The Hotkeys
            // step refuses a clashing choice and holds Continue on a clashing stored or seeded key,
            // but a binding can change in Settings while the wizard is open. Setup never clears the
            // other binding (it does not show it — Codex plan r1, B2): it goes back to the Hotkeys
            // step, rebuilt, which names the clash. (Until 2026-10-13 this handler CLEARED a
            // colliding role or prompt hotkey — "recording wins", Fable diff r6 — which was right
            // while the step showed the roles it cleared.)
            var recordingBinding = _selectedHotkey ?? "RightAlt";
            if (HotkeyConflictScan.ForRole(
                    HotkeyBindingSnapshot.FromSettings(_settings.GetString, HotkeyPrompts.Read()),
                    recordingBinding, HotkeyRole.Recording).Count > 0)
            {
                _stepCache.Remove(7);
                ShowStep(7);
                return;
            }

            // Express: the speech model and the built-in AI, before the AI settle below reads what
            // is stored.
            if (express is { } chosen)
                ApplyExpress(chosen);

            // Persist hotkey selections now (deferred from hotkey step to avoid
            // saving intermediate choices if user navigates back or abandons)
            // Only the recording hotkey: paste-last and redo-last are Settings-only (2026-10-13), so
            // their stored values are left as they are.
            _settings.SetString(AppDefaults.HotkeyModifier, recordingBinding);
            _hotkeys.ReloadHotkeys();
            // ONB-18: stored on every finish, so a first setup keeps Enter off unless it was picked.
            _settings.SetBool(AppDefaults.SendEnterAfterPaste, _holdSendsEnter ?? InitialHoldSendsEnter());
            // PST-25: on for a first setup only; an existing install keeps the built-in off or its own choice.
            if (!_settings.Contains(AppDefaults.HasCompletedOnboarding) && !_settings.Contains(AppDefaults.RestoreClipboardAfterPaste))
                _settings.SetBool(AppDefaults.RestoreClipboardAfterPaste, true);

            // Apply LaunchAtLogin to the Windows registry via the dedicated service.
            // Going through SettingsViewModel.LaunchAtLogin would no-op when the singleton VM
            // already holds the same value (CommunityToolkit OnXxxChanged only fires on change),
            // skipping the registry write on fresh installs.
            App.Services.GetRequiredService<Services.System.AutostartRegistrationService>()
                .Apply(_settings.GetBool(AppDefaults.LaunchAtLogin, true));

            // Setup never ends with AI enhancement ON and nothing able to run it (ONB-14).
            SettleAiEnhancement();

            _settings.SetBool(AppDefaults.HasCompletedOnboarding, true);
            OnboardingCompleted?.Invoke();
        };
        AddButtonRow(CreateBackButton(), finishBtn);
    }

    /// <summary>ONB-15: the speech model Express still has to download for the chosen language, or null.</summary>
    private ModelItemViewModel? ExpressSpeechModelToDownload()
        => _path == SetupPath.Express && DecideExpress().Decision is { DownloadSpeechModel: true } decision
            ? SpeechRow(decision.SpeechModel)
            : null;

    /// <summary>ONB-15: Language's Continue starts, keeps or swaps setup's own speech download. Finish writes the selection.</summary>
    private void StartSpeechDownloadEarly(bool switchOn)
    {
        var row = ExpressSpeechModelToDownload();
        var wanted = row is not null && (row.IsDownloading
            || _earlySpeech.StartsOnContinue(row.Name, switchOn, EarlySpeechDownload.ConnectionIsUnrestricted()));
        if (wanted)
            _installedSpeechPick = null;   // ONB-21: asking for the download again replaces an earlier "Use <model>"
        _earlySpeech.Want(wanted ? row!.Name : null);
    }

    /// <summary>Express setup's decision plus the built-in model it is about (null when none is offered).</summary>
    private readonly record struct ExpressSetupPlan(ExpressSetupDecision Decision, string? BuiltInModelId);

    /// <summary>
    /// What Express fills in (LNC-15), read from what is STORED — <c>Contains</c>, never a read
    /// that falls back to a default (see <see cref="ExpressSetupDefaults"/>). Writes nothing.
    /// </summary>
    private ExpressSetupPlan DecideExpress()
    {
        var stored = _settings.Contains(AppDefaults.SelectedModelName);
        var storedValue = stored ? _settings.GetString(AppDefaults.SelectedModelName, "") : null;
        var downloaded = _downloader.GetDownloadedModels();
        bool OnDisk(string? name) => !string.IsNullOrEmpty(name) && downloaded.Contains(name, ModelDiskReconciliation.NameComparer);

        var cloudRow = CloudModels.IsCloudModel(storedValue)
            ? CloudModels.Models.FirstOrDefault(m => m.Name == CloudModels.Canonicalize(storedValue))
            : null;
        var cloudWithKey = cloudRow is not null && _apiKeys.HasApiKey(cloudRow.Provider.ToString().ToLowerInvariant());

        var recommended = RecommendedLocalModel.Name;
        var storedLocalRow = PredefinedModels.Models
            .FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, storedValue));

        var store = _enhancementModels.LocalModels;
        var offered = Services.AIEnhancement.LocalEngine.OnThisPcAvailability.IsOffered && store is not null;
        var pick = offered
            ? LocalModelsSection.RecommendedPick(_enhancementModels.OnThisPc, LocalHardwareProfile.Read())
            : null;

        var decision = ExpressSetupDefaults.Decide(
            stored, storedValue,
            storedIsServiceableLocal: PersistedLocalSelectionIsServiceable(storedValue, _parakeetAvailable),
            storedIsCloudWithKey: cloudWithKey,
            storedInstalled: OnDisk(storedValue),
            storedCannotRecogniseLanguage: ModelLanguageSupport.CannotRecognise(storedLocalRow, _selectedLanguage),
            recommendedModel: recommended,
            recommendedInstalled: OnDisk(recommended),
            // A prompt with its own provider or model would not run on the pick: offer nothing (ONB-14).
            builtInOffered: pick is not null && !PromptRouteThatWillRun().HasTextOverride,
            aiProviderStored: _settings.Contains(AppDefaults.AiProvider),
            aiSwitchedOff: _settings.Contains(AppDefaults.AiEnhancementEnabled)
                           && !_settings.GetBool(AppDefaults.AiEnhancementEnabled),
            builtInPickInstalled: pick is not null && store!.IsInstalled(pick));
        return new ExpressSetupPlan(decision, pick);
    }

    /// <summary>
    /// Carries out <see cref="DecideExpress"/>'s decision on the finish click (LNC-15). Both
    /// downloads run on app-lifetime owners — the Models page's view model and
    /// <see cref="Services.AIEnhancement.LocalEngine.BuiltInModelAdoption"/> — never this page's
    /// download attempt, which its <c>Unloaded</c> handler cancels.
    /// </summary>
    private void ApplyExpress(ExpressSetupPlan plan)
    {
        var decision = plan.Decision;
        var models = _speechModels;
        // The rows' IsSelected too: the Models page reads them, and this singleton may have been
        // built before the write, from the Defaults fallback.
        if (decision.WriteSpeechModel)
            models.PersistSelectionWithoutLoading(decision.SpeechModel);
        if (decision.DownloadSpeechModel && SpeechRow(decision.SpeechModel) is { } row)
        {
            // ONB-15: a Cancel pressed during setup stands; Home lists the model with a Download button.
            if (SpeechDownloadCancelled(row))
                models.KeepCancelledModelListed(row.Name);
            // The view model reports progress and errors on the Models page, and a recording made
            // before it finishes joins this download (the manager's per-model lock).
            else
                _earlySpeech.Want(row.Name);
        }

        if (plan.BuiltInModelId is not { } pick || decision.Ai == ExpressAiAction.LeaveAlone)
            return;
        if (!_expressAiOn)
        {
            // Turned off on the Done step: nothing downloads, and the switch is stored OFF so a
            // relaunched wizard (and the built-in model adoption) read it as the user's choice.
            _settings.SetBool(AppDefaults.AiEnhancementEnabled, false);
            return;
        }
        _enhancement.SelectedProvider = Services.AIEnhancement.AIProvider.OnThisPc;
        if (decision.Ai == ExpressAiAction.UseInstalledNow)
            _builtInAdoption.UseNow(pick);
        else
            _ = _builtInAdoption.Start(pick);
    }

    private ExpressSetupPlan WithInstalledPick(ExpressSetupPlan plan)
        => plan with
        {
            Decision = WithInstalledPick(plan.Decision,
                SpeechRow(plan.Decision.SpeechModel) is { } row && SpeechDownloadStopped(row),
                _speechModels.InstalledAlternativeTo(plan.Decision.SpeechModel, _selectedLanguage)?.Name,
                _installedSpeechPick),
        };

    /// <summary>ONB-21: Express's decision with the installed model picked after the download stopped, while it stays stopped and that model is still the one offered.</summary>
    internal static ExpressSetupDecision WithInstalledPick(ExpressSetupDecision decision, bool stopped, string? offered, string? picked)
        => decision.DownloadSpeechModel && stopped && picked is not null && picked == offered
            ? decision with { SpeechModel = picked, WriteSpeechModel = true, DownloadSpeechModel = false }
            : decision;

    /// <summary>ONB-21: Retry and an installed model under the Done step's line, once the speech download was cancelled or failed.</summary>
    private void FillStoppedDownloadActions(FlowPanel panel, ExpressSetupDecision decision)
    {
        panel.Children.Clear();
        var show = decision.DownloadSpeechModel && SpeechRow(decision.SpeechModel) is { IsDownloading: false, IsDownloaded: false } row
                   && SpeechDownloadStopped(row);
        panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        panel.Children.Add(AppTheme.CreateCompactButton("Retry download", onClick: (_, _) =>
        {
            // The row of buttons goes away on a start, which moves Finish up under the pointer (UI-29).
            HoldPointerClicksForDoubleClick();
            _earlySpeech.Want(decision.SpeechModel);
        }));
        if (_speechModels.InstalledAlternativeTo(decision.SpeechModel, _selectedLanguage) is { } installed)
        {
            panel.Children.Add(AppTheme.CreateCompactButton($"Use {installed.DisplayName}", onClick: (_, _) =>
            {
                _installedSpeechPick = installed.Name;
                ShowStep(_step);
            }));
        }
    }

    // True from the click on Cancel, while the attempt itself may still be ending.
    private static bool SpeechDownloadCancelled(ModelItemViewModel row)
        => Services.Transcription.BackgroundDownloads.Instance.WasCancelledByUser(row.Name);

    private static bool SpeechDownloadStopped(ModelItemViewModel row)
        => SpeechDownloadState(row.IsDownloading, SpeechDownloadCancelled(row), row.ErrorMessage)
            is SetupSpeechDownload.Cancelled or SetupSpeechDownload.Failed;

    /// <summary>ONB-21: a failed attempt, a Retry included, counts as stopped like a Cancel.</summary>
    internal static SetupSpeechDownload SpeechDownloadState(bool downloading, bool cancelled, string? error)
        => cancelled ? SetupSpeechDownload.Cancelled
         : downloading ? SetupSpeechDownload.Running
         : !string.IsNullOrEmpty(error) ? SetupSpeechDownload.Failed
         : SetupSpeechDownload.AfterFinish;

    /// <summary>The Done step's line about what Express downloads, for this plan and the AI switch.</summary>
    private string? ExpressDownloadNote(ExpressSetupPlan plan, bool aiOn)
    {
        var decision = plan.Decision;
        var row = SpeechRow(decision.SpeechModel);
        var speech = decision.DownloadSpeechModel && row is not { IsDownloaded: true }
            ? PredefinedModels.Models.FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, decision.SpeechModel))
            : null;
        var ai = aiOn && decision.Ai == ExpressAiAction.DownloadThenAdopt && plan.BuiltInModelId is { } id
            ? Services.AIEnhancement.LocalEngine.LocalModelCatalog.Find(id)
            : null;
        return ExpressDownloadNote(
            speech is null ? null : (speech.DisplayName, speech.FileSizeBytes),
            ai is null ? null : (ai.DisplayName, ai.ToDownloadDescriptor().FileSizeBytes),
            row is null ? SetupSpeechDownload.AfterFinish
                : SpeechDownloadState(row.IsDownloading, SpeechDownloadCancelled(row), row.ErrorMessage),
            row?.ErrorMessage);
    }

    /// <summary>ONB-15: where the speech model's download stands when the Done step shows.</summary>
    internal enum SetupSpeechDownload { AfterFinish, Running, Cancelled, Failed }

    /// <summary>
    /// The Done step's line about Express's background downloads, or null when nothing downloads.
    /// It names each model and its size, and says what waits for it: a dictation waits for the
    /// speech model, and AI enhancement turns on once its model is in.
    /// </summary>
    internal static string? ExpressDownloadNote((string Name, long Bytes)? speech, (string Name, long Bytes)? ai,
        SetupSpeechDownload state = SetupSpeechDownload.AfterFinish, string? error = null)
        => (speech, ai) switch
        {
            ({ } s, _) when state != SetupSpeechDownload.AfterFinish => string.Join(" ", new[]
            {
                state == SetupSpeechDownload.Running
                    ? $"{s.Name} ({DownloadProgressText.Size(s.Bytes)}) is downloading. Dictation works once it has downloaded."
                    : state == SetupSpeechDownload.Failed ? $"{s.Name} ({DownloadProgressText.Size(s.Bytes)}): {error}"
                    : $"You cancelled the {s.Name} download ({DownloadProgressText.Size(s.Bytes)}). Dictation needs a speech model.",
                ExpressDownloadNote(null, ai),
            }.OfType<string>()),
            ({ } s, { } a) => $"After you finish, {s.Name} ({DownloadProgressText.Size(s.Bytes)}) and {a.Name} " +
                              $"({DownloadProgressText.Size(a.Bytes)}) download in the background; Home shows their " +
                              $"progress, with Cancel. Dictation works once {s.Name} has downloaded, AI enhancement " +
                              $"once {a.Name} has.",
            ({ } s, null) => $"After you finish, {s.Name} ({DownloadProgressText.Size(s.Bytes)}) downloads in the " +
                             "background; Home shows its progress, with Cancel. Dictation works once it has downloaded.",
            (null, { } a) => $"After you finish, {a.Name} ({DownloadProgressText.Size(a.Bytes)}) downloads in the " +
                             "background; Home shows its progress, with Cancel. AI enhancement turns on once it has " +
                             "downloaded.",
            _ => null,
        };

    // ────────────────────────────────────────────────────────────────
    // Shared helpers
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Adds a step header card to _contentPanel: a card containing a title TextBlock
    /// and an optional subtitle TextBlock.
    /// </summary>
    private void AddStepHeader(string title, string? subtitle = null, int titleFontSize = 24, int subtitleFontSize = 14)
    {
        var cardContent = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        cardContent.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = titleFontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Center
        }.AsHeading(1));

        if (subtitle != null)
        {
            cardContent.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = subtitleFontSize,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center
            });
        }

        _contentPanel.Children.Add(AppTheme.CreateCard(cardContent));
    }

    /// <summary>
    /// Creates a key validation status panel (FontIcon + TextBlock) and a setter action.
    /// Used for API key validation feedback in both cloud transcription and AI enhancement steps.
    /// </summary>
    private static (Grid panel, Action<string, string, Windows.UI.Color, bool> setStatus) CreateKeyStatusPanel()
    {
        var icon = new FontIcon { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var panel = AppTheme.CreateStatusLine(icon, label);
        panel.Visibility = Visibility.Collapsed;
        panel.Margin = new Thickness(0, 2, 0, 0);

        void SetStatus(string glyph, string text, Windows.UI.Color color, bool visible = true)
        {
            icon.Glyph = glyph;
            icon.Foreground = AppTheme.Brush(color);
            label.Text = text;
            label.Foreground = AppTheme.Brush(color);
            panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        return (panel, SetStatus);
    }

    /// <summary>
    /// Greys out a key row's Provider box while one of its key checks runs (PR #1142). A check
    /// belongs to the provider it started for; a provider switch during it left the row's key box,
    /// status and model list showing another provider, which could delete a saved key, overwrite a
    /// new key with the old one, or let setup move on without checking the key typed for the other
    /// provider. Counted, because the Save button and Continue can each start a check on one row.
    /// Used by both key rows, like the status panel above.
    /// </summary>
    private static (Action Lock, Action Unlock) CreateProviderBoxLock(ComboBox providerCombo)
    {
        var checks = 0;
        return (
            () => { if (checks++ == 0) providerCombo.IsEnabled = false; },
            () => { if (--checks == 0) providerCombo.IsEnabled = true; });
    }

    /// <summary>
    /// Creates a selectable option card with icon, title, and subtitle.
    /// Used for the Express / Advanced path cards and the cloud / local transcription cards.
    ///
    /// <para>A <see cref="Button"/> since A11Y-2 (2026-10-23): it was a tapped <c>Border</c>, which
    /// Tab skips, so a keyboard user could take only the preselected path — Advanced setup could
    /// not be chosen. Callers wire <c>Click</c>. The card owns its brushes and gives the template's
    /// hover, press and disabled keys the same instances, so it looks as before (no hover tint) and
    /// <see cref="UpdateOptionStyle"/> recolours it in place. Narrator reads the title and, on the
    /// chosen card, "Selected".</para>
    /// </summary>
    private static Button CreateSelectableOption(string glyph, string title, string subtitle, bool isSelected)
    {
        var iconBlock = new FontIcon
        {
            Glyph = glyph,
            FontSize = 20,
            Foreground = AppTheme.Brush(isSelected ? AppTheme.AccentBlueText : AppTheme.TextSecondary),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var textPanel = new StackPanel { Spacing = 2 };
        textPanel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(isSelected ? AppTheme.AccentBlueText : AppTheme.TextSecondary),
            TextWrapping = TextWrapping.Wrap
        });
        textPanel.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap
        });

        // The star column bounds the texts' width, so they wrap at a larger Windows text size (ONB-22).
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(textPanel, 1);
        row.Children.Add(iconBlock);
        row.Children.Add(textPanel);

        var background = new SolidColorBrush();
        var borderBrush = new SolidColorBrush();
        var card = new Button
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(20, 14, 20, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = background,
            BorderBrush = borderBrush,
            // A click leaves focus where it was, as the Border did; Tab still reaches the card.
            AllowFocusOnInteraction = false,
            Content = row
        };
        foreach (var state in new[] { "PointerOver", "Pressed", "Disabled" })
        {
            card.Resources["ButtonBackground" + state] = background;
            card.Resources["ButtonBorderBrush" + state] = borderBrush;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, title);
        // The name replaces what the content would say, so the subtitle (a download size, what a
        // path adds) is given as help text, read after the name.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(card, subtitle);
        UpdateOptionStyle(card, isSelected);

        return card;
    }

    /// <summary>
    /// Updates an option card to selected (accent) or deselected (card) style, its icon and title
    /// colours included.
    /// </summary>
    private static void UpdateOptionStyle(Button card, bool isSelected)
    {
        if (card.Background is SolidColorBrush background)
            background.Color = isSelected ? AppTheme.ActivePillBg : AppTheme.CardBg;
        if (card.BorderBrush is SolidColorBrush borderBrush)
            borderBrush.Color = isSelected ? AppTheme.AccentBlue : AppTheme.CardBorderColor;
        card.BorderThickness = new Thickness(isSelected ? 2 : 1);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(card, isSelected ? "Selected" : string.Empty);
        UpdateOptionChildColors(card, isSelected);
    }

    /// <summary>
    /// Updates child text/icon colors inside a selectable option card.
    /// </summary>
    private static void UpdateOptionChildColors(Button card, bool isSelected)
    {
        if (card.Content is Grid row && row.Children.Count >= 2)
        {
            if (row.Children[0] is FontIcon icon)
                icon.Foreground = AppTheme.Brush(isSelected ? AppTheme.AccentBlueText : AppTheme.TextSecondary);
            if (row.Children[1] is StackPanel textPanel && textPanel.Children.Count > 0)
            {
                if (textPanel.Children[0] is TextBlock titleBlock)
                    titleBlock.Foreground = AppTheme.Brush(isSelected ? AppTheme.AccentBlueText : AppTheme.TextSecondary);
            }
        }
    }

    /// <summary>The route of the prompt AI will run, read as the adopter reads it (ONB-14).</summary>
    private PromptRoute PromptRouteThatWillRun()
        => PromptThatWillRun.Route(_enhancement, _settings, _enhancementModels.IsEnabled);

    /// <summary>What the finish click and the Done card read about AI enhancement (ONB-14).</summary>
    private SetupAiState ReadSetupAiState()
    {
        var store = _enhancementModels.LocalModels;
        return SetupAiFinish.Read(_settings,
            provider => _apiKeys.GetApiKey(provider.ToString().ToLowerInvariant()),
            _enhancement.RequiresApiKey,
            PromptRouteThatWillRun(),
            Services.AIEnhancement.LocalEngine.OnThisPcAvailability.IsOffered,
            _enhancementModels.OnThisPc?.InstalledModelIds() ?? [],
            id => store?.ActiveDownload(id) is not null);
    }

    /// <summary>Carries out <see cref="SetupAiFinish.Decide"/> on the finish click: provider, then model (through the one adopter), then the switch (ONB-14).</summary>
    private void SettleAiEnhancement()
    {
        var outcome = SetupAiFinish.Decide(ReadSetupAiState());
        if (outcome.ProviderWrite is { } provider)
            _settings.SetString(AppDefaults.AiProvider, provider.ToString());
        if (outcome is { Action: SetupModelAction.UseNow, ModelId: { } use })
            _builtInAdoption.UseNow(use);
        else if (outcome is { Action: SetupModelAction.Track, ModelId: { } track })
            _ = _builtInAdoption.Start(track);
        if (outcome.RemoveSwitch)
            _settings.Remove(AppDefaults.AiEnhancementEnabled);
        // Always: the view model re-reads the switch (restoring the prompt its OFF deactivated) and a model warmed for a removed ON is released.
        _enhancementModels.ReloadPrompts();
        _enhancementModels.ReloadFromSettings();
        _enhancement.SyncOnThisPcResidency();
        _settings.Flush();
    }

    /// <summary>
    /// The Done card's Updates value, one row for the two UPD-4b choices. Install is only ever
    /// triggered by a background check, so "install ON, check OFF" is reported as checks off —
    /// the same reading the Updates step enforces by greying the install switch.
    /// </summary>
    internal static string UpdatesSummary(bool checkEnabled, bool installEnabled)
        => !checkEnabled ? "Automatic checks OFF"
         : installEnabled ? "Check and install automatically"
         : "Check automatically, install when you choose";

    /// <summary>The Done card's "Help improve VoiceWink" value — both flags, always named, so a
    /// mixed state (set in Settings) reads as what it is rather than as one answer.</summary>
    internal static string HelpImproveSummary(bool crashReports, bool promptLogs)
        => $"Crash reports {(crashReports ? "ON" : "OFF")}, prompt logs {(promptLogs ? "ON" : "OFF")}";

    /// <summary>
    /// Creates a summary row for the Done step: icon + label on the left, value on the right.
    /// </summary>
    private static Border CreateSummaryRow(string glyph, string label, string value)
    {
        var valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            // ONB-8: the value column used to be Auto beside a star label column, so the label got only
            // what the value left — on the longest row (Help improve VoiceWink) that was nothing and
            // the two touched; past the card's 450 px cap the label was clipped outright. Now the label
            // column is Auto (it keeps its natural width at every card width the window can reach) and
            // the value takes the rest, right-aligned, wrapping when the card is too narrow, with a
            // fixed gap so the two never meet.
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(16, 0, 0, 0)
        };
        return CreateSummaryRow(glyph, label, valueBlock);
    }

    /// <summary>
    /// A Done-step row whose value is a switch (Express AI enhancement, the recording mute).
    /// </summary>
    private static Border CreateSummaryToggleRow(string glyph, string label, bool isOn, Action<bool> toggled)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = "ON",
            OffContent = "OFF",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, label);
        toggle.Toggled += (_, _) => toggled(toggle.IsOn);
        return CreateSummaryRow(glyph, label, toggle);
    }

    private static Border CreateSummaryRow(string glyph, string label, FrameworkElement valueElement)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center
        };

        var leftPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, labelBlock }
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(leftPanel, 0);
        Grid.SetColumn(valueElement, 1);
        grid.Children.Add(leftPanel);
        grid.Children.Add(valueElement);

        return new Border
        {
            Background = AppTheme.TransparentBrush,
            Padding = new Thickness(4, 4, 4, 4),
            Child = grid
        };
    }

    /// <summary>The provider's key link with the key setup guide beside it (UI-56).</summary>
    private static FlowPanel WithKeyGuide(HyperlinkButton consoleLink) => new()
    {
        HorizontalSpacing = 12,
        Children =
        {
            consoleLink,
            new HyperlinkButton
            {
                Content = AppTheme.KeyGuideText,
                NavigateUri = new Uri(VoiceWinkUrls.ByokSetup),
                FontSize = 12,
                Padding = new Thickness(0),
            },
        },
    };

    /// <summary>Creates a label + control row for form-style layout.</summary>
    private static StackPanel CreateLabeledRow(string label, UIElement control)
    {
        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 0, 0, 4)
        };
        return new StackPanel { Children = { labelBlock, control } };
    }

    /// <summary>Creates a mode explanation row with icon, title, and description using Grid for proper text wrapping.</summary>
    private static Grid CreateModeRow(string glyph, string title, string description)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0)
        };

        var textPanel = new StackPanel { Spacing = 2 };
        textPanel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary)
        });
        textPanel.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(textPanel, 1);
        icon.Margin = new Thickness(0, 2, 12, 0);
        grid.Children.Add(icon);
        grid.Children.Add(textPanel);

        return grid;
    }


    /// <summary>Creates a Back button (does not add to panel).</summary>
    private Button CreateBackButton()
    {
        var btn = AppTheme.CreateSecondaryButton("Back");
        btn.Tag = BackTag;
        btn.Click += (_, _) => ShowStep(_step - 1);
        return btn;
    }

    private void AddButtonRow(params FrameworkElement[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 12,
            Margin = new Thickness(0, 8, 0, 0)
        };
        foreach (var btn in buttons)
        {
            btn.Margin = new Thickness(0);
            row.Children.Add(btn);
        }
        _contentPanel.Children.Add(row);
    }
}
