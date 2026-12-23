using Serilog;
using VoiceWink.Services.AIEnhancement;
using SettingsService = VoiceWink.Services.System.SettingsService;

namespace VoiceWink.Helpers;

/// <summary>PRV-7: a call the Local only switch refused; an InvalidOperationException so handled-failure lists keep it out of Sentry.</summary>
internal sealed class LocalOnlyException() : InvalidOperationException(LocalOnlyMode.Reason);

/// <summary>PRV-7: every decision of the Local only switch; callers only ask.</summary>
internal static class LocalOnlyMode
{
    internal const string Reason = "Local only is on";
    internal const string PickModelMessage = "Local only is on — pick a local model on Models";
    internal const string RetryMessage = "Local only is on — retry with a local model";
    internal const string KeySavedText = "Local only is on — key saved, not checked";

    private static readonly AsyncLocal<bool> HeldForJob = new();

    /// <summary>The switch itself, or the value held for the dictation this code runs in.</summary>
    internal static bool IsOn(SettingsService settings) => HeldForJob.Value || settings.GetBoolDefaulted(AppDefaults.LocalOnly);

    /// <summary>Turning the switch off applies from the next job, so a dictation keeps the value it started with.</summary>
    internal static void HoldForJob(bool startedOn) => HeldForJob.Value = startedOn;

    /// <summary>Stores the switch at once; false when it did not reach the disk and lasts only until the app closes.</summary>
    internal static bool Set(SettingsService settings, bool on)
    {
        settings.SetBool(AppDefaults.LocalOnly, on);
        try
        {
            return settings.TryFlushOrThrow();
        }
        catch (Exception ex)
        {
            Log.ForContext(typeof(LocalOnlyMode)).Warning("Local only switch not saved: {ErrorType}: {ErrorMessage}", ex.GetType().Name, ex.Message);
            return false;
        }
    }

    /// <summary>A cloud provider is blocked whatever address is stored for it; a Local server only when it is not on this PC.</summary>
    internal static bool BlocksProvider(AIProvider provider, string? baseUrl) => provider switch
    {
        AIProvider.OnThisPc => false,
        AIProvider.LocalServer => !IsThisPc(Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) ? uri : null),
        _ => true,
    };

    internal static bool IsThisPc(Uri? address) => address is { IsAbsoluteUri: true, IsLoopback: true };

    /// <summary>Ollama's names for models it runs on ollama.com ("…:cloud", "…:120b-cloud").</summary>
    internal static bool IsForwardedName(string model)
    {
        var tag = model[(model.LastIndexOf(':') + 1)..].Trim();
        return tag.Length < model.Trim().Length
            && (tag.Equals("cloud", StringComparison.OrdinalIgnoreCase) || tag.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>While on, refuse the press only when no app rule could give this dictation a local model; null = the rules could not be read.</summary>
    internal static bool RefusesRecordingStart(bool globalModelIsCloud, bool? anyRuleNamesLocal)
        => globalModelIsCloud && anyRuleNamesLocal == false;
}
