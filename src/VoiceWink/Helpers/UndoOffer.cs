using Serilog;

namespace VoiceWink.Helpers;

/// <summary>HIS-26: the one undo a page offers after a single delete, open for five seconds; UI-thread-affine.</summary>
public sealed class UndoOffer
{
    private static ILogger Logger => Log.ForContext<UndoOffer>();

    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

    private sealed record Entry(Func<Task> Undo, Func<Task>? Ended, CancellationTokenSource Expiry);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private Entry? _open;

    public UndoOffer(Func<TimeSpan, CancellationToken, Task>? delay = null) => _delay = delay ?? Task.Delay;

    /// <summary>Raised when an offer opens, is replaced or closes.</summary>
    public event Action? Changed;

    public bool IsOpen => _open != null;

    /// <summary>Opens an offer, ending the earlier one; <paramref name="ended"/> runs once if the undo is never taken.</summary>
    public void Offer(Func<Task> undo, Func<Task>? ended = null)
    {
        var earlier = _open;
        var entry = new Entry(undo, ended, new CancellationTokenSource());
        _open = entry;
        if (earlier != null)
        {
            earlier.Expiry.Cancel();
            _ = RunEndedAsync(earlier);
        }
        Changed?.Invoke();
        _ = ExpireAsync(entry);
    }

    /// <summary>Takes the undo; when it fails the offer opens again, so the deleted item is not lost to one failed write.</summary>
    public async Task UndoAsync()
    {
        if (Close() is not { } entry) return;
        try
        {
            await entry.Undo();
        }
        catch
        {
            if (_open == null) Offer(entry.Undo, entry.Ended);
            else await RunEndedAsync(entry); // a newer delete holds the line now
            throw;
        }
    }

    /// <summary>Closes the offer without undoing.</summary>
    public Task EndAsync() => Close() is { } entry ? RunEndedAsync(entry) : Task.CompletedTask;

    private Entry? Close()
    {
        var entry = _open;
        if (entry == null) return null;
        _open = null;
        entry.Expiry.Cancel();
        Changed?.Invoke();
        return entry;
    }

    private async Task ExpireAsync(Entry entry)
    {
        try { await _delay(Window, entry.Expiry.Token); }
        catch (OperationCanceledException) { return; }
        if (ReferenceEquals(_open, entry)) await EndAsync();
    }

    private static async Task RunEndedAsync(Entry entry)
    {
        if (entry.Ended == null) return;
        try { await entry.Ended().ConfigureAwait(false); }
        catch (Exception ex) { Logger.Warning(ex, "Finishing a delete failed"); }
    }
}
