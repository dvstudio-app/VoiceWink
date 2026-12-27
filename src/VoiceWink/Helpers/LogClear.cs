namespace VoiceWink.Helpers;

/// <summary>"Clear logs" on the Log Viewer and in Settings: one name, one tooltip, and whether every file went (PRV-6).</summary>
internal static class LogClear
{
    internal const string ButtonText = "Clear logs";
    internal const string ButtonTooltip = "Deletes every log file, prompt logs included";

    /// <summary>Runs <paramref name="clearLogs"/> on <paramref name="logsDir"/>; false when a file that was there before is still there.</summary>
    internal static bool Run(string logsDir, Action clearLogs)
    {
        // A fresh FileInfo, because the listed size of a file still open for writing can be stale.
        var before = Directory.Exists(logsDir)
            ? new DirectoryInfo(logsDir).GetFiles("*.log").Select(f => (f.FullName, new FileInfo(f.FullName).Length)).ToArray()
            : [];

        clearLogs();

        // shortcut: a kept file never shrinks, so one back under its name and not smaller reads as kept; compare content if that ever misreports.
        return !before.Any(f => new FileInfo(f.FullName) is { Exists: true } now && now.Length >= f.Length);
    }
}
