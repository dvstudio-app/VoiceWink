namespace VoiceWink.Helpers;

/// <summary>LIC-46: the two lines above the key box once the free trial has ended: the user's own count and what a license is.</summary>
internal static class TrialEndedLines
{
    internal const int MinDictations = 5;

    internal const string PurchaseFacts = "One-time purchase, every feature included, 30-day money-back guarantee.";

    /// <summary>The user's own count, or null when it is not known or below <see cref="MinDictations"/>.</summary>
    internal static string? UsageLine((int Dictations, int? Days)? use) => use switch
    {
        null or { Dictations: < MinDictations } => null,
        { Days: null } u => $"You dictated {u.Dictations:N0} times.",
        { Days: 1 } u => $"You dictated {u.Dictations:N0} times on 1 day.",
        { } u => $"You dictated {u.Dictations:N0} times on {u.Days:N0} days.",
    };
}
