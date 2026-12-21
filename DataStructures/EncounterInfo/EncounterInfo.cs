using System.Collections.Generic;
using System.Linq;

namespace SWTORCombatParser.DataStructures.EncounterInfo
{
    public enum EncounterType
    {
        Flashpoint,
        Operation,
        Lair,
        Parsing,
        Warzone,
        Huttball,
        Arena,
        OpenWorld,
        Uprising
    }
    public class BossInfo
    {
        private List<long> targetsRequiredForKill = new List<long>();
        private string encounterName;
        public bool IsOpenWorld { get; set; }
        public string EncounterName
        {
            get => encounterName; set
            {
                IsOpenWorld = value.Contains("Open World");
                encounterName = value;
            }
        }
        public List<long> TargetIds { get; set; } = new List<long>();
        public ulong AbilityRequiredForKill { get; set; }
        public List<long> TargetsRequiredForKill
        {
            get
            {
                if (!targetsRequiredForKill.Any())
                    return TargetIds;
                return targetsRequiredForKill;
            }
            set => targetsRequiredForKill = value;
        }

        // Each required NPC can have several IDs for different forms of the same boss.
        public long[][] RequiredTargetGroups { get; set; }
        internal bool HasRequiredDeaths(IReadOnlySet<long> deadTargets) => TargetsRequiredForKill.Count > 0 &&
            (RequiredTargetGroups is { Length: > 0 }
                ? RequiredTargetGroups.All(group => group.Any(deadTargets.Contains))
                : IsOpenWorld ? TargetsRequiredForKill.Any(deadTargets.Contains) : TargetsRequiredForKill.All(deadTargets.Contains));
    }

    public class MapInfo
    {
        public double MinX;
        public double MaxX;
        public double MinY;
        public double MaxY;
    }
    public class OpenWorldBoss
    {
        public string BossName { get; set; }
        public long BossId { get; set; }
    }
    public sealed record AreaAlias(string LogName, ulong LogId);

    public class EncounterInfo
    {
        private List<string> bossNames = new List<string>();
        private Dictionary<string, Dictionary<string, List<long>>> bossIds = new Dictionary<string, Dictionary<string, List<long>>>();
        private string _difficutly = "Story";
        private string _numberOfPlayer = "4";
        private Dictionary<string, Dictionary<string, List<long>>> requiredIdsForKill = new Dictionary<string, Dictionary<string, List<long>>>();
        private string name;
        private Dictionary<string, Dictionary<string, ulong>> requiredAbilitiesForKill;

        public static EncounterInfo GetCopy(EncounterInfo source)
        {
            return new EncounterInfo
            {
                LogName = source.LogName,
                LogId = source.LogId,
                AreaAliases = source.AreaAliases,
                Name = source.Name,
                BossNames = source.BossNames,
                BossIds = source.BossIds,
                RequiredTargetGroups = source.RequiredTargetGroups,
                UseVeteranIdsForMaster = source.UseVeteranIdsForMaster,
                EncounterType = source.EncounterType,
                BossInfos = source.BossInfos,
                MapInfo = source.MapInfo,
                RequiredIdsForKill = source.RequiredIdsForKill,
                RequiredAbilitiesForKill = source.RequiredAbilitiesForKill,
            };
        }

        public string Difficutly
        {
            get => _difficutly;
            set
            {
                _difficutly = value;

            }
        }

        public string NumberOfPlayer
        {
            get => _numberOfPlayer;
            set
            {
                _numberOfPlayer = value;
                BossInfos = GetBossInfos();
            }
        }


        public EncounterType EncounterType { get; set; }
        public bool IsFourPlayer => EncounterType is EncounterType.Flashpoint or EncounterType.Uprising;
        public Dictionary<string, long[][]> RequiredTargetGroups { get; set; }
        public bool UseVeteranIdsForMaster { get; set; } = true;
        public string LogName { get; set; }
        public AreaAlias[] AreaAliases { get; set; } = System.Array.Empty<AreaAlias>();
        public bool IsOpenWorld { get; set; }
        public ulong LogId { get; set; }
        public string NamePlus => GetNamePlus();
        public string Name
        {
            get => name; set
            {
                IsOpenWorld = value.Contains("Open World");
                name = value;
            }
        }
        public MapInfo MapInfo { get; set; }
        public List<string> BossNames
        {
            get => bossNames;
            set => bossNames = value ?? new List<string>();
        }
        public Dictionary<string, Dictionary<string, ulong>> RequiredAbilitiesForKill { get => requiredAbilitiesForKill; set => requiredAbilitiesForKill = value ?? new Dictionary<string, Dictionary<string, ulong>>(); }
        public Dictionary<string, Dictionary<string, List<long>>> RequiredIdsForKill { get => requiredIdsForKill; set => requiredIdsForKill = value ?? new Dictionary<string, Dictionary<string, List<long>>>(); }
        public Dictionary<string, Dictionary<string, List<long>>> BossIds
        {
            get => bossIds;
            set => bossIds = value ?? new Dictionary<string, Dictionary<string, List<long>>>();
        }
        private List<BossInfo> GetBossInfos()
        {
            if (bossIds.Count > 0)
            {
                var bosses = new List<BossInfo>(bossIds.Count);
                foreach (var (name, modes) in BossIds)
                {
                    var mode = GetBossMode(modes);
                    if (!modes.TryGetValue(mode, out var targets)) continue;
                    RequiredIdsForKill.TryGetValue(name, out var requiredModes);
                    var abilityModes = RequiredAbilitiesForKill?.GetValueOrDefault(name);
                    bosses.Add(new BossInfo
                    {
                        EncounterName = name,
                        TargetIds = targets.ToList(),
                        RequiredTargetGroups = RequiredTargetGroups?.GetValueOrDefault(name),
                        TargetsRequiredForKill = requiredModes?.GetValueOrDefault(mode)?.ToList() ?? new List<long>(),
                        AbilityRequiredForKill = abilityModes?.GetValueOrDefault(mode) ?? 0
                    });
                }
                return bosses;
            }
            if (bossNames.Count == 0)
                return new List<BossInfo>();
            return BossNames.Select(b => new BossInfo()
            {
                EncounterName = b.Contains("~?~") ? b.Split("~?~")[0] : b,
                TargetIds = new List<long>()

            }).ToList();
        }

        private string GetBossMode(Dictionary<string, List<long>> modes)
        {
            if (modes.ContainsKey("All")) return "All";
            var size = NumberOfPlayer.Split(' ')[0];
            if (size == "4" && Difficutly == "Story") return "Veteran 4";
            var mode = $"{Difficutly} {size}";
            if (modes.ContainsKey(mode)) return mode;
            // Older operations and Story flashpoints use the Veteran definitions.
            return UseVeteranIdsForMaster && Difficutly == "Master" && size != "4" ? $"Veteran {size}" : mode;
        }
        public bool IsBossEncounter => BossInfos?.Count != 0 && !IsOpenWorld;
        public bool IsPvpEncounter => EncounterType is EncounterType.Warzone or EncounterType.Huttball or EncounterType.Arena;
        public List<BossInfo> BossInfos { get; set; } = new List<BossInfo>();

        private string GetNamePlus()
        {
            if (!IsPvpEncounter && !IsOpenWorld)
            {
                return Name + $" {{{NumberOfPlayer} {Difficutly}}}";
            }
            else
            {
                return Name + $" {{{EncounterType.ToString()}}}";
            }
        }
    }
}
