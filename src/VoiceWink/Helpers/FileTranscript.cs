using System.Text;
using VoiceWink.Models.Entities;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;

namespace VoiceWink.Helpers;

/// <summary>TRN-104b: the last file transcript, kept in memory only until the user saves, copies or discards it.</summary>
internal sealed class FileTranscript
{
    internal enum HistoryState { None, Saving, Saved }

    /// <summary>An unsaved transcript holds an automatic update for at most this long, so a forgotten one cannot block updates.</summary>
    internal static readonly TimeSpan MaxUpdateHold = TimeSpan.FromHours(24);

    private static volatile FileTranscript? _current;

    /// <summary>Replacing or dropping a transcript stops the enhancement running on it (TRN-115).</summary>
    public static FileTranscript? Current
    {
        get => _current;
        set
        {
            var old = _current;
            _current = value;
            if (!ReferenceEquals(old, value)) old?.StopEnhancing?.Invoke();
        }
    }

    /// <summary>Something would be lost with the transcript: its text, its enhanced text, or the enhancement still running on it.</summary>
    public static bool HasUnsaved =>
        Current is { } transcript && (!transcript._saved || transcript.IsEnhancing || transcript.Enhanced is { IsSaved: false });

    /// <summary>What the question before losing it says; only meaningful while <see cref="HasUnsaved"/>.</summary>
    public static string UnsavedWarning => Current switch
    {
        { _saved: true, IsEnhancing: true } => "The enhancement is still running.",
        { _saved: true } => "The enhanced text hasn't been saved.",
        _ => "It hasn't been saved.",
    };

    private bool _saved;

    /// <summary>TRN-115: the last enhancement's result, beside the text and never in its place.</summary>
    public EnhancedText? Enhanced { get; set; }

    /// <summary>TRN-115: the enhancement last started on this transcript, whatever came of it; the picker opens on it.</summary>
    public string? LastEnhancementId { get; set; }

    /// <summary>TRN-115: stops the enhancement running on this transcript; null while none runs.</summary>
    public Action? StopEnhancing { get; set; }

    public bool IsEnhancing => StopEnhancing is not null;

    /// <summary>The text the page shows, copies and saves as a file.</summary>
    public required string Text { get; init; }

    /// <summary>The engine's own words: what History stores for a dictation too.</summary>
    public required string RawText { get; init; }

    public required string SourceName { get; init; }
    public required string ModelName { get; init; }
    public string? Language { get; init; }
    public double AudioSeconds { get; init; }

    /// <summary>TRN-120: parts of the audio the engine returned no text for.</summary>
    public int LostChunks { get; init; }

    /// <summary>TRN-120: the audio file's full path, to run it again; private data, never logged or stored.</summary>
    public string? SourcePath { get; init; }

    public long FinishedAtTicks { get; init; } = Environment.TickCount64;

    public HistoryState History { get; private set; }

    /// <summary>The user has the text elsewhere: saved, or copied by their own click (the automatic copy does not count).</summary>
    public void MarkSaved() => _saved = true;

    public string SuggestedFileName =>
        Path.GetFileNameWithoutExtension(SourceName) is { } name && !string.IsNullOrWhiteSpace(name) ? name : "transcript";

    /// <summary>The enhanced text's file name; a title can hold characters Windows refuses in one.</summary>
    public string SuggestedNameFor(EnhancedText enhanced) =>
        string.Concat(enhanced.Title.Split(Path.GetInvalidFileNameChars())).Trim() is { Length: > 0 } title
            ? $"{SuggestedFileName} - {title}" : SuggestedFileName;

    /// <summary>Whether an automatic update's restart must wait; <paramref name="nowTicks"/> is on the TickCount64 clock.</summary>
    public static bool HoldsUpdate(long nowTicks)
    {
        return Current is { } transcript
            && ((!transcript._saved && Recent(transcript.FinishedAtTicks))
                || (transcript.Enhanced is { IsSaved: false } enhanced && Recent(enhanced.FinishedAtTicks)));

        bool Recent(long finishedAtTicks) => nowTicks - finishedAtTicks < (long)MaxUpdateHold.TotalMilliseconds;
    }

