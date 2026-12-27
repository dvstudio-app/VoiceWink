using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using Providers = VoiceWink.Services.AIEnhancement.Providers;
using VoiceWink.Services.System;

namespace VoiceWink.ViewModels;

public enum ApiKeyStatus { Unknown, Valid, Invalid }

/// <summary>
/// ViewModel for AI enhancement settings.
/// </summary>
public partial class EnhancementViewModel : ObservableObject
{
    private static ILogger Logger => Log.ForContext<EnhancementViewModel>();

    private readonly AIEnhancementService _enhancement;
    private readonly ApiKeyManager _apiKeys;
    private readonly Services.System.SettingsService _settings;
    private readonly Services.AIEnhancement.LocalEngine.BuiltInModelAdoption? _adoption;
    private readonly Services.AppMode.AppModeManager? _appModes;

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private AIProvider _selectedProvider;
    [ObservableProperty] private AIProvider _selectedImageProvider;
    [ObservableProperty] private string _selectedModel = "";
    [ObservableProperty] private string _selectedImageModel = "";
    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private string _imageApiKey = "";
    [ObservableProperty] private ObservableCollection<CustomPrompt> _prompts = new();
    // BulkObservableCollection: these two feed live editable ComboBoxes on EnhancementPage —
    // repopulates must go through ReplaceAll (one Reset), never Clear + Add loops.
    [ObservableProperty] private BulkObservableCollection<string> _availableModels = new();
    [ObservableProperty] private BulkObservableCollection<string> _availableImageModels = new();
    [ObservableProperty] private bool _isLoadingModels;
    [ObservableProperty] private bool _isLoadingImageModels;
    // Two independent escape hatches since the provider card was split into Text and Image
    // (owner 2026-07-31): each card's checkbox governs only its own list, so revealing every
    // text model no longer floods the image dropdown (and vice versa). Session-only, like the
    // single flag they replace — deliberately not persisted.
    [ObservableProperty] private bool _showAllModels;
    [ObservableProperty] private bool _showAllImageModels;
    [ObservableProperty] private ApiKeyStatus _apiKeyStatus = ApiKeyStatus.Unknown;
    [ObservableProperty] private ApiKeyStatus _imageApiKeyStatus = ApiKeyStatus.Unknown;
    // ENH-1: why the last text/image model fetch produced no models (null = no error).
    // UI-destined text (ProviderApiException.UserMessage) — display only, never log.
    [ObservableProperty] private string? _modelFetchError;
    [ObservableProperty] private string? _imageModelFetchError;

    // Observable so the page's key-status indicator reflects ACTUAL stored-key state,
    // not the password box's contents (Codex PR-2 R2 — a DPAPI-failed save left text in
    // the box, which the indicator read as "Key saved — not verified").
    [ObservableProperty]
    private bool _hasExistingKey;
    [ObservableProperty]
    private bool _hasExistingImageKey;
    private bool _suppressModelSync; // prevent feedback loop during provider switch
    private CancellationTokenSource? _fetchCts; // cancel stale text model fetches
    private CancellationTokenSource? _fetchImageCts; // cancel stale image model fetches
    private const string MaskedKeyPlaceholder = "\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022";

    /// <summary>Every provider a combo offers, in the order it shows them — the built-in models
    /// ("On this PC") first where <see cref="Services.AIEnhancement.LocalEngine.OnThisPcAvailability"/>
    /// offers it, then Local server, then the cloud providers in enum order
    /// (<see cref="Helpers.ProviderListLayout"/> groups them).</summary>
    public static AIProvider[] AvailableProviders => Helpers.ProviderListLayout.Ordered(Enum.GetValues<AIProvider>()
        .Where(p => p != AIProvider.OnThisPc || Services.AIEnhancement.LocalEngine.OnThisPcAvailability.IsOffered))
        .ToArray();

    /// <summary>
    /// <see cref="AvailableProviders"/> plus <paramref name="stored"/> when it is not offered here
    /// (settings from a build that offers it, read by one that does not). A provider combo must be able to SHOW the stored
    /// value: a combo that cannot select it reads as "nothing chosen", and the two dialogs then saved
    /// or pre-selected a different provider — moving a prompt's text from "On this PC" to a cloud one.
    /// </summary>
    public static AIProvider[] ProvidersIncluding(AIProvider stored)
    {
        var offered = AvailableProviders;
        return Array.IndexOf(offered, stored) >= 0 ? offered : [.. offered, stored];
    }

    /// <summary>LAI-3: the local AI model store the page's "Local AI models" card renders; null in
    /// tests that construct the view model without it.</summary>
    internal Services.AIEnhancement.LocalEngine.LocalModelStore? LocalModels { get; }

    /// <summary>LAI-4: the engine host the models card hands a finished download or a delete to.</summary>
    internal Services.AIEnhancement.LocalEngine.OnThisPcEngine? OnThisPc { get; }

    /// <summary>LAI-22: the switch from a retired built-in model to this PC's pick; null without a store.</summary>
    internal Services.AIEnhancement.LocalEngine.RetiredModelSwitch? RetiredSwitch { get; }

    /// <summary>A fresh "speed ratings were updated" tracker for one page instance (2026-10-03).</summary>
    internal SpeedRatingsNotice.Tracker CreateSpeedNotice() => new(
        () => _settings.GetString(AppDefaults.SpeedRatingsShownEngine, ""),
        value => _settings.SetString(AppDefaults.SpeedRatingsShownEngine, value));

    /// <summary>The one GPU acceleration preference (2026-10-04: the built-in models card shows the
    /// Models page's switch), read through so nothing holds a stale copy.</summary>
    public bool GpuAccelerationEnabled
    {
        get => GpuAccelerationPreference.Read(_settings);
        set => GpuAccelerationPreference.Write(_settings, value);
    }

    /// <summary>IMG-43: shows image generation; a change also binds or frees the image enhancements' own hotkeys, which the caller re-registers.</summary>
    internal bool ImageGenerationOn
    {
        get => ImageGenerationFeature.IsOn(_settings);
        set
        {
            ImageGenerationFeature.Set(_settings, value);
            _enhancement.SyncOnThisPcResidency(); // it can change which prompt is active
        }
    }

    /// <summary>IMG-43: the prompts to show; <see cref="Prompts"/> stays complete because it is what gets saved.</summary>
    internal IReadOnlyList<CustomPrompt> UsablePrompts => ImageGenerationFeature.Usable(Prompts, _settings);

    /// <summary>LAI-24: the built-in models think before they reply; a change restarts the loaded model.</summary>
    public bool BuiltInThinkingEnabled
    {
        get => _settings.GetBool(AppDefaults.BuiltInThinkingEnabled, false);
        set
        {
            if (value == BuiltInThinkingEnabled)
                return;
            _settings.SetBool(AppDefaults.BuiltInThinkingEnabled, value);
            Logger.Information("Built-in models thinking set: {Thinking}", value ? "on" : "off");
            _enhancement.SyncOnThisPcResidency();
        }
    }

    /// <summary>TRN-59: the restart a GPU acceleration flip offers; null in tests.</summary>
    public Services.System.AppRestartService? AppRestart { get; }

    /// <summary>The provider dictations are cleaned by now, the active prompt's override included;
    /// raised after every prompt save, so the page's "Active" marker follows a Configure change
    /// (Codex diff r1).</summary>
    public AIProvider ActiveTextProvider => _enhancement.ActiveTextProvider();

    /// <summary>Makes a built-in model the text enhancement model: the provider moves to the built-in
    /// models and the model to <paramref name="id"/> (a row's Select, on the page and in setup).</summary>
    internal void UseBuiltInModel(string id)
    {
        SelectedProvider = AIProvider.OnThisPc;
        SelectedModel = id;
    }

    public EnhancementViewModel(AIEnhancementService enhancement, ApiKeyManager apiKeys, Services.System.SettingsService settings,
        Services.AIEnhancement.LocalEngine.LocalModelStore? localModels = null,
        Services.AIEnhancement.LocalEngine.OnThisPcEngine? onThisPc = null,
        Services.System.AppRestartService? appRestart = null,
        Services.AIEnhancement.LocalEngine.BuiltInModelAdoption? adoption = null,
        Services.AppMode.AppModeManager? appModes = null)
    {
        _appModes = appModes;
        LocalModels = localModels;
        OnThisPc = onThisPc;
        AppRestart = appRestart;
        _adoption = adoption;
        _enhancement = enhancement;
        _apiKeys = apiKeys;
        _settings = settings;
        // LAI-22: owned here because the view model outlives the page, whose rows rebuild.
        RetiredSwitch = localModels is null ? null : new Services.AIEnhancement.LocalEngine.RetiredModelSwitch(
            localModels.StartDownload, localModels.IsInstalled,
            // The shown provider too: a cloud provider picked without a key yet is not stored.
            id => IsOnThisPcSelected && enhancement.SelectedProvider == AIProvider.OnThisPc
                  && string.Equals(enhancement.SelectedModel, id, StringComparison.Ordinal),
            // The model lists too, as the Express adoption does: the page may be closed by now.
            id => { UseBuiltInModel(id); RefreshOnThisPcModels(); },
            onThisPc is null ? null : onThisPc.StartFirstUseCheck,
            // LAI-37: the processor timing too, so nothing it loads afterwards replaces the model in use.
            onThisPc is null ? null : onThisPc.WhenFirstUseWorkSettledAsync,
            onThisPc is null ? null : onThisPc.IsWarmupPending,
            onThisPc is null ? null : onThisPc.MeasuredSpeedMs,
            enhancement.SyncOnThisPcResidency);

        _isEnabled = enhancement.IsEnabled;
        _selectedProvider = enhancement.SelectedProvider;
        _selectedImageProvider = enhancement.SelectedImageProvider;
        _selectedModel = enhancement.SelectedModel;
        _selectedImageModel = enhancement.SelectedImageModel;

        ReloadPrompts();
        enhancement.PromptsReplaced += (_, _) =>
        {
            ReloadPrompts(); // ENH-39: an import replaced the list; a stale copy would save over it
            MirrorEnabledFromService(); // SET-3: an import may also have switched AI enhancement on or off.
        };
        LoadApiKey();
        LoadImageApiKey();
        LoadLocalServerSettings();
    }

