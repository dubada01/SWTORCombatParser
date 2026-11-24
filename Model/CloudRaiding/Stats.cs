using SWTORCombatParser.DataStructures;
using SWTORCombatParser.DataStructures.ClassInfos;
using SWTORCombatParser.Model.LogParsing;
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace SWTORCombatParser.Model.CloudRaiding
{
    public static class Stats
    {
        public static async Task RecordCombatState(Combat combat)
        {
            if (combat.IsReplay) return;
            if(!combat.WasBossKilled)
            { return; }
            var report = new GameEncounter
            {
                BossName = combat.EncounterBossDifficultyParts.Item1,
                Difficulty = combat.EncounterBossDifficultyParts.Item3,
                NumberOfPlayers =  int.Parse(combat.EncounterBossDifficultyParts.Item2),
                TimeToKill = combat.DurationSeconds,
                PlayerClasses = combat.CharacterParticipants.Select(c=>GetClass(c.Value,combat.StartTime)).ToList(),
                PlayerNames = combat.CharacterParticipants.Select(c=>c.Value.Name).ToList(),
                EncounterName = combat.ParentEncounter.Name,
                EncounterTimestamp = combat.StartTime.ToUniversalTime(),
                Software_Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "Unknown Version"
            };
            ClientEncounterClock.Stamp(report, combat.EndTime);
            await API_Connection.TryAddBossEncounter(report);
        }

        private static string GetClass(Entity c, DateTime startTime)
        {
            var state = CombatLogStateBuilder.CurrentState;
            SWTORClass playerClass;
            if (!CombatLogStateBuilder.CurrentState.PlayerClassChangeInfo.ContainsKey(c))
            {
                playerClass = null;
            }
            else
            {
                playerClass = state.GetCharacterClassAtTime(c, startTime);
            }
            return playerClass == null ? "Unknown" : playerClass.Name + "/" + playerClass.Discipline;
        }
    }
}
