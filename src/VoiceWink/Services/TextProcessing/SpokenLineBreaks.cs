using System.Text;
using System.Text.RegularExpressions;
using VoiceWink.Helpers;

namespace VoiceWink.Services.TextProcessing;

/// <summary>Turns a spoken "new line" / "new paragraph" into a line break without AI (TRN-113); the break is text, never a key press.</summary>
internal static class SpokenLineBreaks
{
    // shortcut: English phrases only, add translations when users of other languages ask.
    private const string Command = @"new(?:\s+|-)?line|new(?:\s+|-)paragraph";

    /// <summary>CRLF, because classic Windows text boxes show a bare LF as nothing and run the two words together.</summary>
    internal const string LineBreak = "\r\n";

    // Words that rarely end a phrase, a quote or a hyphen before it, or "of" after it: the words are being spoken about.
    // A capital A counts only at a sentence start, so "Plan A new line Plan B" still breaks.
    private const string SpokenAbout =
        @"(?<![\w\-""“„«‘'])(?<!\b(?:(?-i:a)|the|this|my|our|your|his|its|their|every|another|brand|whole)\s+)(?<!(?:^|[.!?]\s+)a\s+)";

    private static readonly Regex Pattern = new(
        $@"\bliteral,?\s+(?<literal>{Command})\b"
        + $@"|\s*{SpokenAbout}(?<command>{Command})(?![\w'’\-]|\s+of\b)(?:\s*(?<mark>[?!]+))?[.,;:!?…]*\s*(?<open>[""'“‘„«(\[]+(?=\w))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    /// <summary>The text with each command replaced; "literal new line" keeps the words "new line".</summary>
    public static string Apply(string text)
    {
        var sb = new StringBuilder(text.Length);
        var capitalizeNext = false;
        var last = 0;
        foreach (Match m in Pattern.Matches(text))
        {
            FillerWordManager.AppendSegment(sb, text.AsSpan(last, m.Index - last), ref capitalizeNext);
            last = m.Index + m.Length;

            // A capital on the removed word means the engine started a sentence there.
            var literal = m.Groups["literal"];
            if (literal.Success)
            {
                capitalizeNext |= char.IsUpper(m.Value[0]);
                FillerWordManager.AppendSegment(sb, literal.ValueSpan, ref capitalizeNext);
                continue;
            }

            var command = m.Groups["command"].Value;
            var paragraph = command.EndsWith("paragraph", StringComparison.OrdinalIgnoreCase);
            MoveMark(sb, m.Groups["mark"].Value);
            sb.Append(LineBreak);
            if (paragraph)
                sb.Append(LineBreak);
            // Appended here, so the capital goes to the word inside an opening quote.
            sb.Append(m.Groups["open"].ValueSpan);
            capitalizeNext |= paragraph || char.IsUpper(command[0]);
        }
        FillerWordManager.AppendSegment(sb, text.AsSpan(last), ref capitalizeNext);

        // shortcut: a dictation of only the command keeps its words, change when the empty-transcript guards accept bare breaks.
        var result = sb.ToString();
        return TranscriptContent.IsEmpty(result) ? text : result;
    }

    /// <summary>"Are you free, new line?": the engine hung the sentence's own mark on the command, so it goes back in place of the comma.</summary>
    private static void MoveMark(StringBuilder sb, string mark)
    {
        var at = sb.Length;
        while (at > 0 && char.IsWhiteSpace(sb[at - 1]))
            at--;
        if (mark.Length == 0 || at == 0)
            return;
        if (sb[at - 1] is ',' or ';' or ':')
            sb.Remove(--at, 1);

        // Already ended, a closing quote or bracket aside: the mark was the command's own.
        var said = sb.ToString(0, at).TrimEnd('"', '\'', '”', '’', '“', '»', ')', ']');
        if (said.Length > 0 && said[^1] is not ('.' or '?' or '!' or '…'))
            sb.Insert(at, mark);
    }
}