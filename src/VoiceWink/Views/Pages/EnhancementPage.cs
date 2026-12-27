using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Serilog;
using VoiceWink.Controls; // FlowPanel (badge, trigger-word and button rows)
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.AIEnhancement.Providers;
using VoiceWink.Services.AppMode;
using VoiceWink.Services.Input;
using VoiceWink.Services.System; // SettingsService (still used; Codex's unused-using nit was incorrect)
using VoiceWink.ViewModels;
using VoiceWink.Views.Dialogs;

using VoiceWink.Services.AIEnhancement.LocalEngine;

namespace VoiceWink.Views.Pages;

/// <summary>
/// AI Enhancement settings page.
/// All UI built in code to bypass PRI/XAML resource loading issues.
/// </summary>
public sealed class EnhancementPage : Page
{
    private static ILogger Logger => Log.ForContext<EnhancementPage>();

    /// <summary>LAI-24: the built-in models' Thinking switch.</summary>
    internal const string ThinkingTitle = "Think before replying";
    internal const string ThinkingDescription = "Replies take much longer.";

    private readonly EnhancementViewModel _viewModel;
    private readonly List<Action> _attachSubscriptions = [];
    private readonly List<Action> _detachSubscriptions = [];
    private StackPanel? _promptListPanel;
    private ComboBox? _textProviderCombo;
    private ComboBox? _imageProviderCombo;
    private bool _subscriptionsAttached;
    // Bumped synchronously at every BuildUI so queued dispatcher callbacks can fence out a
    // superseded control generation — combo.IsLoaded alone lags (Unloaded dispatch is async).
    private int _uiGeneration;
    private readonly AIEnhancementService _enhancement;
    // ENH-48: the current generation's status line refresh; a prompt edit raises no view-model change.
    private Action? _applyStatusLine;
    // ENH-52: kept for the life of the page, across rebuilds.
    private bool _setupOpen;
    private readonly HashSet<string> _cardsShowingMore = [];

    public EnhancementPage()
    {
        RequestedTheme = AppTheme.ElementTheme;
        Background = AppTheme.Brush(AppTheme.ContentBg);
        _viewModel = App.Services.GetRequiredService<EnhancementViewModel>();
        // Resolved ONCE here so the rest of the page shares it. IMG-5's option gating needs the
        // service, and the launch-freeze baseline forbids ADDING service-locator call sites — so
        // this field replaces the existing per-method lookups rather than joining them.
        _enhancement = App.Services.GetRequiredService<AIEnhancementService>();
        // The enable switch is re-read BEFORE the toggle is built (2026-09-13): the singleton
        // ViewModel captured it once, and the onboarding wizard writes it straight to settings —
        // after "Relaunch setup wizard" this page showed the pre-wizard state while the runtime
        // already used the new one. AttachSubscriptions resyncs provider/model/keys but runs on
        // Loaded, after BuildUI has already seeded the toggle, so it cannot do this job.
        _viewModel.ReloadFromSettings();
        // LAI-1: the card shows what is STORED, not an unsaved address from an earlier visit.
        _viewModel.LoadLocalServerSettings();
        BuildUI();
        Loaded += (_, _) =>
        {
            AttachSubscriptions(); // also fetches models
            _viewModel.ReloadPrompts();
            RefreshPromptList();
            // Once per model: Ollama was found running it on the processor, and this PC's Ollama
            // can be switched to integrated graphics.
            if (_viewModel.IsLocalServerSelected && _viewModel.ShouldOfferLocalServerGraphics)
                _ = ShowOllamaGraphicsDialogAsync(markOffered: true);
        };
        Unloaded += (_, _) => DetachSubscriptions();
    }

    private void RegisterViewModelSubscription(PropertyChangedEventHandler handler)
    {
        _attachSubscriptions.Add(() => _viewModel.PropertyChanged += handler);
        _detachSubscriptions.Add(() => _viewModel.PropertyChanged -= handler);
    }

    private void RegisterCollectionSubscription(INotifyCollectionChanged collection, NotifyCollectionChangedEventHandler handler)
    {
        _attachSubscriptions.Add(() => collection.CollectionChanged += handler);
        _detachSubscriptions.Add(() => collection.CollectionChanged -= handler);
    }

    /// <summary>
    /// An API-key label paired with a link to the CURRENT provider's console (owner request
    /// 2026-07-31 — same affordance as the Models page). Two behaviours the owner asked for on
    /// review: the link's WORDING follows whether a key is already stored ("Get API key" when
    /// there is none — the user needs to obtain one; "Manage API key" when there is — the same
    /// console is now where they'd rotate or check it), and it re-targets on every provider
    /// change, HIDING for a provider with no known console so switching can never leave a link
    /// pointing at the previous provider's dashboard.
    ///
    /// <para>Label and link share ONE TextBlock (<see cref="AppTheme.CreateLabelWithLink"/>) so
    /// they sit on a common baseline — see that method's remarks for why a HyperlinkButton beside
    /// the label could not be made to align.</para>
    /// </summary>
    private FlowPanel BuildApiKeyLabelRow(
        string labelText,
        Func<AIProvider> currentProvider,
        string providerPropertyName,
        Func<bool> hasStoredKey,
        string hasKeyPropertyName)
    {
        var (block, applyLink) = AppTheme.CreateLabelWithLink(
            labelText, 13, AppTheme.Brush(AppTheme.SubtleText), linkFontSize: 13);
        var guide = AppTheme.CreateKeyGuideLink(13);

        void ApplyState()
        {
            var consoleUrl = ProviderConsoleUrls.ForProvider(currentProvider());
            applyLink(consoleUrl, hasStoredKey() ? "Manage API key" : "Get API key");
            // UI-56: the guide covers cloud keys only, so it hides with the console link.
            guide.Visibility = consoleUrl is null ? Visibility.Collapsed : Visibility.Visible;
        }
        ApplyState();

        PropertyChangedEventHandler stateChangedHandler = (_, e) =>
        {
            if (e.PropertyName == providerPropertyName || e.PropertyName == hasKeyPropertyName)
                ApplyState();
        };
        RegisterViewModelSubscription(stateChangedHandler);

        return new FlowPanel
        {
            HorizontalSpacing = 12,
            Margin = new Thickness(0, 12, 0, 6),
            Children = { block, guide },
        };
    }

    private void AttachHandlers()
    {
        if (_subscriptionsAttached) return;

        foreach (var attach in _attachSubscriptions)
            attach();

        _subscriptionsAttached = true;
    }

    private void AttachSubscriptions()
    {
        if (_subscriptionsAttached) return;

        AttachHandlers();

        // Sync from persisted settings. If the user previously selected a keyless provider
        // and navigated away, the ViewModel may still hold the keyless provider in memory
        // (settings were never written). Reset both the ViewModel and the combo visuals.
        var enhancement = _enhancement;
        _viewModel.SelectedProvider = enhancement.SelectedProvider;
        _viewModel.SelectedImageProvider = enhancement.SelectedImageProvider;
        _viewModel.SelectedModel = enhancement.SelectedModel;
        _viewModel.SelectedImageModel = enhancement.SelectedImageModel;
        // Force combo sync even if the value didn't change (no PropertyChanged fired)
        SyncTextProviderCombo();
        if (_imageProviderCombo != null)
            _imageProviderCombo.SelectedItem = AIProviderDisplay.Label(_viewModel.SelectedImageProvider);

        // Keys can change on OTHER pages (ModelsPage saves transcription keys for the same
        // OpenAI/Groq providers) while this singleton VM sits detached — resync the masked
        // boxes + HasExistingKey/HasExistingImageKey from the actual store before fetching,
        // or the key-status indicators stay wrong indefinitely (Codex PR-2 R3).
        _viewModel.RefreshApiKeys();

        // Re-fetch models in case API keys changed on another page (e.g. Settings)
        _ = _viewModel.FetchModelsCommand.ExecuteAsync(null);
        if (_viewModel.ImageGenerationOn)
            _ = _viewModel.FetchImageModelsCommand.ExecuteAsync(null);
    }

    /// <summary>The text provider combo shows the selected provider, or nothing while the
    /// built-in models are in use (they are chosen in their own card, not in this combo).</summary>
    private void SyncTextProviderCombo()
    {
        if (_textProviderCombo is not { } combo)
            return;
        if (_viewModel.IsOnThisPcSelected)
            combo.SelectedIndex = -1;
        else
            combo.SelectedItem = AIProviderDisplay.Label(_viewModel.SelectedProvider);
    }

    private void DetachSubscriptions()
    {
        if (!_subscriptionsAttached) return;

        for (var i = _detachSubscriptions.Count - 1; i >= 0; i--)
            _detachSubscriptions[i]();
        _subscriptionsAttached = false;
    }

