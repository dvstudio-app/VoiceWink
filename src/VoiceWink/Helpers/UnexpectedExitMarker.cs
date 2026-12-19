using System.Globalization;
using System.IO;
using Serilog;

namespace VoiceWink.Helpers;

/// <summary>REL-67: a marker written at start and cleared on every deliberate exit; one left behind means the previous session ended unexpectedly.</summary>
/// <remarks>shortcut: a crash before Serilog exists (the start of <c>App()</c>) leaves no marker, upgrade if startup crashes show up in the field.</remarks>
public sealed class UnexpectedExitMarker
{
    public const string RunningFileName = "session-running.txt";
    public const string NoticeFileName = "unexpected-exit.txt";

    private static ILogger Logger => Log.ForContext<UnexpectedExitMarker>();

    private readonly string _runningPath;
    private readonly string _noticePath;
    private readonly int _pid;
    private volatile bool _crashed;

    public UnexpectedExitMarker(string rootDir, int pid)
    {
        _runningPath = Path.Combine(rootDir, RunningFileName);
        _noticePath = Path.Combine(rootDir, NoticeFileName);
        _pid = pid;
    }

    /// <summary>Once, under the single-instance mutex: records the notice when the previous session left its marker, then writes this one's.</summary>
    public bool Start()
    {
        var previousEndedUnexpectedly = false;
        try
        {
            if (File.Exists(_runningPath))
            {
                File.WriteAllText(_noticePath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                previousEndedUnexpectedly = true;
            }
        }
        catch (Exception ex)
        {
            // Keeps the previous marker, so the next start can still record the notice.
            Logger.Warning(ex, "REL-67: could not record the unexpected-exit notice");
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_runningPath)!);
            File.WriteAllText(_runningPath, _pid.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not write the running marker"); }

        return previousEndedUnexpectedly;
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

    /// <summary>Called by the crash handlers, so an exit event raised after them leaves the marker.</summary>
    public void NoteCrash() => _crashed = true;

    public bool HasPendingNotice
    {
        get
        {
            try { return File.Exists(_noticePath); }
            catch { return false; }
        }
    }

    public void DismissNotice()
    {
        try { File.Delete(_noticePath); }
        catch (Exception ex) { Logger.Warning(ex, "REL-67: could not remove the unexpected-exit notice"); }
    }
}
