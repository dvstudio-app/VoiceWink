using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.AIEnhancement.LocalEngine;
using VoiceWink.Services.Audio;
using VoiceWink.Services.Input;
using VoiceWink.Services.Licensing;
using VoiceWink.Services.Transcription;
using SettingsService = VoiceWink.Services.System.SettingsService;
using ApiKeyManager = VoiceWink.Services.System.ApiKeyManager;

namespace VoiceWink.Services;

/// <summary>UI-53: reads what dictation needs and keeps the one status Home and the tray show.</summary>
public sealed class DictationReadinessService : IDisposable
{
    private static ILogger Logger => Log.ForContext<DictationReadinessService>();
    private static readonly TimeSpan MicrophoneBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RecheckPeriod = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DeviceChangeDebounce = TimeSpan.FromMilliseconds(500);

    private readonly SettingsService _settings;
    private readonly ApiKeyManager _apiKeys;
    private readonly TranscriptionServiceRegistry _registry;
    private readonly ModelDownloadManager _downloads;
    private readonly AudioDeviceManager _devices;
    private readonly LicenseService _license;
    private readonly HotkeyService _hotkeys;
    private readonly AIEnhancementService _enhancement;
    private readonly LocalModelStore _localModels;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Timer _recheck;
    private readonly Timer _deviceDebounce;
    private Audio.CaptureDeviceChangeWatcher? _deviceWatcher;

    private MicrophoneCheck _microphone = MicrophoneCheck.Unknown;
    private bool _microphoneRead;
    private IReadOnlyList<AudioDeviceInfo>? _microphones;
    private bool _noticeArmed;
    private int _noticeDue;
    private int _disposed;
    private DictationReadiness _current = DictationReadiness.Ready;
    private string _downloadSet = "";
    private int _hookReadyLogged;

