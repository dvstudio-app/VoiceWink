using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Helpers;

/// <summary>
/// The names <see cref="Services.System.ApiKeyManager"/> stores keys under. Text enhancement and
/// transcription share <c>apikey_{provider}</c>; image generation has its own <c>apikey_image_{provider}</c> (ENH-47).
/// </summary>
public static class ApiKeySlots
{
    /// <summary>Prefix of every image-generation slot name.</summary>
    public const string ImagePrefix = "image_";

    /// <summary>The slot text enhancement (and transcription, for the shared providers) reads.</summary>
    public static string Text(AIProvider provider) => provider.ToString().ToLowerInvariant();

    /// <summary>The slot image generation reads.</summary>
    public static string Image(AIProvider provider) => ImagePrefix + Text(provider);

    /// <summary>The slot a request reads: the image slot for image generation, the text slot otherwise.</summary>
    public static string For(AIProvider provider, bool forImage) => forImage ? Image(provider) : Text(provider);

    /// <summary>
    /// The AI provider a slot name belongs to, for either kind. False for a transcription-only
    /// provider such as "deepgram". Case-insensitive, because every caller passes lowercase.
    /// </summary>
    public static bool TryParseProvider(string slot, out AIProvider provider, out bool isImage)
    {
        isImage = slot.StartsWith(ImagePrefix, StringComparison.OrdinalIgnoreCase);
        var name = isImage ? slot[ImagePrefix.Length..] : slot;
        provider = default;
        // A leading letter keeps a numeric name such as "3" from parsing as an enum value.
        return name.Length > 0 && char.IsLetter(name[0])
            && Enum.TryParse(name, ignoreCase: true, out provider) && Enum.IsDefined(provider);
    }

    /// <summary>
    /// The providers that generate images, which own an image slot. Pinned to the provider
    /// registry by <c>ApiKeySlotsTests</c>.
    /// </summary>
    public static IReadOnlyList<AIProvider> ImageProviders { get; } =
        [AIProvider.OpenAI, AIProvider.Gemini, AIProvider.OpenRouter];

    /// <summary>
    /// Settings key recording that the one-time copy of shared keys into the image slots ran. App-managed,
    /// not in <see cref="AppDefaults.Defaults"/>, so export, import and reset never touch it.
    /// </summary>
    public const string SplitDoneSetting = "imageApiKeysSplit";
}
