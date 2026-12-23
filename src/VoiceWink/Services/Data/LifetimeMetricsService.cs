using System.Threading;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models.Entities;
using VoiceWink.Services.System;

namespace VoiceWink.Services.Data;

/// <summary>
/// Tracks lifetime usage metrics independently from deletable transcription history.
/// Seeds once from existing history so upgrades keep prior totals. "Today" is the USER'S
/// LOCAL calendar day via <see cref="LocalDayBoundary"/> (G3, 2026-07-14 — the old UTC-date
/// comparison rolled the tile at 01:00/02:00 Belgian time).
/// </summary>
public sealed class LifetimeMetricsService
{
    private static ILogger Logger => Log.ForContext<LifetimeMetricsService>();

    private readonly SettingsService _settings;
    private readonly TranscriptionHistoryService _history;
    private readonly LocalDayBoundary _boundary;
    // LNC-14: the days-of-use count, recorded here because this is where every finished dictation
    // and image is recorded whether or not History is on. Same boundary, so tests seam both together.
    private readonly UsageDays _usageDays;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    // UI-61: one path is enough, because a recording that starts drops every kept Retry and last recording.
    // shortcut: the first delivered text counts even if a Retry recovers more, add the difference when totals must match the final text.
    private string? _lastCountedRecording;
    // LIC-46: apart from the one above, so a Retry that completes a partial text still adds its one.
    private string? _lastCompleteRecording;

    public event Action? MetricsChanged;

    public LifetimeMetricsService(SettingsService settings, TranscriptionHistoryService history)
        : this(settings, history, LocalDayBoundary.CreateSystem())
    {
    }

    /// <summary>Test seam: injected zone + clock (see <see cref="LocalDayBoundary"/>).</summary>
    internal LifetimeMetricsService(SettingsService settings, TranscriptionHistoryService history, LocalDayBoundary boundary)
    {
        _settings = settings;
        _history = history;
        _boundary = boundary;
        _usageDays = new UsageDays(settings, boundary);
    }

    public Task InitializeAsync(CancellationToken ct = default) => EnsureInitializedAsync(ct);

    public async Task<MetricsAggregate> GetAggregateStatsAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snap = Snapshot();
            var raw = ReadStateUnsafe(snap);
            var current = NormalizeToday(MigrateIfLegacy(raw, snap), snap);
            if (current != raw)
                WriteStateUnsafe(current);
            return ToAggregate(current);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>LIC-46: dictations with complete text since the first one the totals hold, and their distinct local days (null when only the days are unknown); null when the count is unknown.</summary>
    public (int Dictations, int? Days)? CompleteUse =>
        TryReadState(out var state) && state.CompleteDictations is int dictations ? (dictations, state.DictationDays) : null;

    /// <summary>Counts a finished dictation; transcribing the same <paramref name="recordingPath"/> again adds nothing (UI-61), except to <see cref="CompleteUse"/> when it is the first <paramref name="complete"/> text (LIC-46).</summary>
    public async Task RecordTranscriptionAsync(string metricsText, DateTime timestampUtc, string? recordingPath = null, bool complete = true, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var again = IsSameRecording(recordingPath, _lastCountedRecording);
            var addsComplete = complete && !IsSameRecording(recordingPath, _lastCompleteRecording);
            if (again && !addsComplete)
                return;

            var snap = Snapshot();
            var state = NormalizeToday(MigrateIfLegacy(ReadStateUnsafe(snap), snap), snap);
            var metricsTimestampUtc = timestampUtc.Kind == DateTimeKind.Utc
                ? timestampUtc
                : timestampUtc.ToUniversalTime();

            // LIC-46: only from the first dictation these totals hold, so the two always cover the same use.
            if (state.Total == 0)
                state = state with { CompleteDictations = 0, DictationDays = 0 };
            if (addsComplete)
            {
                state = CountComplete(state, _boundary.LocalDateOf(metricsTimestampUtc));
                _lastCompleteRecording = recordingPath;
            }
            if (!again)
                state = state with
                {
                    Total = state.Total + 1,
                    TotalCharacters = state.TotalCharacters + metricsText.Length,
                    TotalWords = state.TotalWords + CountWords(metricsText),
                    Today = _boundary.LocalDateOf(metricsTimestampUtc) == snap.TodayLocal
                        ? state.Today + 1
                        : state.Today
                };

            WriteStateUnsafe(state);
            if (again)
                return;

            _lastCountedRecording = recordingPath;
            // Under the same lock, so two completions landing together cannot both count a new day.
            _usageDays.Record(metricsTimestampUtc);
        }
        finally
        {
            _stateLock.Release();
        }

