using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.DataStructures.EncounterInfo;
using SWTORCombatParser.Model.CombatParsing;
using SWTORCombatParser.Model.LogParsing;

namespace SWTORCombatParser.Model.LogIndex;

/// <summary>A lightweight, isolated reader of area, player, and combat boundaries; no live parser state or event publication.</summary>
internal sealed class CombatLogMetadataScanner
{
    internal const int ScanVersion = 4;
    private readonly Dictionary<ulong, Area> _areas = new();
    private readonly Dictionary<string, Area> _areasByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, string> _worldBosses = new();
    private readonly EncounterInfo _openWorld;

    public CombatLogMetadataScanner(string metadataDirectory)
    {
        ReadAreas(Path.Combine(metadataDirectory, "RaidNames.json"), "Operation");
        ReadAreas(Path.Combine(metadataDirectory, "FlashpointInfo.json"), "Flashpoint");
        ReadAreas(Path.Combine(metadataDirectory, "UprisingInfo.json"), "Uprising");
        ReadAreas(Path.Combine(metadataDirectory, "PVPAreaNames.json"), "PvP");
        var worldFile = Path.Combine(metadataDirectory, "OpenWorldBosses.json");
        if (File.Exists(worldFile))
            foreach (var boss in JsonConvert.DeserializeObject<List<OpenWorldBoss>>(File.ReadAllText(worldFile)) ?? new())
                _worldBosses[boss.BossId] = boss.BossName;
        _openWorld = new EncounterInfo
        {
            Name = "Open World",
            EncounterType = EncounterType.OpenWorld,
            BossInfos = new() { new BossInfo { EncounterName = "Open World", TargetIds = _worldBosses.Keys.ToList() } }
        };
    }

    private void ReadAreas(string path, string activity)
    {
        // Failure to load packaged metadata is actionable; do not persist an index silently stripped of bosses.
        var encounters = JsonConvert.DeserializeObject<List<EncounterInfo>>(File.ReadAllText(path)) ?? new();
        LogIdFactory.AddIdsToEncounters(encounters);
        foreach (var encounter in encounters)
        {
            var area = new Area(encounter.Name, activity, encounter);
            if (encounter.LogId != 0) _areas[encounter.LogId] = area;
            _areasByName.TryAdd(encounter.LogName ?? encounter.Name, area);
            _areasByName.TryAdd(encounter.Name, area);
            foreach (var alias in encounter.AreaAliases)
            {
                _areas[alias.LogId] = area;
                _areasByName.TryAdd(alias.LogName, area);
            }
        }
    }

