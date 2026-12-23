using VoiceWink.Models;
using VoiceWink.Models.Enums;

namespace VoiceWink.Helpers;

/// <summary>DCT-12: which steps of a dictation use the vocabulary words, for the Dictionary page's order and its status line.</summary>
// shortcut: judges the default speech model and prompt, upgrade when App Mode, hotkey and trigger-word prompts should count.
internal readonly record struct VocabularyReach(bool Speech, bool Rewrite)
{
    /// <summary>The vocabulary card's status line.</summary>
    internal string Line => (Speech, Rewrite) switch
    {
        (true, true) => "Used by your speech model and AI enhancement.",
        (true, false) => "Used by your speech model.",
        (false, true) => "Used by AI enhancement, not by your speech model.",
        (false, false) => "Not used by your speech model or AI enhancement. Use Word Replacements.",
    };

    /// <summary>Whether the speech model is sent the words: its provider takes hints and that provider's switch is on.</summary>
    internal static bool SpeechTakesWords(string? modelName, Func<string, bool> isSwitchOn)
    {
        var name = CloudModels.Canonicalize(modelName);
        return CloudModels.Models.FirstOrDefault(m => m.Name == name)?.Provider switch
        {
            ModelProvider.Deepgram => isSwitchOn(AppDefaults.DeepgramKeytermsEnabled),
            ModelProvider.ElevenLabs => isSwitchOn(AppDefaults.ElevenLabsKeytermsEnabled),
            ModelProvider.OpenAI => OpenAITranscriptionParameters.SupportsKeywords(name) && isSwitchOn(AppDefaults.OpenAIKeywordsEnabled),
            _ => false,
        };
    }
}
