using System.Text;
using VoiceWink.Helpers;

namespace VoiceWink.Services.AppMode;

/// <summary>An app with an open window: the process name a rule matches, and the name to show (APM-6).</summary>
internal sealed record RunningApp(string ProcessName, string DisplayName);

/// <summary>APM-6: the apps a rule can be made for right now. Window titles are never read.</summary>
internal static class RunningAppList
{
    private const int MaxDisplayName = 40;
    private static readonly TimeSpan DisplayNameBudget = TimeSpan.FromSeconds(1.5);

    /// <summary>Slow (one process lookup per app): call it off the UI thread.</summary>
    internal static IReadOnlyList<RunningApp> List(IActiveWindowService names)
    {
        var pids = new HashSet<uint>();
        NativeInterop.EnumWindowsProc callback = (hWnd, _) =>
        {
            NativeInterop.GetWindowThreadProcessId(hWnd, out var pid);
            // Own windows go first: reading their title length waits for the UI thread. By PID, as a development launch runs as "dotnet".
            if (pid != 0 && pid != (uint)Environment.ProcessId
                && NativeInterop.IsWindowVisible(hWnd)
                && NativeInterop.GetWindowTextLength(hWnd) > 0
                && IsPickable(ClassOf(hWnd), CloakOf(hWnd)))
                pids.Add(pid);
            return true;
        };
        NativeInterop.EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        return Compose(pids, pid => names.GetProcessNameById((int)pid), PasteTargetName.ReadProcessDisplayName, DisplayNameBudget);
    }

    /// <summary>False for windows no rule can match (Windows' own frames around Store apps), the desktop, and windows their app hides.</summary>
    internal static bool IsPickable(string className, uint cloakMask) =>
        className is not ("ApplicationFrameWindow" or "Windows.UI.Core.CoreWindow" or "Progman" or "WorkerW")
        // A shell cloak stays in: that window is on another virtual desktop.
        && (cloakMask & NativeInterop.DWM_CLOAKED_APP) == 0;

    /// <summary>One entry per process name, sorted by the name shown.</summary>
    /// <param name="displayNameBudget">An app whose friendly name is not read by then shows its process name.</param>
    internal static IReadOnlyList<RunningApp> Compose(
        IEnumerable<uint> pids, Func<uint, string?> processName, Func<uint, string?> displayName, TimeSpan displayNameBudget)
    {
        var apps = new Dictionary<string, Task<string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in pids)
        {
            var name = processName(pid);
            // A comma separates patterns in the box, so such a name cannot be written as one.
            if (string.IsNullOrWhiteSpace(name) || name.Contains(',') || apps.ContainsKey(name)) continue;
            // In parallel, so one app on a slow drive cannot cost the others their names.
            apps[name] = Task.Run(() => displayName(pid));
        }
        Task.WaitAll(apps.Values.ToArray<Task>(), displayNameBudget);
        return apps
            .Select(a => new RunningApp(a.Key,
                (a.Value.IsCompletedSuccessfully ? UntrustedTextSanitizer.Sanitize(a.Value.Result, MaxDisplayName) : null)
                    ?? ShownProcessName(a.Key)))
            .OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>A process name as text to show; the raw one is only for matching and the patterns box.</summary>
    internal static string ShownProcessName(string processName) =>
        UntrustedTextSanitizer.Sanitize(processName, MaxDisplayName) ?? "?";

    /// <summary>The comma-separated patterns with <paramref name="processName"/> added, unless it is already there.</summary>
    internal static string AddTo(string patterns, string processName)
    {
        var all = patterns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!all.Contains(processName, StringComparer.OrdinalIgnoreCase)) all.Add(processName);
        return string.Join(", ", all);
    }

    private static string ClassOf(IntPtr hWnd)
    {
        var name = new StringBuilder(256);
        return NativeInterop.GetClassName(hWnd, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    private static uint CloakOf(IntPtr hWnd) =>
        NativeInterop.DwmGetWindowAttribute(hWnd, NativeInterop.DWMWA_CLOAKED, out var mask, sizeof(uint)) == 0 ? mask : 0;
}
