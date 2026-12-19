using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.AIEnhancement.LocalEngine;

namespace VoiceWink.Helpers;

/// <summary>Why a provider and text model cannot clean a dictation, or <see cref="Ready"/>.</summary>
internal enum TextReadiness { Ready, NoKey, BadKey, NoModel, NotChat, NotInstalled, EngineUnavailable }

/// <summary>ONB-14: the one "can this provider and model clean text" rule, from stored state only; each check mirrors a refusal in the enhancement path.</summary>
internal static class TextModelReadiness
{
    /// <param name="key">Null = no stored key; otherwise <see cref="ApiKeyFormat.Validate"/>'s verdict.</param>
    internal static TextReadiness Of(bool requiresKey, ApiKeyFormatVerdict? key, string? model,
        bool builtIn, bool engineOffered, Func<string, bool> isInstalled)
        => builtIn && !engineOffered ? TextReadiness.EngineUnavailable
         : requiresKey && key is null ? TextReadiness.NoKey
         // A malformed stored key is refused on every provider, keyless ones included.
         : key is not null && key != ApiKeyFormatVerdict.Ok ? TextReadiness.BadKey
         : string.IsNullOrWhiteSpace(model) ? TextReadiness.NoModel
         // Only key-requiring providers get the chat-model check: a user server's ids are its own.
         : requiresKey && !ModelDisplayPolicy.IsChatModel(model) ? TextReadiness.NotChat
         : builtIn && !isInstalled(model) ? TextReadiness.NotInstalled
         : TextReadiness.Ready;

    /// <summary>ENH-48: the readiness of the model a prompt runs on, its own overrides before <paramref name="global"/>; an image prompt needs none.</summary>
    internal static TextReadiness OfRoute(PromptRoute route, AIProvider global, Func<AIProvider, ProviderTextFacts> facts,
        bool engineOffered, Func<string, bool> isInstalled, out string? model)
    {
        model = null;
        if (route.IsImage)
            return TextReadiness.Ready;
        var provider = route.ProviderOverride ?? global;
        var f = facts(provider);
        model = string.IsNullOrWhiteSpace(route.ModelOverride) ? f.Model : route.ModelOverride;
        return Of(f.RequiresKey, f.Key, model, provider == AIProvider.OnThisPc, engineOffered, isInstalled);
    }

    /// <summary>ENH-48: the built-in model the switch offers — the pick if installed, else an installed one, else the pick; null if none serves the prompt.</summary>
    internal static string? BuiltInOffer(PromptRoute route, string? pick, IReadOnlyList<string> installed, bool engineOffered)
    {
        if (!engineOffered)
            return null;
        var id = pick is not null && installed.Contains(pick) ? pick : installed.Count > 0 ? installed[0] : pick;
        return id is not null && SetupAiFinish.Serves(route, id) ? id : null;
    }

    /// <summary>ENH-48: the AI page's status line; null for an image prompt, which uses no text model.</summary>
    internal static string? StatusLine(PromptRoute route, TextReadiness readiness, string? model)
        => route.IsImage ? null
         : readiness == TextReadiness.Ready
            ? $"Ready: {(model is null ? null : LocalModelCatalog.Find(model)?.DisplayName) ?? model}"
            : "Needs a model";
}
