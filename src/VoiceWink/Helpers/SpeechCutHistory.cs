using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoiceWink.Helpers;

/// <summary>AUD-51: the numbers the Home notice shows — speech cut in <see cref="Cuts"/> of the last <see cref="Dictations"/>.</summary>
public readonly record struct SpeechCutNotice(int Cuts, int Dictations);

/// <summary>
/// AUD-51: per microphone, whether each of its last dictations of 5 s or more had a speech cut-out; pure, stored as one setting.
/// </summary>
public sealed class SpeechCutHistory
{
    /// <summary>Dictations kept per microphone.</summary>
    public const int Window = 10;

    /// <summary>Cuts within <see cref="Window"/> that make the notice due.</summary>
    public const int NoticeAt = 3;

    /// <summary>Shorter dictations are not counted: too little speech to judge a microphone by.</summary>
    public const double MinSeconds = 5.0;

    // shortcut: oldest microphone dropped past this, its dismissal with it; widen if users swap more mics than this.
    internal const int MaxMicrophones = 8;

    private readonly List<Mic> _mics = new(); // least recently counted first

    private sealed class Mic
    {
        internal required string Tag;
        internal readonly List<bool> Cuts = new();
        internal bool Hidden;
        internal bool QuietSinceTest; // AUD-53: a passing test hides the notice until the next cut dictation
    }

    /// <summary>The microphone of the last counted dictation; the notice is about it alone.</summary>
    public string? LastTag { get; private set; }

    /// <summary>Counts one finished dictation; returns whether anything changed.</summary>
    public bool Record(string? tag, double seconds, int cutRuns)
    {
        if (!IsTag(tag) || double.IsNaN(seconds) || seconds < MinSeconds || cutRuns < 0) return false;
        var mic = Touch(tag!);
        mic.Cuts.Add(cutRuns > 0);
        if (cutRuns > 0) mic.QuietSinceTest = false;
        if (mic.Cuts.Count > Window) mic.Cuts.RemoveAt(0);
        LastTag = tag;
        return true;
    }

    /// <summary>The notice for the last counted microphone, or null when it is not due or was hidden.</summary>
    public SpeechCutNotice? Notice
    {
        get
        {
            var mic = Find(LastTag);
            if (mic is null || mic.Hidden || mic.QuietSinceTest) return null;
            var cuts = mic.Cuts.Count(c => c);
            return cuts >= NoticeAt ? new SpeechCutNotice(cuts, mic.Cuts.Count) : null;
        }
    }

    /// <summary>Hides the notice for the last counted microphone until a test passes on it.</summary>
    public bool Dismiss()
    {
        var mic = Find(LastTag);
        if (mic is null || mic.Hidden) return false;
        mic.Hidden = true;
        return true;
    }

    /// <summary>A passing test lifts the dismissal and hides the notice until the next cut dictation; the count stays (AUD-53).</summary>
    public bool TestPassed(string? tag)
    {
        var mic = Find(tag);
        if (mic is null || (!mic.Hidden && (mic.QuietSinceTest || !mic.Cuts.Contains(true)))) return false;
        mic.Hidden = false;
        mic.QuietSinceTest = true;
        return true;
    }

    public string Serialize() => JsonSerializer.Serialize(new Stored
    {
        Last = LastTag,
        Mics = _mics.Select(m => (StoredMic?)new StoredMic
        {
            Tag = m.Tag,
            Cuts = new string(m.Cuts.Select(c => c ? '1' : '0').ToArray()),
            Hidden = m.Hidden,
            QuietSinceTest = m.QuietSinceTest,
        }).ToList(),
    });

    /// <summary>Reads a stored value; anything unreadable gives an empty history.</summary>
    public static SpeechCutHistory Parse(string? json)
    {
        var history = new SpeechCutHistory();
        if (string.IsNullOrWhiteSpace(json)) return history;
        Stored? stored;
        try { stored = JsonSerializer.Deserialize<Stored>(json); }
        catch (JsonException) { return history; }
        if (stored?.Mics is null) return history;

        foreach (var m in stored.Mics.TakeLast(MaxMicrophones))
        {
            if (m is null || !IsTag(m.Tag) || history.Find(m.Tag) is not null) continue;
            var mic = new Mic { Tag = m.Tag!, Hidden = m.Hidden, QuietSinceTest = m.QuietSinceTest };
            foreach (var c in (m.Cuts ?? "").TakeLast(Window))
            {
                if (c is not ('0' or '1')) { mic.Cuts.Clear(); break; }
                mic.Cuts.Add(c == '1');
            }
            history._mics.Add(mic);
        }
        if (history.Find(stored.Last) is not null) history.LastTag = stored.Last;
        return history;
    }

    /// <summary>A capture-device tag: 8 lowercase hex, never the "unknown" sentinel.</summary>
    internal static bool IsTag(string? tag) =>
        tag is { Length: 8 } && tag.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private Mic? Find(string? tag) => tag is null ? null : _mics.FirstOrDefault(m => m.Tag == tag);

    private Mic Touch(string tag)
    {
        var mic = Find(tag);
        if (mic is not null) _mics.Remove(mic);
        else mic = new Mic { Tag = tag };
        _mics.Add(mic);
        if (_mics.Count > MaxMicrophones) _mics.RemoveAt(0);
        return mic;
    }

    private sealed class Stored
    {
        [JsonPropertyName("last")] public string? Last { get; set; }
        [JsonPropertyName("mics")] public List<StoredMic?>? Mics { get; set; }
    }

    private sealed class StoredMic
    {
        [JsonPropertyName("tag")] public string? Tag { get; set; }
        [JsonPropertyName("cuts")] public string? Cuts { get; set; }
        [JsonPropertyName("hidden")] public bool Hidden { get; set; }
        [JsonPropertyName("quietSinceTest")] public bool QuietSinceTest { get; set; }
    }
}
