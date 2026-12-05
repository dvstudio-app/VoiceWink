namespace VoiceWink.Services.System;

/// <summary>REL-56/57: a backup refused as an expected outcome (the file failed the gate, an export over the size limit, or persistence suppressed by a data wipe) — logged at Warning, never a Sentry event.</summary>
public sealed class BackupFileRefusedException : InvalidOperationException
{
    public BackupFileRefusedException(string message) : base(message) { }
}
