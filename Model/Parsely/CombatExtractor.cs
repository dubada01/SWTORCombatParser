using SWTORCombatParser.Model.LogParsing;
using System.IO;
using System.Linq;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.Utilities;

namespace SWTORCombatParser.Model.Parsely
{
    public static class CombatExtractor
    {
        // Synthetic absorb records are numbered above int.MaxValue and have no line in the log file.
        public static (int StartLine, int EndLine) GetPhysicalLineRange(Combat combat)
        {
            var lineNumbers = combat.AllLogs
                .Where(pair => pair.Key != 0 && pair.Value.Effect.EffectType != EffectType.AbsorbShield)
                .Select(pair => pair.Key)
                .ToList();
            return (checked((int)lineNumbers.Min()), checked((int)lineNumbers.Max()));
        }

        public static string GetCombatLinesForCombat(int startLine, int endLine, string combatLogFile)
        {
            var recentLog = CombatLogLoader.LoadSpecificLog(Path.Combine(Settings.ReadSettingOfType<string>("combat_logs_path"), combatLogFile));
            using var reader = recentLog.Data;
            var combatLines = CombatLogParser.ExtractSpecificLines(recentLog, startLine, endLine);
            return string.Join("\r\n", combatLines);
        }
    }
}
