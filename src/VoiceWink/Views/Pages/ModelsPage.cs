using System.ComponentModel;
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
using VoiceWink.Services.System;
using VoiceWink.Services.Transcription;
using VoiceWink.Services.Transcription.Clients;
using VoiceWink.ViewModels;
using VoiceWink.Views.Dialogs;

namespace VoiceWink.Views.Pages;

/// <summary>
/// Model management page.
/// All UI built in code to bypass PRI/XAML resource loading issues.
/// </summary>
public sealed class ModelsPage : Page
{
    private static ILogger Logger => Log.ForContext<ModelsPage>();

    private readonly ModelManagementViewModel _viewModel;
    private readonly ApiKeyManager _apiKeyManager;
    private readonly PropertyChangedEventHandler _vmPropertyChanged;
    private readonly List<(ModelItemViewModel model, PropertyChangedEventHandler handler)> _modelHandlers = new();
    private StackPanel? _modelList;
    private SpeedRatingsNotice.Tracker? _speedNotice;
    private StackPanel? _cloudProviderList;
    private ComboBox? _languageCombo;
    private MyLanguagesEditor? _myLanguages;
    private TextBlock? _gpuAdvisory;
    private TextBlock? _gpuStatus;
    private readonly Action _onGpuSelfTestChanged;
    private readonly Action _onSpeedMeasured;
    private TextBlock? _activeModelName;
    private TextBlock? _activeModelSize;
    private TextBlock? _activeRouteTag;
    private TextBlock? _languageNote;
    private readonly EnhancementViewModel _enhancement;

    /// <param name="openLanguages">Open at the language drop-down with its list open (UI-55).</param>
    public ModelsPage(EnhancementViewModel enhancement, bool openLanguages = false)
    {
        RequestedTheme = AppTheme.ElementTheme;
        Background = AppTheme.Brush(AppTheme.ContentBg);
        _enhancement = enhancement;
        _viewModel = App.Services.GetRequiredService<ModelManagementViewModel>();
        _speedNotice = _viewModel.CreateSpeedNotice();
        _apiKeyManager = App.Services.GetRequiredService<ApiKeyManager>();
        BuildUI();
        if (openLanguages) AppTheme.ScrollToOnLoad(this, () => _languageCombo!, () => AppTheme.OpenPicker(_languageCombo!));
        // UI-12: the GPU row's status line follows the self-test as it runs — raised on the
        // warm-up's thread, so hop to the dispatcher and honour the unload fence like every
        // other queued rebuild here.
        _onGpuSelfTestChanged = () => this.EnqueueWhileLoaded(Detach, RefreshGpuAdvisory);
        // A speech speed check stores its time off the UI thread and raises no ViewModel event,
        // so without this an open page kept the estimate (Kimi diff r2).
        _onSpeedMeasured = () => this.EnqueueWhileLoaded(Detach, RefreshModelList);
        _vmPropertyChanged = (_, e) =>
        {
            if (e.PropertyName is nameof(ModelManagementViewModel.SelectedModelName)
                or nameof(ModelManagementViewModel.SelectedLanguage))
                this.EnqueueWhileLoaded(Detach, RefreshModelList);
        };
        // No constructor rebuild: the fence below starts CLOSED and Loaded performs the
        // initial rebuild (Codex R2 — a page that never loads, e.g. MainWindow's handled
        // add/remove COM failure, must never run its queued rebuild and pin handlers onto
        // the singleton VM's items with no unload ever coming).
        Loaded += (_, _) =>
        {
            _isUnloaded = false;
            // Detach-before-attach: Loaded can refire without a paired Unloaded — a
            // second subscription would double-fire every VM change (Codex R1).
            _viewModel.PropertyChanged -= _vmPropertyChanged;
            _viewModel.ReloadSelectionFromSettings(); // SET-3: a settings import may have changed the model or language; before the subscribe, which would queue extra rebuilds.
            _viewModel.PropertyChanged += _vmPropertyChanged;
            GpuWarmup.Instance.SelfTestChanged -= _onGpuSelfTestChanged;
            GpuWarmup.Instance.SelfTestChanged += _onGpuSelfTestChanged;
            if (SpeechSpeedCheck.Current is { } speedCheck)
            {
                speedCheck.Measured -= _onSpeedMeasured;
                speedCheck.Measured += _onSpeedMeasured;
            }
            // Re-read disk BEFORE building the cards. The VM is a singleton whose LoadModels() ran
            // once at construction, so without this a model deleted from disk stayed "downloaded"
            // for the rest of the process (UAT 15.16, 2026-07-25). In-place + fail-soft.
            _viewModel.RefreshDownloadedState();
            RefreshModelList();
        };
        this.Unloaded += OnUnloaded;
    }

    // Unload fence (F13, Codex R1): RefreshModelList QUEUES its rebuild, so a callback
    // enqueued just before navigation could otherwise run AFTER OnUnloaded's drain and
    // re-subscribe card handlers onto the singleton VM's items with no later unload to
    // detach them — recreating the leak the drain fixes. Starts CLOSED (Codex R2): only
    // a page that actually LOADS may rebuild, so a construction that never enters the
    // tree can't subscribe anything that no unload will ever detach.
    private bool _isUnloaded = true;

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    // Not called from RefreshModelList: Loaded queues the first build, and a wrong IsLoaded there would leave the page empty (HIS-30).
    private void Detach()
    {
        _isUnloaded = true;
        _viewModel.PropertyChanged -= _vmPropertyChanged;
        GpuWarmup.Instance.SelfTestChanged -= _onGpuSelfTestChanged;
        if (SpeechSpeedCheck.Current is { } speedCheck) speedCheck.Measured -= _onSpeedMeasured;
        // Per-model card handlers subscribe onto the SINGLETON ModelManagementViewModel's
        // ModelItemViewModels, and MainWindow creates a fresh page per navigation — without
        // this drain every past visit's closures (capturing this page's controls) stayed
        // subscribed forever: a leak per visit, hottest during downloads (F13).
        DetachModelHandlers();
    }

    // The ONE unsubscribe loop for per-model card handlers — shared by OnUnloaded and
    // RefreshModelList's rebuild (which drains before re-subscribing fresh card closures).
    private void DetachModelHandlers()
    {
        foreach (var (model, handler) in _modelHandlers)
        {
            model.PropertyChanged -= handler;
        }
        _modelHandlers.Clear();
    }

    private void BuildUI()
    {
        // ── Page header ───────────────────────────────────────────────
        var header = AppTheme.CreatePageHeader("Models", "Select a built-in or cloud model for transcription.");

        // ── Default model info card ───────────────────────────────────
        var activeModelSection = AppTheme.CreateSectionHeader("Active model");
        activeModelSection.Margin = new Thickness(0, 0, 0, 12); // reduce top gap after page header
        var defaultModelCard = CreateDefaultModelCard();

        // ── Local Models section ──────────────────────────────────────
        var localSection = AppTheme.CreateSectionHeader("Built-in models");
        var localRoute = CreateSectionRouteLine("Audio stays on this PC.");
        // UI-11: the GPU acceleration row leads the section, above the rows whose speed stars it
        // governs — those are rendered per engine from LocalComputeSnapshot, so this is the one
        // page where the toggle's effect is visible.
        var gpuCard = BuildGpuAccelerationCard();
        _modelList = new StackPanel { Spacing = 12 };

        // ── Language selector ─────────────────────────────────────────
        var languageSection = AppTheme.CreateSectionHeader("Language");
        var languageCombo = BuildLanguageCombo();

        // ── Cloud Providers section ─────────────────────────────────
        var cloudSection = AppTheme.CreateSectionHeader("Cloud providers");
        var cloudRoute = CreateSectionRouteLine("Audio is sent to the provider you choose.");
        // UI-56: once for the section, because each provider's own header row is full.
        var cloudIntro = new FlowPanel
        {
            HorizontalSpacing = 12,
            Margin = cloudRoute.Margin,
            Children = { cloudRoute, AppTheme.CreateKeyGuideLink(12) },
        };
        cloudRoute.Margin = default;
        _cloudProviderList = new StackPanel { Spacing = 16 };

        var root = new StackPanel
        {
            Children =
            {
                header,
                activeModelSection,
                defaultModelCard,
                languageSection,
                languageCombo,
                localSection,
                localRoute,
                gpuCard,
                _modelList,
                cloudSection,
                cloudIntro,
                _cloudProviderList
            }
        };

        AppTheme.SetPageScrollContent(this, root);
    }