    private void BuildUI()
    {
        // Generation-scoped subscription ownership: a mid-session rebuild (enable toggle,
        // set-active-prompt) replaces every control, so the old generation's handlers must
        // detach and its registrations must be discarded WITH the old visual tree — otherwise
        // VM events keep driving detached combos (a live instance of the 0x80070490 crash
        // surface) while the replacement controls never attach.
        _uiGeneration++;
        DetachSubscriptions();
        _attachSubscriptions.Clear();
        _detachSubscriptions.Clear();

        // -- Page header --
        var header = AppTheme.CreatePageHeader(
            "AI Enhancement",
            "Use AI to clean up and enhance transcription output.");

        // -- Enable toggle --
        var syncingEnableToggle = false;
        ToggleSwitch? enableSwitchRef = null;
        var enableToggle = AppTheme.CreateToggleSetting(
            "Enable AI Enhancement",
            "When off, an enhancement hotkey, a trigger word or an App Mode rule can still run AI.",
            _viewModel.IsEnabled,
            isOn =>
            {
                if (syncingEnableToggle) return;
                // ENH-48: ON with nothing able to run the prompt would fail every dictation, so it offers a model instead.
                if (isOn && enableSwitchRef is { } sw && _viewModel.TextModelCheck().Readiness != TextReadiness.Ready)
                {
                    syncingEnableToggle = true;
                    try { sw.IsOn = false; }
                    finally { syncingEnableToggle = false; }
                    _ = OfferModelForSwitchAsync();
                    return;
                }
                _viewModel.IsEnabled = isOn;
                BuildUI(); // rebuild to reflect prompt active states
            },
            out var enableSwitch);
        enableSwitchRef = enableSwitch;

        // IMG-43: outside the setup fold, so it can always be found again.
        var imageToggle = AppTheme.CreateToggleSetting(
            "Image generation",
            "Make images by typing or speaking. When off, image controls are hidden.",
            _viewModel.ImageGenerationOn,
            isOn =>
            {
                _viewModel.ImageGenerationOn = isOn;
                ((App)App.Current).RegisterPromptHotkeys();
                if (isOn)
                    _ = _viewModel.FetchImageModelsCommand.ExecuteAsync(null);
                BuildUI();
            },
            out _);

        // -- AI Provider Integration card --
        var (setupRow, setupHost, applySetup) = BuildSetupFold(BuildProviderSection());

        // ENH-48: one line saying the switch needs a model.
        var statusLine = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var statusGeneration = _uiGeneration;
        void ApplyStatusLine()
        {
            var (route, readiness, model) = _viewModel.TextModelCheck();
            // ENH-52: "Ready" is said on the setup row below.
            var text = readiness == TextReadiness.Ready ? null : TextModelReadiness.StatusLine(route, readiness, model);
            statusLine.Text = text ?? "";
            statusLine.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
            applySetup();
        }
        ApplyStatusLine();
        _applyStatusLine = ApplyStatusLine;
        RegisterViewModelSubscription((_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (statusGeneration == _uiGeneration)
                ApplyStatusLine();
        }));
        // ENH-37: a writer outside the page (a finished built-in download, a settings reload) can flip it while the page is open.
        var enableGeneration = _uiGeneration;
        PropertyChangedEventHandler enabledChangedHandler = (_, e) =>
        {
            if (e.PropertyName != nameof(EnhancementViewModel.IsEnabled)) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (enableGeneration != _uiGeneration || enableSwitch.IsOn == _viewModel.IsEnabled) return;
                syncingEnableToggle = true;
                try { enableSwitch.IsOn = _viewModel.IsEnabled; }
                finally { syncingEnableToggle = false; }
                RefreshPromptList(); // turning on can activate a prompt
            });
        };
        RegisterViewModelSubscription(enabledChangedHandler);

        // -- Enhancement Prompts section --
        var promptsSection = BuildPromptsSection();

        // -- Assemble page --
        var root = new StackPanel
        {
            Children =
            {
                header,
                enableToggle,
                statusLine,
                imageToggle,
                setupRow,
                setupHost,
            }
        };
        root.Children.Add(promptsSection);

        AppTheme.SetPageScrollContent(this, root);

        // Mid-session rebuild: no Loaded event will fire again, so the new generation's
        // handlers go live here. The ctor-time call leaves attachment to Loaded as before.
        if (IsLoaded)
        {
            AttachHandlers();
            ApplyStatusLine(); // ENH-52: a need counts only once the handlers are attached
        }
    }

    /// <summary>ENH-52: unfolds the model and key settings, for a link that leads to them.</summary>
    internal void OpenSetup()
    {
        _setupOpen = true;
        _applyStatusLine?.Invoke();
    }

    /// <summary>ENH-52: the row that folds the model and key settings, their host, and the refresh of both.</summary>
    private (Button Row, StackPanel Host, Action Apply) BuildSetupFold(UIElement setup)
    {
        const string label = "Models and API keys";
        var title = new TextBlock
        {
            Text = label,
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center
        };
        var inUseText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevron = new FontIcon
        {
            FontSize = 10,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            Children = { title, inUseText, chevron }
        };
        Grid.SetColumn(inUseText, 1);
        Grid.SetColumn(chevron, 2);

        var host = new StackPanel();
        var row = AppTheme.CreateCardButton(content, (_, _) =>
        {
            _setupOpen = !_setupOpen;
            _applyStatusLine?.Invoke();
        });
        row.HorizontalAlignment = HorizontalAlignment.Stretch;

        void Apply()
        {
            var (needsUser, inUse) = _viewModel.SetupState();
            // Setup that opened because it was needed never folds under the user; before Loaded the state is not synced yet.
            if (needsUser && _subscriptionsAttached)
                _setupOpen = true;
            // Out of the tree while folded, not collapsed: the built-in rows spend their speed notice when they are built.
            if (_setupOpen && host.Children.Count == 0)
                host.Children.Add(setup);
            else if (!_setupOpen)
                host.Children.Clear();
            inUseText.Text = inUse ?? "";
            chevron.Glyph = _setupOpen ? "\uE70E" : "\uE70D"; // ChevronUp / ChevronDown
            AppTheme.SetButtonEnabled(row, !needsUser);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, inUse is null ? label : $"{label}, {inUse}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(row, _setupOpen ? "Expanded" : "Collapsed");
        }
        return (row, host, Apply);
    }

    /// <summary>ENH-48: the switch was turned on with no model able to run the prompt: offer a built-in model or a cloud key.</summary>
    private async Task OfferModelForSwitchAsync(CustomPrompt? prompt = null)
    {
        if (XamlRoot is null)
            return;
        const string title = "AI Enhancement needs a model";
        var route = _viewModel.TextModelCheck(prompt).Route;
        var engine = _viewModel.OnThisPc;
        var offered = OnThisPcAvailability.IsOffered && _viewModel.LocalModels is not null;
        var offerId = TextModelReadiness.BuiltInOffer(route,
            offered ? LocalModelsSection.RecommendedPick(engine, LocalHardwareProfile.Read()) : null,
            engine?.InstalledModelIds() ?? [], offered);
        var offer = offerId is null ? null : LocalModelCatalog.Find(offerId);
        var installed = offer is not null && _viewModel.LocalModels!.IsInstalled(offer.Id);

        ContentDialog dialog;
        if (offer is null)
        {
            dialog = AppDialog.Confirm(title, "Add an API key for a cloud provider.", "Add API key", destructive: false, XamlRoot);
        }
        else
        {
            dialog = installed
                ? AppDialog.Confirm(title, $"Use {offer.DisplayName} on this PC, or add an API key for a cloud provider.",
                    "Use", destructive: false, XamlRoot)
                : AppDialog.Confirm(title, $"Download {offer.DisplayName} ({LocalModelsSection.FormatSize(offer.Model.SizeBytes)}) to run on this PC, "
                    + "or add an API key for a cloud provider. AI Enhancement turns on when the download finishes.",
                    "Download", destructive: false, XamlRoot);
            dialog.SecondaryButtonText = "Add API key";
        }

        var result = await DialogLease.MainWindow.ShowAsync(dialog, title);
        if (result == ContentDialogResult.None)
            return;
        // Use, Download and Add API key all continue an Activate click; only Cancel leaves the restored prompt unchanged.
        if (prompt is not null)
        {
            _viewModel.RestorePromptOnSwitch(prompt);
            RefreshPromptList();
        }
        if (offer is not null && result == ContentDialogResult.Primary)
        {
            _viewModel.TakeBuiltInModelForSwitch(offer.Id);
            // Rebuilt by hand: with the built-in provider already selected, its rows raise no change.
            DispatcherQueue.TryEnqueue(BuildUI);
            return;
        }
        if (result == (offer is null ? ContentDialogResult.Primary : ContentDialogResult.Secondary)
            && _textProviderCombo is { } combo)
        {
            // ENH-52: the combo is out of the tree while setup is folded.
            OpenSetup();
            UpdateLayout();
            combo.StartBringIntoView();
            combo.Focus(FocusState.Programmatic);
        }
    }

    private UIElement BuildProviderSection()
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Text enhancement");

        // ── Helper: create a provider combo + refresh button row ────────
        (StackPanel row, ComboBox combo) CreateProviderRow(
            string label, AIProvider initial,
            Action<AIProvider> onChanged,
            Func<Task> fetchAction,
            Func<string?> getFetchError,
            string fetchErrorPropertyName,
            bool imageOnly = false,
            bool excludeBuiltIn = false)
        {
            var lbl = new TextBlock
            {
                Text = label,
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var combo = new ComboBox { Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
            AppTheme.AllowParentScroll(combo);
            var registry = App.Services.GetRequiredService<AIProviderRegistry>();
            AppTheme.AddProviderItems(combo, EnhancementViewModel.ProvidersIncluding(initial)
                .Where(p => !imageOnly || registry.SupportsImageGeneration(p))
                .Where(p => !excludeBuiltIn || p != AIProvider.OnThisPc));
            if (excludeBuiltIn)
                combo.PlaceholderText = "Choose a provider";
            if (!excludeBuiltIn || initial != AIProvider.OnThisPc)
                combo.SelectedItem = AIProviderDisplay.Label(initial);
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is string str && AIProviderDisplay.TryParse(str, out var p))
                    onChanged(p);
            };

            var refreshIcon = new FontIcon { Glyph = "\uE72C", FontSize = 14, Foreground = AppTheme.Brush(AppTheme.SubtleText) };
            var loadingRing = new ProgressRing { Width = 14, Height = 14, IsActive = false, Foreground = AppTheme.Brush(AppTheme.AccentBlueText) };
            // ENH-1: single error line per provider row, fed by the VM's fetch-error
            // observable (the fetch commands swallow their exceptions, so a throw-only
            // inline error would stay permanently dark — the observable carries WHY,
            // e.g. "User location is not supported for the API use.").
            var fetchErrorText = new TextBlock
            {
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.FailureText),
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap
            };

            void ApplyFetchError()
            {
                var error = getFetchError();
                fetchErrorText.Text = error ?? "";
                fetchErrorText.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
            }

            ApplyFetchError();
            PropertyChangedEventHandler fetchErrorChangedHandler = (_, e) =>
            {
                if (e.PropertyName == fetchErrorPropertyName)
                    DispatcherQueue.TryEnqueue(ApplyFetchError);
            };
            RegisterViewModelSubscription(fetchErrorChangedHandler);

            Button refreshBtn = null!;
            refreshBtn = AppTheme.CreateCardButton(refreshIcon, async (_, _) =>
            {
                // The button keeps its focus during a fetch, so a second press must not start another.
                if (loadingRing.IsActive) return;
                refreshBtn.Content = loadingRing;
                loadingRing.IsActive = true;
                try
                {
                    await fetchAction();
                }
                catch (Exception ex)
                {
                    // The fetch commands handle their own failures via the observable;
                    // this only catches unexpected command-infrastructure faults.
                    Logger.Warning(ex, "FetchModels failed");
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        fetchErrorText.Text = "Could not fetch models. Check your API key.";
                        fetchErrorText.Visibility = Visibility.Visible;
                    });
                }
                finally
                {
                    loadingRing.IsActive = false;
                    refreshBtn.Content = refreshIcon;
                }
            });
            refreshBtn.Width = 34;
            refreshBtn.Height = 34;
            refreshBtn.Padding = new Thickness(0);
            refreshBtn.CornerRadius = new CornerRadius(8);
            refreshBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            refreshBtn.VerticalAlignment = VerticalAlignment.Center;
            AppTheme.SetIconLabel(refreshBtn, "Fetch available models");

            var row = new FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 8, StretchItems = true, Children = { combo, refreshBtn } };

            // Return a wrapper that includes the label and inline error text
            var wrapper = new StackPanel { Children = { lbl, row, fetchErrorText } };
            return (wrapper, combo);
        }

        // ── Helper: create a pick-only model combo bound to a model list ──
        ComboBox CreateModelCombo(
            string placeholder,
            Func<string> getCurrent,
            Action<string> setCurrent,
            ObservableCollection<string> models,
            string propertyName)
        {
            var combo = new ComboBox
            {
                PlaceholderText = placeholder,
                Width = 280,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AppTheme.AllowParentScroll(combo);

            var suppress = false;

            // Stale fence for queued callbacks: the generation catches a BuildUI rebuild
            // (bumped synchronously — IsLoaded lags, Unloaded dispatch is async), IsLoaded
            // catches nav-away. A skipped refresh is recovered by the combo's own Loaded
            // handler below, which re-runs the full suppressed refresh.
            var generation = _uiGeneration;
            bool IsStale() => generation != _uiGeneration || !combo.IsLoaded;

            // A fetch or a key check can land while the list is open: the change then waits for
            // the close and runs as a full refresh (ComboDropDownGate).
            var dropDownGate = ComboDropDownGate.For(combo);
            void RefreshAfterClose()
            {
                if (!IsStale()) RefreshItems();
            }

            void ApplyCurrent()
            {
                var cur = getCurrent();
                combo.SelectedItem = combo.Items.Contains(cur) ? cur : null;
            }

            void ApplyCurrentSuppressed()
            {
                if (dropDownGate.TryDefer(RefreshAfterClose)) return;
                // A model the rows do not hold yet (a provider switch sets it before the list
                // changes) needs the rows rebuilt so the box can show it.
                if (!combo.Items.Contains(getCurrent())) { RefreshItems(); return; }
                suppress = true;
                try { ApplyCurrent(); }
                finally { suppress = false; }
            }

            void RefreshItems()
            {
                if (dropDownGate.TryDefer(RefreshAfterClose)) return;
                // Full-body suppress, ApplyCurrent included: the reselect is just as
                // programmatic as the repopulate — unsuppressed it writes back into the
                // VM's selected model mid-refresh.
                suppress = true;
                try
                {
                    // Single ItemsSource swap, never Items.Clear()+Add loop: churning a
                    // live combo's item collection corrupts native combo/popup
                    // state (the PR #163 0x80070490 class — this site was its LAST
                    // holdout, and crashed live on 2026-07-30 after a rapid provider
                    // cycle + first-key save; the coalescing below bounds how often a
                    // refresh runs, but only the atomic swap makes the refresh itself
                    // safe). Snapshot then assign once.
                    var rows = models.ToList();
                    // The box is pick-only, so a saved model the list does not hold (hidden by
                    // curation, retired, typed before 2026-10-04, or a list still loading) is
                    // kept as the first row: the box shows the model in use.
                    var cur = getCurrent();
                    if (!string.IsNullOrEmpty(cur) && !rows.Contains(cur))
                        rows.Insert(0, cur);
                    combo.ItemsSource = rows;
                    ApplyCurrent();
                }
                finally { suppress = false; }
            }

            // Coalesce CollectionChanged bursts (a provider switch fires many: Clear at
            // switch + the fetch's repopulate) into ONE queued refresh — per-event
            // unconditional enqueues churn the live editable combo's native item state
            // and corrupt it (fatal COMException 0x80070490 on the next dropdown open).
            var refreshPending = false;
            NotifyCollectionChangedEventHandler collectionChangedHandler = (_, _) =>
            {
                if (refreshPending) return;
                refreshPending = true;
                if (!DispatcherQueue.TryEnqueue(() =>
                {
                    refreshPending = false;
                    if (IsStale()) return;
                    RefreshItems();
                }))
                {
                    refreshPending = false; // enqueue refused (shutdown) — don't wedge the flag
                }
            };
            RegisterCollectionSubscription(models, collectionChangedHandler);
            RefreshItems();
            // Full refresh, not just a reselect: a queued refresh that was fenced out while
            // this combo wasn't loaded yet (rebuild racing an in-flight fetch) would otherwise
            // be lost for good — entering the tree always converges to the VM's current list.
            combo.Loaded += (_, _) => RefreshItems();

            combo.SelectionChanged += (_, _) =>
            {
                if (!suppress && combo.SelectedItem is string selected)
                    setCurrent(selected);
            };

            PropertyChangedEventHandler propertyChangedHandler = (_, e) =>
            {
                if (e.PropertyName == propertyName)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (IsStale()) return;
                        ApplyCurrentSuppressed();
                    });
                }
            };
            RegisterViewModelSubscription(propertyChangedHandler);

            return combo;
        }

        // ── Text Provider + Model ──────────────────────────────────────
        var (textProviderRow, textProviderCombo) = CreateProviderRow(
            "Provider", _viewModel.SelectedProvider,
            p => _viewModel.SelectedProvider = p,
            () => _viewModel.FetchModelsCommand.ExecuteAsync(null),
            () => _viewModel.ModelFetchError,
            nameof(EnhancementViewModel.ModelFetchError),
            excludeBuiltIn: true);
        _textProviderCombo = textProviderCombo;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(textProviderCombo, "Text provider"); // SET-6: the spoken names here are also how the search finds each control
        // A built-in model's Select moves the provider away from this combo's choice: it shows
        // nothing chosen while the built-in models are in use, and the provider again after.
        PropertyChangedEventHandler textProviderSyncHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(EnhancementViewModel.SelectedProvider))
                DispatcherQueue.TryEnqueue(SyncTextProviderCombo);
        };
        RegisterViewModelSubscription(textProviderSyncHandler);

        var modelLabel = new TextBlock
        {
            Text = "Model",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 8, 0, 6)
        };

        var modelCombo = CreateModelCombo(
            "Select a model",
            () => _viewModel.SelectedModel,
            v => _viewModel.SelectedModel = v,
            _viewModel.AvailableModels,
            nameof(EnhancementViewModel.SelectedModel));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modelCombo, "Text model");

        // API Key for text provider — the label carries a "Get API key" link to the CURRENT
        // provider's console (owner request 2026-07-31, mirroring the Models page): the key is
        // asked for here, so this is where the user needs to be told where to get one.
        var apiKeyLabel = BuildApiKeyLabelRow(
            "API key",
            () => _viewModel.SelectedProvider,
            nameof(EnhancementViewModel.SelectedProvider),
            () => _viewModel.HasExistingKey,
            nameof(EnhancementViewModel.HasExistingKey));

        var apiKeyBox = new PasswordBox
        {
            Password = _viewModel.ApiKey,
            PlaceholderText = "Enter your API key",
            Width = 280,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        apiKeyBox.PasswordChanged += (_, _) => _viewModel.ApiKey = apiKeyBox.Password;
        PropertyChangedEventHandler apiKeyChangedHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(EnhancementViewModel.ApiKey) && apiKeyBox.Password != _viewModel.ApiKey)
                apiKeyBox.Password = _viewModel.ApiKey;
        };
        RegisterViewModelSubscription(apiKeyChangedHandler);

        var saveBtn = AppTheme.CreateAccentButton("Save key", async (_, _) => await _viewModel.SaveApiKeyAsync());
        ToolTipService.SetToolTip(saveBtn, AppTheme.SaveKeyTooltip);

        var apiKeyStatus = CreateApiKeyStatusIndicator(
            () => _viewModel.ApiKeyStatus,
            nameof(EnhancementViewModel.ApiKeyStatus),
            // ACTUAL stored-key state, not the password box's contents — a DPAPI-failed
            // save leaves text in the box with nothing persisted (Codex PR-2 R2).
            () => _viewModel.HasExistingKey,
            nameof(EnhancementViewModel.HasExistingKey));

        var saveBtnRow = FieldRow(AppTheme.WithClearButton(apiKeyBox, "Clear API key box (text)"), saveBtn, apiKeyStatus);

        // LAI-1: a local server's key is optional (LM Studio can require one; Ollama never does).
        void ApplyKeyPlaceholder() => apiKeyBox.PlaceholderText = _viewModel.IsLocalServerSelected
            ? "Only if your server requires one"
            : "Enter your API key";
        ApplyKeyPlaceholder();

        var localServerPanel = BuildLocalServerPanel();
        PropertyChangedEventHandler localServerVisibilityHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(EnhancementViewModel.IsLocalServerSelected))
                DispatcherQueue.TryEnqueue(() =>
                {
                    localServerPanel.Visibility = _viewModel.IsLocalServerSelected ? Visibility.Visible : Visibility.Collapsed;
                    ApplyKeyPlaceholder();
                });
        };
        RegisterViewModelSubscription(localServerVisibilityHandler);

        // ── Image Provider + Model ─────────────────────────────────────
        var (imageProviderRow, imageProviderCombo) = CreateProviderRow(
            "Provider", _viewModel.SelectedImageProvider,
            p => _viewModel.SelectedImageProvider = p,
            () => _viewModel.FetchImageModelsCommand.ExecuteAsync(null),
            () => _viewModel.ImageModelFetchError,
            nameof(EnhancementViewModel.ImageModelFetchError),
            imageOnly: true);
        _imageProviderCombo = imageProviderCombo;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(imageProviderCombo, "Image provider");

        var imageModelLabel = new TextBlock
        {
            Text = "Model",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 8, 0, 6)
        };

        var imageModelCombo = CreateModelCombo(
            "Select an image model",
            () => _viewModel.SelectedImageModel,
            v => _viewModel.SelectedImageModel = v,
            _viewModel.AvailableImageModels,
            nameof(EnhancementViewModel.SelectedImageModel));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(imageModelCombo, "Image model");

        var imageModelHint = new TextBlock
        {
            Text = "Used by image generation enhancements (e.g. Generate Image).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 4, 0, 0)
        };

        // HIS-2 (owner request 2026-07-15): the "New image…" + "Open images folder"
        // buttons moved to the History page's toolbar — History is where generated
        // images live; this page keeps only generation SETTINGS.

        // API Key for image provider
        var imageApiKeyLabel = BuildApiKeyLabelRow(
            "API key",
            () => _viewModel.SelectedImageProvider,
            nameof(EnhancementViewModel.SelectedImageProvider),
            () => _viewModel.HasExistingImageKey,
            nameof(EnhancementViewModel.HasExistingImageKey));

        var imageApiKeyBox = new PasswordBox
        {
            Password = _viewModel.ImageApiKey,
            PlaceholderText = "Enter your API key",
            Width = 280,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        imageApiKeyBox.PasswordChanged += (_, _) => _viewModel.ImageApiKey = imageApiKeyBox.Password;
        PropertyChangedEventHandler imageApiKeyChangedHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(EnhancementViewModel.ImageApiKey) && imageApiKeyBox.Password != _viewModel.ImageApiKey)
                imageApiKeyBox.Password = _viewModel.ImageApiKey;
        };
        RegisterViewModelSubscription(imageApiKeyChangedHandler);

        var saveImageBtn = AppTheme.CreateAccentButton("Save key", async (_, _) => await _viewModel.SaveImageApiKeyAsync());
        ToolTipService.SetToolTip(saveImageBtn, AppTheme.SaveKeyTooltip);

        var imageApiKeyStatus = CreateApiKeyStatusIndicator(
            () => _viewModel.ImageApiKeyStatus,
            nameof(EnhancementViewModel.ImageApiKeyStatus),
            () => _viewModel.HasExistingImageKey,
            nameof(EnhancementViewModel.HasExistingImageKey));

        var saveImageBtnRow = FieldRow(AppTheme.WithClearButton(imageApiKeyBox, "Clear API key box (images)"), saveImageBtn, imageApiKeyStatus);

        // ENH-47: always shown — image generation keeps its own key, even for the text provider.
        var imageKeyPanel = new StackPanel
        {
            Children = { imageApiKeyLabel, saveImageBtnRow },
        };

        // Per-card "Show all models" escape hatches (owner 2026-07-31): the text card's box
        // governs the text list, the image card's box the image list — one checkbox used to
        // flood both dropdowns at once.
        var (showAllCheck, showAllWarning) = BuildShowAllModelsRow(
            () => _viewModel.ShowAllModels, v => _viewModel.ShowAllModels = v);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(showAllCheck, "Show all available models, text");
        // The built-in models (LAI-4, "On this PC") have their own card, first (owner, 2026-10-04):
        // the GPU switch, then the model rows — download, "Best for this PC", Select. The second
        // card is the cloud providers and Local server. An "Active" marker names the card in use.
        var localModelsHost = new StackPanel();
        var builtInActive = AppTheme.CreateActiveBadge();
        var providerActive = AppTheme.CreateActiveBadge();
        var localRowsGeneration = _uiGeneration;
        // One tracker per page: a "speed ratings were updated" line stays for the life of the page.
        var speedNotice = _viewModel.CreateSpeedNotice();
        // The rows are built only while their host is on screen: building them records the shown
        // speed ratings, so a page built but never displayed (a failed attach, a queued refresh
        // after the user left) would spend the "updated" line unseen (Codex diff r2/r3).
        // The Models page's status line under the GPU switch, here about the built-in AI model in use
        // (owner, 2026-10-04): secondary text, collapsed when there is nothing to say.
        var gpuStatusLine = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        void ApplyGpuStatusLine()
        {
            var modelId = _enhancement.ActiveBuiltInModel();
            var model = modelId is null ? null : LocalModelCatalog.Find(modelId)?.DisplayName;
            var line = model is null || _viewModel.OnThisPc is not { } onThisPc
                ? null
                : BuiltInGpuStatus.Decide(model, _viewModel.GpuAccelerationEnabled, onThisPc.ComputeFacts(modelId!));
            gpuStatusLine.Text = line ?? string.Empty;
            gpuStatusLine.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        }
        var localRowsShown = false;
        // The engine raises no event when its child loads or exits, so the line is re-read while the
        // section is on screen (Codex diff r1: a dead child otherwise left the tick standing).
        var gpuStatusRefresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        gpuStatusRefresh.Tick += (_, _) =>
        {
            if (localRowsShown && localRowsGeneration == _uiGeneration)
            {
                ApplyGpuStatusLine();
                // ENH-52: a download that starts, fails or is cancelled raises no event the setup row hears.
                _applyStatusLine?.Invoke();
            }
        };
        localModelsHost.Loaded += (_, _) => { localRowsShown = true; ApplyOnThisPcRows(); gpuStatusRefresh.Start(); };
        localModelsHost.Unloaded += (_, _) => { localRowsShown = false; gpuStatusRefresh.Stop(); };
        void RebuildLocalModelRows()
        {
            if (!localRowsShown || localRowsGeneration != _uiGeneration)
                return;
            localModelsHost.Children.Clear();
            if (!OnThisPcAvailability.IsOffered || _viewModel.LocalModels is not { } localModels)
                return;
            localModelsHost.Children.Add(LocalModelsSection.Build(localModels, LocalHardwareProfile.Read(),
                id => _enhancement.SelectedProvider == AIProvider.OnThisPc
                      && string.Equals(_enhancement.SelectedModel, id, StringComparison.Ordinal),
                _viewModel.UseBuiltInModel,
                _viewModel.OnThisPc, _ => _viewModel.RefreshOnThisPcModels(),
                () => DispatcherQueue.TryEnqueue(ApplyOnThisPcRows),
                speedNotice, retiredSwitch: _viewModel.RetiredSwitch));
        }
        void ApplyOnThisPcRows()
        {
            var engine = _viewModel.IsOnThisPcSelected;
            // The markers name what dictations USE: the active prompt's provider override first, else
            // the STORED provider. A cloud provider picked without a key is shown in the combo (so a
            // key can be entered) but is not stored, and the built-in models stay in use until it
            // is (self-review).
            var inUse = _enhancement.ActiveTextProvider();
            // The provider card is marked only while its box shows the provider in use (the box
            // shows nothing while the built-in models are), and a cloud provider stored without a key
            // (an older setup stored one) is not marked: it cannot clean a dictation until a key is saved.
            var activeCard = ActiveTextCard.Resolve(inUse,
                shown: _viewModel.IsOnThisPcSelected ? null : _viewModel.SelectedProvider,
                requiresKey: _enhancement.RequiresApiKey(inUse),
                hasKey: _viewModel.HasStoredApiKey(inUse));
            var keyRows = engine ? Visibility.Collapsed : Visibility.Visible;
            apiKeyLabel.Visibility = keyRows;
            saveBtnRow.Visibility = keyRows;
            showAllCheck.Visibility = keyRows;
            showAllWarning.Visibility = !engine && _viewModel.ShowAllModels
                ? Visibility.Visible : Visibility.Collapsed;
            modelLabel.Visibility = keyRows;
            modelCombo.Visibility = keyRows;
            builtInActive.Visibility = activeCard == ActiveTextCardKind.BuiltIn ? Visibility.Visible : Visibility.Collapsed;
            providerActive.Visibility = activeCard == ActiveTextCardKind.Provider ? Visibility.Visible : Visibility.Collapsed;
            ApplyGpuStatusLine();
            RebuildLocalModelRows();
            // The line under a prompt follows the model in use and this PC's pick (LAI-19).
            if (localRowsShown && localRowsGeneration == _uiGeneration)
                RefreshPromptList();
        }
        ApplyOnThisPcRows();
        PropertyChangedEventHandler onThisPcRowsHandler = (_, e) =>
        {
            // The rows are rebuilt on a new selection too, so Select / Active follows the model
            // chosen here, after a download, or healed after a delete. A running download survives
            // the rebuild: the store owns it and the new row reattaches.
            // A saved key stores the provider picked without one, so the markers move then too.
            if (e.PropertyName is nameof(EnhancementViewModel.IsOnThisPcSelected) or nameof(EnhancementViewModel.HasExistingKey)
                    or nameof(EnhancementViewModel.ActiveTextProvider)
                || (e.PropertyName == nameof(EnhancementViewModel.SelectedModel) && _viewModel.IsOnThisPcSelected))
                DispatcherQueue.TryEnqueue(() =>
                {
                    ApplyOnThisPcRows();
                    // ENH-52: with setup folded the rows are off screen, but the enhancement cards still follow the model.
                    if (!localRowsShown && IsLoaded && localRowsGeneration == _uiGeneration)
                        RefreshPromptList();
                });
        };
        RegisterViewModelSubscription(onThisPcRowsHandler);
        var (showAllImageCheck, showAllImageWarning) = BuildShowAllModelsRow(
            () => _viewModel.ShowAllImageModels, v => _viewModel.ShowAllImageModels = v);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(showAllImageCheck, "Show all available models, images");

        // No fetch here: first-load fetching happens in the Loaded path (AttachSubscriptions),
        // and a mid-session BuildUI rebuild must NOT refetch — the new combos are populated
        // from the VM's current collections by CreateModelCombo's initial RefreshItems().

        // TWO cards, not one (owner 2026-07-31 — the combined card was cluttered): text
        // enhancement and image generation are configured independently, so each gets its own
        // card with its own provider, model, key and show-all toggle. The `separator` that used
        // to divide the two halves is gone — the card edges do that job now.
        var textCardContent = new StackPanel
        {
            Children =
            {
                textProviderRow,
                localServerPanel,
                modelLabel,
                modelCombo,
                apiKeyLabel,
                saveBtnRow,
                showAllCheck,
                showAllWarning
            }
        };

        // NO extra Spacing here (owner 2026-07-31 — "too much blank space"): CreateSectionHeader
        // already carries a 24 px top / 12 px bottom margin and CreateCard a 12 px bottom, so a
        // StackPanel Spacing ADDS to all three and inflated every gap on the page.
        // Laid out like the Models page (owner, 2026-10-04): a "Built-in Models" section with the
        // GPU switch in its own card and one card per model, then the cloud / own-server section.
        var sections = new StackPanel();
        if (OnThisPcAvailability.IsOffered && _viewModel.LocalModels is not null)
        {
            var gpuPresentation = GpuToggleAvailability.Decide(GpuToggleAvailability.Current, _viewModel.GpuAccelerationEnabled);
            sections.Children.Add(AppTheme.CreateSectionHeader("Built-in models", builtInActive));
            var gpuCardContent = new StackPanel { Spacing = 4 };
            gpuCardContent.Children.Add(GpuAccelerationRow.Build(gpuPresentation, isOn => GpuAccelerationRow.Apply(isOn,
                () => _viewModel.GpuAccelerationEnabled,
                value => _viewModel.GpuAccelerationEnabled = value,
                _viewModel.AppRestart,
                () => XamlRoot,
                ApplyGpuStatusLine)));
            gpuCardContent.Children.Add(gpuStatusLine);
            // LAI-24: beside the GPU switch (owner 2026-11-15); a flip restarts the loaded model.
            var thinkingRow = AppTheme.CreateToggleSetting(ThinkingTitle, ThinkingDescription,
                _viewModel.BuiltInThinkingEnabled, isOn => _viewModel.BuiltInThinkingEnabled = isOn);
            AppTheme.StripCardBorder(thinkingRow);
            gpuCardContent.Children.Add(thinkingRow);
            sections.Children.Add(AppTheme.CreateCard(gpuCardContent));
            sections.Children.Add(localModelsHost);
            sections.Children.Add(AppTheme.CreateSectionHeader("Cloud or your own server", providerActive));
        }
        else
        {
            sections.Children.Add(sectionHeader);
        }
        sections.Children.Add(AppTheme.CreateCard(textCardContent));

        if (_viewModel.ImageGenerationOn)
        {
            var imageCardContent = new StackPanel
            {
                Children =
                {
                    imageProviderRow,
                    imageModelLabel,
                    imageModelCombo,
                    imageModelHint,
                    imageKeyPanel,
                    showAllImageCheck,
                    showAllImageWarning
                }
            };

            sections.Children.Add(AppTheme.CreateSectionHeader("Image generation"));
            sections.Children.Add(AppTheme.CreateCard(imageCardContent));
        }

        return sections;
    }

    /// <summary>
    /// LAI-1: the Local server settings — server type, address + Save, the refusal line, and the
    /// remote-server note. Shown only while "Local server" is the text provider. Plain ComboBox,
    /// TextBox, Button and TextBlock only: controls this page already renders in a CLI build.
    /// </summary>
    private StackPanel BuildLocalServerPanel()
    {
        var typeLabel = new TextBlock
        {
            Text = "Server",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 12, 0, 6)
        };
        // Two plain-string items; the index IS the LocalServerApi value (Ollama = 0).
        var typeCombo = new ComboBox { Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(typeCombo, "Local server type");
        AppTheme.AllowParentScroll(typeCombo);
        typeCombo.Items.Add("Ollama");
        typeCombo.Items.Add("OpenAI-compatible (LM Studio and others)");
        typeCombo.SelectedIndex = (int)_viewModel.LocalServerApi;
        typeCombo.SelectionChanged += (_, _) =>
        {
            if (typeCombo.SelectedIndex >= 0 && (LocalServerApi)typeCombo.SelectedIndex != _viewModel.LocalServerApi)
                _viewModel.LocalServerApi = (LocalServerApi)typeCombo.SelectedIndex;
        };

        var addressLabel = new TextBlock
        {
            Text = "Address",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 8, 0, 6)
        };
        var addressBox = new TextBox { Text = _viewModel.LocalServerUrl, Width = 280 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(addressBox, "Local server address");
        // The last value the BOX wrote. ApplyState runs later on the dispatcher, by which time the
        // user may have typed more; comparing box to VM there would reset the box to an older
        // value and drop keystrokes. So only a VM-originated value (a type change, a reload) is
        // pushed into the box.
        string? lastFromBox = null;
        addressBox.TextChanged += (_, _) =>
        {
            lastFromBox = addressBox.Text;
            _viewModel.LocalServerUrl = addressBox.Text;
        };
        var saveAddress = AppTheme.CreateAccentButton("Save", (_, _) => _viewModel.SaveLocalServerAddress());
        var addressRow = FieldRow(addressBox, saveAddress);

        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.FailureText),
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        var remoteNote = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        // LAI-8: model advice (Ollama tags, so Ollama only) and the processor hint.
        var adviceText = new TextBlock
        {
            Text = EnhancementViewModel.LocalServerModelAdvice,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        // One line, never wrapped (owner, 2026-09-28): the hint trims, and the fix lives behind
        // the link (this PC) or the tooltip (a remote server).
        var processorHintText = new TextBlock
        {
            Text = EnhancementViewModel.LocalServerProcessorHint,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var fixLink = AppTheme.CreateActionLink(EnhancementViewModel.LocalServerProcessorFixLink, () => _ = ShowOllamaGraphicsDialogAsync());
        fixLink.TextWrapping = TextWrapping.NoWrap;
        fixLink.Margin = new Thickness(10, 0, 0, 0);
        fixLink.VerticalAlignment = VerticalAlignment.Center;
        var processorHint = new Grid
        {
            // Left-aligned so the link follows the text; the star column still trims the text
            // when the card is too narrow for both.
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };
        processorHint.Children.Add(processorHintText);
        processorHint.Children.Add(fixLink);
        Grid.SetColumn(fixLink, 1);

        void ApplyState()
        {
            var isOllama = _viewModel.LocalServerApi == LocalServerApi.Ollama;
            adviceText.Visibility = isOllama ? Visibility.Visible : Visibility.Collapsed;
            processorHint.Visibility = _viewModel.LocalServerRunsOnProcessor ? Visibility.Visible : Visibility.Collapsed;
            var canFix = _viewModel.CanFixLocalServerGraphics;
            fixLink.Visibility = canFix ? Visibility.Visible : Visibility.Collapsed;
            // The manual instruction only where VoiceWink cannot switch (a server on another computer).
            ToolTipService.SetToolTip(processorHintText, canFix ? null : EnhancementViewModel.LocalServerProcessorHintTooltip);
            errorText.Text = _viewModel.LocalServerError ?? "";
            errorText.Visibility = string.IsNullOrEmpty(_viewModel.LocalServerError) ? Visibility.Collapsed : Visibility.Visible;
            remoteNote.Text = _viewModel.LocalServerSentToNote ?? "";
            remoteNote.Visibility = remoteNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_viewModel.LocalServerUrl != lastFromBox && addressBox.Text != _viewModel.LocalServerUrl)
                addressBox.Text = _viewModel.LocalServerUrl;
            if (typeCombo.SelectedIndex != (int)_viewModel.LocalServerApi)
                typeCombo.SelectedIndex = (int)_viewModel.LocalServerApi;
        }
        ApplyState();

        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName is nameof(EnhancementViewModel.LocalServerError)
                or nameof(EnhancementViewModel.LocalServerSentToNote)
                or nameof(EnhancementViewModel.LocalServerUrl)
                or nameof(EnhancementViewModel.LocalServerApi)
                or nameof(EnhancementViewModel.LocalServerRunsOnProcessor))
                DispatcherQueue.TryEnqueue(ApplyState);
        };
        RegisterViewModelSubscription(handler);

        return new StackPanel
        {
            Children = { typeLabel, typeCombo, addressLabel, addressRow, errorText, remoteNote, adviceText, processorHint },
            Visibility = _viewModel.IsLocalServerSelected ? Visibility.Visible : Visibility.Collapsed
        };
    }

    /// <summary>The integrated-graphics dialog — from the hint's link, or once per model on page open.</summary>
    private async Task ShowOllamaGraphicsDialogAsync(bool markOffered = false)
    {
        if (XamlRoot is null)
            return;
        try
        {
            var dialog = new OllamaGraphicsDialog(_viewModel.SelectedModel, _viewModel.FixLocalServerGraphicsAsync)
            {
                XamlRoot = XamlRoot
            };
            // The one-time offer counts only once the user has seen it: skipped while another dialog
            // holds the window's slot (UI-5b), it is left for the next visit.
            if (markOffered)
                dialog.Opened += (_, _) => _viewModel.MarkLocalServerGraphicsOffered();
            await DialogLease.MainWindow.ShowAsync(dialog, "Speed up AI enhancement");
        }
        catch (Exception ex)
        {
            Log.ForContext<EnhancementPage>().Warning("Integrated-graphics dialog failed: {ErrorType}", ex.GetType().Name);
        }
    }

    /// <summary>The "Show all available models" checkbox + its experimental warning, built per
    /// card so the text and image lists have independent escape hatches (owner 2026-07-31).</summary>
    private static (CheckBox Check, TextBlock Warning) BuildShowAllModelsRow(
        Func<bool> getValue, Action<bool> setValue)
    {
        var check = new CheckBox
        {
            Content = "Show all available models",
            IsChecked = getValue(),
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            // Center content + drop the 32px MinHeight so the box lines up with the single-line
            // label (WinUI's default Top alignment floats the text off-center). Mirrors OnboardingPage.
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 0,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var warning = new TextBlock
        {
            Text = "⚠ Experimental — shows every model the provider returns, including ones this list can't use. Selecting an unsupported model may cause errors.",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Visibility = getValue() ? Visibility.Visible : Visibility.Collapsed
        };
        check.Checked += (_, _) => { setValue(true); warning.Visibility = Visibility.Visible; };
        check.Unchecked += (_, _) => { setValue(false); warning.Visibility = Visibility.Collapsed; };
        return (check, warning);
    }

    private UIElement BuildPromptsSection()
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Enhancements");

        _promptListPanel = new StackPanel { Spacing = 8 };
        RefreshPromptList();

        // Button row: Add Prompt + Add from Template
        var addBtn = AppTheme.CreateAccentButton("+ Add enhancement", (s, e) =>
        {
            // Open the edit dialog immediately on a blank DETACHED draft, so the user is never
            // left with a silently-appended prompt they didn't notice. The draft is not in the
            // collection yet — the dialog commits it only on a valid Save (isNew), so an abandoned
            // or failed add leaves nothing behind.
            var prompt = _viewModel.CreateDraftPrompt();
            ShowEditPromptDialog(prompt, isNew: true);
        });
        addBtn.HorizontalAlignment = HorizontalAlignment.Left;

        var templateBtn = AppTheme.CreateSecondaryButton("Add from template", (s, e) =>
        {
            ShowTemplateDialog();
        });
        templateBtn.HorizontalAlignment = HorizontalAlignment.Left;

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 0, 0, 12),
            Children = { addBtn, templateBtn }
        };

        return new StackPanel
        {
            Children = { sectionHeader, buttonRow, _promptListPanel }
        };
    }

    private void RefreshPromptList()
    {
        if (_promptListPanel == null) return;
        _applyStatusLine?.Invoke();
        _promptListPanel.Children.Clear();

        var prompts = _viewModel.UsablePrompts;
        if (prompts.Count == 0)
        {
            var emptyIcon = new FontIcon
            {
                Glyph = "\uE945",
                FontSize = 36,
                Foreground = AppTheme.Brush(AppTheme.DimText),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var emptyTitle = new TextBlock
            {
                Text = "No enhancements yet",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var emptySubtitle = new TextBlock
            {
                Text = "Add an enhancement or pick one from the templates.",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            var emptyContent = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(0, 32, 0, 32),
                Children = { emptyIcon, emptyTitle, emptySubtitle }
            };
            _promptListPanel.Children.Add(AppTheme.CreateCard(emptyContent));
            return;
        }

        // "Improve Transcription" (the seeded default, immutable key "improve-accuracy") stays
        // pinned at the top in its own section; every other prompt is listed alphabetically below
        // (UAT 2026-07-22). Match by SeedKey so a rename never unpins it, and sort for DISPLAY only —
        // the ViewModel's collection order (and each prompt's IsActive flag) is untouched.
        var pinnedKey = PromptTemplates.ImproveAccuracy.Key;
        var pinned = prompts.Where(p => p.SeedKey == pinnedKey).ToList();
        var rest = prompts.Where(p => p.SeedKey != pinnedKey)
            .OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // This PC's pick is read only when a prompt runs on a built-in model: the read walks the hardware.
        var pickId = prompts.Any(p => _enhancement.BuiltInModelFor(p) is not null)
            ? LocalModelsSection.RecommendedPick(_viewModel.OnThisPc, LocalHardwareProfile.Read()) : null;
        var pick = pickId is null ? null : LocalModelCatalog.Find(pickId);

        foreach (var prompt in pinned)
            _promptListPanel.Children.Add(BuildPromptCard(prompt, pick));

        if (pinned.Count > 0 && rest.Count > 0)
            _promptListPanel.Children.Add(new Border
            {
                Height = 1,
                Background = AppTheme.Brush(AppTheme.CardBorderColor),
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch
            });

        foreach (var prompt in rest)
            _promptListPanel.Children.Add(BuildPromptCard(prompt, pick));
    }

    private UIElement BuildPromptCard(CustomPrompt prompt, LocalModelEntry? builtInPick)
    {
        // Active indicator: green dot when active, dim dot when inactive
        var indicator = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = prompt.IsActive
                ? AppTheme.Brush(AppTheme.AccentGreen)
                : AppTheme.Brush(AppTheme.DimText),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 12, 0)
        };

        // Title
        var titleBlock = new TextBlock
        {
            Text = prompt.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap
        };

        // Description (if available)
        UIElement? descriptionBlock = null;
        if (!string.IsNullOrEmpty(prompt.Description))
        {
            descriptionBlock = new TextBlock
            {
                Text = prompt.Description,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
        }

        // Prompt text — show full text for active prompt, truncated for others
        var previewBlock = new TextBlock
        {
            Text = prompt.PromptText,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = prompt.IsActive ? 0 : 3,
            TextTrimming = prompt.IsActive ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };

        // For inactive prompts, the text is a button that expands and collapses it
        FrameworkElement promptPreview = previewBlock;
        if (!prompt.IsActive)
        {
            var isExpanded = false;
            Button expandBtn = null!;
            expandBtn = AppTheme.CreatePlainButton(previewBlock, new Thickness(0), 4, (_, _) =>
            {
                isExpanded = !isExpanded;
                previewBlock.MaxLines = isExpanded ? 0 : 3;
                previewBlock.TextTrimming = isExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(expandBtn, isExpanded ? "Show less" : "Show all text");
            });
            expandBtn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            // Help text, not the name: a name would replace the prompt text Narrator reads.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(expandBtn, "Show all text");
            promptPreview = expandBtn;
        }
        promptPreview.Margin = new Thickness(0, 4, 0, 0);

        // Type badge: "Image" or "Text"
        var typeBadgeColor = prompt.IsImageGeneration
            ? AppTheme.AccentPurpleText // purple for image
            : AppTheme.AccentBlueText;
        var purple = AppTheme.AccentPurple;
        var typeBadgeBg = prompt.IsImageGeneration
            ? ColorHelper.FromArgb(30, purple.R, purple.G, purple.B)
            : ColorHelper.FromArgb(30, 0, 122, 255);
        var typeBadge = new Border
        {
            Background = AppTheme.Brush(typeBadgeBg),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 2),
            Child = new TextBlock
            {
                Text = prompt.IsImageGeneration ? "Image" : TranslationPrompt.LanguageOf(prompt) != null ? "Translation" : "Text",
                FontSize = 11,
                Foreground = AppTheme.Brush(typeBadgeColor)
            }
        };

        // Model override badge (only if set)
        UIElement? modelOverrideBadge = null;
        if (!string.IsNullOrWhiteSpace(prompt.ModelOverride))
        {
            modelOverrideBadge = new Border
            {
                Background = AppTheme.Brush(ColorHelper.FromArgb(30, 0, 122, 255)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                Child = new TextBlock
                {
                    Text = $"Model: {EngineModelLabel.Label(Enum.TryParse<AIProvider>(prompt.ProviderOverride, out var badgeProvider) ? badgeProvider : _viewModel.SelectedProvider, prompt.ModelOverride)}",
                    FontSize = 11,
                    Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                    TextWrapping = TextWrapping.Wrap
                }
            };
        }

        // Active badge — OMITTED entirely when inactive, not added collapsed. FlowPanel measures
        // every child and adds HorizontalSpacing after it, so a zero-size collapsed child would
        // leave a phantom gap before the first visible badge.
        UIElement? activeBadge = prompt.IsActive ? AppTheme.CreateActiveBadge() : null;

        // Trigger words display
        UIElement? triggerWordsDisplay = null;
        if (prompt.TriggerWords.Count > 0)
        {
            // Wraps so many or long trigger words never run past a narrow card (UI-48).
            var triggerPanel = new FlowPanel
            {
                HorizontalSpacing = 6,
                VerticalSpacing = 6,
                Margin = new Thickness(0, 6, 0, 0)
            };
            // FlowPanel top-aligns each child, so the icon gets a pill's height (an invisible 11 px line plus its padding) to stay centred on the first row (UI-48).
            var micHeightHolder = new TextBlock { Text = "\u200B", FontSize = 11 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(
                micHeightHolder, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var micContent = new StackPanel { Orientation = Orientation.Horizontal };
            micContent.Children.Add(new FontIcon
            {
                Glyph = "\uE720", // microphone
                FontSize = 11,
                Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                VerticalAlignment = VerticalAlignment.Center
            });
            micContent.Children.Add(micHeightHolder);
            triggerPanel.Children.Add(new Border { Padding = new Thickness(0, 2, 0, 2), Child = micContent });
            foreach (var word in prompt.TriggerWords)
            {
                // Only the prompt that loses is marked.
                var winner = BuiltInEnhancement.RunsFor(word, prompt, _viewModel.UsablePrompts);
                var isConflict = winner.Id != prompt.Id;
                var pillBg = isConflict
                    ? ColorHelper.FromArgb(30, 255, 149, 0) // amber tint
                    : ColorHelper.FromArgb(30, 0, 122, 255);
                var pillFg = isConflict ? AppTheme.WarningText : AppTheme.AccentBlueText;

                var wordText = new TextBlock
                {
                    Text = $"\"{word}\"",
                    FontSize = 11,
                    Foreground = AppTheme.Brush(pillFg),
                    TextWrapping = TextWrapping.Wrap
                };
                FrameworkElement pillContent = wordText;
                if (isConflict)
                {
                    var line = AppTheme.CreateStatusLine(new FontIcon
                    {
                        Glyph = "\uE7BA", // warning
                        FontSize = 10,
                        Foreground = AppTheme.Brush(pillFg),
                        VerticalAlignment = VerticalAlignment.Center
                    }, wordText);
                    line.ColumnSpacing = 4;
                    pillContent = line;
                }

                var pill = new Border
                {
                    Background = AppTheme.Brush(pillBg),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 2, 8, 2),
                    Child = pillContent
                };

                if (isConflict)
                {
                    ToolTipService.SetToolTip(pill,
                        $"This trigger word runs \"{winner.Title}\" instead");
                }

                triggerPanel.Children.Add(pill);
            }
            triggerWordsDisplay = triggerPanel;
        }

        // Hotkey badge display
        UIElement? hotkeyDisplay = null;
        if (!string.IsNullOrEmpty(prompt.Hotkey))
        {
            var hotkeyPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(0, 6, 0, 0)
            };
            hotkeyPanel.Children.Add(new FontIcon
            {
                Glyph = "\uE765", // keyboard
                FontSize = 11,
                Foreground = AppTheme.Brush(AppTheme.AccentGreenText),
                VerticalAlignment = VerticalAlignment.Center
            });
            hotkeyPanel.Children.Add(new Border
            {
                Background = AppTheme.Brush(ColorHelper.FromArgb(30, 48, 209, 88)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                Child = new TextBlock
                {
                    Text = HotkeyKeyDisplay.Describe(prompt.Hotkey ?? string.Empty),
                    FontSize = 11,
                    Foreground = AppTheme.Brush(AppTheme.AccentGreenText)
                }
            });
            hotkeyDisplay = hotkeyPanel;
        }

        // Every badge on ONE line (owner 2026-08-05): Active leads, then the blue informational
        // ones. Active used to sit on its own row below them. FlowPanel rather than a horizontal
        // StackPanel because "Model: <id>" can be long enough to overflow a narrow card — it wraps
        // instead of clipping.
        var badgeRow = new FlowPanel
        {
            HorizontalSpacing = 6,
            VerticalSpacing = 6,
            Margin = new Thickness(0, 6, 0, 0)
        };
        if (activeBadge != null) badgeRow.Children.Add(activeBadge);
        badgeRow.Children.Add(typeBadge);
        if (modelOverrideBadge != null) badgeRow.Children.Add(modelOverrideBadge);

        var textPanel = new StackPanel();
        textPanel.Children.Add(titleBlock);
        if (descriptionBlock != null) textPanel.Children.Add(descriptionBlock);
        textPanel.Children.Add(promptPreview);
        textPanel.Children.Add(badgeRow);
        if (triggerWordsDisplay != null) textPanel.Children.Add(triggerWordsDisplay);
        if (hotkeyDisplay != null) textPanel.Children.Add(hotkeyDisplay);
        // LAI-19: where the built-in model this prompt runs on is weak, say what is recommended on this PC.
        var builtInModel = _enhancement.BuiltInModelFor(prompt) is { } builtInId ? LocalModelCatalog.Find(builtInId) : null;
        if (LocalModelAdvice.PromptLine(builtInModel, LocalPromptClassifier.Classify(prompt), builtInPick) is { } adviceLine)
        {
            textPanel.Children.Add(new TextBlock
            {
                Text = adviceLine,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.TextSecondary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        // Action buttons row — wraps so a narrow window never clips Configure and Delete (UI-47).
        var buttonsRow = new FlowPanel
        {
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalSpacing = 8,
            VerticalSpacing = 8
        };

        var setActiveBtn = AppTheme.CreateSecondaryButton(
            prompt.IsActive ? "Deactivate" : "Activate",
            async (s, e) =>
            {
                // If activating while enhancement is off, ask to enable it
                if (!prompt.IsActive && !_viewModel.IsEnabled)
                {
                    // ENH-48: nothing can run this prompt, so the switch's offer replaces "Turn on"; the switch then restores it.
                    if (_viewModel.TextModelCheck(prompt).Readiness != TextReadiness.Ready)
                    {
                        await OfferModelForSwitchAsync(prompt);
                        return;
                    }
                    var dialog = AppDialog.Confirm("AI enhancement is off", "Turn it on to use this enhancement.",
                        "Turn on", destructive: false, this.XamlRoot);
                    if (await DialogLease.MainWindow.ShowAsync(dialog, "AI enhancement is off") != ContentDialogResult.Primary)
                        return;
                    _viewModel.IsEnabled = true;
                }
                _viewModel.SetActivePromptCommand.Execute(prompt);
                BuildUI(); // rebuild to reflect toggle + prompt state
            });
        ToolTipService.SetToolTip(setActiveBtn, prompt.IsActive
            ? "Stops using this enhancement by default"
            : "Makes this the enhancement dictations use by default");
        buttonsRow.Children.Add(setActiveBtn);

        var tryBtn = AppTheme.CreateSecondaryButton("Try", async (s, e) =>
        {
            try
            {
                // ENH-51: an image has no free sample run, so Try sends nothing for it.
                if (prompt.IsImageGeneration)
                    await DialogLease.MainWindow.ShowAsync(AppDialog.Message("Try works with text enhancements",
                        "Your provider can charge for an image. To make one, use New image on the History page.",
                        this.XamlRoot), "Try enhancement");
                else
                    await ((App)App.Current).ShowTryEnhancementAsync(prompt);
            }
            catch (Exception ex) { Logger.Error(ex, "Try enhancement failed"); }
        });
        ToolTipService.SetToolTip(tryBtn, "Runs this enhancement on a sample sentence");
        buttonsRow.Children.Add(tryBtn);

        var editBtn = AppTheme.CreateSecondaryButton("Edit", (s, e) =>
        {
            ShowEditPromptDialog(prompt);
        });
        buttonsRow.Children.Add(editBtn);

        // ENH-52: the rarely used actions sit behind More, in their own wrapping row.
        var moreRow = new FlowPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalSpacing = 8,
            VerticalSpacing = 8
        };
        Button moreBtn = null!;
        moreBtn = AppTheme.CreateSecondaryButton("More", (_, _) =>
        {
            if (!_cardsShowingMore.Remove(prompt.Id))
                _cardsShowingMore.Add(prompt.Id);
            ApplyMore();
        });
        void ApplyMore()
        {
            var shown = _cardsShowingMore.Contains(prompt.Id);
            moreRow.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            AppTheme.SetButtonEnabled(moreBtn, true, shown ? "Less" : "More");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(moreBtn, shown ? "Expanded" : "Collapsed");
        }
        ApplyMore();
        buttonsRow.Children.Add(moreBtn);

        // Trigger words button
        var triggerBtn = AppTheme.CreateSecondaryButton("Trigger words", (s, e) =>
        {
            ShowTriggerWordDialog(prompt);
        });
        moreRow.Children.Add(triggerBtn);

        // Hotkey button
        var hotkeyBtnLabel = string.IsNullOrEmpty(prompt.Hotkey)
            ? "Hotkey"
            : $"Hotkey ({HotkeyKeyDisplay.Describe(prompt.Hotkey)})";
        var hotkeyBtn = AppTheme.CreateSecondaryButton(hotkeyBtnLabel, (s, e) =>
        {
            ShowHotkeyDialog(prompt);
        });
        moreRow.Children.Add(hotkeyBtn);

        // Configure button (type + model override)
        var configBtn = AppTheme.CreateSecondaryButton("Configure", (s, e) =>
        {
            ShowConfigureDialog(prompt);
        });
        ToolTipService.SetToolTip(configBtn, "Type, provider, model and language for this enhancement");
        moreRow.Children.Add(configBtn);

        if (BuiltInEnhancement.CanReset(prompt))
        {
            moreRow.Children.Add(AppTheme.CreateSecondaryButton("Reset to default", async (s, e) =>
            {
                var dialog = AppDialog.Confirm($"Reset \"{prompt.Title}\" to default?",
                    "Its name, text, trigger words and type go back to the shipped version.",
                    "Reset", destructive: true, this.XamlRoot);
                if (await DialogLease.MainWindow.ShowAsync(dialog, "Reset enhancement") != ContentDialogResult.Primary)
                    return;
                _viewModel.ResetToDefault(prompt);
                RefreshPromptList();
            }));
        }

        var deleteBtn = AppTheme.CreateDangerButton("Delete", async (s, e) =>
        {
            // Warn when deleting this enhancement structurally changes something: it's the active
            // prompt, and/or one or more App Modes link to it (Option C — the user must consciously
            // accept the change). Copy is truthful: a deleted enhancement isn't replaced by a fixed
            // "default prompt" — runtime just follows the user's normal enhancement settings.
            var linkedNames = App.Services.GetRequiredService<AppModeManager>()
                .GetAppModeNamesLinkedTo(prompt.Id);
            if (prompt.IsActive || linkedNames.Count > 0)
            {
                var parts = new List<string>();
                if (prompt.IsActive)
                    parts.Add("It's the active enhancement.");
                if (linkedNames.Count > 0)
                    parts.Add($"It's used by: {string.Join(", ", linkedNames)}. Those app modes will "
                         + "follow your normal enhancement settings.");

                // The standard dialog scrolls, so a long list of affected app modes cannot clip the warning (Codex r1).
                var dialog = AppDialog.Confirm($"Delete \"{prompt.Title}\"?", string.Join("\n\n", parts),
                    "Delete", destructive: true, this.XamlRoot);
                if (await DialogLease.MainWindow.ShowAsync(dialog, "Delete enhancement") != ContentDialogResult.Primary)
                    return;
            }
            _viewModel.DeletePromptCommand.Execute(prompt);
            RefreshPromptList();
        });
        moreRow.Children.Add(deleteBtn);

        // Main content grid: indicator dot + text panel
        var contentGrid = new Grid();
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Grid.SetColumn(indicator, 0);
        Grid.SetColumn(textPanel, 1);
        contentGrid.Children.Add(indicator);
        contentGrid.Children.Add(textPanel);

        var innerPanel = new StackPanel
        {
            Children = { contentGrid, buttonsRow, moreRow }
        };

        // Active card gets a left blue accent border; inactive uses standard card
        if (prompt.IsActive)
        {
            return new Border
            {
                Background = AppTheme.Brush(AppTheme.CardBg),
                BorderBrush = AppTheme.Brush(AppTheme.AccentBlue),
                BorderThickness = new Thickness(3, 1, 1, 1),
                CornerRadius = new CornerRadius(AppTheme.CardCornerRadius),
                Padding = new Thickness(AppTheme.CardPadding),
                Margin = new Thickness(0, 0, 0, 4),
                Child = innerPanel
            };
        }

        return AppTheme.CreateCard(innerPanel);
    }

    /// <summary>
    /// Find another prompt whose trigger word MATCHES this one at runtime. Uses the
    /// same token canonicalization as the matcher (PRM-4: TriggerEchoGate token
    /// spans — punctuation/whitespace/case-insensitive), so triggers that collide in
    /// detection ("hey assistant" vs "Hey, assistant") are flagged here too instead
    /// of only literal duplicates (Codex round 4). Returns null if no conflict.
    /// </summary>
    private CustomPrompt? FindConflictingPrompt(string triggerWord, CustomPrompt current)
    {
        var canonical = BuiltInEnhancement.CanonicalTrigger(triggerWord);
        return _viewModel.UsablePrompts.FirstOrDefault(p =>
            p.Id != current.Id && p.TriggerWords.Any(w => BuiltInEnhancement.CanonicalTrigger(w) == canonical));
    }

    // PRM-11: offered before the first edit only; an edited built-in is already the user's.
    private static PersonalCopyOffer? OfferCopyOf(CustomPrompt prompt) =>
        BuiltInEnhancement.IsUntouched(prompt) ? new PersonalCopyOffer() : null;

    // The prompt a save writes to: the personal copy when the user wants one and the save changes something an update would.
    private CustomPrompt SaveTarget(CustomPrompt prompt, PersonalCopyOffer? offer, bool contentChanged) =>
        offer is { Wanted: true } && contentChanged ? _viewModel.CopyBuiltIn(prompt, offer.TakeOver) : prompt;

    private async void ShowEditPromptDialog(CustomPrompt prompt, bool isNew = false)
    {
        try
        {
        var dialog = AppDialog.Form(isNew ? "New AI enhancement" : "Edit AI enhancement", "Save", this.XamlRoot);

        var nameBox = new TextBox
        {
            Text = prompt.Title,
            PlaceholderText = "Enhancement name",
            Margin = new Thickness(0, 0, 0, AppDialog.GroupSpacing)
        };

        // AcceptsReturn BEFORE Text — a single-line TextBox keeps only the first line of what it is given.
        var promptBox = new TextBox
        {
            AcceptsReturn = true,
            Text = prompt.PromptText,
            PlaceholderText = "Enter your prompt instructions",
            TextWrapping = TextWrapping.Wrap,
            Height = 200
        };

        // Keep Save disabled until both fields have real content, so a blank New Prompt can't be
        // "saved" into a silent no-op (Codex diff r2). An existing prompt opens pre-filled, so Save
        // starts enabled and only disables if the user clears a field.
        void UpdateSaveEnabled() =>
            dialog.IsPrimaryButtonEnabled =
                !string.IsNullOrWhiteSpace(nameBox.Text) && !string.IsNullOrWhiteSpace(promptBox.Text);
        nameBox.TextChanged += (_, _) => UpdateSaveEnabled();
        promptBox.TextChanged += (_, _) => UpdateSaveEnabled();
        UpdateSaveEnabled();

        var content = new StackPanel
        {
            Children =
            {
                AppDialog.LabelFor(nameBox, "Name"),
                nameBox,
                AppDialog.LabelFor(promptBox, "Prompt"),
                promptBox
            }
        };

        if (prompt.IsImageGeneration)
        {
            // The image request's prompt is the PROCESSED dictation (text pipeline +
            // trigger-word strip, or whatever the user edits in the generation
            // dialog) — never this PromptText, which is descriptive UI copy only
            // (PRM-2, prompt-stack audit F11). Say so — users editing it expecting
            // behavior change get nothing.
            var imageNote = AppDialog.Note("For image generation, your processed dictation (or the text you edit in the generation dialog) is sent to the image model; this description is not.");
            imageNote.Margin = new Thickness(0, 8, 0, 0);
            content.Children.Add(imageNote);
        }
        else if (TranslationPrompt.LanguageOf(prompt) != null)
        {
            var translationNote = AppDialog.Note("Change the language in Configure. Any other edit here makes this an ordinary text enhancement.");
            translationNote.Margin = new Thickness(0, 8, 0, 0);
            content.Children.Add(translationNote);
        }

        var offer = isNew ? null : OfferCopyOf(prompt);
        AppDialog.SetContent(dialog, content, offer?.Panel);

        var result = await DialogLease.MainWindow.ShowAsync(dialog, "Edit enhancement");

        var newTitle = nameBox.Text.Trim();
        var newText = promptBox.Text.Trim();
        if (result == ContentDialogResult.Primary
            && !string.IsNullOrEmpty(newTitle) && !string.IsNullOrEmpty(newText))
        {
            // A new prompt is added to the collection ONLY here, on a valid Save; an existing
            // prompt is updated in place.
            if (isNew)
                _viewModel.CommitNewPrompt(prompt, newTitle, newText);
            else
            {
                var renamed = newTitle != prompt.Title;
                var target = SaveTarget(prompt, offer, renamed
                    || LocalPromptClassifier.Normalize(newText) != LocalPromptClassifier.Normalize(prompt.PromptText));
                _viewModel.UpdatePrompt(target, renamed ? newTitle : target.Title, newText);
            }
            RefreshPromptList();
        }
        // Cancelled or confirmed with an empty name/body: nothing to clean up — a new prompt's
        // draft was never added to the collection (and neither is an existing prompt changed), so
        // even a dialog that threw before this point leaves the collection untouched.
        }
        catch (Exception ex) { Logger.Error(ex, "ShowEditPromptDialog failed"); }
    }

    private async void ShowTemplateDialog()
    {
        try
        {
        // UI-40: each template is a button (Tab, Enter, Narrator); the add runs after the dialog closed.
        var choices = _viewModel.GetAvailableTemplates()
            .Select(t => new TemplateChoice<TemplatePrompt>(t.Icon, t.Title, t.Description, null, t))
            .ToList();
        var picked = await TemplatePickerDialog.PickAsync(this.XamlRoot, "All templates have already been added.",
            choices, char.ConvertFromUtf32(0xE945), "Enhancement templates");
        if (picked == PromptTemplates.Translation)
        {
            // ENH-14: added on Save, once it has a language.
            var draft = _viewModel.CreateDraftPrompt();
            draft.Icon = picked.Icon;
            ShowConfigureDialog(draft, isNewTranslation: true);
        }
        else if (picked != null)
        {
            _viewModel.AddFromTemplate(picked);
            RefreshPromptList();
        }
        }
        catch (Exception ex) { Logger.Error(ex, "ShowTemplateDialog failed"); }
    }

    private async void ShowTriggerWordDialog(CustomPrompt prompt)
    {
        try
        {
        var dialog = AppDialog.Form($"Trigger words for \"{prompt.Title}\"", "Save", this.XamlRoot);

        var infoText = new TextBlock
        {
            // An image generation enhancement matches a trigger at the start only (UI-36).
            Text = "Trigger words let you activate this enhancement by voice. Say the trigger word at the "
                 + (prompt.IsImageGeneration ? "start" : "start or end")
                 + " of your sentence, and VoiceWink will automatically use this enhancement for that transcription.",
            FontSize = AppDialog.BodyFontSize,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, AppDialog.GroupSpacing)
        };

        var exampleText = AppDialog.Note("Example: Set \"Hey assistant\" as a trigger, then say \"Hey assistant, what's the capital of France?\"");
        exampleText.Margin = new Thickness(0, 0, 0, AppDialog.GroupSpacing);

        var triggerBox = new TextBox
        {
            Text = string.Join(", ", prompt.TriggerWords),
            PlaceholderText = "e.g. Hey assistant, Dear AI",
            AcceptsReturn = false
        };

        var hintText = AppDialog.Note("Separate multiple trigger words with commas.");
        hintText.Margin = new Thickness(0, 4, 0, 0);

        var warningText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };

        triggerBox.TextChanged += (_, _) =>
        {
            var words = triggerBox.Text
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(w => w.Length > 0);
            var conflicts = new List<string>();
            foreach (var w in words)
            {
                var other = FindConflictingPrompt(w, prompt);
                if (other != null)
                    conflicts.Add($"\"{w}\" is also used by \"{other.Title}\" and runs \"{BuiltInEnhancement.RunsFor(w, prompt, _viewModel.UsablePrompts).Title}\"");
            }
            if (conflicts.Count > 0)
            {
                warningText.Text = string.Join("; ", conflicts) + ".";
                warningText.Visibility = Visibility.Visible;
            }
            else
            {
                warningText.Visibility = Visibility.Collapsed;
            }
        };

        // No copy offer here (PRM-11): the original keeps its trigger words, so one removed on a copy would still fire.
        AppDialog.SetContent(dialog, new StackPanel
        {
            Children = { infoText, exampleText, AppDialog.LabelFor(triggerBox, "Trigger words"), triggerBox, hintText, warningText }
        });

        dialog.PrimaryButtonClick += (_, _) =>
        {
            var words = triggerBox.Text
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(w => w.Length > 0)
                .ToList();
            _viewModel.UpdateTriggerWords(prompt, words);
            RefreshPromptList();
        };

        await DialogLease.MainWindow.ShowAsync(dialog, "Trigger words");
        }
        catch (Exception ex) { Logger.Error(ex, "ShowTriggerWordDialog failed"); }
    }

    private async void ShowHotkeyDialog(CustomPrompt prompt)
    {
        try
        {
            var settingsSvc = App.Services.GetRequiredService<SettingsService>();

            // Read every role together, from the one place that knows what the roles ARE. The four
            // hand-read locals this replaces were a third private list of the hotkey roles, and the
            // review found each such list missing something different.
            HotkeyBindingSnapshot PromptConflictSnapshot() => HotkeyBindingSnapshot.FromSettings(
                settingsSvc.GetString,
                [.. _viewModel.Prompts
                    .Where(p => !string.IsNullOrWhiteSpace(p.Hotkey))
                    .Select(p => new PromptHotkey(p.Id, p.Title, p.Hotkey))]);

            var dialog = AppDialog.Form($"Hotkey for \"{prompt.Title}\"", "Save", this.XamlRoot);

            var infoText = new TextBlock
            {
                Text = "Assign a hotkey to this enhancement. Pressing it starts a recording that uses this enhancement.",
                FontSize = AppDialog.BodyFontSize,
                Foreground = AppTheme.Brush(AppTheme.TextPrimary),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, AppDialog.GroupSpacing)
            };

            var hotkeyCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AppTheme.AllowParentScroll(hotkeyCombo);
            AppTheme.PopulateHotkeyCombo(hotkeyCombo, includeNone: true);
            // Items are display names; the stored prompt hotkey is canonical.
            hotkeyCombo.SelectedItem = string.IsNullOrEmpty(prompt.Hotkey)
                ? "None (disabled)"
                : HotkeyKeyDisplay.ToDisplayToken(prompt.Hotkey);

            var warningText = new TextBlock
            {
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.WarningText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed
            };

            // UI-39: also run for the hotkey the dialog opens with, since Enter now saves.
            void CheckHotkey()
            {
                var selected = hotkeyCombo.SelectedItem as string;
                if (string.IsNullOrEmpty(selected) || selected == "None (disabled)")
                {
                    warningText.Visibility = Visibility.Collapsed;
                    dialog.IsPrimaryButtonEnabled = true;
                    return;
                }

                // The item is a display name ("Right Alt"); the scan and storage speak canonical.
                var selectedCanonical = HotkeyKeyDisplay.ToCanonicalToken(selected);

                // ONE scan over every role AND every other prompt — this dialog used to keep its
                // own four-role list, the third such copy in the app, and each copy was missing
                // something different (Codex diff rounds 4 and 5).
                var collisions = HotkeyConflictScan.ForPrompt(PromptConflictSnapshot(), selectedCanonical, prompt.Id);
                if (collisions.Count == 0)
                {
                    dialog.IsPrimaryButtonEnabled = true;
                    warningText.Visibility = Visibility.Collapsed;
                    return;
                }

                // The RECORDING role is the one that blocks — it must always exist, so a prompt may
                // never take it. Everything else warns and proceeds.
                var blocking = collisions.FirstOrDefault(c => c.Role == HotkeyRole.Recording);
                if (blocking.ExistingBinding is not null)
                {
                    warningText.Text = $"{selected} is your recording hotkey and cannot be used here.";
                    warningText.Visibility = Visibility.Visible;
                    dialog.IsPrimaryButtonEnabled = false;
                    return;
                }

                dialog.IsPrimaryButtonEnabled = true;
                var first = collisions[0];
                warningText.Text = first.IsPrompt
                    ? $"{selected} is already assigned to \"{first.PromptTitle}\". Saving will move it to this enhancement."
                    : $"{selected} is {first.Describe()}. This will override that function.";
                warningText.Visibility = Visibility.Visible;
            }
            hotkeyCombo.SelectionChanged += (_, _) => CheckHotkey();
            CheckHotkey();

            AppDialog.SetContent(dialog, new StackPanel
            {
                Children = { infoText, AppDialog.LabelFor(hotkeyCombo, "Hotkey"), hotkeyCombo, warningText }
            });

            dialog.PrimaryButtonClick += (_, _) =>
            {
                var selected = hotkeyCombo.SelectedItem as string;
                var newHotkey = selected is null || selected == "None (disabled)"
                    ? null
                    : HotkeyKeyDisplay.ToCanonicalToken(selected);

                // Clear conflicting hotkey from other prompts.
                //
                // HKY-3: these use the SAME predicates as the warnings above, and that is a
                // correctness requirement rather than tidiness (Grok diff review r2). String
                // equality here while the warnings parse means warn and act can disagree: a
                // stored "Control + F6" warns "will override" and then clears nothing, and
                // RegisterPromptHotkeys afterwards shadows the new prompt off the hook — the
                // user is told the conflict was resolved and left with a dead hotkey.
                if (!string.IsNullOrEmpty(newHotkey))
                {
                    // Prompt-vs-prompt: both single-key, so Conflicts is the right question.
                    foreach (var other in _viewModel.Prompts.Where(p =>
                                 p.Id != prompt.Id && HotkeyBinding.Conflicts(p.Hotkey, newHotkey)))
                        other.Hotkey = null;

                    // Clear whatever ROLE this prompt takes over, from the same scan the warning
                    // used — so what the user was told and what happens cannot disagree. Recording
                    // is unreachable here: the Save button is disabled when it collides.
                    var settingsVm = App.Services.GetRequiredService<SettingsViewModel>();
                    foreach (var collision in HotkeyConflictScan.ForPrompt(
                                 PromptConflictSnapshot(), newHotkey, prompt.Id))
                    {
                        if (collision.Role is { } role and not HotkeyRole.Recording)
                            settingsVm.SetHotkey(role, "");
                    }
                }

                _viewModel.UpdateHotkey(prompt, newHotkey);
                RefreshPromptList();
            };

            await DialogLease.MainWindow.ShowAsync(dialog, "Enhancement hotkey");
        }
        catch (Exception ex) { Logger.Error(ex, "ShowHotkeyDialog failed"); }
    }

    private async void ShowConfigureDialog(CustomPrompt prompt, bool isNewTranslation = false)
    {
        try
        {
            var dialog = AppDialog.Form(isNewTranslation ? "New translation" : $"Configure \"{prompt.Title}\"", "Save", this.XamlRoot);
            // Lifecycle fence (PR C): RefreshModelOptions awaits a per-provider model
            // fetch; if the dialog is dismissed during it, the continuation must not
            // touch the combo. Set in Closed, checked after the await.
            var dialogClosed = false;
            dialog.Closed += (_, _) => dialogClosed = true;

            // ── Name ───────────────────────────────────────────────────────
            var nameLabel = new TextBlock
            {
                Text = "Name",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var nameBox = new TextBox
            {
                Text = prompt.Title,
                PlaceholderText = "Enhancement name",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            // ── Translate to (ENH-14) ───────────────────────────────────
            var translatesTo = TranslationPrompt.LanguageOf(prompt);
            var isTranslation = isNewTranslation || translatesTo != null;
            var otherTitles = _viewModel.Prompts.Where(p => p.Id != prompt.Id).Select(p => p.Title).ToList();
            var targetLabel = new TextBlock
            {
                Text = "Translate to",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6)
            };
            var targetBox = new TextBox
            {
                Text = translatesTo ?? "",
                PlaceholderText = "Language",
                MaxLength = TranslationPrompt.MaxLanguageLength,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            if (isTranslation)
            {
                // The name follows the language until the user gives it one of their own.
                var defaultName = isNewTranslation || TranslationCard.HasDefaultTitle(prompt) ? prompt.Title : null;
                targetBox.TextChanged += (_, _) =>
                {
                    var language = TranslationPrompt.CleanLanguage(targetBox.Text);
                    dialog.IsPrimaryButtonEnabled = language.Length > 0;
                    if (nameBox.Text != defaultName) return;
                    nameBox.Text = defaultName = language.Length == 0 ? ""
                        : language == translatesTo ? prompt.Title
                        : TranslationCard.TitleFor(language, otherTitles);
                };
                dialog.IsPrimaryButtonEnabled = !isNewTranslation;
            }

            // ── Enhancement Type ────────────────────────────────────────
            var typeLabel = new TextBlock
            {
                Text = "Enhancement type",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6)
            };

            var typeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AppTheme.AllowParentScroll(typeCombo);
            typeCombo.Items.Add("Text enhancement");
            typeCombo.Items.Add("Image generation");
            typeCombo.SelectedIndex = prompt.IsImageGeneration ? 1 : 0;

            var typeHint = new TextBlock
            {
                Text = "Text enhancement sends your words to an AI model and uses its reply.\nImage generation turns your words into an image.",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };

            // ── Provider Override ────────────────────────────────────────
            var providerLabel = new TextBlock
            {
                Text = "Provider",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6)
            };

            const string defaultProviderLabel = "Default (from Models and API keys)";
            var providerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AppTheme.AllowParentScroll(providerCombo);
            providerCombo.Items.Add(defaultProviderLabel);
            // Items are DISPLAY labels (LAI-1: "Local server"); every read below converts back through
            // AIProviderDisplay.TryParse, and the stored override stays the member name.
            // A saved override is always listed, offered here or not: a combo that cannot show it
            // would save as "(Default)" and move this prompt to the global provider.
            var hasSavedOverride = Enum.TryParse<AIProvider>(prompt.ProviderOverride, out var savedOverride)
                                   && !string.IsNullOrEmpty(prompt.ProviderOverride);
            AppTheme.AddProviderItems(providerCombo, hasSavedOverride
                ? EnhancementViewModel.ProvidersIncluding(savedOverride)
                : EnhancementViewModel.AvailableProviders);

            // Pre-select from saved override
            if (hasSavedOverride)
            {
                providerCombo.SelectedItem = AIProviderDisplay.Label(savedOverride);
            }
            else
            {
                providerCombo.SelectedIndex = 0;
            }
            // IMG-18: the provider the saved ModelOverride belongs to.
            var savedProviderItem = providerCombo.SelectedItem;

            // ── Model Override ───────────────────────────────────────────
            var modelLabel = new TextBlock
            {
                Text = "Model",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6)
            };

            const string defaultModelLabel = "Default (from Models and API keys)";
            var modelCombo = new ComboBox
            {
                PlaceholderText = defaultModelLabel,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AppTheme.AllowParentScroll(modelCombo);
            var modelGate = ComboDropDownGate.For(modelCombo);

            // ── Image Aspect ────────────────────────────────────────────────
            var aspectLabel = new TextBlock
            {
                Text = "Aspect ratio",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
                Visibility = prompt.IsImageGeneration ? Visibility.Visible : Visibility.Collapsed
            };

            var aspectCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AppTheme.AllowParentScroll(aspectCombo);
            AppTheme.PopulateImageAspectComboWithIndicators(aspectCombo, prompt.ImageAspect);
            aspectCombo.Visibility = aspectLabel.Visibility;

            // ── Image Size (resolution tier) ────────────────────────────────
            var sizeLabel = new TextBlock
            {
                Text = "Size",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
                Visibility = aspectLabel.Visibility
            };

            var sizeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AppTheme.AllowParentScroll(sizeCombo);
            AppTheme.PopulateImageSizeTierComboWithIndicators(sizeCombo, prompt.ImageSizeTier);
            sizeCombo.Visibility = aspectLabel.Visibility;

            var sizeHint = new TextBlock
            {
                Text = "Larger sizes cost more and take longer.",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = aspectLabel.Visibility
            };

            // ── Image Quality (detail) ──────────────────────────────────────
            // Hidden when the resolved provider is Gemini — Gemini-native models have no
            // separate detail knob (their imageSize covers it). The visibility is recomputed
            // when typeCombo or providerCombo changes.
            var qualityLabel = new TextBlock
            {
                Text = "Quality",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
                Visibility = aspectLabel.Visibility
            };
            var qualityCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AppTheme.AllowParentScroll(qualityCombo);
            // IMG-12: the standing REQUEST, tracked apart from the combo's tag (which only ever
            // holds the value clamped to the CURRENT model). See QualitySelectionTracker.
            var qualityAsk = new QualitySelectionTracker(prompt.ImageQuality);
            using (qualityAsk.BeginPopulate())
            {
                AppTheme.PopulateImageQualityComboWithIndicators(qualityCombo, prompt.ImageQuality);
            }
            qualityCombo.SelectionChanged += (_, _) =>
            {
                if (qualityAsk.IsPopulating) return;
                qualityAsk.NoteUserPick(AppTheme.SelectedIndicatorTag(qualityCombo));
            };
            qualityCombo.Visibility = aspectLabel.Visibility;

            // ── Thinking level (Gemini-direct image models) ─────────────────
            // Built like the Quality row: the ask is tracked apart from the clamped display
            // (QualitySelectionTracker is generic), and the row is shown only for a model with
            // documented levels (ImageOptions.SupportedThinkingFor).
            var thinkingLabel = new TextBlock
            {
                Text = "Thinking",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
                Visibility = Visibility.Collapsed
            };
            var thinkingCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            AppTheme.AllowParentScroll(thinkingCombo);
            var thinkingAsk = new QualitySelectionTracker(prompt.ImageThinking);
            using (thinkingAsk.BeginPopulate())
            {
                AppTheme.PopulateImageThinkingComboWithIndicators(thinkingCombo, prompt.ImageThinking);
            }
            thinkingCombo.SelectionChanged += (_, _) =>
            {
                if (thinkingAsk.IsPopulating) return;
                thinkingAsk.NoteUserPick(AppTheme.SelectedIndicatorTag(thinkingCombo));
            };

            // ── Output format (IMG-35, Gemini-direct image models) ──────────
            // Built like the Thinking row; shown only for a model that takes it (ImageOptions.SupportedFormatsFor).
            var formatLabel = new TextBlock
            {
                Text = "Format",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
                Visibility = Visibility.Collapsed
            };
            var formatCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            AppTheme.AllowParentScroll(formatCombo);
            var formatAsk = new QualitySelectionTracker(prompt.ImageFormat);
            using (formatAsk.BeginPopulate())
            {
                AppTheme.PopulateImageFormatComboWithIndicators(formatCombo, prompt.ImageFormat);
            }
            formatCombo.SelectionChanged += (_, _) =>
            {
                if (formatAsk.IsPopulating) return;
                formatAsk.NoteUserPick(AppTheme.SelectedIndicatorTag(formatCombo));
            };

            // UI-19: same guard as the options dialog — the closed box is re-asserted after every
            // dropdown close, and what it held before is logged.
            ComboSelectionBoxGuard.Attach(aspectCombo, "aspect");
            ComboSelectionBoxGuard.Attach(sizeCombo, "size");
            ComboSelectionBoxGuard.Attach(qualityCombo, "quality", () => qualityAsk.BeginPopulate());
            ComboSelectionBoxGuard.Attach(thinkingCombo, "thinking", () => thinkingAsk.BeginPopulate());
            ComboSelectionBoxGuard.Attach(formatCombo, "format", () => formatAsk.BeginPopulate());

            var qualityHint = new TextBlock
            {
                Text = "Auto uses the model's default. Higher quality costs more and takes longer.",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = aspectLabel.Visibility
            };

            // Resolve the effective image provider from the combo (Default → main selection).
            AIProvider EffectiveProvider()
            {
                var sel = providerCombo.SelectedItem as string;
                if (sel == defaultProviderLabel) return _viewModel.SelectedImageProvider;
                return AIProviderDisplay.TryParse(sel, out var p) ? p : _viewModel.SelectedImageProvider;
            }

            // Resolve the effective image model from the combo (Default → null, treated as
            // "unknown" — capability defaults will apply per the provider's typical model).
            string? EffectiveModel()
            {
                var raw = modelCombo.SelectedItem as string;
                if (string.IsNullOrEmpty(raw) || raw == defaultModelLabel) return null;
                return raw;
            }

            // UI-19: RefreshModelOptions re-gates after its fetch, which can land while one of
            // these rows has its dropdown open; the replay waits for that close (ComboDropDownGate).
            ComboDropDownGate.Watch(aspectCombo, sizeCombo, qualityCombo, thinkingCombo, formatCombo);

            // Re-filter the aspect / size / quality dropdowns based on the resolved provider+model.
            // Also toggles visibility of the Size + Quality sub-sections when the model doesn't
            // accept those parameters at all (e.g. gpt-image-1.x has no tier; Gemini has no quality).
            void RefreshImageOptionGating()
            {
                if (typeCombo.SelectedIndex != 1) return; // only meaningful on the image branch
                if (ComboDropDownGate.TryDefer(() => { if (!dialogClosed) RefreshImageOptionGating(); },
                        aspectCombo, sizeCombo, qualityCombo, thinkingCombo, formatCombo)) return;
                var provider = EffectiveProvider();
                // IMG-5: "(Default)" must gate against the model the RUNTIME would pick, not the
                // provider's hardcoded default. Resolved with a NULL prompt deliberately — that is
                // the "no override" view (persisted-for-provider, else provider default). Passing
                // the real prompt would honour prompt.ModelOverride, which is STALE mid-edit: the
                // user's in-progress pick lives in the combo and hasn't been saved yet.
                // IMG-18: until the model rows are bound, the saved override is the pick the dialog
                // is about to show — see ResolveEditorGatingModel.
                var model = ImageOptionGating.ResolveEditorGatingModel(
                    EffectiveModel(),
                    modelRowsBound: modelCombo.ItemsSource != null,
                    savedContextUnchanged: prompt.IsImageGeneration
                        && Equals(providerCombo.SelectedItem, savedProviderItem),
                    prompt.ModelOverride,
                    _enhancement.ResolveEffectiveImageModel(null, provider));
                var gating = ImageOptionGating.Decide(
                    provider, model, _enhancement.ImageCapabilitiesFor(provider, model));
                var tiers = gating.Tiers;

                // Hide AND skip repopulation when the model publishes no aspect_ratio — populating
                // a row we then hide would fall the combo back to Auto and erase the saved aspect
                // on the next Save (PopulateIndicatorCombo atomically replaces the rows, preserving
                // a supported tag; a hidden row's tag is never among them). Mirrors the tier path
                // below.
                var aspectVis = gating.ShowAspect ? Visibility.Visible : Visibility.Collapsed;
                aspectLabel.Visibility = aspectVis;
                aspectCombo.Visibility = aspectVis;
                if (gating.ShowAspect)
                {
                    // IMG-17 (closed by UI-19): an explicit Auto is carried as Auto — the
                    // Try-reader tells it from "not populated yet"; see the options dialog.
                    AppTheme.PopulateImageAspectComboWithIndicators(
                        aspectCombo,
                        IndicatorComboRows.TagToCarry(
                            AppTheme.TryGetSelectedIndicatorTag(aspectCombo, out var aspectTag),
                            aspectTag,
                            prompt.ImageAspect),
                        gating.Aspects);
                }

                var tierVis = tiers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                sizeLabel.Visibility = tierVis;
                sizeCombo.Visibility = tierVis;
                sizeHint.Visibility = tierVis;
                if (tiers.Count > 0)
                {
                    AppTheme.PopulateImageSizeTierComboWithIndicators(
                        sizeCombo,
                        IndicatorComboRows.TagToCarry(
                            AppTheme.TryGetSelectedIndicatorTag(sizeCombo, out var sizeTag),
                            sizeTag,
                            prompt.ImageSizeTier),
                        tiers);
                }

                // IMG-12: per-model quality tiers, so this row repopulates like the two above it
                // (and skips when hidden, so Save cannot erase a tag the model does not expose).
                // The selection is CLAMPED, matching what NormalizeForModel would put on the wire.
                var qVis = gating.ShowQuality ? Visibility.Visible : Visibility.Collapsed;
                qualityLabel.Visibility = qVis;
                qualityCombo.Visibility = qVis;
                qualityHint.Visibility = qVis;
                if (gating.ShowQuality)
                {
                    // Display = the ask, clamped to THIS model; the ask is untouched here.
                    using (qualityAsk.BeginPopulate())
                    {
                        AppTheme.PopulateImageQualityComboWithIndicators(
                            qualityCombo,
                            ImageOptions.ClampQuality(qualityAsk.Requested, gating.Qualities),
                            gating.Qualities);
                    }
                }

                // Thinking: the same hide-AND-skip-repopulate rule; display = the ask clamped down.
                var tVis = gating.ShowThinking ? Visibility.Visible : Visibility.Collapsed;
                thinkingLabel.Visibility = tVis;
                thinkingCombo.Visibility = tVis;
                if (gating.ShowThinking)
                {
                    using (thinkingAsk.BeginPopulate())
                    {
                        AppTheme.PopulateImageThinkingComboWithIndicators(
                            thinkingCombo,
                            ImageOptions.ClampThinking(thinkingAsk.Requested, gating.ThinkingLevels),
                            gating.ThinkingLevels);
                    }
                }

                // IMG-35 Format: the same hide-AND-skip-repopulate rule.
                var fVis = gating.ShowFormat ? Visibility.Visible : Visibility.Collapsed;
                formatLabel.Visibility = fVis;
                formatCombo.Visibility = fVis;
                if (gating.ShowFormat)
                {
                    using (formatAsk.BeginPopulate())
                    {
                        AppTheme.PopulateImageFormatComboWithIndicators(
                            formatCombo,
                            ImageOptions.ClampFormat(formatAsk.Requested, gating.FormatTags),
                            gating.FormatTags);
                    }
                }
            }
            RefreshImageOptionGating();
            // UI-18: and again once the dialog is on screen. The populate above runs before
            // ShowAsync, and an ItemsSource swap while the combo is detached leaves the closed box
            // blank though the selection itself is correct — see PopulateIndicatorCombo. Safe here
            // because Opened precedes any user interaction, so each row re-derives the same tag it
            // derived pre-show; on a text prompt the gating's own early return makes this a no-op.
            // UI-19: the box can also go blank after a USER pick — ComboSelectionBoxGuard, above.
            // UI-21: still the cure it was — on an unchanged row set PopulateIndicatorCombo
            // re-asserts the selection instead of swapping, so the box is still re-derived live;
            // only the repeated container-invalidating swaps are gone.
            dialog.Opened += (_, _) => RefreshImageOptionGating();

            // ── Ask for Image Options toggle ────────────────────────────────
            var askSizeToggle = new ToggleSwitch
            {
                IsOn = prompt.AskImageSize,
                OnContent = "Yes",
                OffContent = "No",
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = prompt.IsImageGeneration ? Visibility.Visible : Visibility.Collapsed
            };
            var askSizeLabel = new TextBlock
            {
                Text = "Ask for image options each time",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 0),
                Visibility = askSizeToggle.Visibility
            };

            // Show/hide image-specific controls when type changes
            typeCombo.SelectionChanged += (_, _) =>
            {
                var vis = typeCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                aspectLabel.Visibility = vis;
                aspectCombo.Visibility = vis;
                sizeLabel.Visibility = vis;
                sizeCombo.Visibility = vis;
                sizeHint.Visibility = vis;
                qualityLabel.Visibility = vis;
                qualityCombo.Visibility = vis;
                qualityHint.Visibility = vis;
                // The thinking row stays hidden until the gating says the model has levels.
                if (typeCombo.SelectedIndex != 1)
                {
                    thinkingLabel.Visibility = Visibility.Collapsed;
                    thinkingCombo.Visibility = Visibility.Collapsed;
                    formatLabel.Visibility = Visibility.Collapsed;
                    formatCombo.Visibility = Visibility.Collapsed;
                }
                askSizeLabel.Visibility = vis;
                askSizeToggle.Visibility = vis;
                if (typeCombo.SelectedIndex == 1) RefreshImageOptionGating();
            };
            // Provider / model changes affect which aspects / tiers are valid + whether Quality
            // applies — re-filter on every change.
            providerCombo.SelectionChanged += (_, _) => RefreshImageOptionGating();
            modelCombo.SelectionChanged    += (_, _) => RefreshImageOptionGating();

            // ── Model list refresh logic ─────────────────────────────────
            // The dialog tracks its LIVE model choice (pendingModelOverride) and routes
            // every refresh through PromptModelOverridePolicy. Restoring from the
            // persisted prompt.ModelOverride here clobbered an in-dialog revert to
            // "(Default)" on the next provider/type change, and carried a model from
            // provider X into provider Y as free text (2026-07-08: claude-fable-5
            // persisted under provider=(default), then sent to OpenAI, then 404).
            int refreshGeneration = 0;
            string? pendingModelOverride = prompt.ModelOverride;
            bool suppressModelTracking = false;

            PromptModelOverridePolicy.OverrideContext CurrentContext() => new(
                providerCombo.SelectedIndex != 0
                    && AIProviderDisplay.TryParse(providerCombo.SelectedItem as string, out var p)
                    ? p : null,
                typeCombo.SelectedIndex == 1);

            var lastContext = CurrentContext();

            // The provider whose list the combo shows: the override, else the main text provider.
            // built-in model rows are names; this maps them back to the stored id.
            AIProvider? ListProvider(PromptModelOverridePolicy.OverrideContext ctx)
                => ctx.ProviderOverride ?? (ctx.IsImage ? null : _viewModel.SelectedProvider);

            string? NormalizeModel(string? raw)
                => string.IsNullOrWhiteSpace(raw) || raw == defaultModelLabel
                    ? null
                    : EngineModelLabel.Id(ListProvider(lastContext), raw.Trim());

            // User-driven changes update the pending choice; programmatic mutations
            // during a refresh are excluded via suppressModelTracking (the ItemsSource
            // swap and the SelectedIndex / SelectedItem assignments raise SelectionChanged too).
            modelCombo.SelectionChanged += (_, _) =>
            {
                if (suppressModelTracking) return;
                pendingModelOverride = NormalizeModel(modelCombo.SelectedItem as string);
            };

            async void RefreshModelOptions()
            {
                int gen = ++refreshGeneration;
                var nextContext = CurrentContext();

                List<string> models;
                if (nextContext.ProviderOverride is not { } provider)
                {
                    // Use the already-loaded main model list
                    models = (nextContext.IsImage ? _viewModel.AvailableImageModels : _viewModel.AvailableModels).ToList();
                }
                else
                {
                    // Fetch models for the overridden provider, greyed out meanwhile so the previous
                    // provider's rows cannot be picked (the image options dialog does the same).
                    modelCombo.PlaceholderText = "Loading models\u2026";
                    modelCombo.IsEnabled = false;
                    models = await _viewModel.FetchModelsForProviderAsync(provider, nextContext.IsImage);
                    if (gen != refreshGeneration || dialogClosed) return; // stale switch, or dialog dismissed mid-fetch
                    modelCombo.PlaceholderText = defaultModelLabel;
                }

                // Never new rows under an open or closing drop-down (ComboDropDownGate): the whole
                // refresh runs again once it has closed.
                if (modelGate.TryDefer(() => { if (!dialogClosed) RefreshModelOptions(); })) return;

                // Decide the selection under the new context BEFORE mutating the combo;
                // a stale override (different provider or text/image domain, absent from
                // the new list) resets to "(Default)".
                pendingModelOverride = PromptModelOverridePolicy.NextSelection(
                    lastContext, nextContext, pendingModelOverride, models);
                lastContext = nextContext;

                suppressModelTracking = true;
                try
                {
                    // Single ItemsSource swap, never Items.Clear()+Add loop: churning a
                    // live combo's item collection corrupts native combo/popup
                    // state (the PR #163 0x80070490 class). Build the list (sentinel
                    // first) then assign once.
                    var items = new List<string>(models.Count + 2) { defaultModelLabel };
                    items.AddRange(EngineModelLabel.Labels(ListProvider(lastContext), models));

                    var pendingLabel = pendingModelOverride is null
                        ? null
                        : EngineModelLabel.Label(ListProvider(lastContext), pendingModelOverride);
                    // Pick-only: a saved override the list does not hold stays visible as a row.
                    if (!string.IsNullOrEmpty(pendingLabel) && !items.Contains(pendingLabel))
                        items.Insert(1, pendingLabel);
                    modelCombo.ItemsSource = items;

                    if (string.IsNullOrEmpty(pendingLabel))
                        modelCombo.SelectedIndex = 0; // defaultModelLabel
                    else
                        modelCombo.SelectedItem = pendingLabel;
                }
                finally
                {
                    suppressModelTracking = false;
                }
                modelCombo.IsEnabled = true;

                // IMG-5: this fetch is what fills the capability cache, so re-gate against it.
                // SelectionChanged is NOT sufficient (the same reason EnhancementOptionsDialog re-gates
                // explicitly after its fetch): a programmatic `Text` assignment above raises no
                // SelectionChanged at all, and a reselection landing on the same string across the
                // ItemsSource swap raises none either. Without this the editor keeps offering the
                // static catch-all — krea with 3 tiers and 10 aspects — while a fresh snapshot
                // saying {1K} sits in the cache, until the user happens to touch a combo.
                RefreshImageOptionGating();
            }

            RefreshModelOptions();
            typeCombo.SelectionChanged += (_, _) => RefreshModelOptions();
            providerCombo.SelectionChanged += (_, _) => RefreshModelOptions();

            // ── Speech recognition language (PRM-5) ────────────────────────
            // UAT 14.7: translating reliably meant setting the GLOBAL transcription language to the
            // SOURCE language; the owner expected it on the enhancement doing the translating. NOT
            // hidden for trigger-word prompts (Codex plan review): the same prompt can also be
            // reached by hotkey or an App-Mode link, where the override DOES apply — the hint below
            // states the one case where it cannot.
            var languageLabel = new TextBlock
            {
                Text = "Speech recognition language",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
            };
            var languageCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AppTheme.AllowParentScroll(languageCombo);
            LanguagePickerRows.Fill(languageCombo,
                LanguagePickerRows.ForOverride(prompt.LanguageOverride, _enhancement.MyLanguages), prompt.LanguageOverride);
            var languageHint = new TextBlock
            {
                // PRM-7 (owner UAT 2026-08-17, §28.1): §28.1 passed but the owner asked for this to
                // be simplified. Cut to one sentence plus one qualifier. The mid-recording caveat is
                // KEPT deliberately — §28's known-limit note says the limitation is stated, not
                // hidden — but it no longer re-explains what the label already says.
                // "before recording STARTS", not "before you start speaking" (Codex diff r1
                // blocker): the cutoff is the claim instant. `MainViewModel` snapshots
                // `_pendingPromptOverride` there (PRM-5, "AT THE CLAIM INSTANT"), so a user who
                // starts recording, pauses, and only then picks a prompt is already past it — the
                // looser wording promised them an override that does not apply. That inaccuracy
                // predates this change; shortening the hint is when it got noticed.
                Text = "Applies when this enhancement is chosen before recording starts. Chosen "
                     + "mid-recording — by trigger word or enhancement hotkey — recording keeps the "
                     + "language it started with.",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };

#if DEBUG
            // ── Reasoning (ENH-8 phase A — DEBUG-only preview) ────────────
            // Text-enhancement only; the stored value is mapped to provider wire
            // parameters via ReasoningEffortPolicy and honored only in Debug builds.
            var reasoningLabel = new TextBlock
            {
                Text = "Reasoning (debug preview)",
                FontSize = 13,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                Margin = new Thickness(0, 12, 0, 6),
                Visibility = prompt.IsImageGeneration ? Visibility.Collapsed : Visibility.Visible
            };
            var reasoningCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = reasoningLabel.Visibility };
            AppTheme.AllowParentScroll(reasoningCombo);
            // ENH-23: for the models ReasoningEffortPolicy lists, "Default" is VoiceWink's dictation
            // default (the lowest reasoning effort the model accepts); a model with no row keeps the
            // provider's own choice, as every model did before ENH-23.
            reasoningCombo.Items.Add("Default (VoiceWink's setting for this model)");
            reasoningCombo.Items.Add("Minimal — fastest");
            reasoningCombo.Items.Add("Thorough — thinks longer");
            reasoningCombo.SelectedIndex = Helpers.ReasoningEffortPolicy.Parse(prompt.ReasoningOverride) switch
            {
                Helpers.ReasoningChoice.Minimal => 1,
                Helpers.ReasoningChoice.Thorough => 2,
                _ => 0
            };
            var reasoningHint = new TextBlock
            {
                Text = "On OpenAI and Gemini, Minimal equals Default (VoiceWink's row for the model, or nothing where it has none) and Thorough sends high; on Anthropic, Minimal is low and Thorough high — all three only for the families that take the parameter (GPT-5 except its chat variants, Gemini 2.5 and later, the Claude families that document effort; any other id sends nothing under every choice); on OpenRouter, Minimal sends low for the families it knows (never for a Pro model) and Thorough high. On Groq and Cerebras, Minimal is VoiceWink's default and Thorough hands the choice back to the provider. Mistral ignores it.",
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = reasoningLabel.Visibility
            };
            typeCombo.SelectionChanged += (_, _) =>
            {
                var vis = typeCombo.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
                reasoningLabel.Visibility = vis;
                reasoningCombo.Visibility = vis;
                reasoningHint.Visibility = vis;
            };
#endif

            // UI-39: each field takes its label as its spoken name.
            foreach (var (field, label) in new (FrameworkElement, TextBlock)[]
                     {
                         (nameBox, nameLabel), (typeCombo, typeLabel), (aspectCombo, aspectLabel), (sizeCombo, sizeLabel),
                         (qualityCombo, qualityLabel), (thinkingCombo, thinkingLabel), (formatCombo, formatLabel), (providerCombo, providerLabel),
                         (modelCombo, modelLabel), (languageCombo, languageLabel), (askSizeToggle, askSizeLabel),
                     })
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(field, label);

            var contentPanel = new StackPanel
            {
                Children =
                {
                    nameLabel, nameBox,
                    typeLabel, typeCombo, typeHint,
                    aspectLabel, aspectCombo,
                    sizeLabel, sizeCombo, sizeHint,
                    qualityLabel, qualityCombo, qualityHint,
                    thinkingLabel, thinkingCombo,
                    formatLabel, formatCombo,
                    askSizeLabel, askSizeToggle,
                    providerLabel, providerCombo,
                    modelLabel, modelCombo,
                    languageLabel, languageCombo, languageHint
                }
            };
            if (isTranslation || !_viewModel.ImageGenerationOn) // IMG-43: with images off there is one type left
            {
                foreach (var typeRow in new UIElement[] { typeLabel, typeCombo, typeHint })
                    contentPanel.Children.Remove(typeRow);
            }
            if (isTranslation)
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(targetBox, targetLabel);
                // Both languages stand together, right under the name.
                var row = contentPanel.Children.IndexOf(nameBox);
                foreach (var element in new UIElement[] { targetLabel, targetBox, languageLabel, languageCombo, languageHint })
                {
                    contentPanel.Children.Remove(element);
                    contentPanel.Children.Insert(++row, element);
                }
            }
