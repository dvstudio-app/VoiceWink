namespace VoiceWink.Helpers;

/// <summary>The friendly app name of a captured paste target, for the pill's label (PILL-1) and the Retry form (PST-27); its process read also names the apps App Mode lists (APM-6).</summary>
internal static class PasteTargetName
{
    private static readonly TimeSpan ReadBudget = TimeSpan.FromMilliseconds(500);

    /// <summary>Null when the read is late, fails, or the window is gone or recycled: a late or wrong name is worse than none.</summary>
    internal static async Task<string?> ReadPasteTargetNameAsync(PasteTargetSnapshot captured)
    {
        // The read never throws, so abandoning a late one leaves no unobserved fault.
        var work = Task.Run(() => ReadProcessDisplayName(captured.Pid));
        if (await Task.WhenAny(work, Task.Delay(ReadBudget)).ConfigureAwait(false) != work)
            return null;

        var name = await work.ConfigureAwait(false);
        if (string.IsNullOrEmpty(name) || !NativeInterop.IsWindow(captured.Hwnd))
            return null;

        var tid = NativeInterop.GetWindowThreadProcessId(captured.Hwnd, out var pid);
        return pid == captured.Pid && tid == captured.ThreadId ? name : null;
    }

    /// <summary>
    /// Fail-soft process metadata read: FileDescription ("Windows Terminal")
    /// preferred, ProcessName fallback (MainModule access throws for elevated
    /// targets), null on any failure.
    /// </summary>
    internal static string? ReadProcessDisplayName(uint pid)
    {
        try
        {
            using var p = global::System.Diagnostics.Process.GetProcessById((int)pid);
            // Windows' own frame around a Store app: its name says nothing about the app inside (PST-27).
            if (p.ProcessName == "ApplicationFrameHost") return null;
            string? description = null;
            try { description = p.MainModule?.FileVersionInfo.FileDescription; }
            catch { /* elevated/protected target — fall back to ProcessName */ }
            return MiniRecorderTargetLabel.PickName(description, p.ProcessName);
        }
        catch
        {
            return null; // process exited / access denied
        }
    }
}
