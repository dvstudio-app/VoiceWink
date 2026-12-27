using VoiceWink.Models;

namespace VoiceWink.Helpers;

/// <summary>
/// TRN-118: what one recording knows about its App Mode rule, captured once at the press.
/// </summary>
/// <param name="Known">False when the app at the press could not be checked against the rules.</param>
/// <param name="AppMode">A detached copy of the matched rule, or null.</param>
/// <param name="Model">The rule's model override, or null when it names none.</param>
/// <param name="Language">The recognition language resolved at the press.</param>
/// <param name="LanguageSource">Where that language came from.</param>
/// <param name="AnyLocalRuleAtStart">Whether any enabled rule named a local model at the press; null when the stored rules could not be read.</param>
/// <param name="NoEnhancement">APM-7: this recording gets no text enhancement.</param>
internal sealed record RecordingRule(
    bool Known,
    AppModeConfig? AppMode,
    string? Model,
    string Language,
    LanguageSource LanguageSource,
    bool? AnyLocalRuleAtStart,
    bool NoEnhancement);

/// <summary>TRN-118: never send a dictation to a cloud model a rule did not name when the rule could not be checked.</summary>
internal static class AppRuleModelGuard
{
    /// <summary>True when an enabled rule names a local model.</summary>
    public static bool AnyEnabledRuleNamesLocalModel(IEnumerable<AppModeConfig> configs) =>
        configs.Any(c => c.IsEnabled
            && !string.IsNullOrWhiteSpace(c.ModelOverride)
            && !CloudModels.IsCloudModel(c.ModelOverride));

    /// <summary>Whether an enabled rule names a local model; null when the stored rules could not be read.</summary>
    public static bool? AnyLocalRuleOrUnknown((IReadOnlyList<AppModeConfig> Configs, bool Unreadable) snapshot) =>
        snapshot.Unreadable ? null : AnyEnabledRuleNamesLocalModel(snapshot.Configs);

    /// <summary>Stop when the rule is unknown, the attempt would go to the cloud, and a rule may name a local model (null = maybe).</summary>
    public static bool MustStop(bool ruleUnknown, bool attemptIsCloud, bool? anyRuleNamesLocal) =>
        ruleUnknown && attemptIsCloud && anyRuleNamesLocal != false;

    /// <summary>APM-7: the rule's own choice when the app is known; otherwise plain whenever a rule may ask for it.</summary>
    public static bool NoEnhancement(bool known, AppModeConfig? mode, (IReadOnlyList<AppModeConfig> Configs, bool Unreadable) snapshot) =>
        known ? mode?.NoEnhancement == true
            : snapshot.Unreadable || snapshot.Configs.Any(c => c.IsEnabled && c.NoEnhancement);
}
