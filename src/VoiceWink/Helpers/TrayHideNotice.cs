using VoiceWink.Services.System;

namespace VoiceWink.Helpers;

/// <summary>UI-54: the tray tooltip and the one notification shown the first time the user hides the main window to the tray.</summary>
public sealed class TrayHideNotice
{
    public const string Title = "VoiceWink";

    private readonly SettingsService _settings;
    private readonly Func<DictationReadiness>? _readiness;
    private readonly Services.DictationReadinessService? _service;

    /// <param name="readiness">UI-53: the status Home shows, so the tooltip gives the same answer; null keeps the hotkey line.</param>
    internal TrayHideNotice(SettingsService settings, Func<DictationReadiness>? readiness = null)
    {
        _settings = settings;
        _readiness = readiness;
    }

    /// <summary>UI-53: the app's notice, following the readiness service once <see cref="Follow"/> runs.</summary>
    internal TrayHideNotice(SettingsService settings, Services.DictationReadinessService service)
        : this(settings, () => service.Current) => _service = service;

    /// <summary>UI-53: keeps the tooltip on Home's status and shows the one ready notice through whichever tray icon is current; call once, at tray setup.</summary>
    internal void Follow(Func<H.NotifyIcon.TaskbarIcon?> trayIcon, Microsoft.UI.Dispatching.DispatcherQueue queue)
    {
        if (_service is not { } service) return;
        service.Changed += () => queue.TryEnqueue(() =>
        {
            if (trayIcon() is not { } icon) return;
            try
            {
                icon.ToolTipText = ToolTip();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Tray tooltip update failed");
            }
            // shortcut: a dead hotkey seen while the icon's add is still retried gets no notice (the tooltip still says it), upgrade if a log shows that case.
            if (!icon.IsCreated) return;
            try
            {
                if (TryShowHotkeyDead(message => icon.ShowNotification(Title, message)))
                    Serilog.Log.Information("Dead hotkey notice shown");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Dead hotkey notice failed");
            }
        });
        service.ReadyNoticeDue += () => queue.TryEnqueue(() =>
        {
            // UI-26: while the icon's add is still being retried the notice stays due for a later refresh.
            if (trayIcon() is not { IsCreated: true } icon) return;
            try
            {
                if (service.TryShowReadyNotice(message => icon.ShowNotification(Title, message)))
                    Serilog.Log.Information("Ready notice shown");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Ready notice failed");
            }
        });
        service.Start();
    }

    /// <summary>The recording hotkey the hook uses: the stored binding, or Right Alt when it does not parse (HotkeyService's fallback).</summary>
    public static string RecordingHotkey(SettingsService settings)
    {
        var stored = settings.GetString(AppDefaults.HotkeyModifier, "RightAlt");
        return HotkeyBinding.TryParse(stored, out var binding, out _) ? binding.Canonical : "RightAlt";
    }

    internal static string ToolTipFor(string canonicalHotkey) =>
        $"VoiceWink — press {HotkeyKeyDisplay.Describe(canonicalHotkey)} to dictate";

    internal static string MessageFor(string canonicalHotkey) =>
        $"VoiceWink keeps running here. Press {HotkeyKeyDisplay.Describe(canonicalHotkey)} to dictate.";

    public string ToolTip() => _readiness is null
        ? ToolTipFor(RecordingHotkey(_settings))
        : DictationReadiness.TrayToolTip(_readiness(), RecordingHotkey(_settings));

    private int _hotkeyDeadShown;

    /// <summary>HKY-21: the one tray notice per run while the hotkey is dead; marked shown before <paramref name="show"/>, so a failed show is not retried on every change.</summary>
    internal bool TryShowHotkeyDead(Action<string> show)
    {
        if (_readiness?.Invoke().Fix != ReadinessFix.Restart || Interlocked.Exchange(ref _hotkeyDeadShown, 1) != 0) return false;
        show(DictationReadiness.HotkeyDeadText);
        return true;
    }

    /// <summary>Shows the notice through <paramref name="show"/> unless it was shown before; marked shown only after <paramref name="show"/> returns, so a throw leaves it for the next hide.</summary>
    public bool TryShowFirstHide(Action<string> show)
    {
        if (_settings.GetBool(AppDefaults.TrayHideNoticeShown)) return false;
        show(MessageFor(RecordingHotkey(_settings)));
        _settings.SetBool(AppDefaults.TrayHideNoticeShown, true);
        return true;
    }
}
