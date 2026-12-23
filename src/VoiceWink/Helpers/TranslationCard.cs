using System.Text.RegularExpressions;
using VoiceWink.Models;

namespace VoiceWink.Helpers;

/// <summary>What goes with a translation enhancement's language: its name, description and trigger phrase (ENH-14).</summary>
internal static class TranslationCard
{
    /// <summary>The shipped name and trigger phrase for a language.</summary>
    internal static string PhraseFor(string language) =>
        language == TranslationPrompt.ShippedChinese ? PromptTemplates.TranslateChinese.Title : $"Translate to {language}";

    /// <summary>The default name for a language, numbered when another card has it.</summary>
    internal static string TitleFor(string language, IEnumerable<string> takenTitles)
    {
        var taken = takenTitles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var title = PhraseFor(language);
        for (var n = 2; taken.Contains(title); n++) title = $"{PhraseFor(language)} ({n})";
        return title;
    }

    /// <summary>Whether a card still has the default name for its language.</summary>
    internal static bool HasDefaultTitle(CustomPrompt prompt) =>
        TranslationPrompt.LanguageOf(prompt) is { } language
        && Regex.IsMatch(prompt.Title, $@"^{Regex.Escape(PhraseFor(language))}( \(\d+\))?\z", RegexOptions.IgnoreCase);

    /// <summary>Makes the prompt translate to <paramref name="language"/>; a description or phrase the user changed stays.</summary>
    internal static void SetLanguage(CustomPrompt prompt, string language, IEnumerable<CustomPrompt> prompts)
    {
        var old = TranslationPrompt.LanguageOf(prompt);
        if (old == language) return;
        prompt.PromptText = PromptTemplates.TranslationText(language);
        if (old is null || prompt.Description == DescriptionFor(old)) prompt.Description = DescriptionFor(language);

        var words = prompt.TriggerWords.ToList();
        var at = words.Count;
        if (old is not null)
        {
            // Compared as the matcher hears it: "translate to dutch!" is still the default phrase.
            var oldPhrase = BuiltInEnhancement.CanonicalTrigger(PhraseFor(old));
            at = words.FindIndex(w => BuiltInEnhancement.CanonicalTrigger(w) == oldPhrase);
            if (at < 0) return;
            words.RemoveAll(w => BuiltInEnhancement.CanonicalTrigger(w) == oldPhrase);
        }
        var phrase = PhraseFor(language);
        if (!prompts.Where(p => p.Id != prompt.Id).SelectMany(p => p.TriggerWords).Concat(words).Any(w => Clash(w, phrase)))
            words.Insert(at, phrase);
        prompt.TriggerWords = words;
    }

    // One phrase opening or closing the other clashes too: the card standing first would take both ("Translate to Chinese" and "Translate to Chinese (Traditional)").
    private static bool Clash(string a, string b)
    {
        var (x, y) = ($" {BuiltInEnhancement.CanonicalTrigger(a)} ", $" {BuiltInEnhancement.CanonicalTrigger(b)} ");
        if (x.Length > y.Length) (x, y) = (y, x);
        return x.Trim().Length > 0 && (y.StartsWith(x, StringComparison.Ordinal) || y.EndsWith(x, StringComparison.Ordinal));
    }

    private static string DescriptionFor(string language) =>
        language == TranslationPrompt.ShippedChinese ? PromptTemplates.TranslateChinese.Description : $"Translates transcription to {language}";
}
