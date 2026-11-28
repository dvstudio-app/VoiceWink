using Serilog;

namespace VoiceWink.Helpers;

/// <summary>REL-56: logs a failure at a user-chosen file's boundary at Error; a file-access exception names the path, so Sentry gets its type and HResult while its text stays in the local file.</summary>
internal static class UserFileFailureLog
{
    /// <summary>True when the exception, or one it wraps, is a file-access failure whose message can carry the path.</summary>
    internal static bool CarriesFilePath(Exception ex)
    {
        if (ex is IOException or UnauthorizedAccessException) return true;
        if (ex is AggregateException aggregate && aggregate.InnerExceptions.Any(CarriesFilePath)) return true;
        return ex.InnerException is { } inner && CarriesFilePath(inner);
    }

    /// <summary>Logs "<paramref name="operation"/> failed" at Error, never attaching a path-carrying exception (the enricher cannot redact one).</summary>
    internal static void Error(ILogger logger, Exception ex, string operation)
    {
        if (CarriesFilePath(ex)) // REL-56: the operation is template text, so Sentry groups each site's failures apart; callers pass a constant
            logger.Error(operation + " failed: {ExceptionType:l} (HResult 0x{HResult:X8}) {LocalException}",
                ex.GetType().Name, ex.HResult, LogValueSanitizer.SingleLine(ex.ToString()));
        else
            logger.Error(ex, "{Operation:l} failed", operation);
    }
}