    /// <summary>
    /// UI-11: the GPU acceleration row, moved here from Settings → General (which is otherwise
    /// window/startup behaviour). It governs both local engines, and the speed stars on this page
    /// are the one place its effect shows.
    ///
    /// <para>Everything below is carried over unchanged from the Settings card, including the
    /// reasons:</para>
    ///
    /// <para>TRN-53/UI-12: the copy used to state the restart requirement; TRN-59's modal now
    /// says it at the moment of the flip and offers the restart, so the standing sentence was
    /// removed (owner, 2026-09-04). The fact it stated is unchanged — the native load order is
    /// process-wide and frozen at the first decode, so a flip cannot apply mid-session by
    /// construction. That is also why the stars on this page do not move until the next launch:
    /// they follow the RESOLVED backend (TRN-52), never the stored preference.</para>
    ///
    /// <para>TRN-61: the row's PRESENTATION comes from the pre-boot Vulkan probe verdict — disabled
    /// and shown OFF only when the toggle is inert for BOTH engines (no Vulkan loader on the
    /// system); a Whisper-only decline keeps the row live and adds the amber advisory below. The
    /// displayed state goes INTO the factory: the toggle factory wires Toggled → onChanged at
    /// construction, so setting IsOn AFTERWARDS would fire the handler and WRITE the persisted
    /// value — the trap the card names. A probe verdict is about THIS machine at THIS boot; the
    /// stored preference stays the user's.</para>
    ///
    /// <para>TRN-50: a failed GPU self-test adds its own amber sentence (which adapter, which
    /// engine is on the CPU, and that off/on re-tests). Read from the LIVE marker through the
    /// warm-up instance — never a boot snapshot — so a re-arm shows on the next page build.</para>
    ///
    /// <para>UI-12: that sentence is scoped to the SELECTED model's engine, so a Parakeet failure
    /// is not shown to a user running Whisper. The selection changes without leaving the page, so
    /// the advisory is a FIELD refreshed by <see cref="RefreshGpuAdvisory"/> rather than a child
    /// added at build time — it is created once, always, and shown or collapsed. The toggle row
    /// itself is deliberately NOT re-rendered: its state comes from the pre-boot probe and the
    /// persisted value, and assigning <c>IsOn</c> after construction would fire <c>Toggled</c> and
    /// write the setting (the trap named above).</para>
    /// </summary>
    private Border BuildGpuAccelerationCard()
    {
        var presentation = CurrentGpuPresentation();

        var row = GpuAccelerationRow.Build(presentation, OnGpuAccelerationToggled);

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(row);
        // TRN-61: amber, in the hotkey-warning style — an actual issue on this machine, never a
        // standing explanation of how the control works. Collapsed when there is nothing to say.
        _gpuAdvisory = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        content.Children.Add(_gpuAdvisory);
        // UI-12: the neutral status line ("Checking…" / "hasn't been checked … yet")
        // — secondary text, never amber: it is progress, not a problem.
        _gpuStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        content.Children.Add(_gpuStatus);
        ApplyGpuLines(presentation);

        return AppTheme.CreateCard(content);
    }

    /// <summary>The row's presentation right now — the pre-boot probe verdict, the persisted
    /// preference, the LIVE self-test marker, and (UI-12) the engine behind the selected model.
    /// <c>ModelRatings.RuntimeOf</c> is the same catalog-derived answer the speed stars use, so
    /// the advisory and the stars can never disagree about which engine a row belongs to; a cloud
    /// or unrecognised selection yields null, which keeps the union.</summary>
    private GpuTogglePresentation CurrentGpuPresentation()
    {
        var runtime = ModelRatings.RuntimeOf(_viewModel.SelectedModelName);
        // ONE snapshot per render (Codex diff r1 Blocker): the provider reads live child state on
        // every call, so two reads could pair a true "on the GPU" flag with a name taken after the
        // child changed — and the tick would then fall back to a persisted name and claim it live.
        var compute = LocalComputeSnapshot.Current;
        return GpuToggleAvailability.Decide(
            GpuToggleAvailability.Current,
            _viewModel.GpuAccelerationEnabled,
            // TRN-64 PR 2: Whisper verdicts are per MODEL, so the summary carries the selected
            // model's own — the positive tick must never speak for a model nobody judged.
            GpuWarmup.Instance.ReadSelfTestSummary(runtime == LocalRuntimeKind.Whisper ? _viewModel.SelectedModelName : null) ?? default,
            runtime,
            // UI-12: "hasn't been checked … yet" is shown only for a model that
            // is on disk — a fresh install with nothing downloaded never preloads, and a missing
            // GGUF never warms (Codex diff r2). The row's flag is the same one the Download /
            // Select buttons render from.
            selectedModelInstalled: _viewModel.Models.FirstOrDefault(m => m.IsSelected)?.IsDownloaded ?? false,
            // TRN-64 PR 2 (self-review): "is running on your graphics card" is a claim about THIS
            // process, so it needs the engine resolved on the GPU here — the same snapshot the
            // speed stars render from, so the tick and the stars can never disagree.
            selectedEngineOnGpu: runtime is { } engine && compute.For(engine) == LocalCompute.Gpu,
            // UI-14: the adapter that engine is on in THIS process, from the SAME snapshot, so the
            // tick names what the stars rate — never a persisted name the live child may not match.
            liveGpuName: runtime is { } liveEngine ? compute.GpuNameFor(liveEngine) : null);
    }

    /// <summary>UI-12: re-evaluate the two lines under the switch for the current selection and
    /// the live marker. Called from <see cref="RefreshModelList"/> (every SelectedModelName
    /// change), from the toggle's own change handler (so a flip OFF drops a stale warning at
    /// once instead of at the next navigation), and from <see cref="GpuWarmup.SelfTestChanged"/>
    /// (so "Checking…" becomes the verdict without leaving the page).</summary>
    private void RefreshGpuAdvisory() => ApplyGpuLines(CurrentGpuPresentation());

