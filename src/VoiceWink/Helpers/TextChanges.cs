using VoiceWink.Services.TextProcessing;

namespace VoiceWink.Helpers;

/// <summary>ENH-55: which steps changed one dictation between the speech model and the final text. In memory only; never logged.</summary>
public sealed class TextChanges
{
    internal const string Brackets = "text in brackets removed";
    internal const string FillerWords = "filler words removed";
    internal const string LineBreaks = "line breaks changed";
    internal const string Replacements = "Dictionary replacements";
    internal const string TriggerWords = "trigger words removed";
    internal const string Snippet = "Dictionary snippet"; // DCT-14

    private readonly List<string> _steps = [];
    private string _text;

    /// <param name="heard">The speech model's own text.</param>
    public TextChanges(string heard) => _text = Original = heard.Trim();

    /// <summary>What the speech model wrote.</summary>
    internal string Original { get; }

    /// <summary>The steps that changed the text, in order; null when the final text is what was heard.</summary>
    internal string? Line => Same(Original, _text) ? null : "What changed: " + string.Join(" \u00B7 ", _steps);

    internal static string AiRewrite(string? enhancement) =>
        string.IsNullOrWhiteSpace(enhancement) ? "AI rewrite" : $"AI rewrite ({enhancement.Trim()})";

    /// <summary>Names the step only when <paramref name="after"/> differs from the text before it.</summary>
    internal void Note(string step, string after)
    {
        if (!Same(_text, after)) _steps.Add(step);
        _text = after;
    }

    /// <summary>Extra spaces and the kind of line ending are not a change the user can see.</summary>
    internal static bool Same(string a, string b) => Normalized(a) == Normalized(b);

    private static string Normalized(string text) => TranscriptionOutputFilter.CollapseHorizontalSpace(text.ReplaceLineEndings("\n"));
}
