using System;
using NUnit.Framework;
using SWTORCombatParser.Model.CloudRaiding;

namespace SWTORCombatParser_Test;

public class ClientEncounterClockTests
{
    private static TimeZoneInfo NewYork=>TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    [TestCase(1,-300,1)] [TestCase(7,-240,0)]
    public void LocalKillTimeCarriesTheOffsetAtTheEvent(int month,int offset,int utcHour)
    {
        var report=new GameEncounter();
        ClientEncounterClock.Stamp(report,new DateTime(2026,month,15,20,0,0),NewYork);
        Assert.That(report.UtcOffsetMinutes,Is.EqualTo(offset));
        Assert.That(report.ClientKilledAt.Value.Hour,Is.EqualTo(utcHour));
        Assert.That(report.ClientKilledAt.Value.Kind,Is.EqualTo(DateTimeKind.Utc));
        Assert.That(report.ClientKilledAt.Value.AddMinutes(offset).Hour,Is.EqualTo(20));
    }

    [TestCase(3,8,2)] [TestCase(11,1,1)]
    public void AmbiguousOrMissingLogHoursAreNotGuessed(int month,int day,int hour)
    {
        var report=new GameEncounter();
        ClientEncounterClock.Stamp(report,new DateTime(2026,month,day,hour,30,0),NewYork);
        Assert.That(report.ClientKilledAt,Is.Null);
        Assert.That(report.UtcOffsetMinutes,Is.Null);
    }

    [Test]
    public void AnExplicitUtcInstantCanResolveTheRepeatedDstHour()
    {
        var report=new GameEncounter();
        var utc=new DateTime(2026,11,1,6,30,0,DateTimeKind.Utc);
        ClientEncounterClock.Stamp(report,utc,NewYork);
        Assert.That(report.ClientKilledAt,Is.EqualTo(utc));
        Assert.That(report.UtcOffsetMinutes,Is.EqualTo(-300));
    }
}
