using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Helpers;

/// <summary>UI-58: where one dictation's audio and text go, as the Models page's Active Model tag.</summary>
internal static class DataRouteTag
{
    /// <summary>One step's destination; a null <paramref name="SentTo"/> means this PC.</summary>
    internal readonly record struct Route(string? SentTo)
    {
        internal static Route ThisPc => new(null);
    }

    /// <summary>The tag's text; null while either route is undecided.</summary>
    /// <param name="speech">Null when no usable speech model is chosen.</param>
    /// <param name="text">Ignored while AI enhancement is off; null when it is on but cannot run.</param>
    internal static string? Compose(Route? speech, bool aiOn, Route? text)
    {
        if (speech is not { } audio || (aiOn && text is null))
            return null;
        if (!aiOn)
            return audio.SentTo is { } to ? $"Audio is sent to {to}" : "Audio stays on this PC";

        var words = text!.Value.SentTo;
        return (audio.SentTo, words) switch
        {
            (null, null) => "Audio and text stay on this PC",
            (null, { } t) => $"Audio stays on this PC · Text is sent to {t}",
            ({ } a, null) => $"Audio is sent to {a} · Text stays on this PC",
            ({ } a, { } t) when string.Equals(a, t, StringComparison.Ordinal) => $"Audio and text are sent to {a}",
            ({ } a, { } t) => $"Audio is sent to {a} · Text is sent to {t}",
        };
    }

    /// <summary>Where the AI text goes; null while the prompt that will run cannot clean a dictation.</summary>
    /// <param name="model">The model that will run, the prompt's own before the provider's.</param>
    /// <param name="localServerRemoteHost">The Local server's host when it is not this PC, else null.</param>
    // shortcut: an image prompt reads as undecided, upgrade when the tag should name image providers.
    internal static Route? Text(PromptRoute route, TextReadiness readiness, AIProvider globalProvider, string? model, string? localServerRemoteHost)
    {
        if (route.IsImage || readiness != TextReadiness.Ready)
            return null;
        return (route.ProviderOverride ?? globalProvider) switch
        {
            AIProvider.OnThisPc => Route.ThisPc,
            AIProvider.LocalServer => new Route(LocalServerSentTo(model, localServerRemoteHost)),
            var provider => new Route(AIProviderDisplay.Label(provider)),
        };
    }

    /// <summary>UI-71: where the Local server's text goes, null for this PC; Ollama on this PC runs a cloud model on its own servers.</summary>
    internal static string? LocalServerSentTo(string? model, string? remoteHost)
        => remoteHost ?? (LocalOnlyMode.IsForwardedName(model ?? "") ? "Ollama's cloud" : null);
}
