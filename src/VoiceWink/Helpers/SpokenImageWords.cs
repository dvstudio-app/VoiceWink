namespace VoiceWink.Helpers;

/// <summary>UI-70: the words of a spoken image request that no History entry holds, until Home can show them. UI thread only.</summary>
internal sealed class SpokenImageWords
{
    private (string Text, DictationText? OnHome)? _waiting;

    /// <param name="onHome">The dictation Home held when these words were spoken; a later one wins over them.</param>
    internal void Keep(string text, DictationText? onHome) => _waiting = (text, onHome);

    /// <summary>The words Home shows now, given once; null while a dictation runs or when a newer one took Home.</summary>
    internal string? Take(bool pipelineIdle, DictationText? onHome)
    {
        if (!pipelineIdle || _waiting is not { } waiting) return null;
        _waiting = null;
        return onHome is null || ReferenceEquals(onHome, waiting.OnHome) ? waiting.Text : null;
    }
}
