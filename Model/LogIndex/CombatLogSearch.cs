using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SWTORCombatParser.Model.LogIndex;

/// <summary>Small, persistent metadata only. Never contains parsed combat events.</summary>
public sealed class IndexedCombatLog
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public int ScanVersion { get; set; }
    public DateTime LastWriteTimeUtc { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public List<string> Players { get; set; } = new();
    public List<IndexedEncounter> Encounters { get; set; } = new();
}

public sealed class IndexedEncounter
{
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public string ActivityType { get; set; } = "Other";
    public string EncounterName { get; set; } = "Open World";
    public string EncounterLogName { get; set; } = "";
    public string BossName { get; set; } = "";
    public string Difficulty { get; set; } = "";
    /// <summary>Declared group size; zero means the log did not declare a size.</summary>
    public int PlayerCount { get; set; }
    public List<string> Players { get; set; } = new();
    public string Outcome { get; set; } = "Combat";
}

public sealed class CombatLogSearchFilter
{
    public string? Keywords { get; set; }
    public string? ActivityType { get; set; }
    public string? EncounterName { get; set; }
    public string? BossName { get; set; }
    public string? Difficulty { get; set; }
    public string? PlayerName { get; set; }
    public int? PlayerCount { get; set; }
    public bool? IsPvp { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
}

public static class CombatLogSearch
{
    public static IReadOnlyList<IndexedCombatLog> Search(IEnumerable<IndexedCombatLog> logs, CombatLogSearchFilter filter)
    {
        var keywords = new KeywordQuery(filter.Keywords);
        bool hasEncounterFilter = !string.IsNullOrWhiteSpace(filter.ActivityType) ||
            !string.IsNullOrWhiteSpace(filter.EncounterName) || !string.IsNullOrWhiteSpace(filter.BossName) ||
            !string.IsNullOrWhiteSpace(filter.Difficulty) || filter.PlayerCount.HasValue || filter.IsPvp.HasValue;
        return logs.Where(log =>
                (!filter.FromDate.HasValue || log.EndTime.Date >= filter.FromDate.Value.Date) &&
                (!filter.ToDate.HasValue || log.StartTime.Date <= filter.ToDate.Value.Date) &&
                (hasEncounterFilter || (!keywords.IsEmpty && log.Encounters.Count > 0)
                    ? log.Encounters.Any(e => MatchesEncounter(e, filter) && keywords.MatchesEncounter(e))
                    : MatchesPlayer(log.Players, filter.PlayerName) && keywords.MatchPlayers(log.Players)))
            .OrderByDescending(log => log.StartTime).ThenBy(log => log.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool MatchesEncounter(IndexedEncounter encounter, CombatLogSearchFilter filter) =>
        Matches(encounter.ActivityType, filter.ActivityType) && Matches(encounter.EncounterName, filter.EncounterName) &&
        Matches(encounter.BossName, filter.BossName) && Matches(encounter.Difficulty, filter.Difficulty) &&
        (!filter.PlayerCount.HasValue || encounter.PlayerCount == filter.PlayerCount.Value) &&
        (!filter.IsPvp.HasValue || (encounter.ActivityType == "PvP") == filter.IsPvp.Value) &&
        (!filter.FromDate.HasValue || encounter.EndTime.Date >= filter.FromDate.Value.Date) &&
        (!filter.ToDate.HasValue || encounter.StartTime.Date <= filter.ToDate.Value.Date) &&
        MatchesPlayer(encounter.Players, filter.PlayerName);

    private static bool Matches(string value, string? filter) =>
        string.IsNullOrWhiteSpace(filter) || value.Equals(filter, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesPlayer(IEnumerable<string> players, string? name) =>
        string.IsNullOrWhiteSpace(name) || players.Any(p => p.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase));

    private sealed class KeywordQuery
    {
        private static readonly Regex Words = new(@"[\p{L}\p{M}\p{N}]+", RegexOptions.Compiled);
        private static readonly Regex ModePhrases = new(@"\b(story|veteran|hard|master|nightmare)[\s-]+mode\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Dictionary<string, string> Modes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["sm"] = "Story", ["storymode"] = "Story",
            ["vm"] = "Veteran", ["veteranmode"] = "Veteran", ["hm"] = "Veteran", ["hardmode"] = "Veteran",
            ["mm"] = "Master", ["mastermode"] = "Master", ["nim"] = "Master", ["nightmaremode"] = "Master"
        };
        private static readonly Dictionary<string, string> EncounterAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["kp"] = "Karagga's Palace",
            ["snv"] = "Scum and Villainy", ["rav"] = "The Ravagers", ["ravs"] = "The Ravagers",
            ["gods"] = "The Gods from the Machine", ["gotm"] = "The Gods from the Machine",
            ["tos"] = "Temple of Sacrifice"
        };
        private static readonly HashSet<string> AcronymStopWords = new(StringComparer.OrdinalIgnoreCase) { "the", "of", "and" };
        private readonly Dictionary<string, string> _acronyms = new(StringComparer.OrdinalIgnoreCase);
        private readonly string[] _words;

        public KeywordQuery(string? query) => _words = string.IsNullOrWhiteSpace(query) ? Array.Empty<string>() :
            Words.Matches(ModePhrases.Replace(query, "${1}mode")).Select(match => match.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        public bool IsEmpty => _words.Length == 0;
        public bool MatchPlayers(IEnumerable<string> players) => _words.All(word => MatchesPlayer(players, word));

        public bool MatchesEncounter(IndexedEncounter encounter)
        {
            if (IsEmpty) return true;
            if (!_acronyms.TryGetValue(encounter.EncounterName, out var acronym))
            {
                acronym = string.Concat(Words.Matches(encounter.EncounterName)
                    .Where(match => !AcronymStopWords.Contains(match.Value)).Select(match => match.Value[0]));
                _acronyms.Add(encounter.EncounterName, acronym);
            }
            return _words.All(word => Modes.TryGetValue(word, out var mode) ? Matches(encounter.Difficulty, mode) :
                (EncounterAliases.TryGetValue(word, out var alias) && Matches(encounter.EncounterName, alias)) ||
                (acronym.Length > 1 && Matches(acronym, word)) ||
                Contains(encounter.EncounterName, word) || Contains(encounter.EncounterLogName, word) || Contains(encounter.BossName, word) ||
                Contains(encounter.ActivityType, word) || Contains(encounter.Difficulty, word) ||
                Contains(encounter.Outcome, word) || MatchesPlayer(encounter.Players, word) ||
                (encounter.PlayerCount > 0 && IsGroupSize(word, encounter.PlayerCount)));
        }

        private static bool IsGroupSize(string word, int size)
        {
            if (word.EndsWith("man", StringComparison.OrdinalIgnoreCase)) word = word[..^3];
            else if (word.EndsWith("m", StringComparison.OrdinalIgnoreCase)) word = word[..^1];
            return int.TryParse(word, out var number) && number == size;
        }

        private static bool Contains(string value, string word) => value.Contains(word, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record LogIndexProgress(int ProcessedFiles, int TotalFiles, int IndexedFiles, int ReusedFiles, int FailedFiles,
    string Message, IReadOnlyList<IndexedCombatLog>? AvailableLogs = null);
