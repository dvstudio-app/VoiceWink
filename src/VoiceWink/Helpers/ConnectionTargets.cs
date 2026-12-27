using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.AIEnhancement.LocalEngine;
using VoiceWink.Services.Licensing;
using VoiceWink.Services.System;
using VoiceWink.Services.Transcription.Clients;
using VoiceWink.Services.Updates;

namespace VoiceWink.Helpers;

/// <summary>One address on the Check connection list: a host name, with its port only when that is not 443.</summary>
/// <param name="Tested">False for an address that is only named, for the IT team.</param>
internal sealed record ConnectionTarget(string Address, bool Tested);

/// <summary>NET-16: the addresses the current settings can reach, read from the definitions the requests themselves use.</summary>
internal static class ConnectionTargets
{
    /// <summary>Hugging Face sends a download on to a host of its own that depends on the region, so only its answer names it.</summary>
    internal const string HuggingFaceFiles = "*.hf.co";

    internal static IReadOnlyList<ConnectionTarget> For(SettingsService settings, Func<string, bool> hasKey)
    {
        var urls = new List<string>();
        if (!LocalOnlyMode.IsOn(settings))
        {
            urls.AddRange(Enum.GetValues<AIProvider>()
                .Where(p => hasKey(ApiKeySlots.Text(p)) || hasKey(ApiKeySlots.Image(p)))
                .Select(p => EnhancementUrl(p, settings)).OfType<string>());
            urls.AddRange(Enum.GetValues<ModelProvider>()
                .Where(p => hasKey(p.ToString().ToLowerInvariant()))
                .Select(TranscriptionUrl).OfType<string>());
        }
        urls.Add(LicenseService.DefaultBaseUrl);
        urls.Add(InstallSourceReporter.BuildUri("any").AbsoluteUri);

        // Privacy policy: Hugging Face is contacted only when a download from our own server fails, so it is named, never tested.
        var downloads = PredefinedModels.Models.Concat(LocalModelCatalog.All.Select(m => m.ToDownloadDescriptor())).ToList();
        urls.AddRange(downloads.SelectMany(m => (m.Files?.Select(f => f.Url) ?? []).Append(m.DownloadUrl)).OfType<string>());
        var fallbacks = downloads.SelectMany(m => (m.Files?.Select(f => f.FallbackUrl) ?? []).Append(m.FallbackUrl)).OfType<string>();

        return [
            .. urls.Select(AddressOf).Distinct().Select(a => new ConnectionTarget(a, Tested: true)),
            .. fallbacks.Select(AddressOf).Distinct().Append(HuggingFaceFiles).Select(a => new ConnectionTarget(a, Tested: false)),
        ];
    }

    /// <summary>Null for a provider on this PC or the user's own server, and for a stored address every request refuses.</summary>
    private static string? EnhancementUrl(AIProvider provider, SettingsService settings)
    {
        if (ProviderListLayout.IsLocal(provider)) return null;
        var custom = settings.GetString($"{AppDefaults.AiBaseUrlPrefix}{ApiKeySlots.Text(provider)}", "");
        try
        {
            var url = new AIProviderConfig { Provider = provider, BaseUrl = custom }.GetBaseUrl();
            return new Uri(url).IsLoopback ? null : url;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal static string? TranscriptionUrl(ModelProvider provider) => provider switch
    {
        ModelProvider.Groq => GroqClient.BaseUrl,
        ModelProvider.Deepgram => DeepgramClient.BaseUrl,
        ModelProvider.OpenAI => OpenAITranscriptionClient.BaseUrl,
        ModelProvider.ElevenLabs => ElevenLabsClient.BaseUrl,
        _ => null,
    };

    /// <summary>Host and any unusual port only: a stored address can hold a user name, a path or a query.</summary>
    private static string AddressOf(string url) => new Uri(url).Authority;
}