    /// <summary>
    /// Re-read the enable switch from the service after something OTHER than this ViewModel wrote
    /// it — the onboarding wizard's AI Enhancement step writes <c>AiEnhancementEnabled</c> straight
    /// to settings (2026-09-13). This is a singleton, and <c>_isEnabled</c> was captured once in the
    /// constructor: after "Relaunch setup wizard" the Enhancement page rebuilt its toggle from the
    /// stale copy while the runtime already read the new value. The page's own
    /// <c>AttachSubscriptions</c> resyncs provider and model but never this flag.
    /// </summary>
    /// <remarks>
    /// A reload to OFF assigns the property under <see cref="_reloadingEnabled"/>, which makes
    /// <see cref="OnIsEnabledChanged"/> a no-op: that branch of the handler is a USER-change
    /// action — it deactivates the active prompt and remembers it — and replaying it while merely
    /// LOADING a preference the service already holds would deactivate a prompt the wizard did not
    /// touch. A reload to ON lets the handler run: its branch is idempotent (a same-value write-back,
    /// and it activates a prompt only when none is active) and it repairs the one state a wizard
    /// write leaves behind — enabled, with the prompt this page's own OFF had deactivated still
    /// off, which <c>MainViewModel</c> would then treat as "no prompt, do not enhance" while the
    /// switch reads ON (self-review, correctness lens). (Not a direct backing-field write: the
    /// toolkit's MVVMTK0034 analyzer warns on that, and the build gate is zero warnings.)
    /// </remarks>
    public void ReloadFromSettings()
    {
        var current = _enhancement.IsEnabled;
        if (IsEnabled == current)
            return;
        _reloadingEnabled = !current;
        try { IsEnabled = current; }
        finally { _reloadingEnabled = false; }
    }

    /// <summary>SET-3: copies the stored switch with no side effects, so an imported prompt list keeps the active state it came with.</summary>
    private void MirrorEnabledFromService()
    {
        var current = _enhancement.IsEnabled;
        if (IsEnabled == current)
            return;
        _reloadingEnabled = true;
        try { IsEnabled = current; }
        finally { _reloadingEnabled = false; }
    }

    /// <summary>True inside a <see cref="ReloadFromSettings"/> to OFF or a <see cref="MirrorEnabledFromService"/> — see their remarks.</summary>
    private bool _reloadingEnabled;

    /// <summary>
    /// Reload prompts from the service. Call when prompts may have been
    /// modified externally (e.g. Settings page clearing a prompt hotkey).
    /// </summary>
    public void ReloadPrompts()
    {
        Prompts.Clear();
        foreach (var p in _enhancement.GetPrompts())
            Prompts.Add(p);
    }

    private void LoadApiKey()
    {
        var key = _apiKeys.GetApiKey(SelectedProvider.ToString().ToLowerInvariant());
        HasExistingKey = !string.IsNullOrEmpty(key);
        ApiKey = HasExistingKey ? MaskedKeyPlaceholder : "";
    }

    private void LoadImageApiKey()
    {
        var key = _apiKeys.GetApiKey(Helpers.ApiKeySlots.Image(SelectedImageProvider));
        HasExistingImageKey = !string.IsNullOrEmpty(key);
        ImageApiKey = HasExistingImageKey ? MaskedKeyPlaceholder : "";
    }

    /// <summary>
    /// Refreshes the masked API key display for both the text and image providers.
    /// Call this after externally loading API keys to update the UI
    /// without rebuilding the entire page.
    /// </summary>
    public void RefreshApiKeys()
    {
        LoadApiKey();
        LoadImageApiKey();
        ApiKeyStatus = ApiKeyStatus.Unknown;
        ImageApiKeyStatus = ApiKeyStatus.Unknown;
        // ENH-52: an earlier visit's fetch error would hold setup open; the refetch that follows reports its own.
        ModelFetchError = null;
        ImageModelFetchError = null;
    }

    partial void OnIsEnabledChanged(bool value)
    {
        // A reload to OFF or an import mirror carries a value the service already holds: no
        // write-back, and no activating or deactivating a prompt the user did not touch here.
        if (_reloadingEnabled)
            return;

        _enhancement.IsEnabled = value;

        if (!value)
        {
            // Remember which prompt was active before deactivating
            var active = Prompts.FirstOrDefault(p => p.IsActive);
            if (active != null)
            {
                _settings.SetString(AppDefaults.LastActivePromptId, active.Id);
                SetActivePrompt(active); // toggles it off + saves
            }
        }
        else if (!UsablePrompts.Any(p => p.IsActive))
        {
            // Restore last active prompt, or fall back to the default Improve Transcription prompt.
            // Match the fallback by immutable SeedKey, not Title — the title is user-facing and was
            // renamed (Improve Accuracy → Improve Transcription, 2026-07-22); SeedKey never changes.
            var lastId = _settings.GetString(AppDefaults.LastActivePromptId, "");
            var toActivate = !string.IsNullOrEmpty(lastId)
                ? UsablePrompts.FirstOrDefault(p => p.Id == lastId)
                : null;
            toActivate ??= UsablePrompts.FirstOrDefault(p => p.SeedKey == PromptTemplates.ImproveAccuracy.Key);
            if (toActivate != null)
                SetActivePrompt(toActivate);
        }
        // The built-in models' model is loaded when enhancement turns on and unloaded when it turns off.
        _enhancement.SyncOnThisPcResidency();
    }

    /// <summary>ENH-48: the prompt the switch runs (or <paramref name="prompt"/>), whether its text model can clean a dictation, and that model.</summary>
    internal (PromptRoute Route, TextReadiness Readiness, string? Model) TextModelCheck(CustomPrompt? prompt = null)
    {
        var route = prompt is null
            ? PromptThatWillRun.Route(_enhancement, _settings, IsEnabled)
            : PromptThatWillRun.Route(prompt, [], "", IsEnabled);
        var readiness = ReadinessOf(route, out var model);
        return (route, readiness, model);
    }

    private TextReadiness ReadinessOf(PromptRoute route, out string? model) =>
        TextModelReadiness.OfRoute(route, _enhancement.SelectedProvider,
            p => SetupAiFinish.FactsOf(_settings, q => _apiKeys.GetApiKey(q.ToString().ToLowerInvariant()), _enhancement.RequiresApiKey, p),
            Services.AIEnhancement.LocalEngine.OnThisPcAvailability.IsOffered,
            id => LocalModels?.IsInstalled(id) == true, out model);

    /// <summary>ENH-52: whether the page's model and key settings must stay open, and the model in use to name while they are folded.</summary>
    internal (bool NeedsUser, string? InUse) SetupState()
    {
        var (route, readiness, model) = TextModelCheck();
        var refused = _enhancement.IsBlockedByLocalOnly(route);
        var imageProvider = route.ProviderOverride ?? _enhancement.SelectedImageProvider;
        var imageKeyMissing = route.IsImage && !_apiKeys.HasApiKey(ApiKeySlots.Image(imageProvider));
        var textFailed = ModelFetchError is not null || LocalServerError is not null || ApiKeyStatus == ApiKeyStatus.Invalid;
        // Local only refuses every image provider, which matters only to an image enhancement in use.
        var imageFailed = ImageGenerationOn && (ImageApiKeyStatus == ApiKeyStatus.Invalid
            || (ImageModelFetchError is not null && !_enhancement.IsBlockedByLocalOnly(SelectedImageProvider)));
        var needsUser = AiSetupFold.NeedsUser(new AiSetupFacts(
            TextModelMissing: ReadinessOf(default, out _) != TextReadiness.Ready
                || Prompts.Select(p => PromptThatWillRun.Route(p, [], "", IsEnabled))
                    .Any(r => r.HasTextOverride && ReadinessOf(r, out _) != TextReadiness.Ready),
            RefusedByLocalOnly: refused || _enhancement.IsBlockedByLocalOnly(default(PromptRoute)),
            TextFailed: textFailed,
            ImageKeyMissing: imageKeyMissing,
            ImageFailed: imageFailed,
            ProviderNotSaved: SelectedProvider != _enhancement.SelectedProvider
                || (ImageGenerationOn && SelectedImageProvider != _enhancement.SelectedImageProvider),
            Downloading: LocalModels?.IsDownloading == true));
        if (refused || imageKeyMissing || (route.IsImage ? imageFailed : textFailed))
            return (needsUser, null);
        var imageModel = !route.IsImage ? null
            : string.IsNullOrWhiteSpace(route.ModelOverride) ? _enhancement.ResolveEffectiveImageModel(null, imageProvider)
            : route.ModelOverride;
        return (needsUser, AiSetupFold.InUse(route, readiness, model, imageModel));
    }

