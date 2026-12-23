using VoiceWink.Models;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Helpers;

/// <summary>REL-68: the text a take produced, so Home can show it again when the take is given back.</summary>
internal sealed record TakeText(string Transcription, DictationText? Dictation, int? HistoryId);

/// <summary>REL-68: a take that failed, lost speech or was not confirmed as pasted, with what its pill said.</summary>
internal sealed record UnresolvedTake(
    TranscriptionRetryContext Context, MiniRecorderTone Tone, string? PillText,
    bool Unconfirmed, LastTakeReport? Report, TakeText? Text)
{
    /// <summary>A take is identified by its recording, never by its text: two takes can say the same.</summary>
    public string Id => Context.WavPath;
}

/// <summary>REL-68: two unresolved takes, of which one can stay.</summary>
internal sealed record KeepQuestion(
    UnresolvedTake Earlier, double EarlierSeconds, UnresolvedTake Latest, double LatestSeconds);

/// <summary>REL-68: the answer to a <see cref="KeepQuestion"/>.</summary>
public enum KeepChoice { Earlier, Latest }

/// <summary>REL-68: how a pipeline run ended, as far as the kept take is concerned.</summary>
/// <param name="Report">Null for a run that says nothing about the take, such as a cancelled one.</param>
internal sealed record TakeOutcome(string? Path, bool Delivered, LastTakeReport? Report, TakeText? Text);

/// <summary>REL-68: what the caller still has to do after <see cref="UnresolvedTakeKeeper.Settle"/>.</summary>
internal enum TakeSettlement { Nothing, Restore, RestoreAfterNoSpeech, HeldDeleted, Ask }

/// <summary>
/// REL-68: keeps ONE unresolved take until a later take is delivered, the user clears it or the app closes. UI thread only.
/// </summary>
public sealed class UnresolvedTakeKeeper
{
    internal const double LongTakeSeconds = 30;
    private const double BytesPerSecond = 32_000; // 16 kHz mono 16-bit

    private sealed record Note(string Id, bool Unconfirmed, LastTakeReport? Report, TakeText? Text);

    private readonly RedoCoordinator _coordinator;
    private readonly LastRecordingSlot _slot;
    private readonly Func<string, long?> _length;
    private UnresolvedTake? _held;
    private KeepQuestion? _question;
    private Note? _note;

    /// <param name="length">The file's length in bytes, null when it is gone.</param>
    public UnresolvedTakeKeeper(
        RedoCoordinator coordinator, LastRecordingSlot slot, Func<string, long?>? length = null)
    {
        _coordinator = coordinator;
        _slot = slot;
        _length = length ?? (static path => new FileInfo(path) is { Exists: true } file ? file.Length : null);
    }

    /// <summary>The take the user can act on now; derived on every read, so it cannot disagree with the armed Retry.</summary>
    internal UnresolvedTake? Open
    {
        get
        {
            if (_coordinator.LastRetryContext is { } retry)
            {
                var note = NoteFor(retry.WavPath);
                return new(retry, _coordinator.RetryTone, _coordinator.RetryStatusText,
                    note?.Unconfirmed == true, note?.Report, note?.Text);
            }
            return _slot.Current is { } last && NoteFor(last.WavPath) is { Unconfirmed: true } known
                ? new(PartialDecodeNotice.RetryContextFor(last), MiniRecorderTone.Warning,
                    PasteResultPresentation.DeliveryUncertainMessage, true, known.Report, known.Text)
                : null;
        }
    }

    internal KeepQuestion? Question => _question;

    /// <summary>A quit now would lose a recording the user has not dealt with.</summary>
    public bool HasUnresolved => _held != null || _question != null || Open != null;

    /// <summary>A failed or partly heard take is waiting behind the current recording.</summary>
    internal bool HoldsFailedTake => _held is { Unconfirmed: false };

    /// <summary>A run's text went out: whether its paste is unconfirmed. Called before the run arms its pill, which reads <see cref="DoneTakeFor"/>.</summary>
    internal void NotePaste(string id, bool unconfirmed)
    {
        if (unconfirmed) _note = new(id, true, null, null);
        else if (Same(_note?.Id, id)) _note = null; // a retry of an unconfirmed take landed this time
    }

    /// <summary>The take a pill's Done button clears, or null for no button: only the unconfirmed take this pill came from.</summary>
    internal string? DoneTakeFor(ArmedAffordance kind)
    {
        var id = kind switch
        {
            ArmedAffordance.Retry => _coordinator.LastRetryContext?.WavPath,
            ArmedAffordance.Redo => _coordinator.LastContext?.SourceTake,
            _ => null,
        };
        return id != null && NoteFor(id)?.Unconfirmed == true ? id : null;
    }

    /// <summary>A recording starts: the open take steps aside until <see cref="Settle"/> or <see cref="TakeBack"/>.</summary>
    internal void Hold()
    {
        if (_question is { } question)
        {
            _question = null;
            if (KeepsEarlier(question, null)) _held = question.Earlier;
        }
        if (Open is not { } open) return;
        Detach(open);
        var earlier = _held; // still held when a superseded start never settled
        _held = open;
        if (earlier == null || Same(earlier.Id, open.Id)) return;
        if ((Seconds(earlier.Id) ?? 0) >= (Seconds(open.Id) ?? 0)) _held = earlier;
        Dispose(ReferenceEquals(_held, earlier) ? open : earlier, "superseded");
    }

