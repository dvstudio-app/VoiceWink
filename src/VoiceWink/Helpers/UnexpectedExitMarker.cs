using System.Globalization;
using System.IO;
using Serilog;

namespace VoiceWink.Helpers;

/// <summary>REL-67: a marker written at start and cleared on every deliberate exit. REL-76: one left behind is a crash only with evidence; a forced stop or a Windows crash leaves it too.</summary>
/// <remarks>shortcut: a crash before Serilog exists (the start of <c>App()</c>) leaves no marker, upgrade if startup crashes show up in the field.</remarks>
public sealed class UnexpectedExitMarker
{
    public const string RunningFileName = "session-running.txt";
    public const string NoticeFileName = "unexpected-exit.txt";
    private const string CrashPrefix = "crash ";

    private static ILogger Logger => Log.ForContext<UnexpectedExitMarker>();

    private readonly string _runningPath;
    private readonly string _noticePath;
    private readonly int _pid;
    private volatile bool _crashed;
    private volatile bool _dismissed;

    public UnexpectedExitMarker(string rootDir, int pid)
    {
        _runningPath = Path.Combine(rootDir, RunningFileName);
        _noticePath = Path.Combine(rootDir, NoticeFileName);
        _pid = pid;
    }

    /// <summary>Once, under the single-instance mutex: writes this session's marker and returns when the previous session started, if it left its own.</summary>
    public DateTime? Start()
    {
        DateTime? previousStartUtc = null;
        try
        {
            if (File.Exists(_runningPath)) previousStartUtc = File.GetLastWriteTimeUtc(_runningPath);
        }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not read the previous running marker"); }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_runningPath)!);
            File.WriteAllText(_runningPath, _pid.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not write the running marker"); }

        return previousStartUtc;
    }

    /// <summary>REL-76: after a marker was left behind, records the notice only when Windows logged a crash or hang of VoiceWink since then.</summary>
    /// <remarks>shortcut: quitting before the lookup ends forgets that crash, upgrade if one goes missing in the field.</remarks>
    public void CheckForCrash(DateTime previousStartUtc, Func<DateTime, string?> findCrash)
    {
        try
        {
            if (findCrash(previousStartUtc) is { } cause)
            {
                Logger.Warning("The previous VoiceWink session stopped working: {Cause}", cause);
                // The crashed run's own notice can be dismissed before this seconds-long lookup ends.
                if (!_dismissed) RecordNotice();
            }
            else Logger.Information("The previous VoiceWink session did not close normally; Windows logged no crash of it");
        }
        catch (Exception ex) { Logger.Warning(ex, "REL-76: could not check whether the previous session crashed"); }
    }

    private void RecordNotice()
    {
        try { File.WriteAllText(_noticePath, CrashPrefix + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)); }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not record the unexpected-exit notice"); }
    }

    /// <summary>A deliberate exit: deletes the marker only when it is this process's (a restart's successor keeps its own), never after <see cref="NoteCrash"/>.</summary>
    public void ClearRunning()
    {
        if (_crashed) return;
        try
        {
            if (!File.Exists(_runningPath)) return;
            var owner = File.ReadAllText(_runningPath).Trim();
            if (owner == _pid.ToString(CultureInfo.InvariantCulture))
                File.Delete(_runningPath);
        }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not clear the running marker"); }
    }

    /// <summary>Called by the crash handlers: they are evidence of their own, and an exit event raised after them leaves the marker.</summary>
    public void NoteCrash()
    {
        _crashed = true;
        RecordNotice();
    }

    /// <summary>REL-76: a file without the prefix is an older version's, written without evidence of a crash.</summary>
    public bool HasPendingNotice
    {
        get
        {
            try { return File.Exists(_noticePath) && File.ReadAllText(_noticePath).StartsWith(CrashPrefix, StringComparison.Ordinal); }
            catch { return false; }
        }
    }

    public void DismissNotice()
    {
        _dismissed = true;
        try { File.Delete(_noticePath); }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not remove the unexpected-exit notice"); }
    }
}
