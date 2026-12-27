namespace VoiceWink.Helpers;

/// <summary>
/// Time saved by dictating instead of typing — the ONE formula behind the Metrics page's "Time
/// Saved" card and, since 2026-10-14, Home's time-saved card (owner: a constant reminder of the
/// app's value). Moved out of <c>MetricsPage</c> so the two surfaces cannot show
/// different numbers.
/// </summary>
/// <remarks>
/// <para>Saved = (W/T + W/100·eₜ) − (W/D + W/100·eᵥ), for W lifetime words: T = typing speed,
/// D = careful dictation speed, eₜ / eᵥ = editing overhead in minutes per 100 words.</para>
///
/// <para>T was 60 — a confident touch typist — while voicewink.app's speed FAQ names 40 WPM as the
/// basis for its "4× faster than typing" claim, so the app and the site described different people.
/// Aligned on 40 by owner decision 2026-09-15. Both surfaces state the figure from this constant.</para>
/// </remarks>
internal static class TimeSavedEstimate
{
    public const double TypingWpm = 40.0;
    public const double DictationWpm = 130.0;
    public const double TypingEditPer100 = 0.1;   // typing needs minimal corrections
    public const double VoiceEditPer100 = 0.4;    // voice needs more review/fixes

    /// <summary>Minutes saved over <paramref name="totalWords"/> dictated words; 0 with no sessions.</summary>
    public static double Minutes(long totalWords, int sessions)
    {
        if (sessions <= 0 || totalWords <= 0) return 0;
        var w = (double)totalWords;
        var typing = w / TypingWpm + w / 100.0 * TypingEditPer100;
        var voice = w / DictationWpm + w / 100.0 * VoiceEditPer100;
        return Math.Max(0, typing - voice);
    }

    /// <summary>UI-62: languages with spaces average well below this many characters per word, the
    /// space included; a dictation without spaces counts as one word and lands far above it.</summary>
    // shortcut: reads the lifetime average, so spaces between phrases in Chinese text keep the (too low) time, count per dictation when that must be exact.
    public const int MaxCharactersPerWord = 15;

    /// <summary>UI-62: false when most of the text has no spaces between words, so the word total means nothing.</summary>
    public static bool WordsCountable(long totalWords, long totalCharacters) =>
        totalWords <= 0 || totalCharacters <= totalWords * MaxCharactersPerWord;

    /// <summary>The Metrics card's label; the same "(estimate)" as <see cref="HomeLabel"/> (UI-62).</summary>
    public const string CardLabel = "Time saved (estimate)";

    /// <summary>What Metrics shows for a figure that needs a word count it does not have (UI-62).</summary>
    public const string NotCounted = "\u2013";

    /// <summary>The info line on Metrics: what the estimate compares, or why there is none.</summary>
    public static string MetricsNote(bool countable) =>
        (countable
            ? $"Time saved compares typing at {TypingWpm:F0} words a minute with dictation, end-to-end."
            : "Words and time saved are not shown: most of your text has no spaces between words.") +
        " Totals are lifetime stats and do not shrink when transcription history is cleared.";

    /// <summary>The Metrics card's value: whole minutes under an hour, hours to one decimal above.</summary>
    public static string CardText(double minutes) =>
        minutes < 60 ? $"{minutes:F0} min" : $"{minutes / 60:F1} hrs";

    /// <summary>Hours in the workday Home counts in (owner, 2026-10-25: 24-hour days would understate it).</summary>
    public const int WorkdayHours = 8;

    /// <summary>The large figure on Home's time-saved card, shown from the very start (owner,
    /// 2026-10-14 — an hour's threshold hid it from new users): workdays, hours and minutes together,
    /// zero parts left out (owner, 2026-10-25). Always rounded DOWN to the minute — an estimate shown
    /// as a reminder must never round up. Under a minute (a new install, or nothing dictated yet)
    /// reads "Less than a minute", never "0 minutes".</summary>
    public static string HomeValue(double minutes)
    {
        if (!(minutes >= 1)) return "Less than a minute";   // also NaN
        var total = (long)Math.Floor(minutes);
        var workdays = total / (WorkdayHours * 60);
        var hours = total % (WorkdayHours * 60) / 60;
        var mins = total % 60;
        var parts = new List<string>(3);
        if (workdays > 0) parts.Add(workdays == 1 ? "1 workday" : $"{workdays:N0} workdays");
        if (hours > 0) parts.Add(hours == 1 ? "1 hour" : $"{hours} hours");
        if (mins > 0) parts.Add(mins == 1 ? "1 minute" : $"{mins} minutes");
        return string.Join(" ", parts);
    }

    /// <summary>The words after the figure on Home's pill.</summary>
    public const string HomeLabel = "saved with VoiceWink (estimate)";

    /// <summary>The tooltip on Home's card: what the estimate assumes, and where the detail is.</summary>
    public static string HomeCardTooltip =>
        $"Estimated: typing at {TypingWpm:F0} words a minute compared with dictating, corrections " +
        $"included. A workday is {WorkdayHours} hours. Opens Metrics.";

    /// <summary>Home's pill: the time saved, or the plain count of dictations where words cannot be counted (UI-62).</summary>
    public static (string Value, string Label, string Tooltip) HomePill(long totalWords, long totalCharacters, int sessions) =>
        sessions <= 0 || WordsCountable(totalWords, totalCharacters)
            ? (HomeValue(Minutes(totalWords, sessions)), HomeLabel, HomeCardTooltip)
            : (sessions == 1 ? "1 dictation" : $"{sessions:N0} dictations", "with VoiceWink",
                "Time saved is not shown: most of your text has no spaces between words. Opens Metrics.");
}
