using NAudio.Wave;
using Serilog;

namespace VoiceWink.Helpers;

/// <summary>TRN-123: finds a long silent end of a recording, over which Groq's Whisper writes words nobody said.</summary>
internal static class SilentTail
{
    private static ILogger Logger => Log.ForContext(typeof(SilentTail));

    /// <summary>Each block is judged alone, so loud speech before it cannot hide a quiet ending.</summary>
    internal const int BlockSeconds = 5;

    /// <summary>No extra text was measured with silent ends shorter than this.</summary>
    internal const int MinSilentBlocks = 2;

    /// <summary>Silence that stays after the last block that is not silent.</summary>
    internal const int KeepSeconds = 1;

    /// <summary>The detectors alone miss loud unclear speech, and loudness alone misses whispering, so a silent block needs both.</summary>
    internal const double MaxLevelDbfs = -60;

    private const int BytesPerSecond = 32_000;
    private const int BlockBytes = BlockSeconds * BytesPerSecond;
    private const int WindowSamples = 1_600;

    // shortcut: only a silent END is found; silence at the start or in the middle is still uploaded, cut it too if words appear there.
    /// <summary>How many bytes of audio to keep, or null to keep the whole recording, which is also the answer to any doubt.</summary>
    internal static async Task<long?> FindKeepBytesAsync(
        string wavPath, Func<byte[], CancellationToken, Task<bool>> hearsNothing, CancellationToken ct)
    {
        try
        {
            using var wav = new WaveFileReader(wavPath);
            if (wav.WaveFormat is not { Encoding: WaveFormatEncoding.Pcm, SampleRate: 16000, BitsPerSample: 16, Channels: 1 })
                return null;

            var end = wav.Length & ~1L;
            var silentBlocks = 0;
            var pcm = new byte[BlockBytes];
            if (end < BlockBytes * MinSilentBlocks) return null;
            while (true)
            {
                // The first block may overlap the one after it, so it is judged at full length too.
                var start = Math.Max(0, end - BlockBytes);
                wav.Position = start;
                wav.ReadExactly(pcm);
                if (!IsQuiet(pcm) || !await hearsNothing(ToWav(pcm, wav.WaveFormat), ct).ConfigureAwait(false)) break;
                // Silent throughout: the user may be retrying a take the detectors cannot hear.
                if (start == 0) return null;
                end = start;
                silentBlocks++;
            }

            if (silentBlocks < MinSilentBlocks) return null;

            var keep = end + KeepSeconds * BytesPerSecond;
            Logger.Information("Silent end left out of the upload: {CutSeconds} of {TotalSeconds} s",
                (wav.Length - keep) / BytesPerSecond, wav.Length / BytesPerSecond);
            return keep;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Warning("Looking for a silent end failed ({ErrorType}); uploading the whole recording", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Whether the loudest 100 ms is at or under <see cref="MaxLevelDbfs"/>.</summary>
    internal static bool IsQuiet(ReadOnlySpan<byte> pcm)
    {
        var samples = global::System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        var maxMeanSquare = Math.Pow(10, MaxLevelDbfs / 10) * 32768.0 * 32768.0;
        for (var start = 0; start < samples.Length; start += WindowSamples)
        {
            var window = samples.Slice(start, Math.Min(WindowSamples, samples.Length - start));
            double sum = 0;
            foreach (var s in window) sum += (double)s * s;
            if (sum / window.Length > maxMeanSquare) return false;
        }
        return true;
    }

    private static byte[] ToWav(byte[] pcm, WaveFormat format)
    {
        var bytes = new MemoryStream(pcm.Length + 64);
        using (var writer = new WaveFileWriter(bytes, format)) writer.Write(pcm, 0, pcm.Length);
        return bytes.ToArray();
    }
}