    /// <summary>The held take for the caller to arm again, exactly once; null when there is none or a newer Retry is armed.</summary>
    internal UnresolvedTake? TakeBack()
    {
        if (_held is not { } held || _coordinator.LastRetryContext != null) return null;
        _held = null;
        return Reopen(held);
    }

    /// <summary>A pipeline run ended: records what it says about its own take and decides about the held one.</summary>
    internal TakeSettlement Settle(TakeOutcome run)
    {
        var latest = Open is { } open && Same(open.Id, run.Path) ? open : null;
        if (latest == null)
        {
            if (Same(_note?.Id, run.Path)) _note = null;
        }
        else if (run.Report != null)
        {
            _note = new(latest.Id, latest.Unconfirmed, run.Report, run.Text ?? latest.Text);
            latest = Open!;
        }

        if (_held is not { } held) return TakeSettlement.Nothing;
        if (latest == null) return run.Delivered ? DropHeld() : TakeSettlement.Restore;
        if (Same(held.Id, latest.Id))
        {
            _held = null;
            return TakeSettlement.Nothing;
        }
        var latestSeconds = Seconds(latest.Id) ?? 0;
        if (Seconds(held.Id) is not { } heldSeconds) return DropHeld();
        if (run.Report?.Heard == TakeHeard.NoSpeech && latestSeconds < LongTakeSeconds)
        {
            Close(latest, "no speech, an earlier take is kept");
            return TakeSettlement.RestoreAfterNoSpeech;
        }
        if (heldSeconds < LongTakeSeconds) return DropHeld();
        _held = null;
        _question = new(held, heldSeconds, latest, latestSeconds);
        return TakeSettlement.Ask;
    }

    /// <summary>Applies the user's choice (null = keep the longer); returns the take to arm again, null when the latest stays or the question is stale.</summary>
    internal UnresolvedTake? Answer(KeepQuestion question, KeepChoice? choice)
    {
        if (!ReferenceEquals(_question, question)) return null;
        _question = null;
        return KeepsEarlier(question, choice) ? Reopen(question.Earlier) : null;
    }

    /// <summary>A redo of this take was pasted: it is resolved, and its recording is the ordinary last recording again.</summary>
    internal bool Confirm(string? id)
    {
        if (Open is not { Unconfirmed: true } open || !Same(open.Id, id)) return false;
        if (_coordinator.LastRetryContext != null) Close(open, "confirmed");
        _note = null;
        return true;
    }

    /// <summary>The user is done with this take: its recording goes. False when another take is open now.</summary>
    internal bool Clear(string? id)
    {
        if (Open is not { } open || !Same(open.Id, id)) return false;
        Close(open, "cleared by the user");
        return true;
    }

    private bool KeepsEarlier(KeepQuestion question, KeepChoice? choice)
    {
        var latest = Open is { } open && Same(open.Id, question.Latest.Id) ? open : null;
        var latestUsable = latest != null && Seconds(latest.Id) != null;
        var wantsEarlier = choice == null
            ? question.EarlierSeconds >= question.LatestSeconds
            : choice == KeepChoice.Earlier;
        // The survivor's file is checked before the other one goes.
        if (Seconds(question.Earlier.Id) == null || (latestUsable && !wantsEarlier))
        {
            Dispose(question.Earlier, "superseded");
            return false;
        }
        if (latest != null) Close(latest, "superseded");
        return true;
    }

    private UnresolvedTake? Reopen(UnresolvedTake take)
    {
        if (Seconds(take.Id) == null)
        {
            Dispose(take, "missing");
            return null;
        }
        _note = new(take.Id, take.Unconfirmed, take.Report, take.Text);
        // REL-63: a copy, so a dialog left open across the recording sees a new arming and abandons.
        return take with { Context = take.Context with { } };
    }

    private TakeSettlement DropHeld()
    {
        var held = _held!;
        _held = null;
        Dispose(held, "superseded");
        return held.Unconfirmed ? TakeSettlement.Nothing : TakeSettlement.HeldDeleted;
    }

    private void Close(UnresolvedTake take, string reason)
    {
        Detach(take);
        _note = null;
        Dispose(take, reason);
    }

    private void Dispose(UnresolvedTake take, string reason) => _slot.Release(take.Context, reason);

    private void Detach(UnresolvedTake open)
    {
        if (Same(_coordinator.LastRetryContext?.WavPath, open.Id)) _coordinator.ClearRetry();
        else if (_slot.Current is { } last && Same(last.WavPath, open.Id)) _slot.TryTake(last);
    }

    private Note? NoteFor(string id) => Same(_note?.Id, id) ? _note : null;

    private double? Seconds(string id) => _length(id) / BytesPerSecond;

    private static bool Same(string? a, string? b) => a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