        MetricsChanged?.Invoke();
    }

    private static bool IsSameRecording(string? path, string? counted) =>
        path != null && string.Equals(path, counted, StringComparison.OrdinalIgnoreCase);

    private static LifetimeMetricsState CountComplete(LifetimeMetricsState state, DateTime day) => state with
    {
        CompleteDictations = state.CompleteDictations + 1,
        // After an earlier day (clock set back, travel) a day could count twice, so the days stay unknown.
        DictationDays = day < state.LastDictationDay ? null
            : day > state.LastDictationDay ? state.DictationDays + 1 : state.DictationDays,
        LastDictationDay = day
    };

    /// <summary>
    /// A finished image generation. It counts as a day of use (LNC-14) and nothing else: the
    /// totals, words and time saved measure dictation (2026-10-15 — images had been counted
    /// as a two-word transcription of their history marker).
    /// </summary>
    public async Task RecordImageAsync(DateTime timestampUtc, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _usageDays.Record(timestampUtc.Kind == DateTimeKind.Utc ? timestampUtc : timestampUtc.ToUniversalTime());
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (TryReadState(out var fast) && fast.ImagesExcluded)
            return;

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryReadState(out var existing))
            {
                if (!existing.ImagesExcluded)
                    await ExcludeImagesUnsafeAsync(existing, ct).ConfigureAwait(false);
                return;
            }

            var seeded = await SeedFromHistoryAsync(ct).ConfigureAwait(false);
            WriteStateUnsafe(seeded);
            Logger.Information("Initialized lifetime metrics from existing history ({Count} records)", seeded.Total);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// One-time correction of totals counted before 2026-10-15, when every successful image
    /// generation was recorded as a transcription of <see cref="TranscriptionRecord.ImageGeneratedMarker"/>.
    /// Takes back the images History still holds; an image whose row was deleted cannot be
    /// found and stays counted. Never goes below zero. Runs under the state lock.
    /// </summary>
    private async Task ExcludeImagesUnsafeAsync(LifetimeMetricsState existing, CancellationToken ct)
    {
        var snap = Snapshot();
        var state = NormalizeToday(MigrateIfLegacy(existing, snap), snap);
        var (images, imagesToday) = await _history.CountGeneratedImagesAsync(_boundary, snap.TodayLocal, ct).ConfigureAwait(false);

        var marker = TranscriptionRecord.ImageGeneratedMarker;
        state = state with
        {
            Total = Math.Max(0, state.Total - images),
            Today = Math.Max(0, state.Today - imagesToday),
            TotalCharacters = Math.Max(0, state.TotalCharacters - (long)images * marker.Length),
            TotalWords = Math.Max(0, state.TotalWords - images * CountWords(marker)),
            ImagesExcluded = true
        };
        WriteStateUnsafe(state);
        Logger.Information("Removed {Count} image generations from the lifetime metrics", images);
    }

    private async Task<LifetimeMetricsState> SeedFromHistoryAsync(CancellationToken ct)
    {
        // ONE day snapshot for the whole seed: the same local date feeds the history
        // query AND the persisted stamp, so a midnight crossing during the DB awaits
        // can't store day D's count under day D+1 (Codex diff review R1). The boundary
        // overload, NOT the public production-clock one — the seed's Today must agree
        // with this service's injected zone/clock (Codex plan review R2).
        var snap = Snapshot();
        var aggregate = await _history.GetAggregateStatsAsync(_boundary, snap.TodayLocal, ct).ConfigureAwait(false);
        return new LifetimeMetricsState
        {
            TodayDateLocal = snap.TodayLocal,
            Total = aggregate.Total,
            Today = aggregate.Today,
            TotalCharacters = aggregate.TotalCharacters,
            TotalWords = aggregate.TotalWords,
            ImagesExcluded = true
        };
    }

    /// <summary>One clock read per locked operation — the UTC instant and the local day
    /// it falls on, taken together so migration, normalization, membership tests, and
    /// persisted stamps can never straddle a midnight (Codex diff review R1).</summary>
    private DaySnapshot Snapshot()
    {
        var utcNow = _boundary.UtcNow();
        return new DaySnapshot(utcNow, _boundary.LocalDateOf(utcNow));
    }

    private readonly record struct DaySnapshot(DateTime UtcNow, DateTime TodayLocal);

    private static MetricsAggregate ToAggregate(LifetimeMetricsState state)
    {
        return new MetricsAggregate
        {
            Total = state.Total,
            Today = state.Today,
            TotalCharacters = state.TotalCharacters,
            TotalWords = state.TotalWords
        };
    }

    /// <summary>
    /// One-time upgrade of a pre-local-day persisted state (only <c>TodayDateUtc</c>
    /// stamped). The Today count is preserved iff the old state was still counting
    /// "today" BY ITS OWN UTC RULE; the new local stamp is written either way, and the
    /// legacy field is left as-is (harmless — never read again once the local stamp
    /// exists). Within the hours where the UTC date and the local date disagree this
    /// preserves a count local rules would have split differently — accepted one-time
    /// imprecision on a metrics counter.
    /// </summary>
    private static LifetimeMetricsState MigrateIfLegacy(LifetimeMetricsState state, DaySnapshot snap)
    {
        if (state.TodayDateLocal != DateTime.MinValue)
            return state; // already local-day format
        if (state.TodayDateUtc == DateTime.MinValue)
            return state; // empty/fresh — seeding stamps it

        var oldRuleStillToday = state.TodayDateUtc.Date == snap.UtcNow.Date;
        return state with
        {
            TodayDateLocal = snap.TodayLocal,
            Today = oldRuleStillToday ? state.Today : 0
        };
    }

    private static LifetimeMetricsState NormalizeToday(LifetimeMetricsState state, DaySnapshot snap)
    {
        if (state.TodayDateLocal == snap.TodayLocal)
            return state;

        return state with
        {
            TodayDateLocal = snap.TodayLocal,
            Today = 0
        };
    }

    private bool TryReadState(out LifetimeMetricsState state)
    {
        state = _settings.Get<LifetimeMetricsState?>(AppDefaults.LifetimeMetricsState, null)
            ?? LifetimeMetricsState.Empty;
        return state != LifetimeMetricsState.Empty;
    }

    private LifetimeMetricsState ReadStateUnsafe(DaySnapshot snap)
    {
        if (TryReadState(out var state))
            return state;

        return new LifetimeMetricsState
        {
            TodayDateLocal = snap.TodayLocal,
            ImagesExcluded = true
        };
    }

    private void WriteStateUnsafe(LifetimeMetricsState state)
    {
        _settings.Set(AppDefaults.LifetimeMetricsState, state);
    }

    private static long CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private sealed record LifetimeMetricsState
    {
        public static LifetimeMetricsState Empty { get; } = new()
        {
            TodayDateUtc = DateTime.MinValue,
            TodayDateLocal = DateTime.MinValue
        };

        /// <summary>Legacy day stamp (UTC rule, pre-2026-07-14). Kept ONLY so old
        /// persisted JSON deserializes for <see cref="MigrateIfLegacy"/>; never written
        /// meaningfully again.</summary>
        public DateTime TodayDateUtc { get; init; }

        /// <summary>The local calendar day <see cref="Today"/> counts toward
        /// (Kind Unspecified, date-only). MinValue = legacy or empty state.</summary>
        public DateTime TodayDateLocal { get; init; }

        public int Total { get; init; }
        public int Today { get; init; }
        public long TotalCharacters { get; init; }
        public long TotalWords { get; init; }

        /// <summary>True once these totals hold no image generations: seeded or started since
        /// 2026-10-15, or corrected once by <see cref="ExcludeImagesUnsafeAsync"/>. Absent
        /// (false) in a state written before then.</summary>
        public bool ImagesExcluded { get; init; }

        /// <summary>LIC-46: see <see cref="CompleteUse"/>; null for good on an install that dictated before this count existed.</summary>
        public int? CompleteDictations { get; init; }

        /// <summary>LIC-46: the distinct local days of <see cref="CompleteDictations"/>; null once a day came before the last one counted.</summary>
        public int? DictationDays { get; init; }

        /// <summary>LIC-46: the last day counted in <see cref="DictationDays"/>.</summary>
        public DateTime LastDictationDay { get; init; }
    }
}