    /// <summary>PRV-7: the switch, for the Models page's data route tag.</summary>
    internal bool LocalOnly => LocalOnlyMode.IsOn(_settings);

    /// <summary>UI-58: whether a dictation runs AI (switch on, a prompt active) and where its text goes, from the stored switch and provider, never this view model's cached copies.</summary>
    internal (bool AiOn, DataRouteTag.Route? Text) StoredTextRoute()
    {
        if (!_enhancement.IsEnabled || _enhancement.GetActivePrompt() is null)
            return (false, null);
        var route = PromptThatWillRun.Route(_enhancement, _settings, viewModelIsEnabled: true);
        if (_enhancement.IsBlockedByLocalOnly(route)) // PRV-7: nothing is sent, so no destination is named.
            return (true, null);
        return (true, DataRouteTag.Text(route, ReadinessOf(route, out var model), _enhancement.SelectedProvider, model, LocalServerRemoteHost));
    }

    /// <summary>ENH-49: whether AI enhancement, once turned on, would clean dictations with a built-in model, from the stored provider.</summary>
    /// <param name="recommendedModel">The built-in model recommended for this PC, or null when none is.</param>
    internal bool WouldRunOnThisPc(string? recommendedModel)
    {
        var route = PromptThatWillRun.Route(_enhancement, _settings, IsEnabled);
        return recommendedModel is not null
               && Services.AIEnhancement.LocalEngine.OnThisPcAvailability.IsOffered
               && _enhancement.SelectedProvider == AIProvider.OnThisPc
               && !route.IsImage && !route.HasTextOverride;
    }

    /// <summary>APM-5: whether the text enhancement with this Id can run now: it exists, its model is ready and Local only allows it.</summary>
    internal bool CanRunText(string promptId)
    {
        if (_enhancement.GetPrompts().FirstOrDefault(p => p.Id == promptId) is not { } prompt) return false;
        var route = PromptThatWillRun.Route(prompt, [], "", viewModelIsEnabled: true);
        return !route.IsImage && !_enhancement.IsBlockedByLocalOnly(route) && ReadinessOf(route, out _) == TextReadiness.Ready;
    }

    /// <summary>ENH-48: the switch, once turned on, restores <paramref name="prompt"/>.</summary>
    internal void RestorePromptOnSwitch(CustomPrompt prompt)
    {
        _settings.SetString(AppDefaults.LastActivePromptId, prompt.Id);
        if (IsEnabled)
        {
            if (!prompt.IsActive)
                SetActivePrompt(prompt);
        }
        // A fresh install leaves a prompt marked active with the switch off, and an active prompt wins over the stored id.
        else if (Prompts.FirstOrDefault(p => p.IsActive) is { } active)
            SetActivePrompt(active);
    }

    /// <summary>ENH-48: the switch's offer — the one adopter takes built-in <paramref name="id"/> into use and turns AI on once it is installed.</summary>
    internal void TakeBuiltInModelForSwitch(string id)
    {
        if (_adoption is null)
            return;
        if (LocalModels?.IsInstalled(id) == true)
        {
            _adoption.UseNow(id);
            return;
        }
        // The click is the user choosing AI on: a stored OFF would stop the adoption.
        _settings.Remove(AppDefaults.AiEnhancementEnabled);
        SelectedProvider = AIProvider.OnThisPc;
        _ = _adoption.Start(id);
    }

    /// <summary>A key is stored for <paramref name="provider"/> (the page's "Active" marker).</summary>
    internal bool HasStoredApiKey(AIProvider provider) => _apiKeys.HasApiKey(provider.ToString().ToLowerInvariant());

    partial void OnSelectedProviderChanged(AIProvider value)
    {
        // Only persist provider to settings if it is USABLE: it has an API key, or it needs none
        // (LAI-1, a user-run server). This prevents navigating away with a keyless CLOUD provider
        // stuck in settings. The UI combo still shows the selection so the user can enter a key
        // and save it, which then persists the provider (see SaveApiKey).
        //
        // The keyless half is not a convenience. Without it, choosing "Local server" while an
        // OpenAI key is stored leaves SelectedProvider on OpenAI, and the next dictation goes to
        // the cloud under a local label — the privacy fail-open the plan's round-1 review found.
        // All three uses below read the same flag: persist, restore the model, fetch the list.
        var usable = _apiKeys.HasApiKey(value.ToString().ToLowerInvariant())
                     || !_enhancement.RequiresApiKey(value);

        // Store it and restore its last-used model, or clear the box if it cannot run.
        if (usable)
            AdoptTextProvider(value, syncResidency: false);
        else
        {
            _suppressModelSync = true;
            SelectedModel = "";
            _suppressModelSync = false;
        }

        ApiKeyStatus = ApiKeyStatus.Unknown;
        ModelFetchError = null; // previous provider's error must not linger
        LoadApiKey();
        LoadLocalServerSettings();
        OnPropertyChanged(nameof(IsLocalServerSelected));
        OnPropertyChanged(nameof(IsOnThisPcSelected));

        // LAI-4: a model downloaded or deleted while another provider was selected.
        HealOnThisPcSelection();

        // After the heal, so a built-in model it prepares is not unloaded first: choosing it loads, leaving it gives the memory back.
        _enhancement.SyncOnThisPcResidency();

        // Fetch text models for the new provider. The loading flag is reset here
        // because a stale in-flight fetch may no longer clear it (its finally is
        // identity-guarded); a new fetch re-sets it immediately.
        AvailableModels.Clear();
        IsLoadingModels = false;
        if (usable)
            _ = FetchModelsAsync();
    }

    // ── LAI-1: Local server settings ────────────────────────────────────

    /// <summary>True while the text provider is the user's own AI server.</summary>
    public bool IsLocalServerSelected => SelectedProvider == AIProvider.LocalServer;

    /// <summary>LAI-4: true while the text provider is the bundled engine.</summary>
    public bool IsOnThisPcSelected => SelectedProvider == AIProvider.OnThisPc;

    /// <summary>
    /// LAI-4: a model was downloaded or deleted — the "On this PC" list is the installed models, so
    /// it is re-read (no request is made). A selection whose model is gone moves to the first
    /// installed one — or clears, so the next dictation says "No AI model selected" instead of
    /// naming a model that is gone; a first download is selected for the user.
    /// </summary>
    internal void RefreshOnThisPcModels()
    {
        // The options dialog binds a cached list; an install or delete makes it stale whichever
        // provider is selected right now.
        _enhancement.InvalidateModelLists(AIProvider.OnThisPc);
        // A finished download's first-use check leaves its model loaded: unloaded again when
        // the built-in models are not in use (the unload waits for the check to end).
        _enhancement.SyncOnThisPcResidency();
        if (!IsOnThisPcSelected)
            return;
        HealOnThisPcSelection();
        _ = FetchModelsAsync();
    }

    /// <summary>While "On this PC" is selected, the model selection always names an INSTALLED model
    /// (the first one when the stored id is empty or gone), or nothing.</summary>
    private void HealOnThisPcSelection()
    {
        if (!IsOnThisPcSelected || OnThisPc is not { } engine)
            return;
        var installed = engine.InstalledModelIds();
        if (string.IsNullOrEmpty(SelectedModel) || !installed.Contains(SelectedModel))
            SelectedModel = installed.Count > 0 ? installed[0] : "";
    }

    /// <summary>
    /// The server type the card shows. Picking one stores it at once together with that type's
    /// default address — the two settings always describe ONE server, never an Ollama API aimed
    /// at LM Studio's port.
    /// </summary>
    [ObservableProperty] private LocalServerApi _localServerApi;

    /// <summary>The address in the card's box — what Save would store.</summary>
    [ObservableProperty] private string _localServerUrl = "";

    /// <summary>Why the last Save was refused; null when it was not.</summary>
    [ObservableProperty] private string? _localServerError;

    /// <summary>
    /// The host the text is sent to when the SAVED address is not this PC, else null — the card
    /// says so, because "Local server" would otherwise read as "stays on this PC".
    /// </summary>
    public string? LocalServerRemoteHost
        => LocalServerEndpoints.RemoteHost(LocalServerEndpoints.EffectiveBaseUrl(StoredLocalServerApi(), StoredLocalServerUrl()));

    /// <summary>UI-71: the card's line when the selected model's text leaves this PC, else null; Local only sends nothing, so it names no destination.</summary>
    public string? LocalServerSentToNote
    {
        get
        {
            var host = LocalServerRemoteHost;
            return LocalOnly || DataRouteTag.LocalServerSentTo(_enhancement.SelectedModel, host) is not { } to
                ? null
                : $"{(host is null ? "Cloud model" : "Remote server")}: your text is sent to {to}.";
        }
    }

