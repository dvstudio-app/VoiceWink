using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.Transcription.Clients;

namespace VoiceWink.Helpers;

/// <summary>TRN-114: a dictation over its provider's upload limit, refused before the upload; Message is the pill sentence.</summary>
internal sealed class RecordingTooLongException(ModelProvider provider)
    : InvalidOperationException($"Too long for {provider}. Retry with another model.");

/// <summary>TRN-114: the upload size limits of the cloud transcription providers, for dictation and Audio Transcribe.</summary>
internal static class CloudUploadLimit
{
    /// <summary>What an upload grows by per second: 16 kHz, 16-bit, mono as FLAC, at the worst ratio measured on speech, 65% (TRN-20).</summary>
    private const long UploadBytesPerSecond = 20_800;

    /// <summary>The provider's upload limit in MB; 0 when none is known or the model is local.</summary>
    internal static int LimitMB(ModelProvider provider) => provider switch
    {
        ModelProvider.Groq => 25,
        ModelProvider.OpenAI => 25,
        ModelProvider.Deepgram => 2000,
        ModelProvider.ElevenLabs => 3000,
        _ => 0,
    };

    internal static bool Exceeds(ModelProvider provider, long bytes)
        => LimitMB(provider) is > 0 and var limit && bytes > limit * 1024L * 1024L;

    /// <summary>Refuses a recording the model's provider would reject for its size; a local model has no limit.</summary>
    internal static void ThrowIfTooLong(string modelName, long bytes)
    {
        if (ProviderOf(modelName) is { } provider && Exceeds(provider, bytes))
            throw new RecordingTooLongException(provider);
    }

    /// <summary>The same refusal on the size this recording really uploads at (TRN-20).</summary>
    internal static async Task ThrowIfTooLongAsync(string modelName, string wavPath, CancellationToken ct)
    {
        if (ProviderOf(modelName) is { } provider)
            ThrowIfTooLong(modelName, await UploadBytesAsync(provider, wavPath, ct).ConfigureAwait(false));
    }

    /// <summary>The bytes this file uploads as; it is compressed to find out only when the WAV itself is over the limit.</summary>
    internal static async Task<long> UploadBytesAsync(ModelProvider provider, string wavPath, CancellationToken ct)
    {
        var wavBytes = new FileInfo(wavPath).Length;
        if (!Exceeds(provider, wavBytes)) return wavBytes;
        var (audio, _) = await CloudUploadAudio.OpenAsync(wavPath, ct).ConfigureAwait(false);
        using (audio)
            return audio.Headers.ContentLength ?? wavBytes;
    }

    /// <summary>Whether a recording this long may already be past the limit of the model it goes to.</summary>
    internal static bool IsPast(string modelName, TimeSpan recorded)
        => ProviderOf(modelName) is { } provider && Exceeds(provider, (long)(recorded.TotalSeconds * UploadBytesPerSecond));

    private static ModelProvider? ProviderOf(string modelName)
    {
        var name = CloudModels.Canonicalize(modelName);
        return CloudModels.Models.FirstOrDefault(m => m.Name == name)?.Provider;
    }
}
