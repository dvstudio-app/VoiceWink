using System.Globalization;
using System.IO;
using System.Management;

namespace VoiceWink.Helpers;

/// <summary>REL-76: asks the Windows Application log whether this program crashed or hung; a forced stop or a Windows crash leaves no such entry.</summary>
/// <remarks>shortcut: with Windows Error Reporting off a native crash leaves no entry, and a development build matches any dotnet.exe crash, upgrade if either shows up in the field.</remarks>
internal static class WindowsCrashLog
{
    /// <summary>The first crash or hang of this program since then, or null. Reads the whole log, so seconds: never on the UI thread.</summary>
    internal static string? Find(DateTime sinceUtc)
    {
        var program = Path.GetFileName(Environment.ProcessPath) ?? "";
        using var searcher = new ManagementObjectSearcher(Query(sinceUtc));
        using var events = searcher.Get();
        foreach (var entry in events)
        {
            using (entry)
            {
                if (Describe(entry["SourceName"] as string, entry["InsertionStrings"] as string[], program) is { } cause)
                    return cause;
            }
        }
        return null;
    }

    /// <summary>The bound is whole seconds in UTC, as the log keeps its times: a fraction would skip a crash in the start's own second.</summary>
    internal static string Query(DateTime sinceUtc) =>
        "SELECT SourceName, InsertionStrings FROM Win32_NTLogEvent WHERE Logfile = 'Application'"
        + " AND ((SourceName = 'Application Error' AND EventCode = 1000) OR (SourceName = 'Application Hang' AND EventCode = 1002))"
        + $" AND TimeGenerated >= '{sinceUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.000000+000'";

    /// <summary>What an entry says about this program: the failing module, code and offset, "hang", or null when it is another program's.</summary>
    internal static string? Describe(string? source, string[]? values, string program)
    {
        if (values is not { Length: > 0 } || !string.Equals(values[0], program, StringComparison.OrdinalIgnoreCase)) return null;
        if (source == "Application Hang") return "hang";
        return values.Length > 7 ? $"crash in {values[3]}, code {values[6]}, offset {values[7]}" : "crash";
    }
}
