using System.Text.RegularExpressions;
using VoiceWink.Helpers;

namespace VoiceWink.Services.Support;

/// <summary>One highlight: a short title, one sentence, and the page its "Show me" button opens, if any.</summary>
internal sealed record ChangelogHighlight(string Title, string Text, SidebarLayout.Entry? Page);

/// <summary>
/// One or more changelog versions as one list. <see cref="Other"/> holds lines from before the lines were sorted.
/// </summary>
internal sealed record ChangelogDigest(
    IReadOnlyList<ChangelogHighlight> Highlights,
    IReadOnlyList<string> Improved,
    IReadOnlyList<string> Fixed,
    IReadOnlyList<string> Other)
{
    /// <summary>The most highlights a list of several versions shows; one version has at most 5.</summary>
    internal const int MaxHighlights = 6;

    internal int LineCount => Highlights.Count + Improved.Count + Fixed.Count + Other.Count;

    /// <summary>Five lines or fewer are shown open, not behind closed rows.</summary>
    internal bool IsShort => LineCount <= 5;

    internal static readonly Regex HighlightLine = new(@"^\*\*(?<title>[^*]+)\*\*: (?<text>.+)$", RegexOptions.Compiled);
    internal static readonly Regex Comment = new(@"\s*<!--\s*(?<key>.*?)\s*:\s*(?<value>.*?)\s*-->", RegexOptions.Compiled);

    /// <summary>Highlights are taken from each version in turn, newest first; those over the limit become improvements.</summary>
    internal static ChangelogDigest Build(IReadOnlyList<ChangelogEntry> entries)
    {
        var highlights = new List<List<string>>();
        List<string> improved = [], fixes = [], other = [];
        foreach (var entry in entries)
        {
            var own = new List<string>();
            highlights.Add(own);
            foreach (var section in entry.Sections)
            {
                var target = section.Title switch
                {
                    "Highlights" => own,
                    "New" or "Improved" => improved,
                    "Fixed" => fixes,
                    _ => other,
                };
                target.AddRange(section.Items.Where(item => !IsCovered(item, entry, entries)));
            }
        }

        var inTurn = highlights.SelectMany(own => own.Select((item, turn) => (item, turn)))
            .OrderBy(h => h.turn).Select(h => ToHighlight(h.item)).ToList();
        return new ChangelogDigest(
            inTurn.Take(MaxHighlights).ToList(),
            inTurn.Skip(MaxHighlights).Select(h => h.Text.Length == 0 ? h.Title : $"{h.Title}: {h.Text}")
                .Concat(improved.Select(PlainText)).ToList(),
            fixes.Select(PlainText).ToList(),
            other.Select(PlainText).ToList());
    }

    /// <summary>The value of a hidden comment at the end of a line, or null.</summary>
    internal static string? CommentValue(string item, string key) =>
        Comment.Matches(item).FirstOrDefault(m => m.Groups["key"].Value == key)?.Groups["value"].Value;

    internal static SidebarLayout.Entry? FindPage(string? label) =>
        SidebarLayout.Main.Concat(SidebarLayout.More).FirstOrDefault(p => p.Label == label);

    // A change to something new in a version that this same list also covers.
    private static bool IsCovered(string item, ChangelogEntry own, IReadOnlyList<ChangelogEntry> entries) =>
        CommentValue(item, "new in") is { } version
        && entries.Any(e => e != own && ChangelogVersion.AreEqual(e.Version, version));

    private static ChangelogHighlight ToHighlight(string item)
    {
        var page = FindPage(CommentValue(item, "page"));
        var match = HighlightLine.Match(Comment.Replace(item, string.Empty));
        return match.Success
            ? new ChangelogHighlight(PlainText(match.Groups["title"].Value), PlainText(match.Groups["text"].Value), page)
            : new ChangelogHighlight(PlainText(item), string.Empty, page);
    }

    private static readonly Regex MdLink = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);

    /// <summary>The small subset of inline markdown the changelog uses, as plain text.</summary>
    private static string PlainText(string s) =>
        MdLink.Replace(Comment.Replace(s, string.Empty), "$1").Replace("**", string.Empty).Replace("`", string.Empty);
}
