namespace VoiceWink.Helpers;

/// <summary>PILL-12: an AI rewrite the user can end to keep the plain text.</summary>
internal static class SkippableRewrite
{
    /// <summary>The rewrite, or cancellation once <paramref name="skip"/> fired: a late reply never replaces the kept text, and a late failure never withholds it.</summary>
    internal static async Task<string> RunAsync(Func<CancellationToken, Task<string>> rewrite, CancellationToken skip)
    {
        try
        {
            var reply = await rewrite(skip);
            skip.ThrowIfCancellationRequested();
            return reply;
        }
        catch (Exception ex) when (skip.IsCancellationRequested && ex is not OperationCanceledException)
        {
            throw new OperationCanceledException(ex.Message, ex, skip);
        }
    }
}
