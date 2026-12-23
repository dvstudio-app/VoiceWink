using VoiceWink.ViewModels;

namespace VoiceWink.Helpers;

/// <summary>LNG-1: what a speech model does with a list of languages.</summary>
internal enum LanguageListUse
{
    /// <summary>Takes no list; it runs on auto-detect.</summary>
    NotSupported,
    /// <summary>Detects only among the listed languages.</summary>
    Limits,
    /// <summary>Is told the languages, without a documented limit.</summary>
    Hint,
}

/// <summary>LNG-1 "My languages": a language value naming several codes ("en,nl"), carried by every place that carries one code.</summary>
internal static class LanguageSet
{
    internal const int MaxLanguages = 3;

    /// <summary>Whether <paramref name="language"/> is written as a list; <see cref="Normalize"/> decides what it holds.</summary>
    internal static bool IsSet(string? language) => language is not null && language.Contains(',');

    /// <summary>The usable codes: lower-case, distinct, in the user's order, at most three; never "auto" or a code the pickers do not list.</summary>
    internal static IReadOnlyList<string> Codes(string? language)
        => (language ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant())
            .Where(c => c != EffectiveTranscriptionLanguage.Auto && ModelManagementViewModel.SupportedLanguages.Contains(c))
            .Distinct()
            .Take(MaxLanguages)
            .ToArray();

    /// <summary>The value to act on: a list of two or three codes, one code, or "auto". A value that is not a list is returned as it is.</summary>
    internal static string Normalize(string? language)
    {
        if (!IsSet(language))
            return string.IsNullOrWhiteSpace(language) ? EffectiveTranscriptionLanguage.Auto : language!;
        var codes = Codes(language);
        return codes.Count == 0 ? EffectiveTranscriptionLanguage.Auto : string.Join(',', codes);
    }

    /// <summary>The language to transcribe in after detection: the detected one, or the list's first when detection gave none of them.</summary>
    internal static string Winner(string? detected, IReadOnlyList<string> codes)
        => codes.FirstOrDefault(c => string.Equals(c, detected, StringComparison.OrdinalIgnoreCase)) ?? codes[0];
}
