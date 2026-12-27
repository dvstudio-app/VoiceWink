namespace VoiceWink.Helpers;

/// <summary>REL-60 the one list of failures that are a provider's or the network's, not a defect of ours.</summary>
internal static class ProviderFailure
{
    /// <summary>True: log Warning without a stack, so no Sentry event. A cancel is not in the list; a site that counts one as noise adds it itself.</summary>
    public static bool IsNoise(Exception ex) =>
        ex is HttpRequestException or InvalidOperationException or TimeoutException
            or InvalidApiKeyFormatException;
}
