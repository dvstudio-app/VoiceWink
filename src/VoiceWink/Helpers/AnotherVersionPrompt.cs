using VoiceWink.Models;

namespace VoiceWink.Helpers;

/// <summary>ENH-50b: the one-off enhancement that rewrites the last dictation the way the user asked aloud.</summary>
internal static class AnotherVersionPrompt
{
    /// <summary>A text enhancement with no model of its own, around the spoken <paramref name="request"/>.</summary>
    internal static CustomPrompt For(string request) => new()
    {
        Title = "Another version",
        PromptText = $"""
            The user spoke the request below about the transcript. Write a new version of the transcript that does what the request asks.
            <REQUEST>
            {Quoted(request)}
            </REQUEST>
            - The request says how to change the transcript. Never put the request itself in the result.
            - Keep facts, names, numbers and the transcript's language unless the request asks for something else.
            - Output only the new version.
            """,
    };

    // Speech has no angle brackets, so none may close the block above (ENH-50b).
    private static string Quoted(string request) => request.Trim().Replace('<', '(').Replace('>', ')');
}
