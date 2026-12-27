using System.Text.RegularExpressions;
using CompiledReplacement = VoiceWink.Services.TextProcessing.WordReplacementService.CompiledReplacement;

namespace VoiceWink.Helpers;

/// <summary>DCT-13: one dictation: the text before AI enhancement and, when AI changed it, the text after.</summary>
/// <param name="IsUnprocessed">Plain is the stored transcript, from before the text pipeline; <c>Language</c> is what the pipeline then needs.</param>
internal sealed record DictationText(string Plain, string? Enhanced, bool IsUnprocessed = false, string? Language = null)
{
    /// <summary>What the user sees and what a corrected copy is made from.</summary>
    internal string Shown => Enhanced ?? Plain;

    /// <summary>ENH-55: what changed this dictation; null for a redo and for a text read from History.</summary>
    internal TextChanges? Changes { get; init; }

    /// <summary>ENH-55: the speech model's own text, when the shown text differs from it.</summary>
    internal string? Original => Changes?.Line is null ? null : Changes.Original;

    /// <summary>ENH-55: the text before the AI rewrite, when it is neither the original nor the shown text.</summary>
    internal string? WithoutAi =>
        Original is { } original && !TextChanges.Same(Plain, original) && !TextChanges.Same(Plain, Shown) ? Plain : null;

    internal static DictationText Create(string plain, string final) => new(plain, final == plain ? null : final);

    /// <summary>The kept text while it still belongs to what is on screen; otherwise the shown text alone.</summary>
    internal static DictationText ForShown(DictationText? kept, string shown) => kept?.Shown == shown ? kept : new(shown, null);
}

/// <summary>DCT-13: the before and after of a rule on this text; <see cref="Unchanged"/> is a phrase the rule leaves alone.</summary>
internal sealed record RulePreview(string Before, string After, string Unchanged);

/// <summary>DCT-13: correcting one misheard word: the corrected copy, and whether a rule can fix it for good.</summary>
internal static class WordCorrection
{
    private const int ContextChars = 30;

    // A sentence end or comma before a space, so "3.5" and "node.js" stay whole.
    private static readonly Regex PhraseBreak = new(@"[.!?,;:]+(?:\s+|$)|[\r\n。！？，、]+");

    /// <summary>The selected text as the misheard word: its first line, without the comma or full stop a selection picks up.</summary>
    internal static string Prefill(string? selected)
        => (selected ?? "").Trim().Split('\r', '\n')[0].TrimEnd(' ', '.', ',', ';', ':', '!', '?');

    /// <summary>Whether both words are filled in and differ.</summary>
    internal static bool IsReady(string heard, string correct)
        => heard.Trim().Length > 0 && correct.Trim().Length > 0 && heard.Trim() != correct.Trim();

    /// <summary>The shown text with the word corrected everywhere, and in how many places; null when the word is not in it.</summary>
    internal static (string Text, int Places)? CorrectedCopy(DictationText text, string heard, string correct)
    {
        var rule = CompiledReplacement.Create(heard.Trim(), correct.Trim());
        var places = rule.CountIn(text.Shown);
        return places == 0 ? null : (rule.Apply(text.Shown), places);
    }

    /// <summary>Why a rule cannot fix this word, or null when it can. A new rule runs last, on <paramref name="ruleInput"/>.</summary>
    internal static string? RuleRefusal(DictationText text, string ruleInput, string heard)
    {
        var word = heard.Trim();
        if (word.Contains(',')) return "Replacements don't work for text with a comma.";
        var rule = CompiledReplacement.Create(word, word);
        if (rule.IndexIn(ruleInput) >= 0) return null;
        if (rule.IndexIn(text.Plain) >= 0) return $"VoiceWink already changes or removes \"{word}\".";
        return rule.IndexIn(text.Shown) >= 0
            ? $"AI enhancement wrote \"{word}\". Change the prompt, not the Dictionary."
            : NotInText(word);
    }

    internal static string NotInText(string heard, string where = "this text") => $"\"{heard.Trim()}\" is not in {where}.";

    /// <summary>The rule on one phrase it changes and one it does not. Call only when <see cref="RuleRefusal"/> is null.</summary>
    internal static RulePreview Preview(string ruleInput, string heard, string correct)
    {
        var rule = CompiledReplacement.Create(heard.Trim(), correct.Trim());
        var before = Around(ruleInput, rule.IndexIn(ruleInput), rule.Original.Length);
        // The other phrases first, then a longer word; Chinese and Japanese match inside words, so a Latin one ends the list.
        var unchanged = PhraseBreak.Split(ruleInput)
            .Select(phrase => phrase.Trim())
            .Append(rule.Original + "s")
            .Append(rule.Replacement)
            .Append("VoiceWink")
            .First(phrase => phrase.Length > 0 && rule.IndexIn(phrase) < 0);
        return new RulePreview(before, rule.Apply(before), Around(unchanged, 0, ContextChars));
    }

    /// <summary>The match with some text on both sides, cut at spaces and on one line.</summary>
    private static string Around(string text, int index, int length)
    {
        var start = Math.Max(0, index - ContextChars);
        var end = Math.Min(text.Length, index + length + ContextChars);
        if (start > 0)
        {
            var space = text.IndexOf(' ', start, index - start);
            if (space >= 0) start = space + 1;
            else if (char.IsLowSurrogate(text[start])) start++;
        }
        if (end < text.Length)
        {
            var space = text.LastIndexOf(' ', end, end - (index + length) + 1);
            if (space >= 0) end = space;
            else if (char.IsLowSurrogate(text[end])) end--;
        }
        return ((start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "")).ReplaceLineEndings(" ");
    }
}