#if DEBUG
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(reasoningCombo, reasoningLabel);
            contentPanel.Children.Add(reasoningLabel);
            contentPanel.Children.Add(reasoningCombo);
            contentPanel.Children.Add(reasoningHint);
#endif
            // PRM-5: the language row makes the RELEASE dialog as tall as Debug already was, so both
            // now wrap in the height-flexible scroller — a bare StackPanel in a ContentDialog clips
            // instead of scrolling (repo rule; Codex plan review asked for this explicitly).
            var offer = OfferCopyOf(prompt);
            bool Renamed() => nameBox.Text?.Trim() is { Length: > 0 } name && name != prompt.Title;
            // An update never touches the other fields here, so changing those alone needs no copy.
            bool ContentChanged() => Renamed()
                || (typeCombo.SelectedIndex == 1) != prompt.IsImageGeneration
                || (typeCombo.SelectedIndex == 1 && askSizeToggle.IsOn) != prompt.AskImageSize;
            if (offer != null)
            {
                void ShowOffer() => offer.Show(ContentChanged());
                nameBox.TextChanged += (_, _) => ShowOffer();
                typeCombo.SelectionChanged += (_, _) => ShowOffer();
                askSizeToggle.Toggled += (_, _) => ShowOffer();
                ShowOffer();
            }
            AppDialog.SetContent(dialog, contentPanel, offer?.Panel);

            dialog.PrimaryButtonClick += (_, _) =>
            {
                var renamed = Renamed();
                var target = SaveTarget(prompt, offer, ContentChanged());
                if (renamed)
                    target.Title = nameBox.Text.Trim();
                if (isTranslation)
                {
                    var language = TranslationPrompt.CleanLanguage(targetBox.Text);
                    // A cleared name box gets the default name for the new language.
                    if (!renamed && language != translatesTo && (isNewTranslation || TranslationCard.HasDefaultTitle(target)))
                        target.Title = TranslationCard.TitleFor(language, otherTitles);
                    TranslationCard.SetLanguage(target, language, _viewModel.Prompts);
                    if (isNewTranslation)
                        _viewModel.CommitNewPrompt(target, target.Title, target.PromptText);
                }
                var isImage = typeCombo.SelectedIndex == 1;
                // Stored as the MEMBER name (what ParseProviderOverride reads), never the label.
                var providerOverride = providerCombo.SelectedIndex != 0
                                       && AIProviderDisplay.TryParse(providerCombo.SelectedItem as string, out var chosenProvider)
                    ? chosenProvider.ToString()
                    : null;
                var modelRaw = modelCombo.SelectedItem as string;
                // IMG-18: never read the combo while its rows are loading or belong to the
                // previous provider — see PromptModelOverridePolicy.ValueToSave.
                var modelOverride = PromptModelOverridePolicy.ValueToSave(
                    lastContext, CurrentContext(), rowsBound: modelCombo.ItemsSource != null,
                    pendingModelOverride, NormalizeModel(modelRaw));
                // We persist the dropdown's current selection regardless of visibility — if the
                // user has set up a "2K" preference on gpt-image-2 and now flips the provider to
                // gemini-2.5-flash-image (no tier), hiding the dropdown shouldn't *erase* the
                // preference. The runtime ignores it on models that don't support it; the value
                // re-appears in the UI when the user returns to a tier-capable model.
                var imageAspect = AppTheme.SelectedIndicatorTag(aspectCombo);
                var imageSizeTier = AppTheme.SelectedIndicatorTag(sizeCombo);
                // IMG-12: quality persists its standing REQUEST, not the combo's tag. Same intent as
                // the comment above — "hiding the dropdown shouldn't erase the preference" — but the
                // quality row now needs it stated in code, because its rows are per-model: a
                // Maximum clamped to Enhanced on a narrow model and then hidden by a third model
                // would otherwise be SAVED as Enhanced and downgraded for good (Codex diff r1).
                var imageQuality = qualityAsk.Requested;
                var imageThinking = thinkingAsk.Requested; // the ask, for the same reason as quality
                var imageFormat = formatAsk.Requested;
                var askImageSize = isImage && askSizeToggle.IsOn;
#if DEBUG
                // ENH-8: persisted via the same UpdatePromptConfig save (mutate-then-save,
                // the prompt.Title pattern). Selection persists regardless of type — the
                // runtime only applies it to text enhancement (image-options precedent:
                // hidden values are preserved, not erased).
                target.ReasoningOverride = reasoningCombo.SelectedIndex switch
                {
                    1 => Helpers.ReasoningEffortPolicy.MinimalValue,
                    2 => Helpers.ReasoningEffortPolicy.ThoroughValue,
                    _ => null
                };
#endif
                // PRM-5: same mutate-then-save pattern as ReasoningOverride/Title. "" (Use default)
                // normalizes to null so the property stays absent from the JSON.
                var languageTag = (languageCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                target.LanguageOverride = string.IsNullOrWhiteSpace(languageTag) ? null : languageTag;
                _viewModel.UpdatePromptConfig(target, isImage, providerOverride, modelOverride,
                    imageAspect, imageSizeTier, askImageSize, imageQuality, imageThinking, imageFormat);
                RefreshPromptList();
            };

            await DialogLease.MainWindow.ShowAsync(dialog, "Configure enhancement");
        }
        catch (Exception ex) { Logger.Error(ex, "ShowConfigureDialog failed"); }
    }

    /// <summary>UI-69: a box with its button and status, wrapping where the window is too narrow for one line.</summary>
    private static FlowPanel FieldRow(params UIElement[] fields)
    {
        var row = new FlowPanel { HorizontalSpacing = 10, VerticalSpacing = 8, StretchItems = true };
        foreach (var field in fields) row.Children.Add(field);
        return row;
    }

    private Grid CreateApiKeyStatusIndicator(
        Func<ApiKeyStatus> getStatus, string propertyName,
        Func<bool> getHasKey, string hasKeyPropertyName)
    {
        var icon = new FontIcon
        {
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };

        var text = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        var panel = AppTheme.CreateStatusLine(icon, text);

        void Apply()
        {
            var status = getStatus();
            switch (status)
            {
                case ApiKeyStatus.Valid:
                    icon.Glyph = "\uE73E"; // Checkmark
                    icon.Foreground = AppTheme.Brush(AppTheme.AccentGreenText);
                    text.Text = "Key valid";
                    text.Foreground = AppTheme.Brush(AppTheme.AccentGreenText);
                    panel.Visibility = Visibility.Visible;
                    break;
                case ApiKeyStatus.Invalid:
                    icon.Glyph = "\uE783"; // Error
                    icon.Foreground = AppTheme.Brush(AppTheme.FailureText);
                    text.Text = "Invalid API key";
                    text.Foreground = AppTheme.Brush(AppTheme.FailureText);
                    panel.Visibility = Visibility.Visible;
                    break;
                default: // ApiKeyStatus.Unknown
                    // ENH-1: Unknown now also covers "key saved but the validation fetch
                    // failed for a non-auth reason" (geo-block, outage). Showing "No key
                    // set" beside a masked key would contradict the row \u2014 distinguish by
                    // key presence.
                    icon.Glyph = "\uE946"; // Info (Segoe MDL2 Assets)
                    icon.Foreground = AppTheme.Brush(AppTheme.SubtleText);
                    text.Text = getHasKey() ? "Key saved \u2014 not verified" : "No key set";
                    text.Foreground = AppTheme.Brush(AppTheme.SubtleText);
                    panel.Visibility = Visibility.Visible;
                    break;
            }
        }

        Apply();
        PropertyChangedEventHandler statusChangedHandler = (_, e) =>
        {
            if (e.PropertyName == propertyName || e.PropertyName == hasKeyPropertyName)
                DispatcherQueue.TryEnqueue(Apply);
        };
        RegisterViewModelSubscription(statusChangedHandler);

        return panel;
    }

}
