namespace VoiceWink.Helpers;

/// <summary>
/// INS-6: how long a Velopack fast-callback hook may still wait on the runtime installer. Velopack's
/// timeout starts when Update.exe spawns the hook process, so the budget is measured from process start,
/// never from the moment the installer step begins. Pure managed code, safe in stage 1.
/// </summary>
internal static class HookBudget
{
    /// <summary>Velopack 0.0.1298 kills the install hook 30 s after it starts.</summary>
    internal const int InstallTimeoutMs = 30_000;

    /// <summary>Left for the last log line, the mutex release and Environment.Exit.</summary>
    internal const int InstallHeadroomMs = 5_000;

    /// <summary>Velopack 0.0.1298 kills the update hook 15 s after it starts.</summary>
    internal const int UpdateTimeoutMs = 15_000;

    internal const int UpdateHeadroomMs = 2_000;

    /// <summary>Below this the installer is not started: it would be killed with the hook mid-install.</summary>
    internal const int MinInstallerBudgetMs = 3_000;

    /// <summary>The time left for the installer wait; zero or less means none. An unknown start, or one
    /// in the future, counts as no time spent, which is the budget the hook had before INS-6.</summary>
    internal static int RemainingMs(int hookTimeoutMs, int headroomMs, global::System.DateTime? processStartUtc, global::System.DateTime nowUtc)
    {
        var elapsedMs = ElapsedMs(processStartUtc, nowUtc) ?? 0;
        return (int)global::System.Math.Max(int.MinValue, (long)hookTimeoutMs - headroomMs - elapsedMs);
    }

    /// <summary>Milliseconds since process start, clamped at zero; null when the start is unknown.</summary>
    internal static long? ElapsedMs(global::System.DateTime? processStartUtc, global::System.DateTime nowUtc)
    {
        if (processStartUtc is not { } start) return null;
        var ms = (long)(nowUtc - start).TotalMilliseconds;
        return ms < 0 ? 0 : ms;
    }

    /// <summary>This process's creation time in UTC, or null when Windows will not say.</summary>
    internal static global::System.DateTime? ProcessStartUtc()
    {
        try
        {
            using var self = global::System.Diagnostics.Process.GetCurrentProcess();
            return self.StartTime.ToUniversalTime();
        }
        catch
        {
            return null;
        }
    }
}
