using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.Model.LogParsing;
using SWTORCombatParser.Model.Parsely;

namespace SWTORCombatParser_Test;

public class ParselyCombatExtractionTests
{
    private const string Area = "[] [] [AreaEntered {836045448953664}: Somewhere {1}]";
    private const string Enter = "[] [] [Event {836045448945472}: EnterCombat {836045448945489}]";
    private const string Exit = "[] [] [Event {836045448945472}: ExitCombat {836045448945490}]";

    [Test]
    public void LineRangeIgnoresSyntheticAbsorbRecords()
    {
        var combat = new Combat();
        combat.AllLogs[10] = Log(EffectType.Apply);
        combat.AllLogs[25] = Log(EffectType.Apply);
        combat.AllLogs[(long)int.MaxValue + 1] = Log(EffectType.AbsorbShield);
        combat.AllLogs[(long)int.MaxValue + 2] = Log(EffectType.AbsorbShield);

        Assert.That(CombatExtractor.GetPhysicalLineRange(combat), Is.EqualTo((10, 25)));
    }

    [Test]
    public void ExtractionIncludesLastLineOfCombat()
    {
        var lines = Extract(2, 4, Area, "before", Enter, "hit", Exit, "after");

        Assert.That(lines, Is.EqualTo(new[] { Area, Enter, "hit", Exit }));
    }

    [Test]
    public void ExtractionContinuesToExitCombatLoggedAfterBossDeath()
    {
        var lines = Extract(1, 3, Area, Enter, "hit", "death", "late", Exit, "after");

        Assert.That(lines, Is.EqualTo(new[] { Area, Enter, "hit", "death", "late", Exit }));
    }

    [TestCase(Enter)]
    [TestCase(Area)]
    public void ExtractionDoesNotRunIntoNextCombatOrArea(string next)
    {
        var lines = Extract(1, 3, Area, Enter, "hit", "death", "late", next, "other", Exit);

        Assert.That(lines, Is.EqualTo(new[] { Area, Enter, "hit", "death" }));
    }

    [Test]
    public void ExtractionStopsAtCombatEndWhenLogHasNoExitCombat()
    {
        var lines = Extract(1, 3, Area, Enter, "hit", "death", "late");

        Assert.That(lines, Is.EqualTo(new[] { Area, Enter, "hit", "death" }));
    }

    private static ParsedLogEntry Log(EffectType type) => new() { Effect = new Effect { EffectType = type } };

    private static string[] Extract(int start, int end, params string[] log)
    {
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\r\n", log))));
        return CombatLogParser.ExtractSpecificLines(new CombatLogFile { Data = reader }, start, end).ToArray();
    }
}