    public DictationReadinessService(SettingsService settings, ApiKeyManager apiKeys,
        TranscriptionServiceRegistry registry, ModelDownloadManager downloads, AudioDeviceManager devices,
        LicenseService license, HotkeyService hotkeys, AIEnhancementService enhancement, LocalModelStore localModels)
    {
        _settings = settings;
        _apiKeys = apiKeys;
        _registry = registry;
        _downloads = downloads;
        _devices = devices;
        _license = license;
        _hotkeys = hotkeys;
        _enhancement = enhancement;
        _localModels = localModels;

        BackgroundDownloads.Instance.Changed += OnDownloadsChanged;
        _apiKeys.KeyChanged += OnKeyChanged;
        _hotkeys.HookEnabled += OnHookEnabled;
        _hotkeys.HookDied += OnHookChanged;
        _hotkeys.RecordingHotkeyChanged += OnRecordingHotkeyChanged;
        // UI-53: a lost hook, a licence change or a settings switch raises nothing, so the tray re-reads on a clock.
        // UI-53b: without device notifications the clock recounts microphones itself.
        _recheck = new Timer(_ => _ = RefreshAsync(devicesChanged: _deviceWatcher is { IsListening: false }), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        // UI-53b: a burst of endpoint notifications becomes one fresh device count.
        _deviceDebounce = new Timer(_ => _ = RefreshAsync(includeMicrophone: true, devicesChanged: true),
            null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The last computed status; until the first refresh it is Ready, which Home shows as the pipeline's own text.</summary>
    internal DictationReadiness Current => Volatile.Read(ref _current);

    /// <summary>Raised on any thread when <see cref="Current"/> or the recording hotkey changes.</summary>
    internal event Action? Changed;

    /// <summary>UI-55: the last device list read, or null when none could be.</summary>
    internal IReadOnlyList<AudioDeviceInfo>? Microphones => Volatile.Read(ref _microphones);

    /// <summary>Raised on any thread after <see cref="Microphones"/> is read again.</summary>
    internal event Action? MicrophonesRead;

    /// <summary>Raised on any thread once the first speech model has arrived and everything else is ready.</summary>
    internal event Action? ReadyNoticeDue;

    /// <summary>Starts the clock that re-reads every check; called once the gated runtime starts.</summary>
    internal void Start()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _recheck.Change(RecheckPeriod, RecheckPeriod);
        // UI-53b: a microphone disabled or unplugged while the app runs must move Home off Ready.
        _deviceWatcher ??= Audio.CaptureDeviceChangeWatcher.Start(
            () => _deviceDebounce.Change(DeviceChangeDebounce, Timeout.InfiniteTimeSpan));
        _ = RefreshAsync(includeMicrophone: true);
    }

    /// <summary>Reads every check again off the calling thread. The microphone is read the first time, after a read that failed, when <paramref name="includeMicrophone"/> asks and it was not last seen present, and after a device change, since enumerating devices logs.</summary>
    internal Task RefreshAsync(bool includeMicrophone = false, bool devicesChanged = false) =>
        Volatile.Read(ref _disposed) != 0 ? Task.CompletedTask
            : Task.Run(() => RefreshCoreAsync(includeMicrophone, devicesChanged));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        BackgroundDownloads.Instance.Changed -= OnDownloadsChanged;
        _apiKeys.KeyChanged -= OnKeyChanged;
        _hotkeys.HookEnabled -= OnHookEnabled;
        _hotkeys.HookDied -= OnHookChanged;
        _hotkeys.RecordingHotkeyChanged -= OnRecordingHotkeyChanged;
        _deviceWatcher?.Dispose();
        _deviceDebounce.Dispose();
        _recheck.Dispose();
    }

    private void OnKeyChanged(string provider) => _ = RefreshAsync();

    private void OnHookEnabled()
    {
        // LNC-2: the first hook start only; the clock is read here, the line is written off the hook thread.
        if (Interlocked.Exchange(ref _hookReadyLogged, 1) == 0)
        {
            var now = DateTime.UtcNow;
            _ = Task.Run(() =>
            {
                if (HookBudget.ElapsedMs(HookBudget.ProcessStartUtc(), now) is { } ms)
                    Logger.Information("Hotkey ready {ElapsedMs} ms after process start", ms);
            });
        }
        OnHookChanged();
    }

    private void OnHookChanged() => _ = RefreshAsync();

    // UI-65: the tray tooltip names the hotkey; the status itself is unchanged, so a refresh would raise nothing.
    private void OnRecordingHotkeyChanged() => Changed?.Invoke();

    private async Task RefreshCoreAsync(bool includeMicrophone, bool devicesChanged)
    {
        try
        {
            await _refreshGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_microphoneRead || _microphone == MicrophoneCheck.Unknown || devicesChanged
                    || (includeMicrophone && _microphone != MicrophoneCheck.Ok))
                {
                    // Publish what is already known, so Home never shows the placeholder while devices enumerate.
                    var early = Read(out _, out _);
                    if (DictationReadiness.ShowsBeforeMicrophone(early))
                        Publish(early);
                    _microphone = await ReadMicrophoneAsync(fresh: devicesChanged).ConfigureAwait(false);
                    _microphoneRead = true;
                    MicrophonesRead?.Invoke();
                }
                var result = Read(out var facts, out var anyLocal);
                if (StepNotice(_settings, ref _noticeArmed, facts.SpeechModel, result.IsReady, anyLocal))
                    Volatile.Write(ref _noticeDue, 1);
                Publish(result);
            }
            finally
            {
                _refreshGate.Release();
            }
            if (Volatile.Read(ref _noticeDue) == 1)
                ReadyNoticeDue?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Dictation readiness refresh failed");
        }
    }

    private DictationReadiness Read(out DictationFacts facts, out bool anyLocal)
    {
        facts = new DictationFacts(ReadLicence(), ReadSpeechModel(_settings, _registry, _downloads, out var provider, out var engineCause, out anyLocal), provider,
            _microphone, DictationReadiness.ShortcutOf(_hotkeys.IsHookRunning, _hotkeys.IsHookDead), ReadRewrite(), engineCause);
        return DictationReadiness.Decide(facts);
    }

    private void Publish(DictationReadiness result)
    {
        if (Equals(Interlocked.Exchange(ref _current, result), result)) return;
        Logger.Information("Dictation readiness: {Status}", result.IsReady ? "ready" : result.Text);
        Changed?.Invoke();
    }

    /// <summary>Shows the ready notice through <paramref name="show"/> once; marked shown before the call, so a failed show is not retried on every refresh.</summary>
    internal bool TryShowReadyNotice(Action<string> show)
    {
        // UI-53b: a notice that came due while the tray was unavailable waits until dictation is ready again.
        if (!Current.IsReady || Interlocked.Exchange(ref _noticeDue, 0) == 0 || _settings.GetBool(AppDefaults.ReadyNoticeShown)) return false;
        _settings.SetBool(AppDefaults.ReadyNoticeShown, true);
        show(DictationReadiness.ReadyNotice(TrayHideNotice.RecordingHotkey(_settings)));
        return true;
    }

    // Changed also fires on every progress tick; only a download starting, ending or stopping can move the status.
    private void OnDownloadsChanged()
    {
        var set = string.Join("|", BackgroundDownloads.Instance.Snapshot().Select(r => r.Stopped ? r.Key + "!" : r.Key));
        if (Interlocked.Exchange(ref _downloadSet, set) != set)
            _ = RefreshAsync();
    }

    /// <summary>Moves the ready notice one step; true when it is due now.</summary>
    internal static bool StepNotice(SettingsService settings, ref bool armed, SpeechModelCheck model, bool ready, bool anyLocalModel)
    {
        if (settings.GetBool(AppDefaults.ReadyNoticeShown)) return false;
        switch (DictationReadiness.NextNoticeStep(armed, model, ready, anyLocalModel))
        {
            case ReadyNoticeStep.Arm: armed = true; return false;
            case ReadyNoticeStep.MarkShown: settings.SetBool(AppDefaults.ReadyNoticeShown, true); return false;
            case ReadyNoticeStep.Show: return true;
            default: return false;
        }
    }

    private LicenceCheck ReadLicence()
    {
        try
        {
            return LicenseService.IsRecordingBlocked(_license.GetCachedSnapshot().Status) ? LicenceCheck.Blocked : LicenceCheck.Ok;
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Dictation readiness: licence read failed");
            return LicenceCheck.Unknown;
        }
    }

    // shortcut: an engine that passes its build and processor check but fails when started (blocked, crashing) still counts as ready, upgrade if a user sees Ready for such a model (UI-68).
    internal static SpeechModelCheck ReadSpeechModel(SettingsService settings, TranscriptionServiceRegistry registry,
        ModelDownloadManager downloads, out string? cloudProvider, out ParakeetUnavailableCause? engineCause, out bool anyLocal)
    {
        cloudProvider = null;
        engineCause = null;
        anyLocal = false;
        try
        {
            var installed = InstalledCatalogModels.Known(downloads.GetDownloadedModels());
            anyLocal = installed.Count > 0;
            var selected = CloudModels.Canonicalize(
                settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel));
            if (CloudModels.Models.FirstOrDefault(m => m.Name == selected) is { } cloud)
            {
                cloudProvider = cloud.Provider.ToString();
                return LocalOnlyMode.IsOn(settings) ? SpeechModelCheck.LocalOnly : registry.HasKeyFor(cloud.Provider) ? SpeechModelCheck.Ok : SpeechModelCheck.NoKey;
            }
            // UI-68: before the download check, as the hotkey press asks it: a download cannot repair an engine.
            if (registry.LocalRuntimeFor(selected) is { IsAvailable: false } engine)
            {
                engineCause = engine.StaticUnavailableCause;
                return SpeechModelCheck.EngineUnavailable;
            }
            if (RunnableTranscriptionModels.Preselect(installed, selected) is not null)
                return SpeechModelCheck.Ok;
            var name = ParakeetCatalog.CanonicalName(selected);
            return BackgroundDownloads.Instance.Snapshot()
                .Any(r => !r.Stopped && ModelDiskReconciliation.IsSameModel(ParakeetCatalog.CanonicalName(r.Key), name))
                ? SpeechModelCheck.Downloading : SpeechModelCheck.NotDownloaded;
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Dictation readiness: speech model read failed");
            return SpeechModelCheck.Unknown;
        }
    }

    private async Task<MicrophoneCheck> ReadMicrophoneAsync(bool fresh)
    {
        try
        {
            // After a change, a joined in-flight scan could return the list from before it (AUD-20).
            var devices = await (fresh ? _devices.RefreshDevicesFreshAsync() : _devices.RefreshDevicesAsync())
                .WaitAsync(MicrophoneBudget).ConfigureAwait(false);
            Volatile.Write(ref _microphones, _devices.LastEnumerationFailed ? null : devices);
            return DictationReadiness.MicrophoneOf(devices.Count, _devices.LastEnumerationFailed);
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Dictation readiness: microphone read failed or timed out");
            Volatile.Write(ref _microphones, null);
            return MicrophoneCheck.Unknown;
        }
    }

    private RewriteCheck ReadRewrite()
    {
        try
        {
            if (!_enhancement.IsEnabled) return RewriteCheck.Off;
            // The route the active prompt runs, so a provider or model override and an image prompt are judged as dictation runs them.
            var route = PromptThatWillRun.Route(_enhancement, _settings, viewModelIsEnabled: true);
            if (_enhancement.IsBlockedByLocalOnly(route))
                return RewriteCheck.LocalOnly;
            return DictationReadiness.RewriteOf(TextModelReadiness.OfRoute(route, _enhancement.SelectedProvider,
                    p => SetupAiFinish.FactsOf(_settings, q => _apiKeys.GetApiKey(q.ToString().ToLowerInvariant()), _enhancement.RequiresApiKey, p),
                    OnThisPcAvailability.IsOffered, _localModels.IsInstalled, out _));
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Dictation readiness: AI enhancement read failed");
            return RewriteCheck.Unknown;
        }
    }
}
