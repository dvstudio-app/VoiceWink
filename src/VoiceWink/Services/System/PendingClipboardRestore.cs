namespace VoiceWink.Services.System;

/// <summary>PST-19: the newest scheduled clipboard restore, read and changed under ClipboardService's write lease.</summary>
internal sealed class PendingClipboardRestore
{
    private readonly object _gate = new();
    private long _lastId;
    private long _id;
    private ClipboardService.ClipboardSnapshot? _snapshot;
    private string? _pastedText;
    private uint _sequence;

    /// <summary>Windows' format that asks every clipboard tool to skip the content; its presence is the request.</summary>
    internal const string MonitorExclusionFormat = "ExcludeClipboardContentFromMonitorProcessing";

    /// <summary>PST-25: the copy asks not to be kept (a password manager's, or our own paste), so a restore could outlive its owner's timed clear.</summary>
    /// <param name="markers">The history and cloud formats present; the value 0 is the request, and GlobalSize may round the data up.</param>
    internal static bool AsksNotToBeKept(
        bool hiddenFromMonitors, IReadOnlyCollection<uint> markers, IEnumerable<(uint format, byte[] data)> formats)
        // shortcut: a copy made by a browser extension carries no marker and is put back; add it if browsers let extensions mark one.
        => hiddenFromMonitors || formats.Any(f => markers.Contains(f.format) && f.data.Take(4).All(b => b == 0));

    /// <summary>PST-25: whether the clipboard is still the one our write left; 0 = the number could not be read, so never.</summary>
    public static bool IsUnchanged(uint writtenSequence, uint currentSequence)
        => writtenSequence != 0 && writtenSequence == currentSequence;

    /// <summary>Record the restore a proven paste scheduled; it replaces any earlier one. Returns its id.</summary>
    /// <param name="sequence">The clipboard sequence number right after that paste's own write.</param>
    public long Park(ClipboardService.ClipboardSnapshot snapshot, string pastedText, uint sequence)
    {
        lock (_gate)
        {
            _id = ++_lastId;
            _snapshot = snapshot;
            _pastedText = pastedText;
            _sequence = sequence;
            return _id;
        }
    }

    /// <summary>The pending original while the clipboard is still that paste's (same number, and same text unless the capture failed); else the fresh one, dropping the stale entry.</summary>
    /// <param name="sequence">Read before the capture, so a copy made in between differs in text.</param>
    public ClipboardService.ClipboardSnapshot? ChooseOriginal(ClipboardService.ClipboardSnapshot? fresh, uint sequence)
    {
        lock (_gate)
        {
            if (_snapshot is null) return fresh;
            if (IsUnchanged(_sequence, sequence)
                && (fresh is null || string.Equals(fresh.UnicodeText, _pastedText, StringComparison.Ordinal)))
                return _snapshot;
            // Something else was copied since, so its restore would skip; a later failed capture must not borrow it.
            _snapshot = null;
            _pastedText = null;
            return fresh;
        }
    }

    /// <summary>Drop the pending restore: an in-process write emptied the clipboard it would compare against.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _snapshot = null;
            _pastedText = null;
        }
    }

    /// <summary>True, and empties the slot, only while <paramref name="id"/> is still the pending restore.</summary>
    public bool TryClaim(long id)
    {
        lock (_gate)
        {
            if (_snapshot is null || _id != id) return false;
            _snapshot = null;
            _pastedText = null;
            return true;
        }
    }
}
