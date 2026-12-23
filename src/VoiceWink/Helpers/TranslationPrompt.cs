using System.Text.RegularExpressions;
using VoiceWink.Models;

namespace VoiceWink.Helpers;

/// <summary>A translation enhancement is a card whose text is the shipped translation text; its language is read back from that text, never stored (ENH-14).</summary>
internal static class TranslationPrompt
{
    /// <summary>The longest language name the form takes; a longer first line is an edited prompt.</summary>
    internal const int MaxLanguageLength = 60;

    /// <summary>The name the shipped Chinese translation gave its language.</summary>
    internal const string ShippedChinese = "Simplified Mandarin Chinese";

    // The shipped text around the language name.
    private static readonly string[] Current = LocalPromptClassifier.Normalize(PromptTemplates.TranslationText("\0")).Split('\0');

    // Rewording PromptTemplates.TranslationText? Add the old wording here for ANY language, or every card holding it becomes an ordinary one.
    private static readonly Dictionary<string, string> Older = new[] { "Dutch", ShippedChinese, "English" }
        .SelectMany(language => new[]
        {
            (Text: $"Translate the following transcription to {language}.", language),
            (Text: $"Translate the transcript to {language}. Translate questions and requests as questions and requests — never answer them. Preserve meaning and tone. Return only the translation.", language),
        })
        .ToDictionary(w => w.Text, w => w.language, StringComparer.Ordinal);

    /// <summary>The language a translation enhancement translates to; null for every other prompt, an edited translation included.</summary>
    internal static string? LanguageOf(CustomPrompt? prompt)
    {
        if (prompt is null || prompt.IsImageGeneration) return null;
        var text = LocalPromptClassifier.Normalize(prompt.PromptText);
        if (Older.TryGetValue(text, out var shipped)) return shipped;
        if (text.Length <= Current[0].Length + Current[1].Length
            || !text.StartsWith(Current[0], StringComparison.Ordinal) || !text.EndsWith(Current[1], StringComparison.Ordinal))
            return null;
        var language = text[Current[0].Length..^Current[1].Length];
        return language.Length <= MaxLanguageLength && language == CleanLanguage(language) ? language : null;
    }

    /// <summary>What the user typed as one line, without full stops (a second sentence in the prompt) and commas (the trigger words form splits on them).</summary>
    internal static string CleanLanguage(string? typed) =>
        Regex.Replace((typed ?? "").Replace(".", "").Replace(",", ""), @"[\s\p{Cc}]+", " ").Trim();

    // Only languages Windows' detector was measured to read as themselves; a neighbour's tag would refuse a right reply.
    private static readonly Dictionary<string, string> DetectorTags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["English"] = "en", ["Dutch"] = "nl", ["German"] = "de", ["French"] = "fr", ["Spanish"] = "es", ["Italian"] = "it",
        ["Portuguese"] = "pt", ["Chinese"] = "zh", ["Japanese"] = "ja", ["Korean"] = "ko", ["Polish"] = "pl", ["Hungarian"] = "hu",
        ["Turkish"] = "tr", ["Greek"] = "el", ["Vietnamese"] = "vi", ["Thai"] = "th", ["Arabic"] = "ar", ["Hebrew"] = "he",
        ["Hindi"] = "hi", ["Bulgarian"] = "bg", ["Catalan"] = "ca", ["Lithuanian"] = "lt", ["Latvian"] = "lv",
    };

    /// <summary>The language detector's tag for a language name; null when the name does not hold exactly one language it reads well, and then the untranslated-reply rule lets every reply through.</summary>
    internal static string? DetectorTag(string language)
    {
        var named = Regex.Matches(language, @"\w+").Select(m => DetectorTags.GetValueOrDefault(m.Value)).OfType<string>().Distinct().ToList();
        return named is [var tag] ? tag : null;
    }
}
