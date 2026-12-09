using System.Collections.Generic;
using System.Globalization;
using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Helpers;

/// <summary>HIS-25: History's image line — each option the model offers or the row holds, the ask beside a changed value, then counts and sizes.</summary>
public static class HistoryImageDetails
{
    private const string Separator = "  •  ";

    /// <param name="provider">The row's provider; null when its label cannot be parsed, which shows the pre-HIS-25 set.</param>
    /// <param name="capabilities">The catalog's answer for the model (OpenRouter), as the dialog gates with.</param>
    public static string Describe(
        AIProvider? provider, string? model, ImageModelCapabilities? capabilities,
        string? aspect, string? size, string? quality, string? thinking, string? format,
        string? asked, int? versionCount, int referenceCount, PixelSize? pixels, string? fileSize)
    {
        var askedByKind = ImageAskedOptions.Decode(asked);
        var parts = new List<string>();

        void Add(ImageOptionKind kind, string name, string? sent, bool offered, System.Func<string?, string> label)
        {
            var hasAsk = askedByKind.TryGetValue(kind, out var ask);
            if (!offered && string.IsNullOrWhiteSpace(sent) && !hasAsk) return;
            var text = $"{name}: {label(sent)}";
            if (hasAsk) text += $" (asked {label(ask)})";
            parts.Add(text);
        }

        static string Plain(string? tag) => string.IsNullOrWhiteSpace(tag) ? "Auto" : tag!;

        // An unknown provider keeps the old line: Aspect, Size and Quality always.
        var known = provider.HasValue;
        Add(ImageOptionKind.Aspect, "Aspect", aspect,
            !known || ImageOptions.SupportedAspectsFor(provider!.Value, model, capabilities).Count > 0, Plain);
        Add(ImageOptionKind.Size, "Size", size,
            !known || ImageOptions.SupportedTiersFor(provider!.Value, model, capabilities).Count > 0, Plain);
        Add(ImageOptionKind.Quality, "Quality", quality,
            !known || ImageOptions.SupportedQualitiesFor(provider!.Value, model, capabilities).Count > 0,
            ImageOptions.QualityLabelFor);
        Add(ImageOptionKind.Thinking, "Thinking", thinking,
            known && ImageOptions.SupportedThinkingFor(provider!.Value, model).Count > 0,
            ImageOptions.ThinkingLabelFor);
        Add(ImageOptionKind.Format, "Format", format,
            known && ImageOptions.SupportedFormatsFor(provider!.Value, model).Count > 0,
            ImageOptions.FormatLabelFor);

        if (versionCount is > 1) parts.Add($"Versions: {versionCount.Value.ToString(CultureInfo.InvariantCulture)}");
        if (referenceCount > 0)
            parts.Add($"{(referenceCount == 1 ? "Reference image" : "Reference images")}: {referenceCount.ToString(CultureInfo.InvariantCulture)}");
        if (pixels is { } px)
            parts.Add($"{px.Width.ToString(CultureInfo.InvariantCulture)} × {px.Height.ToString(CultureInfo.InvariantCulture)} px");
        if (!string.IsNullOrEmpty(fileSize)) parts.Add(fileSize);

        return string.Join(Separator, parts);
    }
}
