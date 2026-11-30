using Serilog;

namespace VoiceWink.Helpers;

/// <summary>What this PC says about itself, read once per microphone test (AUD-50).</summary>
internal readonly record struct SystemAudioIdentity(string Maker, string Model, bool ElevocInstalled)
{
    internal const string Unknown = "unknown";

    internal static SystemAudioIdentity None => new(Unknown, Unknown, false);

    /// <summary>The one vendor suppressor confirmed on hardware: Lenovo Vantage's, built on Elevoc.</summary>
    internal bool IsLenovoWithElevoc =>
        ElevocInstalled && Maker.Contains("LENOVO", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A step the cut-found card lists (AUD-50).</summary>
internal enum MicrophoneCheckStep
{
    LenovoVantage,
    NoiseCancellationApp,
    WindowsEnhancements,
}

/// <summary>Which steps the cut-found card lists, and the registry read behind the vendor step (AUD-50).</summary>
internal static class MicrophoneCheckAdvice
{
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string ElevocServiceKey = @"SYSTEM\CurrentControlSet\Services\ElevocService";

    private static ILogger Logger => Log.ForContext(typeof(MicrophoneCheckAdvice));

    /// <summary>Windows' Audio enhancements switch first: it also stopped the Lenovo suppressor on the test laptop (AUD-54).</summary>
    internal static IReadOnlyList<MicrophoneCheckStep> StepsFor(SystemAudioIdentity identity) =>
        identity.IsLenovoWithElevoc
            ? [MicrophoneCheckStep.WindowsEnhancements, MicrophoneCheckStep.LenovoVantage, MicrophoneCheckStep.NoiseCancellationApp]
            : [MicrophoneCheckStep.WindowsEnhancements, MicrophoneCheckStep.NoiseCancellationApp];

    /// <summary>Reads maker, model and the Elevoc service's presence; any failure reads as unknown.</summary>
    internal static SystemAudioIdentity ReadIdentity()
    {
        try
        {
            using var bios = global::Microsoft.Win32.Registry.LocalMachine.OpenSubKey(BiosKey);
            using var elevoc = global::Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ElevocServiceKey);
            return new SystemAudioIdentity(
                Clean(bios?.GetValue("SystemManufacturer") as string),
                Clean(bios?.GetValue("SystemProductName") as string),
                elevoc != null);
        }
        catch (Exception ex)
        {
            Logger.Debug("Microphone check: system identity unreadable ({Error})", ex.GetType().Name);
            return SystemAudioIdentity.None;
        }
    }

    internal static string Clean(string? value)
    {
        var line = LogValueSanitizer.SingleLine(value).Trim();
        if (line.Length == 0 || line == LogValueSanitizer.EmptyMarker) return SystemAudioIdentity.Unknown;
        return line.Length <= 64 ? line : line[..64];
    }
}