    public IndexedCombatLog Scan(FileInfo file, CancellationToken cancellationToken)
    {
        var length = file.Length;
        var result = new IndexedCombatLog
        {
            FilePath = file.FullName, FileName = file.Name, FileSize = length, LastWriteTimeUtc = file.LastWriteTimeUtc,
            ScanVersion = ScanVersion
        };
        var fileStart = FileStart(file);
        var date = fileStart.Date;
        DateTime? lastTime = null;
        string localPlayer = "";
        var players = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entities = new Dictionary<Actor, Entity>();
        var emptyEntity = new Entity();
        var state = new LogState();
        var detector = new CombatDetector(state);
        var record = new ParsedLogEntry { SourceInfo = new(), TargetInfo = new(), Effect = new() };
        var area = new Area("Open World", "Other", null);
        string difficulty = "";
        int groupSize = 0;
        Fight? combat = null;
        detector.AlertExitCombatTimedOut += (_, _) => FinishCombat();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var fileStream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        using var bounded = new BoundedReadStream(fileStream, length);
        using var reader = new StreamReader(bounded, Encoding.GetEncoding(1252), true, 65536);
        string? line;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) != null)
        {
            if ((lineNumber++ & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            var remaining = line.AsSpan();
            var timestampText = NextField(ref remaining);
            if (!TimeSpan.TryParseExact(timestampText, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out var clock)) continue;
            var timestamp = date + clock;
            if (!lastTime.HasValue && timestamp < fileStart.AddHours(-12))
            {
                date = date.AddDays(1);
                timestamp = date + clock;
            }
            // A small out-of-order timestamp is not a midnight boundary.
            if (lastTime.HasValue && timestamp < lastTime.Value.AddHours(-12))
            {
                date = date.AddDays(1);
                timestamp = date + clock;
            }
            if (!lastTime.HasValue) result.StartTime = timestamp;
            lastTime = !lastTime.HasValue || timestamp > lastTime.Value ? timestamp : lastTime;
            var source = Actor.Read(NextField(ref remaining));
            var targetField = NextField(ref remaining);
            var target = targetField.SequenceEqual("=") ? source : Actor.Read(targetField);
            var ability = NextField(ref remaining);
            var effect = NextField(ref remaining);
            if (effect.IsEmpty) continue; // Ignore a partial trailing record from a currently written log.
            var separator = effect.IndexOf(':');
            var type = separator >= 0 ? ReadEffectType(effect[..separator]) : EffectType.Unknown;
            var effectId = separator >= 0 ? FirstId(effect[(separator + 1)..]) : 0;
            if (type == EffectType.Event && (effectId == _7_0LogParsing.TargetSetId || effectId == _7_0LogParsing.TargetClearedId))
                type = EffectType.TargetChanged;
            if (source.IsPlayer) players.Add(source.Name);
            if (target.IsPlayer) players.Add(target.Name);

            if (type == EffectType.AreaEntered)
            {
                if (source.IsPlayer) localPlayer = source.Name;
                ReadArea(effect[(separator + 1)..], out var areaId, out var areaName, out var difficultyId);
                area = _areas.GetValueOrDefault(areaId) ?? _areasByName.GetValueOrDefault(areaName) ?? new Area(areaName, "Other", null);
                difficulty = EncounterLoader.GetLeaderboardFriendlyDifficulty(difficultyId);
                groupSize = difficultyId switch
                {
                    836045448953651 or 836045448953652 or 836045448953655 => 8,
                    836045448953653 or 836045448953654 or 836045448953656 => 16,
                    836045448953657 or 836045448953658 or 836045448953659 => 4,
                    _ => 0
                };
                var encounter = area.Metadata == null ? _openWorld : EncounterInfo.GetCopy(area.Metadata);
                if (groupSize > 0 && area.Metadata != null && !encounter.IsPvpEncounter)
                {
                    encounter.Difficutly = difficulty;
                    encounter.NumberOfPlayer = groupSize.ToString(CultureInfo.InvariantCulture);
                }
                if (groupSize > 0 || encounter.IsPvpEncounter || encounter.IsOpenWorld)
                {
                    state.EncounterEnteredInfo[timestamp] = encounter;
                    state.CacheEncounterEnterList();
                }
            }

            if (effectId == _7_0LogParsing.EnterCombatId || effectId == _7_0LogParsing.ExitCombatId)
            {
                if (source.IsPlayer && localPlayer.Length == 0) localPlayer = source.Name;
                if (!source.IsPlayer || !source.Name.Equals(localPlayer, StringComparison.OrdinalIgnoreCase)) effectId = 0;
            }
            record.TimeStamp = timestamp;
            record.SourceInfo.Entity = EntityFor(source);
            record.TargetInfo.Entity = EntityFor(target);
            if (source.IsPlayer) record.Source.IsLocalPlayer = source.Name.Equals(localPlayer, StringComparison.OrdinalIgnoreCase);
            record.AbilityId = FirstId(ability);
            record.Effect.EffectType = type;
            record.Effect.EffectId = effectId;

            CombatLogStateBuilder.UpdatePlayerDeathState(state, record);
            if (type == EffectType.DisciplineChanged)
                CombatLogStateBuilder.UpdatePlayerClassState(state, record, realTime: false);
            if (type == EffectType.TargetChanged && source.IsPlayer)
            {
                CombatLogStateBuilder.UpdatePlayerTargets(state, record);
                // Target history retains its EntityInfo after the reusable record advances.
                if (effectId == _7_0LogParsing.TargetSetId) record.TargetInfo = new EntityInfo { Entity = record.Target };
            }
            if (combat == null && effectId != _7_0LogParsing.EnterCombatId) continue;
            var transition = detector.CheckForCombatState(record);
            if (transition is CombatState.ExitedCombat or CombatState.ExitedByEntering)
            {
                combat?.Observe(record);
                FinishCombat();
            }
            if (transition is CombatState.EnteredCombat or CombatState.ExitedByEntering)
                combat = new Fight(timestamp, area, difficulty, groupSize, state.GetEncounterActiveAtTime(timestamp), _worldBosses);
            if (detector.InCombat) combat?.Observe(record);
        }
        cancellationToken.ThrowIfCancellationRequested();
        result.EndTime = lastTime ?? date;
        if (!lastTime.HasValue) result.StartTime = date;
        FinishCombat(inProgress: !detector.HasPendingExit);
        result.Players = players.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        return result;

        void FinishCombat(bool inProgress = false)
        {
            if (combat == null) return;
            result.Encounters.Add(combat.Summarize(inProgress));
            combat = null;
        }

        Entity EntityFor(Actor actor)
        {
            if (actor.Name.Length == 0) return emptyEntity;
            var key = actor.IsPlayer && actor.Id != 0 ? actor with { Name = "" } : actor;
            if (entities.TryGetValue(key, out var entity)) return entity;
            var id = actor.Id == 0 ? -1L - entities.Count : actor.Id;
            entity = new Entity { Name = actor.Name, Id = id, LogId = id, IsCharacter = actor.IsPlayer };
            entities.Add(key, entity);
            return entity;
        }
    }

    private static EffectType ReadEffectType(ReadOnlySpan<char> field)
    {
        int open = field.IndexOf('{');
        int close = field.IndexOf('}');
        return open >= 0 && close > open ? _7_0LogParsing.GetEffectTypeById(field[(open + 1)..close].Trim()) : EffectType.Unknown;
    }

    private static void ReadArea(ReadOnlySpan<char> location, out ulong id, out string name, out ulong difficulty)
    {
        int brace = location.IndexOf('{');
        name = brace >= 0 ? location[..brace].Trim().ToString() : "Open World";
        id = FirstId(location);
        int close = location.IndexOf('}');
        difficulty = close >= 0 ? FirstId(location[(close + 1)..]) : 0;
    }

    private static ulong FirstId(ReadOnlySpan<char> field)
    {
        int open = field.IndexOf('{');
        if (open < 0) return 0;
        var rest = field[(open + 1)..];
        int close = rest.IndexOf('}');
        return close >= 0 && ulong.TryParse(rest[..close], out var value) ? value : 0;
    }

    private static ReadOnlySpan<char> NextField(ref ReadOnlySpan<char> input)
    {
        int start = input.IndexOf('[');
        if (start < 0) return ReadOnlySpan<char>.Empty;
        int depth = 1;
        for (int i = start + 1; i < input.Length; i++)
        {
            if (input[i] == '[') depth++;
            if (input[i] != ']') continue;
            depth--;
            if (depth != 0) continue;
            var value = input.Slice(start + 1, i - start - 1);
            input = input[(i + 1)..];
            return value;
        }
        return ReadOnlySpan<char>.Empty;
    }

    internal static DateTime FileStart(FileInfo file)
    {
        var name = file.Name;
        if (name.StartsWith("combat_", StringComparison.OrdinalIgnoreCase) && name.Length >= 26 &&
            DateTime.TryParseExact(name.AsSpan(7, 19), "yyyy-MM-dd_HH_mm_ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
            return start;
        if (name.StartsWith("combat_", StringComparison.OrdinalIgnoreCase) && name.Length >= 17 &&
            DateTime.TryParseExact(name.AsSpan(7, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date;
        return file.LastWriteTime.Date;
    }

    private sealed record Area(string Name, string Activity, EncounterInfo? Metadata);
    private sealed class Fight(DateTime start, Area area, string difficulty, int groupSize, EncounterInfo encounter,
        IReadOnlyDictionary<long, string> worldBosses)
    {
        private readonly HashSet<string> _players = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<long> _knownTargets = encounter.BossInfos.SelectMany(boss => boss.TargetIds).ToHashSet();
        private readonly HashSet<ulong> _killAbilities = encounter.BossInfos.Select(boss => boss.AbilityRequiredForKill).Where(id => id != 0).ToHashSet();
        private readonly HashSet<long> _seenTargets = new();
        private readonly HashSet<long> _deadTargets = new();
        private readonly HashSet<ulong> _seenAbilities = new();
        private string? _worldBoss;
        private DateTime _end = start;

        public void Observe(ParsedLogEntry record)
        {
            if (record.TimeStamp > _end) _end = record.TimeStamp;
            var source = record.Source;
            var target = record.Target;
            if (source.IsCharacter) _players.Add(source.Name);
            if (target.IsCharacter) _players.Add(target.Name);
            if (record.Effect.EffectId == _7_0LogParsing.DeathCombatId) _deadTargets.Add(target.LogId);
            if (_killAbilities.Contains(record.AbilityId)) _seenAbilities.Add(record.AbilityId);

            if (!CombatIdentifier.IsBossEvidence(record)) return;
            if (encounter.IsOpenWorld)
                _worldBoss ??= worldBosses.GetValueOrDefault(target.LogId);
            CombatIdentifier.ObserveBossTargets(record, _knownTargets, _seenTargets);
        }

        public IndexedEncounter Summarize(bool inProgress)
        {
            var boss = CombatIdentifier.FindBoss(encounter, _seenTargets);
            var name = encounter.IsOpenWorld ? _worldBoss : boss?.EncounterName;
            var killed = boss != null && (boss.HasRequiredDeaths(_deadTargets) || _seenAbilities.Contains(boss.AbilityRequiredForKill));
            return new IndexedEncounter
            {
                StartTime = start, EndTime = _end, EncounterName = area.Name, EncounterLogName = area.Metadata?.LogName ?? "",
                ActivityType = area.Activity,
                BossName = name ?? "", Difficulty = difficulty, PlayerCount = groupSize,
                Players = _players.OrderBy(player => player, StringComparer.OrdinalIgnoreCase).ToList(),
                Outcome = killed && name != null ? "Kill" : inProgress ? "In progress" : name == null ? "Combat" : "Attempt"
            };
        }
    }
    private readonly record struct Actor(string Name, long Id, bool IsPlayer)
    {
        public static Actor Read(ReadOnlySpan<char> field)
        {
            field = field.Trim();
            if (field.IsEmpty) return new Actor("", 0, false);
            if (field[0] == '@')
            {
                // Companions use @Owner#id/Companion {id}:instance; their combat events are not the owner's.
                int slash = field.IndexOf('/');
                int position = field.IndexOf('|');
                if (slash >= 0 && (position < 0 || slash < position)) field = field[(slash + 1)..];
                else
                {
                    int end = field.IndexOfAny('#', '|', ':');
                    var name = (end < 0 ? field[1..] : field.Slice(1, end - 1)).ToString();
                    if (name.Length == 0) return new Actor("", 0, false);
                    long playerId = 0;
                    if (end >= 0 && field[end] == '#')
                    {
                        var id = field[(end + 1)..];
                        var idEnd = id.IndexOfAny('|', ':');
                        long.TryParse(idEnd < 0 ? id : id[..idEnd], out playerId);
                    }
                    return new Actor(name, playerId, true);
                }
            }
            int brace = field.IndexOf('{');
            return brace < 0 ? new Actor("", 0, false) : new Actor(field[..brace].Trim().ToString(), (long)FirstId(field), false);
        }
    }

    /// <summary>Freeze the scan boundary even while SWTOR appends to the same open file.</summary>
    private sealed class BoundedReadStream(Stream inner, long remaining) : Stream
    {
        private long _remaining = remaining;
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
            _remaining -= read;
            return read;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
