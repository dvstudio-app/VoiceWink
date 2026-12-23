namespace VoiceWink.Helpers;

/// <summary>The space appended after pasted text, skipped after a line break so the next dictation does not start with one (TRN-113).</summary>
internal static class TrailingSpace
{
    internal static string Append(string text, bool enabled)
        => enabled && !text.EndsWith('\n') ? text + " " : text;
}