    private void ApplyGpuLines(GpuTogglePresentation presentation)
    {
        if (_gpuAdvisory is not null)
        {
            _gpuAdvisory.Text = presentation.Advisory ?? string.Empty;
            _gpuAdvisory.Visibility = presentation.Advisory is null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (_gpuStatus is not null)
        {
            _gpuStatus.Text = presentation.Status ?? string.Empty;
            _gpuStatus.Visibility = presentation.Status is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>TRN-59: the write, then the restart offer (<see cref="GpuAccelerationRow.Apply"/>).
    /// UI-12: the lines under the switch follow the flip at once — OFF hides a self-test warning
    /// (the user chose the CPU), ON after a re-arm shows what the cleared marker owes.</summary>
    private void OnGpuAccelerationToggled(bool isOn)
        => GpuAccelerationRow.Apply(isOn,
            () => _viewModel.GpuAccelerationEnabled,
            value => _viewModel.GpuAccelerationEnabled = value,
            _viewModel.AppRestart,
            () => XamlRoot,
            RefreshGpuAdvisory);

    /// <summary>
    /// Builds the language selection card: <see cref="LanguagePickerRows"/>, and under it the
    /// "My languages" pickers while that row is chosen (LNG-1).
    /// Each ComboBoxItem stores the ISO code as its Tag for lossless round-tripping.
    /// </summary>
    private Border BuildLanguageCombo()
    {
        _languageCombo = new ComboBox
        {
            Width = 200,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var combo = _languageCombo;
        AppTheme.AllowParentScroll(combo);

        _myLanguages = new MyLanguagesEditor(_viewModel.SetMyLanguages);
        LanguagePickerRows.Fill(combo, LanguagePickerRows.ForModelsPage(_viewModel.SelectedLanguage),
            LanguageSet.IsSet(_viewModel.SelectedLanguage) ? LanguagePickerRows.MyLanguagesTag : _viewModel.SelectedLanguage);
        if (LanguageSet.IsSet(_viewModel.SelectedLanguage)) _myLanguages.Show(_viewModel.SelectedLanguage);

        combo.SelectionChanged += (s, e) =>
        {
            if ((combo.SelectedItem as ComboBoxItem)?.Tag is not string code) return;
            if (code != LanguagePickerRows.MyLanguagesTag)
            {
                _myLanguages.View.Visibility = Visibility.Collapsed;
                _viewModel.SelectedLanguage = code;
                return;
            }
            // The remembered list comes back; with none yet, the pickers start from the language in use.
            if (!LanguageSet.IsSet(_viewModel.SelectedLanguage) && _viewModel.MyLanguages is { Length: > 0 } remembered)
                _viewModel.SelectedLanguage = remembered;
            _myLanguages.Show(_viewModel.SelectedLanguage);
            _viewModel.SelectedLanguage = _myLanguages.Value; // an imported code the pickers cannot show gives way to what they show
        };

        var titleBlock = new TextBlock
        {
            Text = "Transcription language",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(combo, titleBlock); // SET-6: also how a search result finds it

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleBlock, 0);
        Grid.SetColumn(combo, 1);
        grid.Children.Add(titleBlock);
        grid.Children.Add(combo);

        // The selected model may not be able to honour the selected language — Parakeet
        // auto-detects and covers 25 European languages, so a pinned Chinese silently becomes
        // auto-detect against an engine with no Chinese. Before change D that fact reached the user
        // only as a log line.
        //
        // A sibling TextBlock, deliberately NOT per-item annotation of the combo: rebuilding a live
        // ComboBox's items is the operation behind this repo's fatal COMException 0x80070490
        // (ENH-7) and the 0x800F1000 crash (2026-08-03), and a UIElement in a ComboBoxItem's
        // Content is forbidden outright. Updated in place by RefreshModelList, same as the active
        // model's subtitle.
        _languageNote = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        var stack = new StackPanel();
        stack.Children.Add(grid);
        stack.Children.Add(_myLanguages.View);
        stack.Children.Add(_languageNote);
        UpdateLanguageNote();

        return new Border
        {
            Background = AppTheme.Brush(AppTheme.CardBg),
            BorderBrush = AppTheme.Brush(AppTheme.CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = stack
        };
    }

    /// <summary>
    /// Show or hide the "this model cannot serve that language" note.
    ///
    /// <para>Every word comes from <see cref="ModelLanguageSupport.ComposeLanguageNote"/> — a pure
    /// function, so the wording is unit-testable without a page, and so the coverage phrase stays a
    /// single sourced string rather than a second hand-maintained copy of one already rendered a few
    /// rows above (the drift TRN-3 and TRN-8 spent their review rounds eliminating).</para>
    /// </summary>
    private void UpdateLanguageNote()
    {
        if (_languageNote is null) return;

        var model = EffectiveTranscriptionLanguage.Find(_viewModel.SelectedModelName);
        var note = ModelLanguageSupport.ComposeModelsPageNote(model, _viewModel.SelectedLanguage);

        _languageNote.Text = note ?? "";
        _languageNote.Foreground = AppTheme.Brush(
            EffectiveTranscriptionLanguage.For(model, _viewModel.SelectedLanguage).Diverges ? AppTheme.WarningText : AppTheme.SubtleText);
        _languageNote.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>UI-58: the line under a section header that says where that section's audio goes.</summary>
    private static TextBlock CreateSectionRouteLine(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = AppTheme.Brush(AppTheme.SubtleText),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, -6, 0, 12),
    };

    private static TextBlock CreateRouteTagText() => new()
    {
        FontSize = 12,
        Foreground = AppTheme.Brush(AppTheme.SubtleText),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 0),
        Visibility = Visibility.Collapsed,
    };

    /// <summary>UI-58: where the selected speech model sends audio; null while it cannot run (not downloaded, no key, no model, blocked by Local only).</summary>
    private DataRouteTag.Route? CurrentSpeechRoute()
    {
        if (_viewModel.Models.FirstOrDefault(m => m.IsSelected) is { } local)
            return local.IsDownloaded && local.UnavailableReason.Length == 0 ? DataRouteTag.Route.ThisPc : null;
        var selectedName = CloudModels.Canonicalize(_viewModel.SelectedModelName);
        return !_enhancement.LocalOnly && CloudModels.Models.FirstOrDefault(m => m.Name == selectedName) is { } cloud
               && _apiKeyManager.HasApiKey(cloud.Provider.ToString().ToLowerInvariant())
            ? new DataRouteTag.Route(cloud.Provider.ToString())
            : null;
    }

    /// <summary>UI-58: the Active Model card's tag, hidden while either route is undecided.</summary>
    private void RefreshRouteTag()
    {
        if (_activeRouteTag is null || _isUnloaded) return;
        string? tag = null;
        try
        {
            var (aiOn, text) = _enhancement.StoredTextRoute();
            tag = DataRouteTag.Compose(CurrentSpeechRoute(), aiOn, text);
        }
        catch (Exception ex)
        {
            // A tag must never take the page down; an unreadable route reads as undecided.
            Logger.Warning(ex, "Models page: data route tag unavailable");
        }
        _activeRouteTag.Text = tag ?? "";
        _activeRouteTag.Visibility = tag is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Creates a highlighted card showing the currently active model at the top of the page.
    /// </summary>
    private Border CreateDefaultModelCard()
    {
        var activeModel = _viewModel.Models.FirstOrDefault(m => m.IsSelected);
        var modelName = activeModel?.DisplayName ?? "No model selected";
        var modelSize = activeModel?.FileSizeDisplay ?? "";

        var iconBorder = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = AppTheme.Brush(AppTheme.ActivePillBg),
            Child = new FontIcon
            {
                Glyph = "\uE8D6", // Microphone icon
                FontSize = 18,
                Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        _activeModelName = new TextBlock
        {
            Text = modelName,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary)
        };

        _activeModelSize = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            // TRN-7: the subtitle gained the star pair, so it is now long enough to reach the
            // Active badge — size, then TWO five-glyph star pairs, then a language bucket.
            // Deliberately no example row here: this comment carried one, and it went stale twice
            // in a single day as the speed stars moved. Star VALUES cannot change the width (a
            // pair is always five glyphs either way), so the worst case is only ever the longest
            // size and language strings, and naming a row added nothing but something to rot.
            // Wrapping keeps it readable instead of clipping the language bucket off the end.
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };

        SetRatingText(_activeModelSize, modelSize);

        _activeRouteTag = CreateRouteTagText();
        var textPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            Children = { _activeModelName, _activeModelSize, _activeRouteTag }
        };

        // Active badge
        var activeBadge = AppTheme.CreateActiveStatusBadge();

        // TRN-7: a two-column Grid, NOT the horizontal StackPanel this used to be. A horizontal
        // StackPanel measures its children with INFINITE available width, so the subtitle's
        // TextWrapping had no bound to wrap against — the text ran to its natural width and
        // clipped under the Active badge, i.e. the wrap was decorative and the fix ineffective
        // (Codex diff review). Auto for the icon, star for the text, so the text column gets a
        // real bounded width; textPanel is a VERTICAL StackPanel, which passes that bound down
        // to the TextBlock. Its 14 px left margin still supplies the gap after the icon.
        var leftPanel = new Grid();
        leftPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(iconBorder, 0);
        Grid.SetColumn(textPanel, 1);
        leftPanel.Children.Add(iconBorder);
        leftPanel.Children.Add(textPanel);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(leftPanel, 0);
        Grid.SetColumn(activeBadge, 1);
        grid.Children.Add(leftPanel);
        grid.Children.Add(activeBadge);

        return AppTheme.CreateCard(grid);
    }

    private void RefreshModelList()
    {
        if (_modelList == null) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            // A rebuild queued before navigation must not run after OnUnloaded's drain —
            // it would re-subscribe onto the singleton VM with no future unload (F13).
            if (_isUnloaded) return;
            // Model or language changed — either can make the note appear, change or go away.
            UpdateLanguageNote();
            // UI-12: and the model change can make the GPU self-test warning appear or go away,
            // because it is scoped to the selected model's engine.
            RefreshGpuAdvisory();

            // Unsubscribe stale PropertyChanged handlers from previous model cards
            DetachModelHandlers();

            _modelList.Children.Clear();

            // TRN-52: ONE compute snapshot per refresh, handed to every row AND the Active Model
            // card below. Reading LocalComputeSnapshot.Current per call would let a Parakeet
            // Auto→Cpu latch (or a Whisper fall-back from its pinned order) land between two reads
            // and leave the selected row and its card showing different speed stars until the next
            // navigation (Codex diff r1 Blocker). The snapshot is still re-read on every refresh.
            var compute = LocalComputeSnapshot.Current;
            // ONE read of the measurements for the whole render, like the compute snapshot.
            var speeds = TranscriptionSpeedStore.Current?.Snapshot();

            // 2026-10-03: a change in the local rows' speed stars (a speed check finished, the GPU
            // switched) is announced once, never silent.
            var rated = _viewModel.Models
                .Select(m => (m.Name, Rating: ModelRatings.Find(m.Name)))
                .Where(m => m.Rating is not null)
                .ToList();
            // The build before this one showed the table's own stars.
            if (_speedNotice?.Show(
                    SpeedRatingsNotice.Fingerprint(rated.Select(m => (m.Name, ModelRatings.SpeedFor(m.Rating!, compute, speeds)))),
                    SpeedRatingsNotice.Fingerprint(rated.Select(m => (m.Name, ModelRatings.TableSpeed(m.Rating!, compute))))) == true)
            {
                _modelList.Children.Add(new TextBlock
                {
                    Text = SpeedRatingsNotice.Text,
                    FontSize = 12,
                    Foreground = AppTheme.Brush(AppTheme.TextSecondary),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            var parakeetAvailable = _viewModel.Models.FirstOrDefault(m => ModelDiskReconciliation.IsSameModel(m.Name, DefaultLocalModel.ParakeetName))
                is { UnavailableReason.Length: 0 };
            var recommended = DefaultLocalModel.Resolve(parakeetAvailable, _viewModel.SelectedLanguage);
            foreach (var model in _viewModel.Models)
            {
                _modelList.Children.Add(CreateModelCard(model, compute, speeds,
                    isRecommended: ModelDiskReconciliation.IsSameModel(model.Name, recommended)));
            }

            // Update the active model status card — check local models first, then cloud
            var activeModel = _viewModel.Models.FirstOrDefault(m => m.IsSelected);
            if (activeModel != null)
            {
                if (_activeModelName != null)
                    _activeModelName.Text = activeModel.DisplayName;
                if (_activeModelSize != null)
                    SetRatingText(_activeModelSize, ComposeActiveModelSubtitle(
                        activeModel.FileSizeDisplay,
                        GetRatingStarsLabel(activeModel.Name, compute, speeds),
                        GetLanguageSupportLabel(activeModel.Name)));
            }
            else
            {
                // No local model is selected — check if a cloud model is active.
                // Canonicalize (PRM-3): an oddly-cased persisted name still matches
                // its catalog entry.
                var selectedName = CloudModels.Canonicalize(_viewModel.SelectedModelName);
                var cloudModel = CloudModels.Models.FirstOrDefault(m => m.Name == selectedName);
                if (cloudModel != null)
                {
                    if (_activeModelName != null)
                        _activeModelName.Text = cloudModel.DisplayName;
                    if (_activeModelSize != null)
                        SetRatingText(_activeModelSize, ComposeActiveModelSubtitle(
                            cloudModel.Provider.ToString(),
                            GetRatingStarsLabel(cloudModel.Name, compute, speeds),
                            GetLanguageSupportLabel(cloudModel.Name)));
                }
                else
                {
                    // ONB-6: neither a local row nor a cloud model — recording refuses this
                    // selection, so name the model this PC should use instead.
                    if (_activeModelName != null)
                        _activeModelName.Text = "No model selected";
                    if (_activeModelSize != null)
                        SetRatingText(_activeModelSize, UnusableModelSelection.RecommendationLine(
                            parakeetAvailable, _viewModel.SelectedLanguage));
                }
            }
            RefreshRouteTag();

            // Sync language combo with ViewModel (may have changed on model select)
            if (_languageCombo != null)
            {
                // LNG-1: the "My languages" pickers pass through one or no language while they are being filled.
                var editing = _myLanguages?.View.Visibility == Visibility.Visible && _myLanguages.Value == _viewModel.SelectedLanguage;
                var shown = editing || LanguageSet.IsSet(_viewModel.SelectedLanguage)
                    ? LanguagePickerRows.MyLanguagesTag : _viewModel.SelectedLanguage;
                if (shown == LanguagePickerRows.MyLanguagesTag && !editing) _myLanguages?.Show(_viewModel.SelectedLanguage);
                foreach (ComboBoxItem item in _languageCombo.Items)
                {
                    if (item.Tag is string tag && tag == shown)
                    {
                        _languageCombo.SelectedItem = item;
                        break;
                    }
                }
            }

            // Refresh cloud provider cards
            RefreshCloudProviders();
        });
    }

    private UIElement CreateModelCard(ModelItemViewModel model, LocalComputeSnapshot compute,
        TranscriptionSpeedStore? speeds, bool isRecommended)
    {
        // A selected model still downloading is not in use yet (Express setup selects it before the
        // download ends), so it is shown as a download until it is installed.
        var isActive = model.IsSelected && model.IsDownloaded;

        // A download started elsewhere (Express setup, a recording) changes these while the page is
        // open; the card is rebuilt so it turns Active and loses its progress panel when it ends.
        PropertyChangedEventHandler stateHandler = (_, e) =>
        {
            if (e.PropertyName is nameof(ModelItemViewModel.IsDownloaded) or nameof(ModelItemViewModel.IsDownloading))
                this.EnqueueWhileLoaded(Detach, RefreshModelList);
        };
        model.PropertyChanged += stateHandler;
        _modelHandlers.Add((model, stateHandler));

        // ── Left side: icon + model info ──────────────────────────────
        var iconBg = isActive
            ? AppTheme.Brush(ColorHelper.FromArgb(51, 48, 209, 88))   // green 20%
            : model.IsDownloaded
                ? AppTheme.Brush(AppTheme.ActivePillBg)                // blue 20%
                : AppTheme.Brush(ColorHelper.FromArgb(40, 142, 142, 147)); // subtle

        var iconGlyph = model.IsDownloaded ? "\uE73E" : "\uE896"; // Checkmark or Download
        var iconColor = isActive
            ? AppTheme.AccentGreenText
            : model.IsDownloaded
                ? AppTheme.AccentBlueText
                : AppTheme.SubtleText;

        var iconBorder = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = iconBg,
            Child = new FontIcon
            {
                Glyph = iconGlyph,
                FontSize = 16,
                Foreground = AppTheme.Brush(iconColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        // The colour carries the meaning; the tooltip says it.
        ToolTipService.SetToolTip(iconBorder, AppTheme.ModelStatusTooltip(isActive, model.IsDownloaded));

        // One wrapping block, as on the AI page: a narrow window wraps the size and the tag instead of cutting them off.
        var title = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap
        };
        title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = model.DisplayName });
        title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = $"  {model.FileSizeDisplay.Replace(' ', '\u00A0')}",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            Foreground = AppTheme.Brush(AppTheme.SubtleText)
        });
        // TRN-116: never on a row whose engine cannot run here (no Whisper build fits this processor).
        if (isRecommended && model.UnavailableReason.Length == 0)
            title.Inlines.Add(AppTheme.CreateBestForThisPcTag());

        // Description based on model type
        var description = GetModelDescription(model.Name, compute, speeds);
        var descBlock = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };
        SetRatingText(descBlock, description);
        // Where this row's speed star came from: this PC's speed check, or an estimate for it.
        if (ModelRatings.Find(model.Name) is { } rating
            && ModelRatings.SpeedTooltip(ModelRatings.Rate(rating, compute, speeds ?? TranscriptionSpeedStore.Current,
                ModelRatings.IsArm64Os).Basis) is { } speedTip)
        {
            ToolTipService.SetToolTip(descBlock, speedTip);
        }

        var textPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Children = { title, descBlock }
        };
        if (model.UnavailableReason.Length > 0)
        {
            textPanel.Children.Add(new TextBlock
            {
                Text = model.UnavailableReason,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.WarningText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        var leftPanel = new Grid { VerticalAlignment = VerticalAlignment.Center };
        leftPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(textPanel, 1);
        leftPanel.Children.Add(iconBorder);
        leftPanel.Children.Add(textPanel);

        // ── Right side: actions ───────────────────────────────────────
        var rightPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (isActive)
        {
            // Green "Active" badge
            var activeBadge = AppTheme.CreateActiveStatusBadge();
            rightPanel.Children.Add(activeBadge);
        }

        // TRN-79: a row whose engine cannot run on this PC offers neither Download nor Select (owner,
        // 2026-10-17: shown, disabled, with the reason). Delete stays on an unselected downloaded row
        // so the disk can be reclaimed.
        var unavailable = model.UnavailableReason.Length > 0;

        if (model.IsDownloaded)
        {
            if (!model.IsSelected)
            {
                Button? selectBtn = null;
                if (!unavailable)
                {
                    var select = AppTheme.CreateCompactButton("Select");
                    select.MinWidth = AppTheme.ModelCardControlMinWidth;
                    select.Click += async (_, _) =>
                    {
                        // The English-only confirmation dialog that used to sit here is gone with the
                        // rows it guarded (2026-08-03): no catalogue model is English-only, so it could
                        // only ever protect an unreachable state. `EnglishOnlyModelNaming.IsEnglishOnly`
                        // survives for the recognition language, where getting it wrong is silent, but
                        // there is nothing left to warn about at selection time.
                        AppTheme.SetButtonEnabled(select, false, "Loading...");
                        await _viewModel.SelectModelCommand.ExecuteAsync(model);
                        RefreshModelList();
                    };
                    rightPanel.Children.Add(select);
                    selectBtn = select;
                }

                var deleteBtn = AppTheme.CreateCompactButton("Delete", isDanger: true);
                deleteBtn.Click += async (_, _) =>
                {
                    var dialog = AppDialog.Confirm($"Delete {model.DisplayName}?", "You'll need to download it again to use it.",
                        "Delete", destructive: true, this.XamlRoot);

                    if (await DialogLease.MainWindow.ShowAsync(dialog, "Delete model") == ContentDialogResult.Primary)
                    {
                        // TRN-37 (Kimi plan round B1 + self-review lens 2, Blocker): the FULL
                        // sibling pattern — disable BEFORE awaiting, then await the async
                        // command. The disable is the re-entrancy guard, and selectBtn is the
                        // dangerous one: with the UI live during the pool-side delete, a Select
                        // on this row would persist a selection to the model being deleted
                        // (settings naming a missing model + a silent re-download at the next
                        // recording start). AsyncRelayCommand does NOT gate ExecuteAsync — its
                        // no-concurrent-executions default only feeds CanExecute, which a
                        // Click+= wiring never consults (measured against toolkit 8.4.0).
                        // `.Execute` instead of the await would separately let RefreshModelList
                        // rebuild the card before IsDownloaded flips (the UAT 15.16 dead-button
                        // class) and fault an unobserved task. (The toolkit strips the Async
                        // suffix, so the generated property is still DeleteModelCommand.)
                        if (selectBtn is not null) AppTheme.SetButtonEnabled(selectBtn, false);
                        AppTheme.SetButtonEnabled(deleteBtn, false, "Deleting...");
                        await _viewModel.DeleteModelCommand.ExecuteAsync(model);
                        RefreshModelList();
                    }
                };
                rightPanel.Children.Add(deleteBtn);
            }
        }
        else if (model.IsDownloading)
        {
            rightPanel.Children.Add(CreateDownloadProgressPanel(model));
        }
        else if (!unavailable)
        {
            var downloadBtn = AppTheme.CreateCompactButton("Download", isAccent: true);
            downloadBtn.MinWidth = AppTheme.ModelCardControlMinWidth;
            var installBtn = AppTheme.CreateCompactButton(InstallFromFileDialog.Title);

            async Task RunAsync(Func<Task> work)
            {
                // The page or this row can be gone by the time a file is picked (NET-16); a panel added then would never let go of the view model.
                if (!_isUnloaded && rightPanel.IsLoaded)
                {
                    rightPanel.Children.Remove(downloadBtn);
                    rightPanel.Children.Remove(installBtn);
                    rightPanel.Children.Add(CreateDownloadProgressPanel(model));
                }

                await work();
                RefreshModelList();
            }

            downloadBtn.Click += async (_, _) => await RunAsync(() => _viewModel.DownloadModelCommand.ExecuteAsync(model));
            installBtn.Click += async (_, _) =>
            {
                if (PredefinedModels.Models.FirstOrDefault(m => m.Name == model.Name) is { } descriptor
                    && await InstallFromFileDialog.OpenAsync(XamlRoot, descriptor) is { } picked)
                {
                    await RunAsync(() => _viewModel.InstallModelFromFileAsync(model, picked));
                }
            };
            rightPanel.Children.Add(installBtn);
            rightPanel.Children.Add(downloadBtn);
        }

        // TRN-29: the legacy sherpa bundle is cleaned up AUTOMATICALLY by the coordinator after
        // the new engine's first successful transcription (owner, 2026-08-24) — the "Free 670 MB"
        // offer + confirm dialog that briefly lived here never shipped in a release and were
        // removed the same day the flip merged.

        // ── Assemble card grid ────────────────────────────────────────
        var grid = LocalModelsSection.ModelRow(leftPanel, rightPanel);

        // Error message (hidden when empty)
        var errorText = new TextBlock
        {
            Text = model.ErrorMessage,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.FailureText),
            TextWrapping = TextWrapping.Wrap,
            Visibility = string.IsNullOrEmpty(model.ErrorMessage) ? Visibility.Collapsed : Visibility.Visible,
            Margin = new Thickness(0, 8, 0, 0)
        };
        PropertyChangedEventHandler errorHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(ModelItemViewModel.ErrorMessage))
            {
                this.EnqueueWhileLoaded(Detach, () =>
                {
                    errorText.Text = model.ErrorMessage;
                    errorText.Visibility = string.IsNullOrEmpty(model.ErrorMessage)
                        ? Visibility.Collapsed : Visibility.Visible;
                });
            }
        };
        model.PropertyChanged += errorHandler;
        _modelHandlers.Add((model, errorHandler));

