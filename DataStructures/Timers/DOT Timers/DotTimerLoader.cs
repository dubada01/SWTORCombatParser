using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SWTORCombatParser.Model.Timers;
using System.Collections.Generic;
using System.IO;

namespace SWTORCombatParser.DataStructures.Timers.HOT_Timers
{
    public static class DotTimerLoader
    {
        public static void TryLoadDots()
        {
            var timerToLoad = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(Path.Combine(Environment.CurrentDirectory, @"DataStructures/Timers/DOT Timers/timers.json")));
            var timers = (timerToLoad["Timers"] as JArray).ToObject<List<Timer>>();
            List<Timer> copiedTimers = new List<Timer>();
            foreach (var timer in timers)
            {
                timer.IsBuiltInDot = true;
                timer.ResetOnEffectLoss = true;
                timer.TrackOutsideOfCombat = false;
                timer.ShowIconIfPossible = true;
                copiedTimers.Add(timer.Copy());
            }
            DefaultOrbsTimersManager.AddTimersForSource(copiedTimers, "DOTS", UpgradeDot);
        }

        private static void UpgradeDot(Timer saved, Timer bundled)
        {
            // Older copies lost IsBuiltInDot. Match the bundled ID, never the display name.
            const string severForceId = "e3d03e0a-b453-43ec-8917-4c327fa28b3d";
            if (saved.Id != severForceId || saved.TimerRev >= 1 || bundled.TimerRev < 1 ||
                saved.IsUserAddedTimer || saved.IsImportedFromSP || saved.IsSubTimer ||
                saved.TriggerType != TimerKeyType.EffectGained || saved.Effect != bundled.Effect)
                return;

            // One cast can apply the same effect to both caster and enemy. Only
            // migrate the original target, and respect later edits back to Any.
            if (saved.Target == "Any" && !saved.TargetIsLocal && !saved.TargetIsAnyButLocal)
                saved.Target = bundled.Target;
            saved.TimerRev = 1;
        }
    }
}
