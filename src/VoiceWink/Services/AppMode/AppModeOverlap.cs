using System.Text.RegularExpressions;
using VoiceWink.Models;

namespace VoiceWink.Services.AppMode;

/// <summary>APM-6: which rule wins where two enabled rules cover the same app; the first in stored order does.</summary>
internal static class AppModeOverlap
{
    /// <summary>The lines for the cards, per rule Id; a rule without an overlap has no entry.</summary>
    /// <param name="configs">The rules in stored order, the order the matcher uses.</param>
    // shortcut: two wildcards that only partly overlap (note* and *pad) are not reported, compare the patterns themselves if a user reports one.
    internal static IReadOnlyDictionary<string, List<string>> Lines(IReadOnlyList<AppModeConfig> configs)
    {
        var enabled = configs.Where(c => c.IsEnabled).ToList();
        var overlaps = enabled
            .SelectMany(c => c.ProcessPatterns)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            // A wildcard's own text stands in for the apps it covers: "chrom*" matches "chrome*".
            .Select(p => (Pattern: p, Rules: enabled.Where(c => Matches(p, c)).ToList()))
            .Where(o => o.Rules.Count > 1)
            .GroupBy(o => string.Join('|', o.Rules.Select(r => r.Id)));

        var lines = new Dictionary<string, List<string>>();
        foreach (var group in overlaps)
        {
            var patterns = string.Join(", ", group.Select(o => o.Pattern));
            var rules = group.First().Rules;
            var losers = string.Join(", ", rules.Skip(1).Select(NameOf));
            Add(rules[0], $"{patterns}: wins over {losers}");
            foreach (var loser in rules.Skip(1))
                Add(loser, $"{patterns}: {NameOf(rules[0])} wins");
        }
        return lines;

        void Add(AppModeConfig rule, string line)
        {
            if (!lines.TryGetValue(rule.Id, out var own)) lines[rule.Id] = own = [];
            own.Add(line);
        }
    }

    private static bool Matches(string pattern, AppModeConfig rule)
    {
        try
        {
            return ActiveWindowService.MatchesPatterns(pattern, rule.ProcessPatterns);
        }
        catch (RegexMatchTimeoutException)
        {
            return false; // the matcher skips such a rule too
        }
    }

    private static string NameOf(AppModeConfig rule) =>
        string.IsNullOrWhiteSpace(rule.Name) ? AppModeManager.UnnamedAppMode : $"“{rule.Name}”";
}
