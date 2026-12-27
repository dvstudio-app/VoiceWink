using System.Globalization;
using System.Text;

namespace VoiceWink.Helpers;

/// <summary>DCT-14: when a dictation is a snippet's trigger phrase, and the form a snippet is stored in.</summary>
internal static class SnippetMatch
{
    /// <summary>What two phrases are compared by: case, spaces, punctuation and invisible characters do not count; empty when nothing is left.</summary>
    internal static string Key(string? text)
    {
        var key = new StringBuilder();
        foreach (var rune in (text ?? "").EnumerateRunes())
            if (!TranscriptContent.IsContentless(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.OtherNotAssigned)
                key.Append(Rune.ToLowerInvariant(rune).ToString());
        return key.ToString().Normalize(); // Normalize throws on a broken surrogate pair and on U+FFFE, which the loop takes out
    }

    /// <summary>Whether the text can be the whole dictation: after a no-speech block the engine does not report lost chunks, so only a recording that fits in one chunk counts there.</summary>
    internal static bool IsWholeDictation(int lostChunks, bool afterNoSpeechBlock, double? recordingSeconds)
        => lostChunks == 0
           && (!afterNoSpeechBlock || recordingSeconds <= LongAudioChunker.MaxChunkSeconds + LongAudioChunker.SearchBandSeconds);

    /// <summary>One line, trimmed, single spaces: a trigger phrase as stored, and a text as the list shows it.</summary>
    internal static string OneLine(string text)
        => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The text as saved, with Windows line breaks: a text box gives a lone CR, which other apps do not show.</summary>
    internal static string StoredText(string text) => text.ReplaceLineEndings("\r\n");
}
