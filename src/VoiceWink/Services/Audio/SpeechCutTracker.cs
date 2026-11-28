using Serilog;
using VoiceWink.Helpers;

namespace VoiceWink.Services.Audio;

/// <summary>
/// AUD-51: keeps <see cref="SpeechCutHistory"/> in settings and says when the Home notice about speech cut-outs is due.
/// </summary>
public sealed class SpeechCutTracker
{
    private static ILogger Logger => Log.ForContext<SpeechCutTracker>();

    private readonly System.SettingsService _settings;
    private readonly object _gate = new();
    private SpeechCutHistory? _history;

    public SpeechCutTracker(System.SettingsService settings) => _settings = settings;

    /// <summary>Raised after any change, on the thread that made it.</summary>
    public event Action? Changed;

    /// <summary>The notice to show now, or null.</summary>
    public SpeechCutNotice? Current
    {
        get
        {
            try { lock (_gate) return Load().Notice; }
            catch (Exception ex)
            {
                Logger.Debug("Speech cut history read failed ({Error})", ex.GetType().Name);
                return null;
            }
        }
    }

    /// <summary>Counts one finished dictation; never throws.</summary>
    public void Record(string? deviceTag, double seconds, int cutRuns) =>
        Update(h =>
        {
            var before = h.Notice;
            if (!h.Record(deviceTag, seconds, cutRuns)) return false;
            if (before is null && h.Notice is { } due)
                Logger.Information("Speech cut notice due: {Cuts} of the last {Dictations} dictations had a cut (dev={DeviceTag})",
                    due.Cuts, due.Dictations, deviceTag);
            return true;
        }, "record");

    /// <summary>The notice's close button.</summary>
    public void Dismiss() => Update(h => h.Dismiss(), "dismiss");

    /// <summary>A microphone test found no cut-outs on this microphone.</summary>
    public void TestPassed(string? deviceTag) => Update(h => h.TestPassed(deviceTag), "test passed");

    private void Update(Func<SpeechCutHistory, bool> change, string what)
    {
        bool changed;
        try
        {
            lock (_gate)
            {
                var history = Load();
                changed = change(history);
                if (changed) _settings.SetString(AppDefaults.SpeechCutHistory, history.Serialize());
            }
        }
        catch (Exception ex)
        {
            Logger.Debug("Speech cut history {What} failed ({Error})", what, ex.GetType().Name);
            return;
        }
        if (!changed) return;
        try { Changed?.Invoke(); }
        catch (Exception ex) { Logger.Debug("Speech cut history listener threw ({Error})", ex.GetType().Name); }
    }

    private SpeechCutHistory Load() =>
        _history ??= SpeechCutHistory.Parse(_settings.GetString(AppDefaults.SpeechCutHistory, ""));
}
