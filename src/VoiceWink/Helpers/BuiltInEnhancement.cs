using VoiceWink.Models;

namespace VoiceWink.Helpers;

/// <summary>Personal copies of built-in enhancements, and their way back to the shipped version (PRM-11).</summary>
internal static class BuiltInEnhancement
{
    /// <summary>A built-in that updates still change: the moment to offer a copy instead of an edit.</summary>
    internal static bool IsUntouched(CustomPrompt prompt) =>
        TemplateOf(prompt, PromptTemplates.All) is { } template && SameContent(prompt, template);

    /// <summary>A built-in the user changed.</summary>
    internal static bool CanReset(CustomPrompt prompt) =>
        TemplateOf(prompt, PromptTemplates.Extended) is { } template && !SameContent(prompt, template);

    /// <summary>Puts back exactly what an update would write; Id, hotkey and active state stay, and so does the model unless the type changes back.</summary>
    internal static void Reset(CustomPrompt prompt)
    {
        if (TemplateOf(prompt, PromptTemplates.Extended) is not { } template) return;
        var shipped = DefaultsManifest.ContentOf(template);
        // A model chosen for the other type cannot run this one.
        if (prompt.IsImageGeneration != shipped.IsImageGeneration) prompt.ProviderOverride = prompt.ModelOverride = null;
        prompt.Title = shipped.Title;
        prompt.PromptText = shipped.PromptText;
        prompt.Icon = shipped.Icon;
        prompt.Description = shipped.Description;
        prompt.TriggerWords = [.. shipped.TriggerWords];
        prompt.IsImageGeneration = shipped.IsImageGeneration;
        prompt.AskImageSize = shipped.AskImageSize;
    }

    /// <summary>Adds a personal copy to <paramref name="prompts"/>; with <paramref name="takeOver"/> it runs wherever the original did.</summary>
    internal static CustomPrompt AddCopy(IList<CustomPrompt> prompts, CustomPrompt original, bool takeOver)
    {
        var copy = original.Clone();
        copy.Id = Guid.NewGuid().ToString();
        copy.SeedKey = null;
        copy.CopiedFromSeedKey = original.SeedKey;
        copy.IsPredefined = false;
        copy.Title = UniqueTitle(original.Title, prompts);
        copy.DateCreated = DateTime.UtcNow;
        if (!takeOver)
        {
            copy.IsActive = false;
            copy.Hotkey = null;
            copy.TriggerWords = [];
            prompts.Add(copy);
            return copy;
        }

        original.IsActive = false;
        original.Hotkey = null;
        // The original keeps its trigger words (clearing them would end its updates), and the first match in the list runs.
        var firstRival = prompts.TakeWhile(p => p != original && !SharesTrigger(p, copy)).Count();
        prompts.Insert(firstRival, copy);
        return copy;
    }

    private static bool SharesTrigger(CustomPrompt a, CustomPrompt b) =>
        a.TriggerWords.Select(CanonicalTrigger).Intersect(b.TriggerWords.Select(CanonicalTrigger)).Any();

    /// <summary>A trigger word as the matcher compares it: case, spacing and punctuation do not count (PRM-4).</summary>
    internal static string CanonicalTrigger(string word) =>
        string.Join(' ', TriggerEchoGate.TokenizeSpans(word).Select(t => t.Token));

    /// <summary>The enhancements users already had when they were given a shipped phrase (ENH-50).</summary>
    internal static readonly TemplatePrompt[] GivenPhrases = [PromptTemplates.Chat, PromptTemplates.Email, PromptTemplates.CodingAgent];

    /// <summary>A shipped phrase given to an enhancement users already had: every other trigger word wins over it (ENH-50).</summary>
    internal static bool Yields(CustomPrompt prompt, string word) =>
        TemplateOf(prompt, GivenPhrases) is { } template
        && template.DefaultTriggerWords.Any(w => CanonicalTrigger(w) == CanonicalTrigger(word));

    /// <summary>The enhancement a trigger word runs when <paramref name="current"/> has it too, as PromptDetectionService decides it (ENH-50).</summary>
    internal static CustomPrompt RunsFor(string word, CustomPrompt current, IEnumerable<CustomPrompt> prompts)
    {
        var canonical = CanonicalTrigger(word);
        var sharing = prompts.Where(p => p.Id == current.Id || p.TriggerWords.Any(w => CanonicalTrigger(w) == canonical)).ToList();
        return sharing.FirstOrDefault(p => !Yields(p, word)) ?? sharing.FirstOrDefault() ?? current;
    }

    private static string UniqueTitle(string title, IEnumerable<CustomPrompt> prompts)
    {
        var taken = prompts.Select(p => p.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = $"{title} (copy)";
        for (var n = 2; taken.Contains(candidate); n++) candidate = $"{title} (copy {n})";
        return candidate;
    }

    private static TemplatePrompt? TemplateOf(CustomPrompt prompt, TemplatePrompt[] templates) =>
        string.IsNullOrEmpty(prompt.SeedKey) ? null : templates.FirstOrDefault(t => t.Key == prompt.SeedKey);

    private static bool SameContent(CustomPrompt prompt, TemplatePrompt template) =>
        DefaultsManifest.Matches(DefaultsManifest.ContentOf(prompt), DefaultsManifest.Hash(DefaultsManifest.ContentOf(template)));
}