    private static string LocalServerUrlKey => AppDefaults.AiBaseUrlPrefix + AIProvider.LocalServer.ToString().ToLowerInvariant();

    private LocalServerApi StoredLocalServerApi()
        => LocalServerEndpoints.ParseApi(_settings.GetString(AppDefaults.LocalServerApiSetting, LocalServerEndpoints.OllamaToken));

    private string StoredLocalServerUrl() => _settings.GetString(LocalServerUrlKey, "");

    private bool _loadingLocalServer;

    /// <summary>
    /// LAI-8: the model advice under the Ollama card, from the laptop and desktop benchmarks
    /// (<c>docs/plans/2026-09-23-local-ai-enhancement/bench/</c>; LAI-10 kept qwen3.5:4b over its 2b
    /// and 9b sizes). Ollama tags, so shown for the Ollama type only. The thinking-only qwen3:4b
    /// warning was dropped 2026-09-28 (owner): no longer a model anyone picks.
    /// </summary>
    public const string LocalServerModelAdvice =
        "Recommended model: qwen3.5:4b. With a dedicated graphics card: gemma4:12b-it-qat.";

    /// <summary>
    /// LAI-8: shown when Ollama reported the selected model on the processor. One line, plain
    /// words (owner, 2026-09-28); the fix is behind the page's "Speed it up" link.
    /// </summary>
    public const string LocalServerProcessorHint = "Ollama runs this model on the processor, which is slower.";

    /// <summary>The page link that opens the integrated-graphics dialog.</summary>
    public const string LocalServerProcessorFixLink = "Speed it up";

    /// <summary>
    /// The processor hint's tooltip — for a server on another computer, where VoiceWink cannot make
    /// the switch: the manual step, the one place besides the dialog's failure line that names the variable.
    /// </summary>
    public const string LocalServerProcessorHintTooltip =
        "To use that computer's graphics, set OLLAMA_IGPU_ENABLE to 1 there and restart Ollama.";

    /// <summary>
    /// True when the integrated-graphics fix can run here: the hint shows and the server is on
    /// this PC — the fix sets a variable and restarts Ollama on THIS machine.
    /// </summary>
    public bool CanFixLocalServerGraphics => LocalServerRunsOnProcessor && LocalServerRemoteHost is null;

    /// <summary>
    /// True when the page should open the integrated-graphics dialog by itself: the fix can run
    /// and the dialog has not been shown for this model before. Once per model — declining is an
    /// answer, and the hint's link stays for later.
    /// </summary>
    public bool ShouldOfferLocalServerGraphics
        => CanFixLocalServerGraphics
           && !ReadOfferedGraphicsModels().Contains(_enhancement.SelectedModel, StringComparer.OrdinalIgnoreCase);

    /// <summary>Records that the dialog was shown for the selected model.</summary>
    public void MarkLocalServerGraphicsOffered()
    {
        var models = ReadOfferedGraphicsModels();
        var model = _enhancement.SelectedModel;
        if (string.IsNullOrWhiteSpace(model) || models.Contains(model, StringComparer.OrdinalIgnoreCase))
            return;
        models.Add(model);
        // Bounded: a user trying many models must not grow settings.json without end.
        var kept = models.Skip(Math.Max(0, models.Count - MaxOfferedGraphicsModels));
        _settings.SetString(AppDefaults.LocalServerGraphicsOfferedModels, string.Join("\n", kept));
    }

    private const int MaxOfferedGraphicsModels = 20;

