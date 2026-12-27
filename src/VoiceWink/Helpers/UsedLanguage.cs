using System.Globalization;
using VoiceWink.ViewModels;

namespace VoiceWink.Helpers;

/// <summary>LNG-5: the language a dictation was transcribed in, as far as it is certain; kept in memory only.</summary>
internal static class UsedLanguage
{
    /// <summary>The language code the engine detected for one decode; null when it reported none.</summary>
    internal sealed class Listener
    {
        internal string? Detected { get; set; }
    }

    // Per async flow, because the transcription clients are cached and shared between jobs (LNG-5).
    private static readonly AsyncLocal<Listener?> Current = new();

    /// <summary>Starts an empty listener for the decode that follows in this async flow.</summary>
    internal static Listener Listen() => Current.Value = new Listener();

    /// <summary>Called by an engine with the language it detected; does nothing when no dictation listens.</summary>
    internal static void Report(string? code)
    {
        if (Current.Value is { } listener)
            listener.Detected = code;
    }

    /// <summary>The words for the last dictation's facts, or null when the language is not known for certain.</summary>
    internal static string? Describe(string? modelName, string? requested, string? detected)
    {
        if (NameOf(detected) is { } heard)
            return $"{heard} (auto-detect)";
        var model = EffectiveTranscriptionLanguage.Find(modelName);
        // OpenAI takes even one language as a hint and never says what it used (LNG-5).
        if (model is not null && ModelLanguageSupport.ListUseFor(model) == LanguageListUse.Hint)
            return null;
        var effective = EffectiveTranscriptionLanguage.For(model, requested).Language;
        if (LanguageSet.IsSet(effective))
            return null;
        if (NameOf(effective) is { } pinned)
            return pinned;
        var asked = LanguageSet.Normalize(requested);
        return LanguageSet.IsSet(asked) ? "auto-detect (My languages not used)"
            : NameOf(asked) is { } ignored ? $"auto-detect ({ignored} setting not used)"
            : null;
    }

    /// <summary>The display name for an engine's code ("nl", "nld", "nl-BE"); null for auto-detect or a code the app has no name for.</summary>
    private static string? NameOf(string? code)
    {
        var tag = code?.Split('-', '_')[0].Trim() ?? "";
        if (tag.Length == 0 || tag.Equals(EffectiveTranscriptionLanguage.Auto, StringComparison.OrdinalIgnoreCase))
            return null;
        return ModelManagementViewModel.LanguageDisplayNames.GetValueOrDefault(tag)
            ?? ModelManagementViewModel.LanguageDisplayNames.GetValueOrDefault(TwoLetterCode(tag));
    }

    /// <summary>ElevenLabs reports three-letter codes, the app's names are keyed on two.</summary>
    private static string TwoLetterCode(string tag)
    {
        // Windows' own answers for these two, "cmn" and "jv", are not the app's codes.
        if (tag.Equals("cmn", StringComparison.OrdinalIgnoreCase))
            return "zh";
        if (tag.Equals("jav", StringComparison.OrdinalIgnoreCase))
            return "jw";
        try
        {
            return CultureInfo.GetCultureInfo(tag).TwoLetterISOLanguageName;
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }
}
