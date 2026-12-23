using VoiceWink.Services.Transcription;

namespace VoiceWink.Helpers;

/// <summary>PILL-12: passes a long dictation's decode progress to the recorder pill, once per whole percent.</summary>
public sealed class DictationDecodeProgress
{
    /// <summary>Shorter recordings show the clock alone.</summary>
    internal const double MinAudioSeconds = 120;

    private volatile Reporter? _current; // set on the UI thread, read on the decode's

    /// <summary>The share of the audio decoded so far, 0..1; raised on the decode's thread.</summary>
    public event Action<double>? Changed;

    /// <summary>A reporter for the decode about to start, or null when the engine reports nothing or the recording is short.</summary>
    internal IProgress<double>? Begin(ITranscriptionService transcriber, double? audioSeconds)
        => _current = transcriber is IProgressReportingTranscriber && audioSeconds > MinAudioSeconds ? new Reporter(this) : null;

    private sealed class Reporter(DictationDecodeProgress owner) : IProgress<double>
    {
        private int _lastPercent = -1;

        public void Report(double value)
        {
            var percent = FileTranscriptionStatus.Percent(value);
            // An earlier decode still winding down must not write its figure on the next one.
            if (!ReferenceEquals(owner._current, this) || percent == _lastPercent)
                return;
            _lastPercent = percent;
            owner.Changed?.Invoke(value);
        }
    }
}