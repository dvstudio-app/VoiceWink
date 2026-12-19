using VoiceWink.Models.Enums;

namespace VoiceWink.Helpers;

/// <summary>PILL-11: which page a message pill opens on click, read from the page its own app-authored wording names.</summary>
internal static class PillPageLink
{
    /// <summary>The Models page for "… on Models" / "… the Models page", AI Enhancement for "… check AI Enhancement", else <see cref="PillMessageAction.None"/>.</summary>
    internal static PillMessageAction ActionFor(string message)
    {
        // Case-sensitive: "AI enhancement unavailable" names no page and stays inert.
        if (message.Contains(" on Models", StringComparison.Ordinal)
            || message.Contains("the Models page", StringComparison.Ordinal))
            return PillMessageAction.OpenModelsPage;
        if (message.Contains("check AI Enhancement", StringComparison.Ordinal))
            return PillMessageAction.OpenEnhancementPage;
        return PillMessageAction.None;
    }
}
