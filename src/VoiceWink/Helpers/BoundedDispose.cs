namespace VoiceWink.Helpers;

/// <summary>Disposes an async-disposable from synchronous teardown, waiting at most a bounded time (TRN-112).</summary>
internal static class BoundedDispose
{
    /// <summary>True when disposal finished in time; false when it is still running or threw, so the caller skips anything the native worker may still use.</summary>
    public static bool TryDispose(IAsyncDisposable target, TimeSpan timeout)
    {
        // Task.Run: the caller may be the UI thread, whose sync context the awaited disposal must not need.
        var task = Task.Run(() => target.DisposeAsync().AsTask());
        try
        {
            return task.Wait(timeout);
        }
        catch (AggregateException)
        {
            return false;
        }
    }
}
