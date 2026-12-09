using System;
using System.Collections.Generic;
using System.Linq;

namespace VoiceWink.Helpers;

/// <summary>The five image options a History row records, in display order.</summary>
public enum ImageOptionKind { Aspect, Size, Quality, Thinking, Format }

/// <summary>HIS-25: the asks that differ from what was sent, stored as <c>size=8K;aspect=auto</c>; only the app's own tags are written or read.</summary>
public static class ImageAskedOptions
{
    private const string AutoToken = "auto";

    private static readonly (ImageOptionKind Kind, string Key, IReadOnlyList<string> Vocabulary)[] Keys =
    {
        (ImageOptionKind.Aspect, "aspect", ImageOptions.AllKnownAspects),
        (ImageOptionKind.Size, "size", ImageOptions.AllTiers),
        (ImageOptionKind.Quality, "quality", ImageOptions.AllQualities),
        (ImageOptionKind.Thinking, "thinking", ImageOptions.AllThinkingLevels),
        (ImageOptionKind.Format, "format", ImageOptions.AllFormats),
    };

    /// <summary>The asked values that differ from the sent ones, or null when every option went out as asked.</summary>
    public static string? Encode(
        string? askedAspect, string? askedSize, string? askedQuality, string? askedThinking, string? askedFormat,
        EffectiveImageOptions sent)
    {
        var asked = new[] { askedAspect, askedSize, askedQuality, askedThinking, askedFormat };
        var sentValues = new[] { sent.Aspect, sent.SizeTier, sent.Quality, sent.Thinking, sent.Format };
        var parts = new List<string>();
        for (var i = 0; i < Keys.Length; i++)
        {
            var a = Blank(asked[i]);
            if (string.Equals(a, Blank(sentValues[i]), StringComparison.Ordinal)) continue;
            if (a != null && !Keys[i].Vocabulary.Contains(a)) continue;
            parts.Add($"{Keys[i].Key}={a ?? AutoToken}");
        }
        return parts.Count == 0 ? null : string.Join(';', parts);
    }

    /// <summary>The recorded asks by option; a null value means the user asked for Auto.</summary>
    public static IReadOnlyDictionary<ImageOptionKind, string?> Decode(string? stored)
    {
        var result = new Dictionary<ImageOptionKind, string?>();
        if (string.IsNullOrWhiteSpace(stored)) return result;
        foreach (var part in stored.Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq];
            var value = part[(eq + 1)..];
            foreach (var (kind, k, vocabulary) in Keys)
            {
                if (!string.Equals(k, key, StringComparison.Ordinal) || result.ContainsKey(kind)) continue;
                if (value == AutoToken) result[kind] = null;
                else if (vocabulary.Contains(value)) result[kind] = value;
            }
        }
        return result;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