        var cardStack = new StackPanel();
        cardStack.Children.Add(grid);
        cardStack.Children.Add(errorText);

        // Highlighted border for active model
        var cardBorder = new Border
        {
            Background = AppTheme.Brush(AppTheme.CardBg),
            BorderBrush = isActive
                ? AppTheme.Brush(ColorHelper.FromArgb(80, 48, 209, 88))  // subtle green border for active
                : AppTheme.Brush(AppTheme.CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(AppTheme.CardCornerRadius),
            Padding = new Thickness(AppTheme.CardPadding, 16, AppTheme.CardPadding, 16),
            Child = cardStack
        };

        return cardBorder;
    }

    private StackPanel CreateDownloadProgressPanel(ModelItemViewModel model)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10
        };

        var progressBar = new ProgressBar
        {
            Width = 100,
            Height = 6,
            Value = model.DownloadProgress * 100,
            Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
            Background = AppTheme.Brush(ColorHelper.FromArgb(40, 142, 142, 147)),
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center
        };

        var progressText = new TextBlock
        {
            Text = DownloadProgressText.Percent(model.DownloadProgress),
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 32
        };

        var cancelBtn = AppTheme.CreateCompactButton("Cancel", isDanger: true);
        // The Downloads card's Cancel: it also stops a dictation waiting for this model, and a
        // dictation does not start the model again by itself until a Download button asks.
        cancelBtn.Click += (_, _) => Services.Transcription.BackgroundDownloads.Instance.Cancel(model.Name);

        PropertyChangedEventHandler progressHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(ModelItemViewModel.DownloadProgress))
            {
                this.EnqueueWhileLoaded(Detach, () =>
                {
                    progressBar.Value = model.DownloadProgress * 100;
                    progressText.Text = DownloadProgressText.Percent(model.DownloadProgress);
                });
            }
        };
        model.PropertyChanged += progressHandler;
        _modelHandlers.Add((model, progressHandler));

        panel.Children.Add(progressBar);
        panel.Children.Add(progressText);
        panel.Children.Add(cancelBtn);

        return panel;
    }

    // ── Cloud provider UI ─────────────────────────────────────────

    /// <summary>
    /// Rebuilds the cloud providers section with provider groups and model cards.
    /// </summary>
    private void RefreshCloudProviders()
    {
        if (_cloudProviderList == null) return;

        _cloudProviderList.Children.Clear();

        // Group cloud models by provider, preserving enum order
        var providers = CloudModels.Models
            .GroupBy(m => m.Provider)
            .OrderBy(g => g.Key);

        foreach (var group in providers)
        {
            _cloudProviderList.Children.Add(CreateCloudProviderGroup(group.Key, group.ToArray()));
        }
    }

    /// <summary>
    /// Creates a provider group card containing an API key row and model cards.
    /// </summary>
    private UIElement CreateCloudProviderGroup(ModelProvider provider, TranscriptionModelInfo[] models)
    {
        var providerKey = provider.ToString().ToLowerInvariant();
        var hasKey = _apiKeyManager.HasApiKey(providerKey);

        var groupPanel = new StackPanel { Spacing = 8 };

        // ── Provider header with API key management ─────────────
        var providerName = new TextBlock
        {
            Text = provider.ToString(),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center
        }.AsHeading(3);

        // UI-69: the name left, the key parts right, wrapping where the window is too narrow for one line.
        var header = new FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            StretchItems = true,
            PushAfterFirst = true,
            Children = { providerName }
        };

        // The key check's status, on its own line under the header (see AddApiKeyEntry).
        var keyStatusPanel = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = Visibility.Collapsed
        };

        // Link to the provider's own console, on the RIGHT with the other key affordances (owner
        // 2026-07-31) — added FIRST so it stays at the group's left edge in BOTH states: tapping
        // "Edit" removes the saved panel and APPENDS the key entry, so a link added last would
        // jump sides mid-interaction. Rendered only when a URL is known, so a provider without one
        // can never show a dead link; wording follows whether a key is stored. An inline hyperlink
        // rather than a HyperlinkButton keeps it on the baseline of the 12 px text beside it —
        // see AppTheme.CreateInlineLink.
        var consoleUrl = ProviderConsoleUrls.ForProvider(provider);
        if (consoleUrl != null)
        {
            var (consoleLink, applyConsoleLink) = AppTheme.CreateInlineLink(12);
            applyConsoleLink(consoleUrl, hasKey ? "Manage API key" : "Get API key");
            header.Children.Add(consoleLink);
        }

        if (hasKey)
        {
            // Show "Key saved" indicator with Edit link
            var savedIcon = new FontIcon
            {
                Glyph = "\uE73E", // Checkmark
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.AccentGreenText),
                VerticalAlignment = VerticalAlignment.Center
            };

            var savedText = new TextBlock
            {
                Text = "Key saved",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.AccentGreenText),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };

            var editLink = new TextBlock
            {
                Text = "Edit",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };

            // When "Edit" is tapped, replace the saved indicator with a PasswordBox
            var savedPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { savedIcon, savedText, editLink }
            };

            editLink.Tapped += (_, _) =>
            {
                header.Children.Remove(savedPanel);
                AddApiKeyEntry(header, keyStatusPanel, provider, isEditing: true);
            };

            header.Children.Add(savedPanel);
        }
        else
        {
            // Show inline API key entry
            AddApiKeyEntry(header, keyStatusPanel, provider);
        }

        groupPanel.Children.Add(header);
        groupPanel.Children.Add(keyStatusPanel);

        // ── Model cards within this provider ────────────────────
        foreach (var model in models)
        {
            groupPanel.Children.Add(CreateCloudModelCard(model, providerKey));
        }

        // ── PRM-3: "Send dictionary and trigger words" toggles (owner rework
        // 2026-07-18: Deepgram gets a toggle too, the small privacy risk is disclosed
        // explicitly, and BOTH toggles default ON; renamed from "Enable Dictionary"
        // 2026-07-23 — the row gates the whole keyterm payload incl. trigger words,
        // not just Dictionary data) ──────────
        const string dictionaryToggleLead = "Improves recognition of dictionary and trigger words. ";
        if (provider == ModelProvider.Deepgram)
        {
            groupPanel.Children.Add(CreateDictionaryToggleRow(provider,
                AppDefaults.DeepgramKeytermsEnabled,
                dictionaryToggleLead + "Words are sent in the request URL and may be logged."));
        }
        else if (provider == ModelProvider.ElevenLabs)
        {
            groupPanel.Children.Add(CreateDictionaryToggleRow(provider,
                AppDefaults.ElevenLabsKeytermsEnabled,
                dictionaryToggleLead + "Up to 100 terms; adds 20% to the transcription cost."));
        }
        else if (provider == ModelProvider.OpenAI)
        {
            // Scoped to TRANSCRIPTION deliberately. An earlier draft said the words "stay on this
            // device" while the toggle is off, which is not something this row can promise — AI
            // enhancement can carry vocabulary to a provider by a completely separate path. A
            // privacy claim that is true of one subsystem and false of the app is worse than none.
            groupPanel.Children.Add(CreateDictionaryToggleRow(provider,
                AppDefaults.OpenAIKeywordsEnabled,
                // "sent with GPT Transcribe only" is implementation truth. An earlier draft said the
                // other OpenAI models "don't accept them" — a claim about OpenAI's API we cannot
                // actually support: keywords are merely UNDOCUMENTED for those models, which is why
                // we don't send them, not a demonstrated rejection.
                dictionaryToggleLead + "Sent with GPT Transcribe only."));
        }

        return new Border
        {
            Background = AppTheme.Brush(AppTheme.CardBg),
            BorderBrush = AppTheme.Brush(AppTheme.CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(AppTheme.CardCornerRadius),
            Padding = new Thickness(AppTheme.CardPadding, 16, AppTheme.CardPadding, 16),
            Child = groupPanel
        };
    }

    /// <summary>
    /// PRM-3: the shared "Send dictionary and trigger words" row (owner rework
    /// 2026-07-18 — one label per provider, provider-specific disclosure beside
    /// it, toggle right-aligned; exported + imported like any preference).
    /// The per-request read in TranscriptionServiceRegistry means a flip takes effect immediately.
    ///
    /// <para>The switch reads <see cref="SettingsService.GetBoolDefaulted"/>, NOT a literal fallback
    /// — the SAME call the request path makes. It was a hardcoded <c>true</c>, harmless while every
    /// provider defaulted ON and a lie the moment one did not. The subtler half is that even a
    /// correct literal is not enough: <c>Get</c> only consults the defaults table when a key is
    /// ABSENT, so a malformed stored value returns whatever literal each caller passed, and a UI
    /// literal that merely happens to match the request literal today is one edit from disagreeing.</para>
    /// </summary>
    private UIElement CreateDictionaryToggleRow(ModelProvider provider, string settingKey, string disclosureText)
    {
        var settings = App.Services.GetRequiredService<SettingsService>();

        // The master Dictionary toggle (Dictionary page) is a CONTENT gate; this row
        // stays a TRANSPORT gate and remains operable while the master is off —
        // prompt trigger words still ride the keyterm payload (URL exposure /
        // surcharge), so the user must keep the opt-out. The note makes the
        // interaction visible; build-time read is fine (pages are constructed fresh
        // per navigation).
        if (!settings.GetBool(AppDefaults.DictionaryEnabled, true))
        {
            disclosureText += " Dictionary is off — only trigger words will be sent.";
        }

        var label = new TextBlock
        {
            Text = "Send dictionary and trigger words",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary)
        };
        var disclosure = new TextBlock
        {
            Text = disclosureText,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.Brush(AppTheme.SubtleText)
        };
        var textPanel = new StackPanel { Spacing = 2, Children = { label, disclosure } };

        var toggle = new ToggleSwitch
        {
            IsOn = settings.GetBoolDefaulted(settingKey),
            OnContent = null,
            OffContent = null,
            // The default template reserves ~154px for On/Off content; with none, the
            // knob floats mid-card instead of at the card edge (owner screenshot
            // 2026-07-18). MinWidth 0 + right alignment pin it to the edge.
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, $"{label.Text}, {provider}"); // SET-6: three switches share the label
        toggle.Toggled += (_, _) =>
            settings.SetBool(settingKey, toggle.IsOn);

        var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(textPanel, 0);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(textPanel);
        row.Children.Add(toggle);
        return row;
    }

    /// <summary>
    /// Adds an inline PasswordBox + Save button for API key entry to the given panel. The check's
    /// status goes into <paramref name="statusPanel"/>, a line of its own under the header: in the
    /// header row it took the width from the provider name, which shrank to "Ele" beside
    /// "Invalid API key" (owner report 2026-10-10).
    /// </summary>
    private void AddApiKeyEntry(FlowPanel container, Border statusPanel, ModelProvider provider, bool isEditing = false)
    {
        var providerKey = provider.ToString().ToLowerInvariant();
        var existingKey = _apiKeyManager.GetApiKey(providerKey);
        var passwordBox = new PasswordBox
        {
            PlaceholderText = "Enter API key",
            Password = existingKey ?? "",
            Width = 250,
            VerticalAlignment = VerticalAlignment.Center
        };
        AppTheme.AllowParentScroll(passwordBox);

        var statusIcon = new FontIcon
        {
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusLabel = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusPanel.Child = AppTheme.CreateStatusLine(statusIcon, statusLabel);
        statusPanel.Visibility = Visibility.Collapsed;

        var saveBtn = AppTheme.CreateCompactButton("Save", isAccent: true);
        ToolTipService.SetToolTip(saveBtn, AppTheme.SaveKeyTooltip);
        saveBtn.Click += async (_, _) =>
        {
            try
            {
                var key = passwordBox.Password;

                // ENH-17: claim the slot's write generation synchronously, before any await.
                // apikey_{provider} is ONE flat slot shared with the Enhancement page, so without a
                // claim this surface's save is invisible to an in-flight enhancement save's commit
                // check — last CLICK could lose to last COMPLETER. SetApiKey also advances the
                // generation, so an unclaimed write can never be overtaken; claiming additionally
                // orders two saves made from THIS page.
                var generation = _apiKeyManager.BeginKeyWrite(providerKey);

                // Empty key = clear the saved key
                if (string.IsNullOrWhiteSpace(key))
                {
                    if (!_apiKeyManager.TryCommitApiKey(providerKey, "", generation, out _))
                    {
                        // Nothing was written, so do not go on to log "cleared" or refresh against
                        // pre-newer-write state — the newer claim owns the slot (Kimi ENH-17 review).
                        Logger.Information("API key clear for {Provider} superseded by a newer write", providerKey);
                        return;
                    }
                    Logger.Information("API key cleared for provider: {Provider}", providerKey);
                    RefreshCloudProviders();
                    RefreshRouteTag();
                    return;
                }

                // Capture existing key so we can restore on validation failure
                var previousKey = _apiKeyManager.GetApiKey(providerKey) ?? "";

                statusIcon.Glyph = "\uE946";
                statusIcon.Foreground = AppTheme.Brush(AppTheme.TextSecondary);
                statusLabel.Text = "Validating...";
                statusLabel.Foreground = AppTheme.Brush(AppTheme.TextSecondary);
                statusPanel.Visibility = Visibility.Visible;

                var http = App.Services.GetRequiredService<IHttpClientFactory>().CreateClient("transcription");
                var check = await TranscriptionKeyCheck.RunAsync(http, providerKey, key);
                var isValid = check.Outcome == Helpers.ApiKeyCheckOutcome.Valid;
                var couldNotValidate = check.Outcome == Helpers.ApiKeyCheckOutcome.Unverified;

                if (isValid)
                {
                    // A failed LOCAL save (DPAPI refusal — F28/F44) must not report success:
                    // the key would silently evaporate at restart.
                    if (!_apiKeyManager.TryCommitApiKey(providerKey, key, generation, out var saveResult))
                    {
                        Logger.Information("API key save for {Provider} superseded by a newer write", providerKey);
                        return;
                    }
                    if (!saveResult.IsSuccess())
                    {
                        statusIcon.Glyph = "\uE783"; // Error
                        statusIcon.Foreground = AppTheme.Brush(AppTheme.FailureText);
                        statusLabel.Text = saveResult == Services.System.ApiKeySaveResult.InvalidFormat ? Helpers.ApiKeyFormat.DescribeCandidate(key) : "Could not save the key on this device — try again";
                        statusLabel.Foreground = AppTheme.Brush(AppTheme.FailureText);
                        return;
                    }
                    Logger.Information("API key saved for provider: {Provider}", providerKey);
                    statusIcon.Glyph = "\uE73E"; // Checkmark
                    statusIcon.Foreground = AppTheme.Brush(AppTheme.AccentGreenText);
                    statusLabel.Text = "Key valid";
                    statusLabel.Foreground = AppTheme.Brush(AppTheme.AccentGreenText);
                    await Task.Delay(1500);
                    RefreshCloudProviders();
                    RefreshRouteTag();
                }
                else if (couldNotValidate)
                {
                    // Network error — save the key but warn
                    if (!_apiKeyManager.TryCommitApiKey(providerKey, key, generation, out var saveResult))
                    {
                        Logger.Information("API key save for {Provider} superseded by a newer write", providerKey);
                        return;
                    }
                    if (!saveResult.IsSuccess())
                    {
                        statusIcon.Glyph = "\uE783"; // Error
                        statusIcon.Foreground = AppTheme.Brush(AppTheme.FailureText);
                        statusLabel.Text = saveResult == Services.System.ApiKeySaveResult.InvalidFormat ? Helpers.ApiKeyFormat.DescribeCandidate(key) : "Could not save the key on this device — try again";
                        statusLabel.Foreground = AppTheme.Brush(AppTheme.FailureText);
                        return;
                    }
                    statusIcon.Glyph = "\uE7BA"; // Warning
                    statusIcon.Foreground = AppTheme.Brush(AppTheme.WarningText);
                    statusLabel.Text = Helpers.ApiKeyCheck.KeySavedText(check.UserText);
                    statusLabel.Foreground = AppTheme.Brush(AppTheme.WarningText);
                    RefreshRouteTag();
                }
                else
                {
                    // Invalid — restore previous key, don't save
                    if (!_apiKeyManager.IsCurrentKeyWrite(providerKey, generation))
                    {
                        // ENH-17 (Codex round 3): a stale REJECTED validation must not repaint a
                        // row a newer save already owns — restoring the previous password can empty
                        // the box, and the next save would then clear the newer key.
                        Logger.Information("API key rejection for {Provider} superseded — row left alone", providerKey);
                        return;
                    }
                    passwordBox.Password = previousKey;
                    statusIcon.Glyph = "\uE783"; // Error
                    statusIcon.Foreground = AppTheme.Brush(AppTheme.FailureText);
                    statusLabel.Text = "Invalid API key";
                    statusLabel.Foreground = AppTheme.Brush(AppTheme.FailureText);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Error saving/validating API key");
            }
        };

        container.Children.Add(AppTheme.WithClearButton(passwordBox, $"Clear {provider} API key box"));
        container.Children.Add(saveBtn);

        if (isEditing)
        {
            var cancelBtn = AppTheme.CreateCompactButton("Cancel");
            cancelBtn.Click += (_, _) => RefreshCloudProviders();
            container.Children.Add(cancelBtn);
        }
    }

    /// <summary>
    /// Creates a single cloud model card row with name and select/active button.
    /// </summary>
    private UIElement CreateCloudModelCard(TranscriptionModelInfo model, string providerKey)
    {
        // Canonicalized (PRM-3): an oddly-cased persisted selection still lights up
        // its catalog card as active.
        var isActive = CloudModels.Canonicalize(_viewModel.SelectedModelName) == model.Name;
        var hasKey = _apiKeyManager.HasApiKey(providerKey);

        // ── Left side: cloud icon + model name ──────────────────
        var iconColor = isActive
            ? AppTheme.AccentGreenText
            : hasKey
                ? AppTheme.AccentBlueText
                : AppTheme.SubtleText;

        var iconBg = isActive
            ? AppTheme.Brush(ColorHelper.FromArgb(51, 48, 209, 88))   // green 20%
            : hasKey
                ? AppTheme.Brush(AppTheme.ActivePillBg)                // blue 20%
                : AppTheme.Brush(ColorHelper.FromArgb(40, 142, 142, 147)); // subtle

        var iconBorder = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Background = iconBg,
            Child = new FontIcon
            {
                Glyph = "\uE753", // Cloud icon
                FontSize = 14,
                Foreground = AppTheme.Brush(iconColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var nameBlock = new TextBlock
        {
            Text = model.DisplayName,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };

        // Guidance line, mirroring the local rows' description style (owner 2026-07-31).
        var cloudDescBlock = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };

        SetRatingText(cloudDescBlock, GetCloudModelDescription(model.Name));

        var cloudTextPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { nameBlock, cloudDescBlock }
        };

        // A Grid, because a horizontal StackPanel never wraps its text (NET-16).
        var leftPanel = new Grid { ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
        leftPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(cloudTextPanel, 1);
        leftPanel.Children.Add(iconBorder);
        leftPanel.Children.Add(cloudTextPanel);

        // ── Right side: select button or active badge ───────────
        var rightPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (isActive)
        {
            // Green "Active" badge
            var activeBadge = AppTheme.CreateActiveStatusBadge();
            rightPanel.Children.Add(activeBadge);
        }
        else
        {
            if (!hasKey)
            {
                // Warning icon — no API key
                var warningIcon = new FontIcon
                {
                    Glyph = "\uE7BA", // Warning icon
                    FontSize = 14,
                    Foreground = AppTheme.Brush(AppTheme.WarningText),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                // The disabled Select beside it cannot show a tooltip, so the reason sits here.
                AppTheme.SetIconLabel(warningIcon, "Needs this provider's API key");
                rightPanel.Children.Add(warningIcon);
            }

            var selectBtn = AppTheme.CreateCompactButton("Select");
            selectBtn.MinWidth = AppTheme.ModelCardControlMinWidth;
            var modelName = model.Name; // capture for closure

            if (!hasKey)
            {
                AppTheme.SetButtonEnabled(selectBtn, false);
            }
            else
            {
                selectBtn.Click += (_, _) =>
                {
                    _viewModel.SelectCloudModel(modelName);
                    RefreshModelList();
                };
            }

            rightPanel.Children.Add(selectBtn);
        }

        // ── Assemble row grid ───────────────────────────────────
        var grid = LocalModelsSection.ModelRow(leftPanel, rightPanel);

        // Subtle separator line between model rows
        return new Border
        {
            BorderBrush = AppTheme.Brush(AppTheme.CardBorderColor),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 4),
            Child = grid
        };
    }

    // Model guidance (owner formula 2026-07-31 v2, unchanged in FORM): a star weighting on
    // exactly three labels — Accuracy ★1–5, Speed ★1–5, and a language-count bucket.
    //
    // The rows and their written bases now live in Helpers/ModelRatings.cs (backlog TRN-3).
    // They used to be two switch expressions right here with the reasoning in a comment, and
    // nothing checked the reasoning: accuracy was read off FOUR evidence sources at once, which
    // produced a visible ordering inversion (gpt-4o-mini-transcribe below nova-3 while carrying
    // the better measured value). The measured third-party index values that fixed that were
    // later REMOVED before go-public (backlog LNC-6 data-licence decision, 2026-08-23); the
    // corrected ordering stands as judgement, recorded per row in ModelRatings.cs.
    //
    // The anchoring rules survive intact and are now enforced by tests rather than by care:
    // the same weights carry the same DISPLAYED accuracy stars on every host, and SPEED does
    // not, being openly the model plus its host. Note "displayed" — this is an owner-pinned
    // PRESENTATION rule, not a measured fact: published indices score identical Whisper weights
    // very differently depending on who serves them, so accuracy is emphatically not a property
    // of the model alone; Helpers/ModelRatings.cs is why the hosted rows we have no basis for
    // are marked unmeasured rather than rated off someone else's run.
    //
    // Display format is byte-identical to the hand-written version. This card moved where the
    // numbers come from, not how they look.
    //
    // TRN-52 (2026-09-02): the SPEED star each local row shows follows the live
    // LocalComputeSnapshot — the GPU set when that row's ENGINE resolved a GPU backend in this
    // process, the CPU set otherwise. Both the rows and the Active Model card go through the
    // two-argument ModelRatings forms, which read the same snapshot, so they cannot disagree.
    // The snapshot is re-read on every render; a page already open when the Whisper backend
    // first loads keeps its stars until re-navigated (accepted). Accuracy never varies.

    /// <summary>Active Model subtitle: the left part (file size for a local model, the provider
    /// name for a cloud one), the star pair, and the language bucket. ANY part may be absent — a
    /// cloud row has no size, and an unknown model contributes neither stars nor bucket — so
    /// separators are derived from what actually survives rather than positioned in advance
    /// (never a stray "· " on the card, and never a doubled one when only the middle is missing,
    /// which is the case a fixed two-slot format got wrong once the third part arrived).
    ///
    /// <para>TRN-7 (owner UAT 2026-08-03) added the stars beside the languages the 2026-07-31
    /// request put here. Both come from <see cref="ModelRatings"/>, the same table the rows below
    /// render from, so the card cannot disagree with the row it describes.</para></summary>
    internal static string ComposeActiveModelSubtitle(string? left, string? ratings, string? languages) =>
        string.Join(" · ", new[] { left, ratings, languages }
            .Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>The language bucket alone, for the Active Model card (owner request 2026-07-31 —
    /// the card must state language support like the rows below it). Reads the same table the
    /// rows render from, so the card can never disagree with the row. Unknown/custom models
    /// contribute nothing rather than a guess.</summary>
    private static string? GetLanguageSupportLabel(string modelName) => ModelRatings.LanguagesFor(modelName);

    /// <summary>The accuracy/speed star pair alone, for the Active Model card (TRN-7). Same table,
    /// same reasoning as <see cref="GetLanguageSupportLabel"/>: an unknown model yields null and
    /// simply drops out of the subtitle, rather than rendering an invented rating.</summary>
    internal static string? GetRatingStarsLabel(string modelName, LocalComputeSnapshot compute,
        TranscriptionSpeedStore? speeds = null) =>
        ModelRatings.StarsFor(modelName, compute, speeds);

    /// <summary>A11Y-5: the stars on screen, "4 of 5" to a screen reader.</summary>
    private static void SetRatingText(TextBlock target, string text)
    {
        target.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(target, ModelRatings.Spoken(text));
    }

    internal static string GetModelDescription(string modelName) =>
        GetModelDescription(modelName, LocalComputeSnapshot.Current);

    /// <summary>The row description against an explicit snapshot — the form RefreshModelList
    /// uses, so every row and the Active Model card of one refresh share one reading
    /// (TRN-52, Codex diff r1 Blocker).</summary>
    internal static string GetModelDescription(string modelName, LocalComputeSnapshot compute,
        TranscriptionSpeedStore? speeds = null) =>
        ModelRatings.Describe(modelName, "Whisper model for built-in transcription.", compute, speeds);

    internal static string GetCloudModelDescription(string modelName) =>
        ModelRatings.Describe(modelName, "Cloud transcription model.");
}

// Extension to get DI services from page
internal static class ServiceProviderExtensions
{
    public static T GetRequiredService<T>(this IServiceProvider provider) where T : notnull
        => (T)provider.GetService(typeof(T))!;
}
