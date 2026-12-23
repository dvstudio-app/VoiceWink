using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http.Headers;
using NAudio.MediaFoundation;
using NAudio.Wave;
using Serilog;

namespace VoiceWink.Services.Transcription.Clients;

/// <summary>TRN-20: the audio a cloud client uploads, as lossless FLAC, or the WAV itself when it cannot be compressed.</summary>
internal static class CloudUploadAudio
{
    private static ILogger Logger => Log.ForContext(typeof(CloudUploadAudio));

    /// <summary>MFTranscodeContainerType_FLAC (mfapi.h), which NAudio does not define.</summary>
    private static readonly Guid FlacContainer = new("31344aa3-05a9-42b5-901b-8e9d4257f75e");

    // shortcut: FLAC is held in memory, so a longer WAV (about 4.7 hours) goes up uncompressed; encode to a file if such uploads matter.
    private const long MaxWavBytes = 512L * 1024 * 1024;

    /// <summary>Opens the upload for one attempt; the content owns its stream, and the file name's extension matches its format.</summary>
    internal static async Task<(StreamContent Content, string FileName)> OpenAsync(
        string wavPath, CancellationToken ct, long? keepBytes = null)
    {
        // shortcut: only the FLAC honours keepBytes (TRN-123), a WAV goes up whole; trim it too if many PCs cannot make FLAC.
        var flac = await Task.Run(() => TryEncodeFlac(() => new WaveFileReader(wavPath), ct, keepBytes), ct).ConfigureAwait(false);
        var stream = flac ?? (Stream)new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(flac != null ? "audio/flac" : "audio/wav");
        // OpenAI and Groq tell the format from the file name.
        return (content, Path.ChangeExtension(Path.GetFileName(wavPath), flac != null ? ".flac" : ".wav"));
    }

    internal static MemoryStream? TryEncodeFlac(Func<WaveStream> openWav, CancellationToken ct, long? keepBytes = null)
    {
        var flac = new MemoryStream();
        try
        {
            var clock = Stopwatch.StartNew();
            using var wav = openWav();
            var format = wav.WaveFormat;
            if (format is not { Encoding: WaveFormatEncoding.Pcm, SampleRate: 16000, BitsPerSample: 16, Channels: 1 }
                || wav.Length is 0 or > MaxWavBytes)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }

            var length = Math.Min(wav.Length, keepBytes ?? wav.Length);
            MediaFoundationApi.Startup();
            // A large read buffer: the encoder waits a fixed time per buffer, so small ones make long files slow.
            using (var encoder = new MediaFoundationEncoder(FlacType(format)) { DefaultReadBufferSize = 1 << 20 })
                encoder.Encode(flac, new StoppableProvider(wav, length, ct), FlacContainer);
            ct.ThrowIfCancellationRequested();

            if (TotalSamples(flac) != length / format.BlockAlign || flac.Length >= wav.Length)
            {
                Logger.Warning("FLAC upload not used ({FlacBytes} bytes from {WavBytes}); sending WAV", flac.Length, length);
                return null;
            }

            flac.Position = 0;
            Logger.Information("Cloud upload compressed: {WavBytes} to {FlacBytes} bytes in {ElapsedMs} ms",
                length, flac.Length, clock.ElapsedMilliseconds);
            return flac;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A cancel before the first read gives the encoder no audio, which it reports as an error.
            ct.ThrowIfCancellationRequested();
            // Windows N has no Media Foundation; a bigger upload beats a failed dictation.
            Logger.Warning("FLAC encoding failed ({ErrorType}, 0x{HResult:X8}); sending WAV", ex.GetType().Name, ex.HResult);
            return null;
        }
    }

    /// <summary>Built by hand: the encoder takes 16 kHz mono but does not list it, so NAudio's SelectMediaType finds nothing.</summary>
    private static MediaType FlacType(WaveFormat format)
    {
        var type = MediaFoundationApi.CreateMediaType();
        type.SetGUID(MediaFoundationAttributes.MF_MT_MAJOR_TYPE, MediaTypes.MFMediaType_Audio);
        type.SetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, AudioSubtypes.MFAudioFormat_FLAC);
        type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_SAMPLES_PER_SECOND, format.SampleRate);
        type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_NUM_CHANNELS, format.Channels);
        type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_BITS_PER_SAMPLE, format.BitsPerSample);
        return new MediaType(type);
    }

    /// <summary>The length the FLAC header declares, in samples; 0 means unknown, which some decoders refuse.</summary>
    internal static long TotalSamples(MemoryStream flac)
    {
        // "fLaC", a 4-byte block header, then STREAMINFO: the 36-bit count ends 18 bytes into it.
        var header = flac.GetBuffer().AsSpan(0, (int)Math.Min(flac.Length, 26));
        if (header.Length < 26 || !header.StartsWith("fLaC"u8)) return 0;
        return ((long)(header[21] & 0x0F) << 32) | BinaryPrimitives.ReadUInt32BigEndian(header[22..]);
    }

    /// <summary>Ends the audio after <paramref name="length"/> bytes, or early on a cancel or a failed read: an exception thrown into the encoder hangs its release (TRN-20).</summary>
    private sealed class StoppableProvider(IWaveProvider source, long length, CancellationToken ct) : IWaveProvider
    {
        private long _left = length;

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            if (ct.IsCancellationRequested) return 0;
            try
            {
                var read = source.Read(buffer, offset, (int)Math.Min(count, _left));
                _left -= read;
                return read;
            }
            catch (Exception ex)
            {
                // The FLAC is then too short, and the sample count check sends the WAV.
                Logger.Warning("Reading the recording to compress it failed ({ErrorType})", ex.GetType().Name);
                return 0;
            }
        }
    }
}
