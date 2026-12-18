using System;

namespace SWTORCombatParser.Model.CloudRaiding;

internal static class ClientEncounterClock
{
    internal static void Stamp(GameEncounter report, DateTime ended, TimeZoneInfo zone=null)
    {
        zone ??= TimeZoneInfo.Local;
        report.ClientKilledAt=null;
        report.UtcOffsetMinutes=null;
        if(ended.Kind==DateTimeKind.Utc)
        {
            report.ClientKilledAt=ended;
            report.UtcOffsetMinutes=(int)zone.GetUtcOffset(ended).TotalMinutes;
            return;
        }
        var wall=DateTime.SpecifyKind(ended,DateTimeKind.Unspecified);
        // SWTOR logs have no offset. At a DST overlap/gap, leave the local-time sample unknown.
        if(zone.IsAmbiguousTime(wall)||zone.IsInvalidTime(wall))return;
        var local=new DateTimeOffset(wall,zone.GetUtcOffset(wall));
        report.ClientKilledAt=local.UtcDateTime;
        report.UtcOffsetMinutes=(int)local.Offset.TotalMinutes;
    }
}
