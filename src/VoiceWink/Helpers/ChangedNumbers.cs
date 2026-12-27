using System.Text.RegularExpressions;
using VoiceWink.Models;
using VoiceWink.Models.Enums;

namespace VoiceWink.Helpers;

/// <summary>ENH-53: the numbers a clean-up or translation seems to have changed, as written; never log them.</summary>
/// <remarks>A false mark costs more than a missed one, so a number only dropped or only added gives no mark, and neither does a pair that may be equal.</remarks>
internal sealed record ChangedNumbers(IReadOnlyList<string> OnlyInOriginal, IReadOnlyList<string> OnlyInRewrite)
{
    // shortcut: whole numbers up to this are not judged, read other languages' number words when users miss it.
    private const int LargestUnjudged = 12;

    /// <summary>The most numbers in a row read as one regrouped number: a phone number spoken digit by digit.</summary>
    private const int LongestRun = 12;

    // shortcut: English only, so "15, nee, zestien" written as 16 is marked; add a language when users report it.
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5",
        ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["ten"] = "10", ["eleven"] = "11",
        ["twelve"] = "12", ["thirteen"] = "13", ["fourteen"] = "14", ["fifteen"] = "15", ["sixteen"] = "16",
        ["seventeen"] = "17", ["eighteen"] = "18", ["nineteen"] = "19", ["twenty"] = "20", ["thirty"] = "30",
        ["forty"] = "40", ["fifty"] = "50", ["sixty"] = "60", ["seventy"] = "70", ["eighty"] = "80",
        ["ninety"] = "90", ["half"] = "5",
        ["first"] = "1", ["second"] = "2", ["third"] = "3", ["fourth"] = "4", ["fifth"] = "5", ["sixth"] = "6",
        ["seventh"] = "7", ["eighth"] = "8", ["ninth"] = "9", ["tenth"] = "10", ["eleventh"] = "11",
        ["twelfth"] = "12", ["thirteenth"] = "13", ["fourteenth"] = "14", ["fifteenth"] = "15", ["sixteenth"] = "16",
        ["seventeenth"] = "17", ["eighteenth"] = "18", ["nineteenth"] = "19", ["twentieth"] = "20", ["thirtieth"] = "30",
    };

    private static readonly Dictionary<string, string> Scales = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hundred"] = "00", ["thousand"] = "000", ["million"] = "000000", ["billion"] = "000000000",
    };

    /// <summary>What follows an hour: "2 PM", "2 o'clock", and the 2 in "from 2 to 4:30 p.m.".</summary>
    private static readonly Regex HourMark = new(
        @"\G\s*(?:(?:-|–|to|till|until|and)\s*[0-9]{1,2}(?:[.:][0-9]{2})?\s*)?(?:[ap]\.?\s?m|o['’]?\s?clock)(?!\p{L})",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex Token = new(
        @"(?<time>(?<![0-9:])[0-9]{1,2}:[0-9]{2}(?![0-9]|:[0-9]))"
        + @"|(?<grouped>(?<![0-9][.,])[1-9][0-9]{0,2}(?:[.,'’\u00A0\u202F][0-9]{3})+(?:[.,][0-9]{1,2})?(?![0-9]|[.,][0-9]))"
        + @"|(?<decimal>(?<![0-9][.,])[0-9]+[.,][0-9]+(?![0-9]|[.,][0-9]))"
        + @"|(?<whole>[0-9]+)"
        + @"|(?<word>\p{L}+)",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    private static readonly Regex ListMarker = new(@"^[ \t]*[0-9]{1,2}[.)](?=\s)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>The numbers that differ, or null for no mark; only the shipped clean-up, E-mail, Chat and translation texts are judged.</summary>
    internal static ChangedNumbers? Between(CustomPrompt? prompt, string? original, string? rewrite)
    {
        if (string.IsNullOrEmpty(original) || string.IsNullOrEmpty(rewrite)
            || LocalPromptClassifier.Classify(prompt)
                is not (LocalPromptClass.Cleanup or LocalPromptClass.EmailChat or LocalPromptClass.Translate))
            return null;

        var before = Read(original);
        var gone = Unmatched(before, Read(rewrite));
        var added = Unmatched(Read(ListMarker.Replace(rewrite, "")), before);

        // A changed number leaves one gone AND one new of the same kind: 15:30 said as "half past three" is neither.
        gone.RemoveAll(g => !added.Exists(a => a.IsTime == g.IsTime));
        added.RemoveAll(a => !gone.Exists(g => g.IsTime == a.IsTime));
        return gone.Count == 0 ? null : new(AsWritten(gone), AsWritten(added));
    }

    /// <summary>The pill line and tone for a rewrite that reached its destination; unchanged without a mark.</summary>
    internal static (string Status, MiniRecorderTone Tone) Mark(
        (string Status, MiniRecorderTone Tone) delivered, CustomPrompt? prompt, string? original, string? rewrite)
        => Between(prompt, original, rewrite) is null
            ? delivered
            : ($"{delivered.Status}, but check the numbers", MiniRecorderTone.Warning);

    /// <summary>History's line above the rewrite.</summary>
    internal string HistoryNote
        => $"Check the numbers. Only in the original: {string.Join(", ", OnlyInOriginal)}. Only in the rewrite: {string.Join(", ", OnlyInRewrite)}.";

    private readonly record struct Number(
        string Written, string Digits, bool IsTime = false, string? WholePart = null, bool IsWord = false, bool IsHour = false)
    {
        internal string Significant => Digits.Trim('0');

        internal bool IsWhole => !IsTime && WholePart == null;

        internal int? Value => int.TryParse(Digits, out var value) ? value : null;

        internal bool IsJudged => !IsWord && Significant.Length > 0 && !(IsWhole && Value <= LargestUnjudged);

        /// <summary>The time a "15:30", a "15.30" or a "15" can mean, on the 12-hour clock.</summary>
        internal string? Clock
        {
            get
            {
                var (hour, minutes) = IsTime || WholePart?.Length == Digits.Length - 2 ? (Digits[..^2], Digits[^2..])
                    : IsWhole ? (Digits, "00")
                    : ("", "");
                return int.TryParse(hour, out var h) && h <= 24 && string.CompareOrdinal(minutes, "60") < 0 ? $"{h % 12}:{minutes}" : null;
            }
        }
    }

    private static List<Number> Read(string text)
    {
        var numbers = new List<Number>();
        var follows = false; // the previous token was a number, so a scale word or a unit belongs to it
        foreach (Match match in Token.Matches(text))
        {
            var written = match.Value;
            if (!match.Groups["word"].Success)
            {
                var digitsOnly = string.Concat(written.Where(char.IsAsciiDigit));
                var decimals = written.Length - 1 - written.LastIndexOfAny(['.', ',']);
                var hasDecimals = match.Groups["decimal"].Success || (match.Groups["grouped"].Success && decimals < 3);
                numbers.Add(new(written, digitsOnly, match.Groups["time"].Success, hasDecimals ? digitsOnly[..^decimals] : null));
                follows = true;
            }
            else if (Scales.TryGetValue(written, out var zeros))
            {
                if (!follows || numbers[^1].IsTime)
                    numbers.Add(new(written, "1" + zeros, IsWord: true));
                else
                    numbers[^1] = numbers[^1] with
                    {
                        Written = $"{numbers[^1].Written} {written}",
                        // "1.2 million" is equal to 1,200,000 on its significant digits already.
                        Digits = numbers[^1].WholePart == null ? numbers[^1].Digits + zeros : numbers[^1].Digits,
                    };
                follows = true;
            }
            else if (Words.TryGetValue(written, out var digits))
            {
                if (follows && digits.Length == 1 && numbers[^1] is { IsWord: true, Digits: [>= '2', '0'] } tens)
                    numbers[^1] = tens with { Digits = tens.Digits[..1] + digits };
                else
                    numbers.Add(new(written, digits, IsWord: true));
                follows = true;
            }
            else
            {
                follows = false;
            }
            if (follows && HourMark.IsMatch(text, match.Index + match.Length))
                numbers[^1] = numbers[^1] with { IsHour = true };
        }
        return numbers;
    }

    private static List<Number> Unmatched(List<Number> own, List<Number> other)
    {
        var matched = new bool[own.Count];
        var otherRuns = Runs(other).ToList();
        var regrouped = otherRuns.Select(r => r.Digits.Trim('0')).ToHashSet(StringComparer.Ordinal);
        // "2 million 50 thousand" and 2,050,000 differ only in zeros; two single numbers never compare that way.
        var singles = otherRuns.Where(r => r.Count == 1).Select(r => r.Digits.Replace("0", "")).ToHashSet(StringComparer.Ordinal);
        var spoken = otherRuns.Where(r => r.Count > 1).Select(r => r.Digits.Replace("0", "")).ToHashSet(StringComparer.Ordinal);
        foreach (var (first, last, count, digits) in Runs(own))
            if (regrouped.Contains(digits.Trim('0')) || (count > 1 ? singles : spoken).Contains(digits.Replace("0", "")))
                Array.Fill(matched, true, first, last - first + 1);
        return own.Where((n, i) => n.IsJudged && !matched[i] && !other.Exists(o => IsSame(n, o))).ToList();
    }

    /// <summary>Every run of numbers read as one: "20 26", "0470 12 34 56"; Count leaves out a bare 0, which adds nothing to its neighbour.</summary>
    private static IEnumerable<(int First, int Last, int Count, string Digits)> Runs(List<Number> numbers)
    {
        for (var first = 0; first < numbers.Count; first++)
        {
            var (digits, count) = ("", 0);
            for (var last = first; last < Math.Min(numbers.Count, first + LongestRun) && !numbers[last].IsTime; last++)
            {
                digits += numbers[last].Digits;
                if (numbers[last].Significant.Length > 0)
                    count++;
                if (count > 0)
                    yield return (first, last, count, digits);
            }
        }
    }

    private static bool IsSame(Number a, Number b)
    {
        // 14 is "2 PM", but 14 people are not 2 people, and 15.50 euros are not 3.50.
        if ((a.IsTime || b.IsTime || a.IsHour || b.IsHour) && a.Clock is { } clock && clock == b.Clock)
            return true;
        if (a.IsTime && b.IsTime)
            return false;
        // shortcut: 15 and 150 count as equal, because 1.2 million, 0.5 and 50% only compare without their zeros; compare whole values when users miss it.
        return a.Significant == b.Significant || IsPartOfTime(a, b) || IsPartOfTime(b, a)
            || IsWholePartOf(a, b) || IsWholePartOf(b, a) || IsShortYearOf(a, b) || IsShortYearOf(b, a);
    }

    /// <summary>"quarter to 9", "half past eight" and "no, 45" can all be 8:45 or 8:30.</summary>
    private static bool IsPartOfTime(Number part, Number time)
        => time.IsTime && part is { IsWhole: true, Value: { } value } && time.Value is { } clock
            && (value == clock % 100 || (value <= 24 && (value % 12 == clock / 100 % 12 || value % 12 == (clock / 100 + 1) % 12)));

    /// <summary>"25 and a half" and "25.12." written as a date both leave only the 25 to compare.</summary>
    private static bool IsWholePartOf(Number whole, Number dotted)
        => whole.IsWhole && dotted.WholePart == whole.Digits && (whole.IsJudged || IsHalfOrDate(dotted));

    /// <summary>"2.5" and "5.12." can be a small number said in words; 1.25 or "1.2 million" beside a 1 can not.</summary>
    private static bool IsHalfOrDate(Number dotted)
        => char.IsAsciiDigit(dotted.Written[^1])
            && int.TryParse(dotted.Digits.AsSpan(dotted.WholePart!.Length), out var decimals) && decimals <= 12;

    private static bool IsShortYearOf(Number shorter, Number year)
        => shorter is { IsWhole: true, Digits.Length: 2 }
            && year is { IsWhole: true, Digits: ['1', '9', _, _] or ['2', '0', _, _] }
            && year.Digits.EndsWith(shorter.Digits, StringComparison.Ordinal);

    private static List<string> AsWritten(List<Number> numbers) => numbers.Select(n => n.Written).Distinct().ToList();
}
