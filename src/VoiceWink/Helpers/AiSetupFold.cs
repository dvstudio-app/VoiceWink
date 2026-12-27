namespace VoiceWink.Helpers;

/// <summary>ENH-52: what holds the AI page's model and key settings open: something only the user can settle, or a download to watch.</summary>
internal readonly record struct AiSetupFacts(bool TextModelMissing = false, bool RefusedByLocalOnly = false, bool TextFailed = false,
    bool ImageKeyMissing = false, bool ImageFailed = false, bool ProviderNotSaved = false, bool Downloading = false);

/// <summary>ENH-52: the AI page folds its model and key settings into one row once a model works.</summary>
internal static class AiSetupFold
{
    /// <summary>True while the settings must stay open.</summary>
    internal static bool NeedsUser(AiSetupFacts facts) => facts != default;

    /// <summary>The row's text naming the model in use; null when none can run.</summary>
    /// <param name="imageModel">The model an image prompt runs on.</param>
    internal static string? InUse(PromptRoute route, TextReadiness readiness, string? textModel, string? imageModel)
        => route.IsImage ? $"Ready: {imageModel}"
         : readiness == TextReadiness.Ready ? TextModelReadiness.StatusLine(route, readiness, textModel)
         : null;
}
