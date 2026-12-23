namespace VoiceWink.Helpers;

/// <summary>PST-27: where the Retry form offers to put the text; absent when there is no window to paste into.</summary>
/// <param name="AppName">The captured window's app, already safe to show.</param>
/// <param name="IsOriginalTarget">Whether that window is the one the dictation was meant for; anything else makes keeping the text the default.</param>
public sealed record RetryDestination(string AppName, bool IsOriginalTarget)
{
    internal const string KeepText = "Keep the text here";
    internal const string UnknownApp = "The window in front";

    private const int AppRow = 0;
    private const int MaxNameLength = 40;

    internal string[] Rows => [AppName, KeepText];

    internal int PreselectedRow => IsOriginalTarget ? AppRow : AppRow + 1;

    /// <summary>Only the app's own row pastes, so a box with nothing selected keeps the text.</summary>
    internal static bool KeepsText(int selectedRow) => selectedRow != AppRow;

    /// <summary>The original window is only compared here, never pasted to: Windows recycles handles, hence the process id beside it.</summary>
    internal static RetryDestination For(PasteTargetSnapshot captured, IntPtr originalWindow, uint originalPid, string? appName)
        => new(
            UntrustedTextSanitizer.Sanitize(appName, MaxNameLength) ?? UnknownApp,
            originalPid != 0 && captured.Hwnd == originalWindow && captured.Pid == originalPid);
}
