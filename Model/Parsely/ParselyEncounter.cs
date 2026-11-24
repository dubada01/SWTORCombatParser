using System;
using System.Linq;
using System.Text.Json;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.DataStructures.EncounterInfo;

namespace SWTORCombatParser.Model.Parsely;

internal sealed record ParselyEncounter(string Group, string Area, string Boss, string Mode, bool SixteenPlayer)
{
    public static ParselyEncounter? FromCombat(Combat combat)
    {
        var (boss, size, difficulty) = combat.EncounterBossDifficultyParts;
        if (string.IsNullOrWhiteSpace(boss)) return null;
        if (combat.Targets.ContainsKey(2857785339412480L) ||
            (boss == "Training Dummy" && combat.ParentEncounter?.EncounterType == EncounterType.Parsing) ||
            boss.Equals("Operations Training Dummy", StringComparison.OrdinalIgnoreCase) ||
            boss.Equals("Ship Operations Training Dummy", StringComparison.OrdinalIgnoreCase))
            return new("", "", "operations-dummy", "", false);

        var group = combat.ParentEncounter?.EncounterType switch
        {
            EncounterType.Flashpoint => "fp",
            EncounterType.Operation or EncounterType.Lair => "op",
            _ => null
        };
        var mode = difficulty switch { "Story" => "sm", "Veteran" => "hm", "Master" => "mm", _ => null };
        return group == null || mode == null ? null :
            new(group, combat.ParentEncounter!.Name, boss, mode, group == "op" && size == "16");
    }

    public string? RatingPath(JsonElement catalog)
    {
        if (Group == "")
            return catalog.TryGetProperty(Boss, out _) ? Boss : null;
        if (!catalog.TryGetProperty(Group, out var bosses) || bosses.ValueKind != JsonValueKind.Object)
            return null;

        // Some log names differ from both the display name and the slug. A few
        // flashpoints also share a display name for distinct encounters.
        var alias = (Area, Boss) switch
        {
            ("The Foundry", "HK-47") => "hk-47",
            ("The False Emperor", "HK-47") => "hk-47-fe",
            ("The False Emperor", "Darth Malgus") => "darth-malgus",
            ("Objective Meridian", "Darth Malgus") => "darth-malgus-cor",
            ("Ruins of Nul", "Darth Malgus") => "darth-malgus-nul",
            ("Assault on Tython", "Republic Commander") => "republic-commander-tython",
            ("Assault on Tython", "Imperial Commander") => "imperial-commander-tython",
            ("Korriban Incursion", "Republic Commander") => "republic-commander-korriban",
            ("Korriban Incursion", "Imperial Commander") => "imperial-commander-korriban",
            (_, "Annihilation Droid XRR-3") => "annihilation-droid",
            (_, "G4-B3 Heavy Fabricator") => "heavy-fabricator",
            (_, "Zorn & Toth") => "toth-and-zorn",
            (_, "The Dread Guard") => "dread-guards",
            (_, "Nefra, Who Bars the Way") => "nefra",
            (_, "Grob'thok, Who Feeds the Forge") => "grobthok",
            ("Dxun", "Red") => "the-pack-leader",
            ("Dxun", "Holding Pens I") => "encounter-one",
            ("Dxun", "Holding Pens II") => "encounter-two",
            ("Dxun", "Trandosians") => "mutant-trandoshan-squad",
            (_, "Velasu Graege & Drinda-Zel") => "drinda-zel-and-velasu-graege",
            (_, "Vinn Atrius & Zildrog") => "vinn-atrius",
            (_, "Tau Idair") => "tau-adair",
            _ => null
        };

        var name = Normalize(Boss);
        string? slug = null;
        foreach (var entry in bosses.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.String) continue;
            if (alias != null ? entry.Name != alias :
                Normalize(entry.Name) != name && Normalize(entry.Value.GetString()!) != name) continue;
            if (slug != null) return null;
            slug = entry.Name;
        }
        return slug == null ? null : Uri.EscapeDataString(slug) + "/" + Mode + (SixteenPlayer ? "/16" : "");
    }

    private static string Normalize(string name) =>
        new(name.ToLowerInvariant().Replace("&", "and").Where(char.IsLetterOrDigit).ToArray());
}
