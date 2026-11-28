namespace VoiceWink.Services.System;

/// <summary>REL-56: the backup file gate refused the file the user picked — an expected outcome, logged at Warning, never a Sentry event.</summary>
public sealed class BackupFileRefusedException : InvalidOperationException
{
    public BackupFileRefusedException(string message) : base(message) { }
}
