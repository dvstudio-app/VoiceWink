using VoiceWink.Services.System;

namespace VoiceWink.Helpers;

/// <summary>
/// UPD-3c: the one-shot "show the window after an update restart" rule, extracted so the
/// read/consume split is unit-testable without launching WinUI (same pure-helper pattern as
/// <see cref="MiniRecorderRecreateGate"/> / <c>UpdateScheduleDecision</c>).
///
/// <para>An attended update restart (the "Apply &amp; restart" button) persists
/// <see cref="AppDefaults.ShowWindowAfterUpdateRestart"/> right before the graceful
/// quit-for-update, and the NEXT launch overrides the StartMinimized preference once so the
/// user gets visible confirmation (the What's-new dialog). UPD-18: an AUTOMATIC restart persists
/// <see cref="AppDefaults.StartHiddenAfterUpdateRestart"/> instead, so the relaunch goes to the
/// tray rather than over the user's work. Both are READ early (to compute launch visibility) but
/// CONSUMED only when the onboarded post-legal path actually proceeds — a legal decline/exit must
/// preserve the one-shot for the next accepted launch.</para>
/// </summary>
internal static class UpdateRestartVisibility
{
    /// <summary>Reads the show one-shot WITHOUT consuming it — safe before the legal gate.</summary>
    public static bool ReadShowAfterUpdate(SettingsService settings) =>
        settings.GetBool(AppDefaults.ShowWindowAfterUpdateRestart, false);

    /// <summary>UPD-18: reads the hidden one-shot WITHOUT consuming it.</summary>
    public static bool ReadStartHiddenAfterUpdate(SettingsService settings) =>
        settings.GetBool(AppDefaults.StartHiddenAfterUpdateRestart, false);

    /// <summary>
    /// Effective start-minimized INTENT for this launch: the user's preference, overridden by
    /// either one-shot; show wins over hidden because it is only written by a restart the user asked
    /// for. Intent, not actual visibility — the tray-not-ready fallback can leave the window visible
    /// independently.
    /// </summary>
    public static bool StartMinimizedIntent(bool startMinimizedSetting, bool showAfterUpdate, bool hiddenAfterUpdate) =>
        !showAfterUpdate && (startMinimizedSetting || hiddenAfterUpdate);

    /// <summary>
    /// Writes the one-shot for an update restart (not flushed): attended shows the window, unattended
    /// starts hidden (UPD-18). Each write clears the other so a stale one-shot cannot win.
    /// </summary>
    public static void MarkUpdateRestart(SettingsService settings, bool attended)
    {
        settings.SetBool(AppDefaults.ShowWindowAfterUpdateRestart, attended);
        settings.SetBool(AppDefaults.StartHiddenAfterUpdateRestart, !attended);
    }

    /// <summary>
    /// Consumes both one-shots. Call ONLY when the onboarded post-legal launch path is
    /// proceeding to the gated runtime services (clear-on-use): clearing any earlier would
    /// burn the confirmation on a launch that never got to show it.
    /// </summary>
    public static void ConsumeShowAfterUpdate(SettingsService settings)
    {
        if (settings.GetBool(AppDefaults.ShowWindowAfterUpdateRestart, false))
            settings.SetBool(AppDefaults.ShowWindowAfterUpdateRestart, false);
        if (settings.GetBool(AppDefaults.StartHiddenAfterUpdateRestart, false))
            settings.SetBool(AppDefaults.StartHiddenAfterUpdateRestart, false);
    }
}
