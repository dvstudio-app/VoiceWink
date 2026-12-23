using VoiceWink.Services.Licensing;
using VoiceWink.Services.System;

namespace VoiceWink.Helpers;

/// <summary>LIC-45: tells a user who works from the hotkey and the tray how long the free trial has left, and that it has ended.</summary>
/// <param name="snapshot">The licence status, the remaining time and the ended flag from one clock sample (<c>LicenseService.GetCachedSnapshot</c>).</param>
internal sealed class TrialReminder(
    SettingsService settings, Func<(LicenseStatus Status, TimeSpan? TrialRemaining, bool TrialEnded)> snapshot)
{
    /// <summary>The reminder stage due now: 1 in the last 48 hours, 2 in the last 24, 0 when nothing is due or that stage was shown.</summary>
    internal static int DueStage(LicenseStatus status, TimeSpan? remaining, int shownStage)
    {
        if (status != LicenseStatus.FirstRunGrace || remaining is not { } left
            || left <= TimeSpan.Zero || left > TimeSpan.FromHours(48)) return 0;
        var stage = left <= TimeSpan.FromHours(24) ? 2 : 1;
        return stage > shownStage ? stage : 0;
    }

    /// <summary>Shows the due line through <paramref name="show"/>; a false from it leaves the stage for the next clean dictation.</summary>
    internal bool TryShow(Func<string, bool> show)
    {
        var (status, remaining, _) = snapshot();
        var stage = DueStage(status, remaining, settings.GetInt(AppDefaults.TrialReminderStage));
        if (stage == 0 || !show(TryoutWindowCopy.FormatLeft(remaining!.Value))) return false;
        settings.SetInt(AppDefaults.TrialReminderStage, stage);
        return true;
    }

    /// <summary>The tray menu's trial line, the same decision as Home's.</summary>
    internal HomeTrialLine MenuLine()
    {
        var (status, remaining, ended) = snapshot();
        return HomeTrialLine.Resolve(status, remaining, ended);
    }

    private bool _hidden;

    /// <summary>The main window was hidden to the tray, so its next showing counts as opening VoiceWink.</summary>
    internal void HiddenToTray() => _hidden = true;

    /// <summary>Call when the window is on screen: true once per hide, when the trial has ended; a hide is used up either way, so an open window is never moved to another page.</summary>
    internal bool OpensOnLicensePage()
    {
        if (!_hidden) return false;
        _hidden = false;
        return MenuLine().Kind == HomeTrialLineKind.Ended;
    }
}
