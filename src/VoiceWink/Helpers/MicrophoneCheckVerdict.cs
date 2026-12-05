namespace VoiceWink.Helpers;

/// <summary>What one microphone test found (AUD-50).</summary>
internal enum MicrophoneCheckKind
{
    /// <summary>No audio arrived: the microphone could not be opened, or it delivered nothing.</summary>
    CaptureFailed,
    /// <summary>Every sample was an exact zero, for at least the digital-silence evidence bound (AUD-56).</summary>
    NoSound,
    /// <summary>At least one stretch of speech was replaced by exact zeros.</summary>
    SpeechCut,
    /// <summary>Too little speech was heard to say anything.</summary>
    NotEnoughSpeech,
    /// <summary>Speech was heard, at a low level.</summary>
    Quiet,
    /// <summary>Enough speech was heard and no cut was measured.</summary>
    NoCutsFound,
}

/// <summary>One test's verdict and the numbers behind it (AUD-50).</summary>
internal readonly record struct MicrophoneCheckResult(
    MicrophoneCheckKind Kind,
    int CutRuns,
    int EdgeRuns,
    double ActiveRmsDbfs,
    double SpeechSeconds,
    double Seconds);

/// <summary>Counts speech heard so far, in 100 ms windows at or above the activity floor (AUD-50).</summary>
internal sealed class SpeechSecondsCounter
{
    private readonly int _windowSamples;
    private readonly double _floorPower;
    private double _sumSquares;
    private int _fill;
    private int _activeWindows;

    internal SpeechSecondsCounter(int sampleRate)
    {
        _windowSamples = global::System.Math.Max(1, sampleRate / 10);
        _floorPower = global::System.Math.Pow(10.0, ZeroRunClassifier.ActivityFloorDbfs / 10.0);
    }

    internal double SpeechSeconds => _activeWindows / 10.0;

    internal void Add(float sample)
    {
        _sumSquares += (double)sample * sample;
        if (++_fill < _windowSamples) return;
        if (_sumSquares / _fill >= _floorPower) _activeWindows++;
        _sumSquares = 0;
        _fill = 0;
    }

    /// <summary>Adds 16-bit little-endian mono PCM, the capture converter's output.</summary>
    internal void AddPcm16(ReadOnlySpan<byte> pcm)
    {
        for (var i = 0; i + 1 < pcm.Length; i += 2)
            Add((short)(pcm[i] | (pcm[i + 1] << 8)) / 32768f);
    }
}

/// <summary>Turns one test's samples into a verdict; a warning needs a measured cut (AUD-50).</summary>
internal static class MicrophoneCheckVerdict
{
    /// <summary>Speech the test must hear before it may report that no cut was found.</summary>
    internal const double RequiredSpeechSeconds = 12; // AUD-53: 8 s missed about 1 affected microphone in 4

    /// <summary>The longest a test records.</summary>
    internal const int MaxSeconds = 30;

    /// <summary>Active level below which the microphone is reported as quiet.</summary>
    internal const double QuietDbfs = -50;

    /// <summary>Decodes 16-bit little-endian mono PCM the way the recording's zero-run scan reads it.</summary>
    internal static float[] DecodePcm16(ReadOnlySpan<byte> pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (short)(pcm[2 * i] | (pcm[2 * i + 1] << 8)) / 32768f;
        return samples;
    }

    internal static MicrophoneCheckResult Evaluate(float[] samples, int sampleRate)
    {
        if (samples.Length == 0 || sampleRate <= 0)
            return new MicrophoneCheckResult(MicrophoneCheckKind.CaptureFailed, 0, 0, WavLevelAnalyzer.SilenceSentinelDbfs, 0, 0);

        var seconds = samples.Length / (double)sampleRate;
        var counter = new SpeechSecondsCounter(sampleRate);
        var allZero = true;
        foreach (var s in samples)
        {
            if (s != 0f) allZero = false;
            counter.Add(s);
        }

        var levels = WavLevelAnalyzer.Measure(samples, sampleRate);
        var rms = levels?.ActiveRmsDbfs ?? WavLevelAnalyzer.SilenceSentinelDbfs;
        // AUD-56: zeros shorter than the evidence bound are an early stop, not a silent microphone (AUD-34's rule).
        if (allZero)
            return new MicrophoneCheckResult(
                seconds * 1000.0 >= DigitalSilenceVerdict.MinEvidenceMs
                    ? MicrophoneCheckKind.NoSound
                    : MicrophoneCheckKind.NotEnoughSpeech,
                0, 0, rms, 0, seconds);

        var runs = ZeroRunClassifier.Classify(samples, sampleRate);
        var speech = counter.SpeechSeconds;
        MicrophoneCheckKind kind;
        if (runs.SpeechCutRuns >= 1) kind = MicrophoneCheckKind.SpeechCut;
        else if (levels is null || speech < RequiredSpeechSeconds) kind = MicrophoneCheckKind.NotEnoughSpeech;
        else if (rms < QuietDbfs) kind = MicrophoneCheckKind.Quiet;
        else kind = MicrophoneCheckKind.NoCutsFound;

        return new MicrophoneCheckResult(kind, runs.SpeechCutRuns, runs.EdgeRuns, rms, speech, seconds);
    }
}
