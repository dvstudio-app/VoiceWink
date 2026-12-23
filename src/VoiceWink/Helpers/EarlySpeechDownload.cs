using Windows.Networking.Connectivity;

namespace VoiceWink.Helpers;

/// <summary>ONB-15: which speech model Express setup has downloading; the Models page's view model runs it. UI thread only.</summary>
/// <param name="start">Starts the model's download; the task ends when that attempt has ended.</param>
/// <param name="cancel">Cancels the model's running attempt without recording a user Cancel.</param>
/// <param name="isDownloading">Whether the model is downloading, whoever started it.</param>
/// <param name="wasCancelledByUser">Whether the user pressed Cancel on the model since its last start.</param>
internal sealed class EarlySpeechDownload(
    Func<string, Task> start, Action<string> cancel,
    Func<string, bool> isDownloading, Func<string, bool> wasCancelledByUser)
{
    private readonly Dictionary<string, Task> _ending = new(StringComparer.OrdinalIgnoreCase);
    // Per model, so a click for one never starts another on a metered connection.
    private readonly Dictionary<string, bool> _switch = new(StringComparer.OrdinalIgnoreCase);
    private Task _attempt = Task.CompletedTask;
    private int _generation;

    /// <summary>The model setup's own download is for, or null when setup started none.</summary>
    internal string? Current { get; private set; }

    /// <summary>Makes <paramref name="model"/> (null: none) setup's one download; cancels only setup's own download of another.</summary>
    internal void Want(string? model)
    {
        var running = !_attempt.IsCompleted;
        if (running && Same(Current, model))
            return;

        var generation = ++_generation;
        if (running && Current is { } previous)
        {
            _ending[previous] = _attempt;
            cancel(previous);
        }
        Current = null;
        _attempt = Task.CompletedTask;
        if (model is null)
            return;

        if (_ending.TryGetValue(model, out var ending) && !ending.IsCompleted)
        {
            Current = model;
            _attempt = StartAfterAsync(ending, model, generation);
        }
        else if (!isDownloading(model))
        {
            Current = model;
            _attempt = start(model);
        }
    }

    // The view model ignores a start while the cancelled attempt is still ending, so the new one waits for it.
    private async Task StartAfterAsync(Task ending, string model, int generation)
    {
        await ending;
        if (generation == _generation && !wasCancelledByUser(model))
            await start(model);
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Keeps the user's click on the model's switch.</summary>
    internal void SetSwitch(string model, bool on) => _switch[model] = on;

    /// <summary>The model's switch position: the user's, else on only where a large download costs nothing extra and no Cancel stands.</summary>
    internal bool SwitchOn(string model, bool unrestricted)
        => _switch.TryGetValue(model, out var on) ? on : unrestricted && !wasCancelledByUser(model);

    /// <summary>Whether Continue starts the model's download; a start uses up the user's click, so the next one asks again.</summary>
    internal bool StartsOnContinue(string model, bool shownOn, bool unrestrictedNow)
    {
        var starts = shownOn && (_switch.ContainsKey(model) || unrestrictedNow);
        if (starts)
            _switch.Remove(model);
        return starts;
    }

    internal static string SwitchLabel(string name, long bytes) => $"Download {name} ({DownloadProgressText.Size(bytes)}) now";

    /// <summary>The line under the switch, or null while it is on.</summary>
    internal static string? OffNote(bool on, bool cancelledByUser, bool unrestricted)
        => on ? null
         : cancelledByUser ? "Download cancelled. You can start it from Home after setup."
         : unrestricted ? "The download starts when you finish setup."
         : "Your connection may be metered. The download starts when you finish setup.";

    /// <summary>Whether Windows reports the internet connection as unrestricted; unknown or unreadable is not.</summary>
    internal static bool ConnectionIsUnrestricted()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost() is { } cost
                   && IsUnrestricted(cost.NetworkCostType, cost.Roaming, cost.OverDataLimit);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("Could not read the connection cost: {ErrorType}", ex.GetType().Name);
            return false;
        }
    }

    internal static bool IsUnrestricted(NetworkCostType cost, bool roaming, bool overDataLimit)
        => cost == NetworkCostType.Unrestricted && !roaming && !overDataLimit;
}
