using Serilog;
using VoiceWink.Models.Enums;

namespace VoiceWink.Services.Licensing;

/// <summary>
/// The ONE cached-status licence check behind every recording, redo, Retry and file-transcription
/// entry (LIC-3, LIC-42, LIC-43): network-free, fail-closed, with the refusal copy the user sees.
/// </summary>
internal static class LicenseGate
{
    private static ILogger Logger => Log.ForContext(typeof(LicenseGate));

    /// <summary>The tail every refusal ends with; the Audio Transcribe page renders it as a link (LIC-43).</summary>
    internal const string LicensePageLinkText = "open the License page";

    /// <summary>"We can't tell what the license is": the read threw, or a status this switch does not classify.</summary>
    internal const string StatusUnknownMessage = "License status unknown — " + LicensePageLinkText;

    /// <summary>
    /// True when the cached status lets the user start new work; false with the refusal copy otherwise.
    /// <paramref name="trialEnded"/> is true only for an Unlicensed status whose free trial ran out (LNC-11).
    /// A throwing read blocks: the gate fails closed and the cause is logged.
    /// </summary>
    internal static bool Allows(LicenseService license, out string blockedMessage, out bool trialEnded)
    {
        LicenseStatus status;
        bool storedKeyExpired;
        trialEnded = false;
        try
        {
            status = license.GetCachedStatus();
            // Expired-key nuance (LIC-4): read only on the rare Invalid path, off the per-press hot path.
            storedKeyExpired = status == LicenseStatus.Invalid && license.IsStoredKeyExpired();
            // Ended-trial nuance (LIC-21 PR A): read only on the blocked Unlicensed path.
            trialEnded = status == LicenseStatus.Unlicensed && license.HasFirstRunGraceEnded();
        }
        catch (Exception ex)
        {
            // Our own read (settings, DPAPI, fingerprint) threw, a defect by definition: Error once per type per run, Warning after.
            Logger.Write(Helpers.SessionErrorBudget.LevelFor("license-gate-threw:" + ex.GetType().Name), ex,
                "License gate: GetCachedStatus threw — failing closed and blocking recording");
            blockedMessage = StatusUnknownMessage;
            return false;
        }

        if (!LicenseService.IsRecordingBlocked(status))
        {
            blockedMessage = string.Empty;
            return true;
        }

        blockedMessage = MessageForBlockedStatus(status, storedKeyExpired, trialEnded);
        return false;
    }

    /// <summary>
    /// The refusal copy for a blocked <see cref="LicenseStatus"/>. The default arm logs loudly: a new
    /// status added without an arm here is our defect and must not fall through silently.
    /// </summary>
    internal static string MessageForBlockedStatus(LicenseStatus status, bool storedKeyExpired = false, bool trialEnded = false)
    {
        switch (status)
        {
            // The free trial ends as Unlicensed (LIC-21), so trialEnded is what names the reason.
            case LicenseStatus.Unlicensed:
                return trialEnded
                    ? "Your free trial has ended — " + LicensePageLinkText
                    : "License required — " + LicensePageLinkText;
            // Offline too long, or a fresh session's cache aged out before reconcile: neutral copy covers both.
            case LicenseStatus.GraceExpired:
                return "License needs revalidation — " + LicensePageLinkText;
            // Expired keys collapse to Invalid (LIC-4); the flag names the KEY, never the free trial.
            case LicenseStatus.Invalid:
                return storedKeyExpired
                    ? "Your license key has expired — " + LicensePageLinkText
                    : "License invalid — " + LicensePageLinkText;
            case LicenseStatus.DisabledReadOnly:
                return "License disabled — " + LicensePageLinkText;
            default:
                Logger.Write(Helpers.SessionErrorBudget.LevelFor("license-gate-unclassified:" + status),
                    "License gate: unclassified blocked status {Status} — using generic message", status);
                return StatusUnknownMessage;
        }
    }

    /// <summary>
    /// Splits a refusal into its lead text and the <see cref="LicensePageLinkText"/> tail, so a page can
    /// render the tail as a link; a message without that tail returns it whole and no link.
    /// </summary>
    internal static (string Lead, string? Link) SplitForLink(string message) =>
        message.EndsWith(LicensePageLinkText, StringComparison.Ordinal)
            ? (message[..^LicensePageLinkText.Length], LicensePageLinkText)
            : (message, null);
}