    private List<string> ReadOfferedGraphicsModels()
        => _settings.GetString(AppDefaults.LocalServerGraphicsOfferedModels, "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    /// <summary>
    /// Sets OLLAMA_IGPU_ENABLE=1, restarts Ollama and re-checks where the selected model runs;
    /// the hint follows the new reading.
    /// </summary>
    public async Task<OllamaGraphicsFixOutcome> FixLocalServerGraphicsAsync(CancellationToken ct)
    {
        var fix = new OllamaIntegratedGraphics(
            new WindowsOllamaHost(),
            token => _enhancement.WaitForLocalServerAsync(TimeSpan.FromSeconds(30), token),
            _enhancement.RecheckLocalServerComputeAsync);
        try
        {
            return await Task.Run(() => fix.ApplyAsync(ct), ct);
        }
        finally
        {
            OnPropertyChanged(nameof(LocalServerRunsOnProcessor));
            OnPropertyChanged(nameof(CanFixLocalServerGraphics));
        }
    }

    /// <summary>
    /// LAI-8: true when the last preload of the SELECTED model found it with nothing in video
    /// memory. Re-read when the card is built and when the model changes; a preload that finishes
    /// while the page is open shows on the next visit.
    /// </summary>
    public bool LocalServerRunsOnProcessor
        => LocalServerApi == global::VoiceWink.Services.AIEnhancement.LocalServerApi.Ollama
           && _enhancement.LocalServerComputeFor(_enhancement.SelectedModel) == LocalServerCompute.Processor;

    /// <summary>
    /// Re-read the stored server into the card — at construction, on a provider change, and each
    /// time the page is built (this VM is a singleton, so an unsaved address typed on an earlier
    /// visit would otherwise reappear as if it were stored).
    /// </summary>
    public void LoadLocalServerSettings()
    {
        _loadingLocalServer = true;
        try
        {
            var api = StoredLocalServerApi();
            LocalServerApi = api;
            LocalServerUrl = LocalServerEndpoints.EffectiveBaseUrl(api, StoredLocalServerUrl());
            LocalServerError = null;
        }
        finally { _loadingLocalServer = false; }
        OnPropertyChanged(nameof(LocalServerSentToNote));
        OnPropertyChanged(nameof(LocalServerRunsOnProcessor));
    }

    partial void OnLocalServerApiChanged(LocalServerApi value)
    {
        if (_loadingLocalServer)
            return;
        LocalServerUrl = LocalServerEndpoints.DefaultUrlFor(value);
        // A different kind of server means a different model catalog: the old id would be sent to
        // the new server and fail, so the selection starts empty and the user picks from the list.
        if (IsLocalServerSelected)
            SelectedModel = "";
        SaveLocalServerAddress();
    }

    /// <summary>
    /// Store the server type and the address in the box. A refused address changes nothing
    /// stored — the previous server keeps working until a valid one is saved.
    /// </summary>
    [RelayCommand]
    public void SaveLocalServerAddress()
    {
        var url = LocalServerUrl.Trim();
        var reason = LocalServerEndpoints.Validate(url);
        if (reason is not null)
        {
            LocalServerError = reason;
            return;
        }

        var api = LocalServerApi;
        _settings.SetString(AppDefaults.LocalServerApiSetting, LocalServerEndpoints.TokenFor(api));
        _settings.SetString(LocalServerUrlKey, url);
        _enhancement.InvalidateModelLists(AIProvider.LocalServer);
        LocalServerError = null;
        OnPropertyChanged(nameof(LocalServerSentToNote));
        Logger.Information("Local server set: api={Api}, remote={Remote}", api, LocalServerEndpoints.RemoteHost(url) is not null);

        if (IsLocalServerSelected)
        {
            ModelFetchError = null;
            AvailableModels.Clear();
            _ = FetchModelsAsync();
        }
    }

    partial void OnSelectedImageProviderChanged(AIProvider value)
    {
        var hasImageKey = _apiKeys.HasApiKey(Helpers.ApiKeySlots.Image(value));

        // Store it and restore its last-used image model, or clear the box if no key
        if (hasImageKey)
            AdoptImageProvider(value);
        else
        {
            _suppressModelSync = true;
            SelectedImageModel = "";
            _suppressModelSync = false;
        }

        ImageApiKeyStatus = ApiKeyStatus.Unknown;
        ImageModelFetchError = null; // previous provider's error must not linger
        LoadImageApiKey();

        // Fetch image models for the new provider (loading-flag reset: see text mirror)
        AvailableImageModels.Clear();
        IsLoadingImageModels = false;
        if (hasImageKey && ImageGenerationOn)
            _ = FetchImageModelsAsync();
    }

    partial void OnSelectedModelChanged(string value)
    {
        if (!_suppressModelSync)
        {
            _enhancement.SelectedModel = value;
            // A newly selected built-in model is loaded now, replacing the previous one.
            _enhancement.SyncOnThisPcResidency();
        }
        // LAI-8: the processor hint is keyed on the selected model, and the card re-reads it only
        // on this notification.
        OnPropertyChanged(nameof(LocalServerRunsOnProcessor));
        OnPropertyChanged(nameof(LocalServerSentToNote));
    }

    partial void OnSelectedImageModelChanged(string value)
    {
        if (!_suppressModelSync)
            _enhancement.SelectedImageModel = value;
    }

    partial void OnShowAllModelsChanged(bool value) => _ = FetchModelsAsync();

    partial void OnShowAllImageModelsChanged(bool value) => _ = FetchImageModelsAsync();

    [RelayCommand]
    public async Task SaveApiKeyAsync()
    {
        if (ApiKey == MaskedKeyPlaceholder)
            return;

        // ENH-17: capture the provider ONCE and use the captured local for every read after the
        // await — storage write, KeyChanged and UI alike.
        //
        // This is KEY HYGIENE, not tidiness. Under validate-before-write the ONLY write happens
        // after the await, so a live `SelectedProvider` read there would write this provider's key
        // into whichever slot the combo had moved to — an OpenAI key landing in `apikey_groq` and
        // then being sent to api.groq.com. The old write-first flow could not produce that, because
        // its write happened before the await; deleting the temp-save is what makes the capture
        // load-bearing (Kimi, ENH-17 plan review). The fetch path has always done this via
        // IsCurrentTextFetch; the save path never did.
        var provider = SelectedProvider;
        var providerKey = Helpers.ApiKeySlots.Text(provider);
        var newKey = ApiKey;

        // Claim the slot's write generation SYNCHRONOUSLY, before the first await. Clear claims
        // too — a clear owns the slot exactly as a save does, and one that did not claim would be
        // silently overwritten by an in-flight save's commit.
        var generation = _apiKeys.BeginKeyWrite(providerKey);

        // Empty or whitespace-only = clear.
        if (string.IsNullOrWhiteSpace(newKey))
        {
            if (!_apiKeys.TryCommitApiKey(providerKey, "", generation, out _))
            {
                Logger.Information("Key clear for {Provider} superseded by a newer write", provider);
                return;
            }
            HasExistingKey = false;
            ApiKeyStatus = ApiKeyStatus.Unknown;
            ModelFetchError = null;
            CancelPendingTextFetch();
            Logger.Information("API key cleared for {Provider}", provider);
            AvailableModels.Clear();
            // LAI-1: a keyless provider still works without the key — list its models again.
            if (!_enhancement.RequiresApiKey(provider) && TextRowStillShows(provider))
                _ = FetchModelsAsync();
            return;
        }

        // Format-check the candidate BEFORE any network call — the same rule the write funnel
        // enforces, so a malformed paste is refused with identical copy and never leaves the
        // machine. It also makes InvalidApiKeyFormatException unreachable in this flow: the
        // candidate is pre-checked, and the stored key is never read during validation.
        var verdict = Helpers.ApiKeyFormat.Validate(Helpers.ApiKeyFormat.Normalize(newKey));
        if (verdict != Helpers.ApiKeyFormatVerdict.Ok)
        {
            ApiKeyStatus = ApiKeyStatus.Invalid;
            ModelFetchError = Helpers.ApiKeyFormat.Describe(verdict);
            Logger.Warning("Candidate API key for {Provider} rejected: {Verdict}", provider, verdict);
            return;
        }

        // Invalidate any in-flight background fetch before touching row state (Codex PR-2 R2): a
        // page-attach fetch completing later still passes its CTS identity check and would
        // overwrite this save's outcome.
        CancelPendingTextFetch();
        ApiKeyStatus = ApiKeyStatus.Unknown;

        try
        {
            // ENH-17: validate the CANDIDATE. Nothing is written and nothing is cached until it
            // passes — which is what deletes the rollback, and with it every defect that lived in
            // one. ONE fetch answers both questions: RawCount decides whether the KEY works (so
            // judging it on a FILTERED list would let a curation rule masquerade as a bad key),
            // while testModels is the display list.
            var showAll = ShowAllModels;
            var (testModels, rawModelCount, fetchError) = await _enhancement.ValidateCandidateKeyAsync(
                provider, newKey, Providers.ModelCatalogQuery.Text, showAll: showAll, ct: default);

            if (fetchError != null)
            {
                // The provider failed for a NON-auth reason (geo-block, outage, timeout) — the key
                // may be perfectly fine, so save it. Under write-first this happened by accident
                // of ordering; now it is a DELIBERATE write, and it still goes through the commit
                // check so a clear during the window wins. Status stays Unknown, never Valid.
                if (!CommitKeyAndOwnRow(providerKey, newKey, generation, provider))
                    return;
                HasExistingKey = true;
                ApiKey = MaskedKeyPlaceholder;
                AdoptTextProvider(provider);
                ApiKeyStatus = ApiKeyStatus.Unknown;
                ModelFetchError = fetchError;
                AvailableModels.Clear(); // stale models beside a fetch error would mislead
                Logger.Warning("API key for {Provider} saved, but the model fetch failed for a non-auth reason", provider);
                return;
            }

            // Empty CATALOG with a key set likely means the key was rejected (some providers
            // return an empty list instead of 401). Nothing was written, so there is nothing to
            // undo — the stored key was never touched.
            // LAI-1: not for a keyless provider — its key is optional, and a user server with no
            // models installed says nothing about the key.
            if (rawModelCount == 0 && _enhancement.RequiresApiKey(provider))
            {
                RejectCandidate(providerKey, generation, provider);
                Logger.Warning("API key for {Provider} returned no models — likely invalid, not saved", provider);
                return;
            }

            if (!CommitKeyAndOwnRow(providerKey, newKey, generation, provider))
                return;

            HasExistingKey = true;
            ApiKeyStatus = ApiKeyStatus.Valid;
            ModelFetchError = null;
            Logger.Information("API key saved for {Provider}", provider);
            ApiKey = MaskedKeyPlaceholder;
            AdoptTextProvider(provider);

            // testModels already reflects the display policy — fetched with `showAll: ShowAllModels`,
            // so curation ran inside the fetch. No second request, and no window where the dropdown
            // sits empty next to "Key valid".
            AvailableModels.ReplaceAll(testModels);
            if (showAll != ShowAllModels)
                await FetchModelsAsync(); // the commit cancelled the refresh that "Show all" started
        }
        catch (HttpRequestException ex) when (Helpers.ApiKeyCheck.IsKeyRefusal(ex.StatusCode))
        {
            // Rejected. Nothing was ever written, so the stored key is already correct.
            RejectCandidate(providerKey, generation, provider);
            Logger.Warning("API key invalid for {Provider}, not saved ({Status})", provider, ex.StatusCode);
        }
        catch (Exception ex)
        {
            // Network error — same deliberate-write posture as the fetchError branch above.
            if (!CommitKeyAndOwnRow(providerKey, newKey, generation, provider))
                return;
            HasExistingKey = true;
            ApiKey = MaskedKeyPlaceholder;
            AdoptTextProvider(provider);
            ApiKeyStatus = ApiKeyStatus.Unknown;
            Logger.Warning(ex, "Could not validate API key for {Provider}, saved anyway", provider);
            _ = FetchModelsAsync();
        }
    }

    /// <summary>
    /// Commit a validated candidate AND confirm this flow still owns the row. Returns <c>false</c>
    /// when the caller must touch nothing further — superseded, write refused, or the row moved on.
    /// </summary>
    /// <remarks>
    /// <para>The ownership check is INSIDE this method deliberately. When it sat in the callers, the
    /// DPAPI-failure branch painted the row BEFORE the check ran, so a save begun for OpenAI and
    /// then switched to Groq wrote OpenAI's save error onto the Groq row — a post-await UI mutation
    /// that bypassed the very gate meant to prevent it (Codex ENH-17 verification round). Folding it
    /// in makes that ordering unexpressible rather than merely fixed.</para>
    ///
    /// <para>The one and only ordering check per flow. It may only ever GATE — if it is ever used to
    /// choose WHAT to write, the rollback has been reinvented.</para>
    /// </remarks>
    private bool CommitKeyAndOwnRow(string providerKey, string key, int generation, AIProvider provider)
    {
        if (!_apiKeys.TryCommitApiKey(providerKey, key, generation, out var result))
        {
            // K6: the only post-mortem evidence that a save was abandoned mid-flight.
            Logger.Information("API key save for {Provider} superseded by a newer write", provider);
            return false;
        }

        if (!result.IsSuccess())
        {
            // The slot was ours, but the write itself failed — a DPAPI refusal (F28/F44). The
            // previously stored key is untouched. Report it only on the row that asked.
            if (TextRowStillShows(provider))
            {
                ApiKeyStatus = ApiKeyStatus.Unknown;
                ModelFetchError = "Could not save the key on this device — try again.";
            }
            return false;
        }

        if (!TextRowStillShows(provider))
            return false;
        CancelPendingTextFetch(); // NET-17: a refresh begun with the old key must not repaint the new verdict
        return true;
    }

    /// <summary>
    /// The provider refused the candidate. Nothing was written, so this only re-derives the row
    /// from whatever is actually stored — there is no rollback to perform.
    /// </summary>
    private void RejectCandidate(string providerKey, int generation, AIProvider provider)
    {
        // Nothing is written on this path, so there is no commit to gate it — but it still
        // repaints the row, and a superseded save must not paint "Invalid" over a newer save's
        // validated key.
        if (!_apiKeys.IsCurrentKeyWrite(providerKey, generation) || !TextRowStillShows(provider))
        {
            Logger.Information("Rejection for {Provider} superseded or the row moved on — left alone", provider);
            return;
        }
        LoadApiKey();
        ApiKeyStatus = ApiKeyStatus.Invalid;
        ModelFetchError = null; // the key status line owns auth messaging
    }
    [RelayCommand]
    public async Task SaveImageApiKeyAsync()
    {
        if (ImageApiKey == MaskedKeyPlaceholder)
            return;

        // Captured once — see the text row's comment for why this is key hygiene rather than a
        // UI nicety now that the only write happens after the await.
        var provider = SelectedImageProvider;
        // ENH-47: the image key has its own slot, so saving it never touches the text row.
        var providerKey = Helpers.ApiKeySlots.Image(provider);
        var newKey = ImageApiKey;

        var generation = _apiKeys.BeginKeyWrite(providerKey);

        if (string.IsNullOrWhiteSpace(newKey))
        {
            if (!_apiKeys.TryCommitApiKey(providerKey, "", generation, out _))
            {
                Logger.Information("Image key clear for {Provider} superseded by a newer write", provider);
                return;
            }
            HasExistingImageKey = false;
            ImageApiKeyStatus = ApiKeyStatus.Unknown;
            ImageModelFetchError = null;
            CancelPendingImageFetch();
            Logger.Information("API key cleared for image provider {Provider}", provider);
            AvailableImageModels.Clear();
            return;
        }

        var verdict = Helpers.ApiKeyFormat.Validate(Helpers.ApiKeyFormat.Normalize(newKey));
        if (verdict != Helpers.ApiKeyFormatVerdict.Ok)
        {
            ImageApiKeyStatus = ApiKeyStatus.Invalid;
            ImageModelFetchError = Helpers.ApiKeyFormat.Describe(verdict);
            Logger.Warning("Candidate API key for image provider {Provider} rejected: {Verdict}", provider, verdict);
            return;
        }

        CancelPendingImageFetch();
        ImageApiKeyStatus = ApiKeyStatus.Unknown;

        try
        {
            var showAll = ShowAllImageModels;
            var (testModels, rawModelCount, fetchError) = await _enhancement.ValidateCandidateKeyAsync(
                provider, newKey, Providers.ModelCatalogQuery.Image, showAll: showAll, ct: default);

            if (fetchError != null)
            {
                if (!CommitImageKeyAndOwnRow(providerKey, newKey, generation, provider))
                    return;
                HasExistingImageKey = true;
                ImageApiKey = MaskedKeyPlaceholder;
                AdoptImageProvider(provider);
                ImageApiKeyStatus = ApiKeyStatus.Unknown;
                ImageModelFetchError = fetchError;
                AvailableImageModels.Clear();
                Logger.Warning("API key for image provider {Provider} saved, but the model fetch failed for a non-auth reason", provider);
                return;
            }

            if (rawModelCount == 0)
            {
                RejectImageCandidate(providerKey, generation, provider);
                Logger.Warning("API key for image provider {Provider} returned no models — likely invalid, not saved", provider);
                return;
            }

            if (!CommitImageKeyAndOwnRow(providerKey, newKey, generation, provider))
                return;

            HasExistingImageKey = true;
            ImageApiKeyStatus = ApiKeyStatus.Valid;
            ImageModelFetchError = null;
            Logger.Information("API key saved for image provider {Provider}", provider);
            ImageApiKey = MaskedKeyPlaceholder;
            AdoptImageProvider(provider);

            AvailableImageModels.ReplaceAll(testModels);
            if (showAll != ShowAllImageModels)
                await FetchImageModelsAsync(); // see SaveApiKeyAsync
        }
        catch (HttpRequestException ex) when (Helpers.ApiKeyCheck.IsKeyRefusal(ex.StatusCode))
        {
            RejectImageCandidate(providerKey, generation, provider);
            Logger.Warning("API key invalid for image provider {Provider}, not saved ({Status})", provider, ex.StatusCode);
        }
        catch (Exception ex)
        {
            if (!CommitImageKeyAndOwnRow(providerKey, newKey, generation, provider))
                return;
            HasExistingImageKey = true;
            ImageApiKey = MaskedKeyPlaceholder;
            AdoptImageProvider(provider);
            ImageApiKeyStatus = ApiKeyStatus.Unknown;
            Logger.Warning(ex, "Could not validate API key for image provider {Provider}, saved anyway", provider);
            _ = FetchImageModelsAsync();
        }
    }

    /// <summary>Image-row twin of <see cref="CommitKeyAndOwnRow"/> — see its remarks.</summary>
    private bool CommitImageKeyAndOwnRow(string providerKey, string key, int generation, AIProvider provider)
    {
        if (!_apiKeys.TryCommitApiKey(providerKey, key, generation, out var result))
        {
            Logger.Information("Image API key save for {Provider} superseded by a newer write", provider);
            return false;
        }

        if (!result.IsSuccess())
        {
            if (ImageRowStillShows(provider))
            {
                ImageApiKeyStatus = ApiKeyStatus.Unknown;
                ImageModelFetchError = "Could not save the key on this device — try again.";
            }
            return false;
        }

        if (!ImageRowStillShows(provider))
            return false;
        CancelPendingImageFetch(); // NET-17: see CommitKeyAndOwnRow
        return true;
    }

    /// <summary>Image-row twin of <see cref="RejectCandidate"/> — nothing was written.</summary>
    private void RejectImageCandidate(string providerKey, int generation, AIProvider provider)
    {
        if (!_apiKeys.IsCurrentKeyWrite(providerKey, generation) || !ImageRowStillShows(provider))
        {
            Logger.Information("Image rejection for {Provider} superseded or the row moved on — left alone", provider);
            return;
        }
        LoadImageApiKey();
        ImageApiKeyStatus = ApiKeyStatus.Invalid;
        ImageModelFetchError = null;
    }

    /// <summary>
    /// True while THIS fetch invocation is still the current one for the current
    /// provider. Every fetch-owned observable mutation (model list, fetch error, key
    /// status, loading flag) must pass this — a stale fetch completing after a provider
    /// switch or a newer fetch must not touch the newer state (ENH-1 round-3 review:
    /// the old auth-failure and finally branches checked provider equality only, so a stale
    /// auth failure could mark the CURRENT provider invalid).
    /// </summary>
    private bool IsCurrentTextFetch(CancellationTokenSource cts, AIProvider provider)
        => ReferenceEquals(cts, _fetchCts) && provider == SelectedProvider;

    /// <summary>
    /// Does the TEXT row still show the provider this save was started for?
    /// </summary>
    /// <remarks>
    /// ENH-17 (Codex diff review). The storage write uses the CAPTURED provider — that is key
    /// hygiene and must never follow the combo. But the row's UI and
    /// <c>_enhancement.SelectedProvider</c> describe what the user is looking at NOW, so a save
    /// that completes after a provider switch must not touch them: it would paint the new row with
    /// the old provider's verdict and, worse, point the service at OpenAI while the UI reads Groq,
    /// so the next dictation would silently enhance through the wrong provider. Same rule the fetch
    /// path has always had via <see cref="IsCurrentTextFetch"/>.
    /// </remarks>
    private bool TextRowStillShows(AIProvider provider) => SelectedProvider == provider;

    /// <summary>Image-row twin of <see cref="TextRowStillShows"/>.</summary>
    private bool ImageRowStillShows(AIProvider provider) => SelectedImageProvider == provider;

    /// <summary>The service uses <paramref name="provider"/> for text, its remembered model shown and the built-in model loaded or released to match (ENH-46).</summary>
    private void AdoptTextProvider(AIProvider provider, bool syncResidency = true)
    {
        _enhancement.SelectedProvider = provider;
        _suppressModelSync = true;
        SelectedModel = _enhancement.SelectedModel;
        _suppressModelSync = false;
        if (syncResidency)
            _enhancement.SyncOnThisPcResidency();
    }

    /// <summary>The service uses <paramref name="provider"/> for images, its remembered model shown, so a model pick is stored under the provider on screen (ENH-45).</summary>
    private void AdoptImageProvider(AIProvider provider)
    {
        _enhancement.SelectedImageProvider = provider;
        _suppressModelSync = true;
        SelectedImageModel = _enhancement.SelectedImageModel;
        _suppressModelSync = false;
    }

    private bool IsCurrentImageFetch(CancellationTokenSource cts, AIProvider provider)
        => ReferenceEquals(cts, _fetchImageCts) && provider == SelectedImageProvider;

    /// <summary>
    /// Cancel + invalidate the in-flight text model fetch (key-clear paths). Nulling
    /// the CTS makes the identity guard reject the stale completion even for the SAME
    /// provider — without this, a fetch racing a key clear could repopulate the just-
    /// cleared models/error.
    /// </summary>
    private void CancelPendingTextFetch()
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = null;
        // The invalidated fetch's finally is identity-guarded and will NOT clear the
        // flag anymore — reset it here or the spinner sticks (Codex diff round 5).
        IsLoadingModels = false;
    }