    /// <summary>Writes the text file; a failed write leaves the transcript unsaved.</summary>
    public async Task SaveTextAsync(string path)
    {
        await WriteTextFileAsync(path, Text);
        _saved = true;
    }

    /// <summary>UTF-8 with a byte-order mark and Windows line ends.</summary>
    private static Task WriteTextFileAsync(string path, string text) =>
        File.WriteAllTextAsync(path, text.ReplaceLineEndings("\r\n"), Encoding.UTF8);

    /// <summary>TRN-115: one enhancement's result, with a saved state of its own, so a late save of an older result never marks a newer one.</summary>
    internal sealed class EnhancedText
    {
        public required string Title { get; init; }
        public required string Text { get; init; }
        public long FinishedAtTicks { get; init; } = Environment.TickCount64;
        public bool IsSaved { get; private set; }

        public void MarkSaved() => IsSaved = true;

        public async Task SaveTextAsync(string path)
        {
            await WriteTextFileAsync(path, Text);
            IsSaved = true;
        }
    }

    /// <summary>Writes one History row; null when a row is already there or on its way.</summary>
    public async Task<RowWriteDisposition?> SaveToHistoryAsync(TranscriptionHistoryWriter writer)
    {
        if (History != HistoryState.None) return null;
        History = HistoryState.Saving;
        var committed = false;
        try
        {
            var record = new TranscriptionRecord
            {
                Text = RawText,
                Timestamp = DateTime.UtcNow, // the save, not the decode: retention would otherwise delete an older one at once
                DurationSeconds = AudioSeconds,
                ModelName = ModelName,
                Language = Language,
            };
            var result = await writer.TryWriteWithDispositionAsync(record);
            // An Id means the row was written even though the save then threw; a retry would add a second one.
            committed = result.Disposition == RowWriteDisposition.Committed || record.Id != 0;
            if (committed) _saved = true;
            return committed ? RowWriteDisposition.Committed : result.Disposition;
        }
        finally
        {
            History = committed ? HistoryState.Saved : HistoryState.None;
        }
    }

    /// <summary>The status line after "Save to History"; <paramref name="retentionMinutes"/> is null while History keeps everything.</summary>
    public static string HistoryStatus(RowWriteDisposition disposition, int? retentionMinutes) => disposition switch
    {
        RowWriteDisposition.Committed when retentionMinutes is { } minutes =>
            $"Saved to History, which deletes it after {RetentionText(minutes)}.",
        RowWriteDisposition.Committed => "Saved to History.",
        RowWriteDisposition.Disabled => "Not saved: turn on History on the History page first.",
        _ => "Couldn't save to History. Try again.",
    };

    /// <summary>How long auto-delete keeps a History entry, read as <c>TranscriptionCleanupService</c> reads it; null while it is off (HIS-27).</summary>
    public static int? RetentionMinutes(SettingsService settings) =>
        settings.GetBoolDefaulted(AppDefaults.IsTranscriptionCleanupEnabled)
            ? settings.GetInt(AppDefaults.TranscriptionRetentionMinutes, 10080)
            : null;

    /// <summary>The History page's line on how long entries stay (HIS-27).</summary>
    public static string HistoryKeptLine(int? retentionMinutes) => retentionMinutes is { } minutes
        ? $"Kept on this PC and deleted after {RetentionText(minutes)}"
        : "Kept on this PC until you delete it";

    private static string RetentionText(int minutes) => minutes switch
    {
        60 => "1 hour",
        > 1440 when minutes % 1440 == 0 => $"{minutes / 1440} days",
        _ when minutes % 60 == 0 => $"{minutes / 60} hours",
        _ => $"{minutes} minutes",
    };
}