    private void CancelPendingImageFetch()
    {
        _fetchImageCts?.Cancel();
        _fetchImageCts?.Dispose();
        _fetchImageCts = null;
        IsLoadingImageModels = false;
    }

    [RelayCommand]
    public async Task FetchModelsAsync()
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        var cts = _fetchCts = new CancellationTokenSource();
        var provider = SelectedProvider;

        IsLoadingModels = true;
        try
        {
            // unfiltered: ShowAllModels — NOT an unconditional true. Providers that publish model
            // metadata (Mistral) can only be curated where the JSON is still in hand, i.e. inside
            // the fetch, so asking for a filtered list is what lets that curation run. The
            // ShowAllModels escape hatch still returns everything; toggling it already re-fetches
            // (OnShowAllModelsChanged).
            var (allModels, _, fetchError) = await _enhancement.TryFetchAvailableModelsAsync(
                Providers.ModelCatalogQuery.Text, showAll: ShowAllModels, providerOverride: provider, ct: cts.Token,
                checkKey: ApiKeyStatus != ApiKeyStatus.Valid);

            // If a newer call has replaced _fetchCts, our `cts` may be disposed — reading
            // cts.Token would throw ObjectDisposedException. Compare identities first.
            if (!IsCurrentTextFetch(cts, provider))
                return;

            ModelFetchError = fetchError;

            // Display-ready: ModelDisplayPolicy.ApplyDisplayPolicy already ran capability +
            // preview/date policy (and honoured ShowAllModels). Re-filtering here would undo
            // provider curation — for OpenRouter's image catalog it dropped 33 of 40.
            AvailableModels.ReplaceAll(allModels);

            if (fetchError != null)
            {
                // The provider refused/failed for a NON-auth reason (geo-block, outage,
                // timeout). A green "Key valid" beside the error line would lie; the key
                // may well be fine, so Unknown — not Invalid — is the honest status.
                ApiKeyStatus = ApiKeyStatus.Unknown;
            }
            else if (HasExistingKey)
            {
                // Models fetched successfully — key is valid
                ApiKeyStatus = ApiKeyStatus.Valid;
            }

            // "Received", not "Fetched {Total}": the fetch now pre-filters unless ShowAllModels is
            // on, so this count is what the service handed back — NOT the provider's catalog size.
            // The provider-side total is logged by the fetch itself.
            Logger.Information("Received {Received} models for text provider {Provider} ({Text} shown, showAll={ShowAll}, fetchError={HasError})",
                allModels.Count, provider, AvailableModels.Count, ShowAllModels, fetchError != null);
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException ex) when (Helpers.ApiKeyCheck.IsKeyRefusal(ex.StatusCode))
        {
            Logger.Warning("API key invalid for text provider {Provider}: {Status}", provider, ex.StatusCode);
            if (IsCurrentTextFetch(cts, provider))
            {
                ApiKeyStatus = ApiKeyStatus.Invalid;
                ModelFetchError = null; // the key status line owns auth messaging
            }
        }
        catch (Helpers.InvalidApiKeyFormatException ex)
        {
            // ENH-15: page-attach fetch over a malformed STORED key. No rollback here — nothing
            // was just saved — but the row must say so rather than fall into the silent generic
            // catch below, which is what left the owner with a dead provider and no explanation.
            // The reason is shown because, unlike the auth case, the key status line has no copy
            // that tells the user what to actually fix.
            Logger.Warning("Stored API key for text provider {Provider} has an invalid format: {Verdict}",
                provider, ex.Verdict);
            if (IsCurrentTextFetch(cts, provider))
            {
                ApiKeyStatus = ApiKeyStatus.Invalid;
                ModelFetchError = ex.UserMessage;
            }
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to fetch text models");
        }
        finally
        {
            if (IsCurrentTextFetch(cts, provider))
                IsLoadingModels = false;
        }
    }

    [RelayCommand]
    public async Task FetchImageModelsAsync()
    {
        _fetchImageCts?.Cancel();
        _fetchImageCts?.Dispose();
        var cts = _fetchImageCts = new CancellationTokenSource();
        var provider = SelectedImageProvider;

        IsLoadingImageModels = true;
        try
        {
            var (allModels, _, fetchError) = await _enhancement.TryFetchAvailableModelsAsync(
                Providers.ModelCatalogQuery.Image, showAll: ShowAllImageModels, providerOverride: provider, ct: cts.Token,
                checkKey: ImageApiKeyStatus != ApiKeyStatus.Valid);

            // See comment in FetchModelsAsync: avoid touching potentially-disposed cts.Token.
            if (!IsCurrentImageFetch(cts, provider))
                return;

            ImageModelFetchError = fetchError;

            AvailableImageModels.ReplaceAll(allModels); // display-ready — see FetchModelsAsync

            if (fetchError != null)
                ImageApiKeyStatus = ApiKeyStatus.Unknown; // see FetchModelsAsync rationale
            else if (HasExistingImageKey)
                ImageApiKeyStatus = ApiKeyStatus.Valid;

            Logger.Information("Fetched {Total} models for image provider {Provider} ({Image} image, fetchError={HasError})",
                allModels.Count, provider, AvailableImageModels.Count, fetchError != null);
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException ex) when (Helpers.ApiKeyCheck.IsKeyRefusal(ex.StatusCode))
        {
            Logger.Warning("API key invalid for image provider {Provider}: {Status}", provider, ex.StatusCode);
            if (IsCurrentImageFetch(cts, provider))
            {
                ImageApiKeyStatus = ApiKeyStatus.Invalid;
                ImageModelFetchError = null; // the key status line owns auth messaging
            }
        }
        catch (Helpers.InvalidApiKeyFormatException ex)
        {
            // ENH-15: mirrors the text fetch's arm — see the comment there.
            Logger.Warning("Stored API key for image provider {Provider} has an invalid format: {Verdict}",
                provider, ex.Verdict);
            if (IsCurrentImageFetch(cts, provider))
            {
                ImageApiKeyStatus = ApiKeyStatus.Invalid;
                ImageModelFetchError = ex.UserMessage;
            }
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to fetch image models");
        }
        finally
        {
            if (IsCurrentImageFetch(cts, provider))
                IsLoadingImageModels = false;
        }
    }

    /// <summary>
    /// Create a blank DETACHED prompt for the "Add Prompt" flow — deliberately NOT added to the
    /// collection. The edit dialog opens on it; only <see cref="CommitNewPrompt"/> adds + persists
    /// it, and only once the user saves valid content. Keeping it detached until commit means a
    /// cancelled add — or a dialog that throws before it returns — can never leave an invisible
    /// blank prompt in the collection that a later save would then persist (Codex diff review r1).
    /// Blank Title/PromptText let the dialog show its placeholder watermarks instead of filler
    /// text. A user prompt carries no SeedKey, so the re-seed never manages it (UPD-4).
    /// </summary>
    public CustomPrompt CreateDraftPrompt() => new()
    {
        Title = "",
        PromptText = "",
        IsActive = false
    };

    /// <summary>
    /// Commit a draft from <see cref="CreateDraftPrompt"/>: set its title/text, add it to the
    /// collection, and persist — only once the user has confirmed valid content, so an abandoned
    /// or failed add never touches the collection.
    /// </summary>
    public void CommitNewPrompt(CustomPrompt prompt, string title, string promptText)
    {
        prompt.Title = title;
        prompt.PromptText = promptText;
        Prompts.Add(prompt);
        SavePrompts();
    }

    /// <summary>
    /// Add a new prompt from a template. Skips if a prompt with the same title OR the same
    /// SeedKey already exists — the SeedKey guard prevents a duplicate provenance record when the
    /// user renamed the seeded default and its template title became "available" again (UPD-4,
    /// Codex diff r2: a duplicate SeedKey would drop both from the reseed's unique index and null
    /// the App-Mode links pointing at it).
    /// </summary>
    public bool AddFromTemplate(TemplatePrompt template)
    {
        if (Prompts.Any(p => p.Title == template.Title
                || (!string.IsNullOrEmpty(template.Key) && p.SeedKey == template.Key)))
        {
            Logger.Information("Template '{Title}' already exists (by title or seed key), skipping", template.Title);
            return false;
        }

        var prompt = template.ToCustomPrompt();
        Prompts.Add(prompt);
        SavePrompts();
        Logger.Information("Prompt added from template: {Title}", template.Title);
        return true;
    }

    /// <summary>
    /// Resolve the enhancement an App-Mode template should link to by its stable SeedKey, adding it
    /// from the shipped default when absent — so adding e.g. Outlook restores the E-mail enhancement
    /// the user had removed. Deterministic, UI-free (the App-Mode add flow decides the notice from
    /// the outcome). Resolves ONLY against <see cref="PromptTemplates.All"/> (the reseed-managed set)
    /// so an auto-added prompt is one the re-seed keeps in sync. The notice title comes from the
    /// shipped template, never user text (privacy: keeps user prompt names out of logs).
    /// </summary>
    public DefaultEnhancementResolution ResolveOrAddDefaultEnhancement(string? seedKey)
    {
        if (string.IsNullOrEmpty(seedKey))
            return new(null, DefaultEnhancementOutcome.NoKey, null);

        var template = PromptTemplates.All.FirstOrDefault(t => t.Key == seedKey);
        var title = template?.Title;

        var existing = Prompts.Where(p => p.SeedKey == seedKey).ToList();
        if (existing.Count == 1)
            return new(existing[0].Id, DefaultEnhancementOutcome.LinkedExisting, title);
        if (existing.Count > 1)
            return new(null, DefaultEnhancementOutcome.AmbiguousSeedKey, title);

        // None present. Only a reseed-managed template key is auto-addable.
        if (template == null)
            return new(null, DefaultEnhancementOutcome.UnknownKey, null);

        // AddFromTemplate returns false on a title OR SeedKey collision; the SeedKey case is already
        // ruled out (count == 0), so a false here means a same-title UNSEEDED prompt blocks it.
        if (!AddFromTemplate(template))
            return new(null, DefaultEnhancementOutcome.TitleConflict, title);

        var added = Prompts.FirstOrDefault(p => p.SeedKey == seedKey);
        return added != null
            ? new(added.Id, DefaultEnhancementOutcome.Added, title)
            : new(null, DefaultEnhancementOutcome.TitleConflict, title); // defensive; should not happen
    }

    /// <summary>
    /// Get templates that haven't been added yet: no prompt has a matching title OR SeedKey (so a renamed
    /// seeded default doesn't re-offer its template and create a duplicate SeedKey — UPD-4).
    /// Translation is always there: a user can have one per language (ENH-14).
    /// </summary>
    public TemplatePrompt[] GetAvailableTemplates()
    {
        var allTitles = Prompts.Select(p => p.Title).ToHashSet();
        var allSeedKeys = Prompts.Where(p => !string.IsNullOrEmpty(p.SeedKey)).Select(p => p.SeedKey!).ToHashSet();
        return
        [
            .. PromptTemplates.All.Where(t => !allTitles.Contains(t.Title) && !allSeedKeys.Contains(t.Key)
                && (ImageGenerationOn || !t.IsImageGeneration)),
            PromptTemplates.Translation,
        ];
    }

    [RelayCommand]
    public void DeletePrompt(CustomPrompt prompt)
    {
        Prompts.Remove(prompt);
        SavePrompts();

        // Re-register hotkeys so the deleted prompt's hotkey is removed
        if (!string.IsNullOrEmpty(prompt.Hotkey))
            ((App)App.Current).RegisterPromptHotkeys();
    }

    [RelayCommand]
    public void SetActivePrompt(CustomPrompt prompt)
    {
        // Toggle: if already active, deactivate it; otherwise activate it and deactivate all others
        var wasActive = prompt.IsActive;
        foreach (var p in Prompts)
            p.IsActive = false;
        if (!wasActive)
            prompt.IsActive = true;
        SavePrompts();
    }

    /// <summary>
    /// Update the trigger words for a prompt.
    /// </summary>
    public void UpdateTriggerWords(CustomPrompt prompt, List<string> triggerWords)
    {
        prompt.TriggerWords = triggerWords;
        SavePrompts();
        // {Prompt}/{TriggerWords} carry user-authored text — both names are redacted in the
        // Sentry sub-logger + breadcrumb scrub (local file keeps detail). NOT the generic {Title}.
        Logger.Information("Trigger words updated: userTerm={Prompt} | {TriggerWords}",
            Helpers.LogValueSanitizer.SingleLine(prompt.Title), Helpers.LogValueSanitizer.SingleLine(string.Join(", ", triggerWords)));
    }

    /// <summary>
    /// Update prompt title and text (for editing).
    /// </summary>
    public void UpdatePrompt(CustomPrompt prompt, string title, string promptText)
    {
        prompt.Title = title;
        prompt.PromptText = promptText;
        SavePrompts();
    }

    /// <summary>Adds a personal copy of a built-in; with <paramref name="takeOver"/> the hotkey, active state and app modes move to it (PRM-11).</summary>
    public CustomPrompt CopyBuiltIn(CustomPrompt original, bool takeOver)
    {
        // A form left open over a page change holds an instance the list has since replaced.
        original = Prompts.FirstOrDefault(p => p.Id == original.Id) ?? original;
        var copy = BuiltInEnhancement.AddCopy(Prompts, original, takeOver);
        SavePrompts();
        if (takeOver)
        {
            // Links move after the prompts are stored, so an interruption leaves them on the original.
            _appModes?.RelinkEnhancement(original.Id, copy.Id);
            if (_settings.GetString(AppDefaults.LastActivePromptId, "") == original.Id)
                _settings.SetString(AppDefaults.LastActivePromptId, copy.Id);
            if (!string.IsNullOrEmpty(copy.Hotkey))
                ((App)App.Current).RegisterPromptHotkeys();
        }
        Logger.Information("Personal copy made of built-in {SeedKey}, takeOver={TakeOver}", original.SeedKey, takeOver);
        return copy;
    }

    /// <summary>Puts a built-in back to its shipped content, which also lets updates change it again (PRM-11).</summary>
    public void ResetToDefault(CustomPrompt prompt)
    {
        BuiltInEnhancement.Reset(prompt);
        SavePrompts();
        Logger.Information("Built-in {SeedKey} reset to default", prompt.SeedKey);
    }

    /// <summary>
    /// Fetch models for a specific provider (for the per-prompt provider override dialog).
    /// Returns a filtered list without touching the main AvailableModels collection.
    /// </summary>
    public async Task<List<string>> FetchModelsForProviderAsync(AIProvider provider, bool isImage)
    {
        try
        {
            // unfiltered: isImage — the text side asks for a filtered list so provider-metadata
            // curation (Mistral) runs inside the fetch; image discovery stays unfiltered and is
            // narrowed by ModelDisplayPolicy.ApplyDisplayPolicy inside the service (dated
            // snapshots only — previews are shown). This said "narrowed by ShouldShowImageModel
            // below"; there is no such narrowing below, and that helper has no production call
            // site at all. Corrected 2026-08-06 (weekly model review).
            // Display-ready from the service (ShowAllModels deliberately not honoured here — this
            // path is the per-prompt override dialog, where the user explicitly picked a provider).
            return await _enhancement.FetchAvailableModelsAsync(
                isImage ? Providers.ModelCatalogQuery.Image : Providers.ModelCatalogQuery.Text,
                showAll: false, providerOverride: provider);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to fetch models for provider {Provider}", provider);
            return new();
        }
    }

    /// <summary>
    /// Update the prompt type, provider override, model override, and image-generation knobs.
    /// </summary>
    public void UpdatePromptConfig(
        CustomPrompt prompt,
        bool isImageGeneration,
        string? providerOverride,
        string? modelOverride,
        string? imageAspect = null,
        string? imageSizeTier = null,
        bool askImageSize = false,
        string? imageQuality = null,
        string? imageThinking = null,
        string? imageFormat = null)
    {
        prompt.IsImageGeneration = isImageGeneration;
        prompt.ProviderOverride = string.IsNullOrWhiteSpace(providerOverride) ? null : providerOverride.Trim();
        prompt.ModelOverride = string.IsNullOrWhiteSpace(modelOverride) ? null : modelOverride.Trim();
        prompt.ImageAspect = isImageGeneration && !string.IsNullOrWhiteSpace(imageAspect) ? imageAspect.Trim() : null;
        prompt.ImageSizeTier = isImageGeneration && !string.IsNullOrWhiteSpace(imageSizeTier) ? imageSizeTier.Trim() : null;
        prompt.AskImageSize = isImageGeneration && askImageSize;
        prompt.ImageQuality = isImageGeneration && !string.IsNullOrWhiteSpace(imageQuality) ? imageQuality.Trim() : null;
        prompt.ImageThinking = isImageGeneration && !string.IsNullOrWhiteSpace(imageThinking) ? imageThinking.Trim() : null;
        prompt.ImageFormat = isImageGeneration && !string.IsNullOrWhiteSpace(imageFormat) ? imageFormat.Trim() : null;
        SavePrompts();
        Logger.Information("Prompt config updated: type={Type}, provider={Provider}, model={Model}, aspect={Aspect}, tier={Tier}, quality={Quality}, thinking={Thinking}, format={Format}, askOptions={Ask} userTerm={Prompt}",
            isImageGeneration ? "Image" : "Text",
            prompt.ProviderOverride ?? "(default)", prompt.ModelOverride ?? "(default)",
            prompt.ImageAspect ?? "(auto)", prompt.ImageSizeTier ?? "(auto)", prompt.ImageQuality ?? "(auto)",
            Helpers.ImageOptions.ThinkingForLog(prompt.ImageThinking),
            Helpers.ImageOptions.FormatForLog(prompt.ImageFormat), prompt.AskImageSize,
            Helpers.LogValueSanitizer.SingleLine(prompt.Title));
    }

    /// <summary>
    /// Update the hotkey for a prompt. Pass null or empty to clear.
    /// </summary>
    public void UpdateHotkey(CustomPrompt prompt, string? hotkey)
    {
        prompt.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey.Trim();
        SavePrompts();
        // Re-register all prompt hotkeys with HotkeyService
        ((App)App.Current).RegisterPromptHotkeys();
        Logger.Information("Hotkey updated: hotkey={Hotkey} userTerm={Prompt}",
            prompt.Hotkey ?? "(none)", Helpers.LogValueSanitizer.SingleLine(prompt.Title));
    }

    private void SavePrompts()
    {
        _enhancement.SavePrompts(Prompts.ToList());
        // The active prompt, or its provider or model override, may have changed.
        _enhancement.SyncOnThisPcResidency();
        OnPropertyChanged(nameof(ActiveTextProvider));
    }
}
