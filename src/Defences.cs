using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace Unwritten;

// How well a colony can defend itself, for the report and the lookup. Only runs when one of them is written.
public static class Defences
{
    private const int LineLength = 260;

    // Why this person can't fight now, or null if they can.
    // Somebody of another mod who can't be read counts as able, so that they don't cost the AI the whole report.
    public static string WhyNot(Pawn pawn) => Briefing.Safely("who can fight", () =>
        pawn.Downed ? "downed"
        : pawn.DevelopmentalStage.Juvenile() ? "a child"
        : pawn.WorkTagIsDisabled(WorkTags.Violent) ? "incapable of violence"
        : pawn.InMentalState ? "in a breakdown"
        : !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving) || !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) || pawn.health.summaryHealth.SummaryHealthPercent < 0.4f ? "too hurt or ill"
        : null);

    // "3 assault rifles, 2 clubs, 1 unarmed", the most frequent first.
    public static string Grouped(IEnumerable<string> labels, int most = 6, bool things = true)
    {
        var groups = labels.GroupBy(label => label).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).ToList();
        string text = string.Join(", ", groups.Take(most).Select(group => $"{group.Count()} {(things ? Plural(group.Key, group.Count()) : group.Key)}"));
        int others = groups.Skip(most).Sum(group => group.Count());
        return others > 0 ? $"{text}, {others} more" : text;
    }

    public static string Plural(string label, int count) =>
        count == 1 || label == "" || label == Unarmed || label.EndsWith('s') ? label : Find.ActiveLanguageWorker.Pluralize(label, count);

    public const string Unarmed = "unarmed";

    public static string Weapon(Pawn pawn) => pawn.equipment?.Primary is { } weapon ? Text.Clean(weapon.def.label, 30) : Unarmed;

    public static IEnumerable<string> Report(Map map)
    {
        var here = map.mapPawns.FreeColonistsSpawned.ToList(); // The game uses its list again for the next caller.
        var fighters = here.Where(pawn => WhyNot(pawn) == null).ToList();
        // One thing of another mod that breaks must not cost the AI the other lines.
        return ((Func<string>[])[
            () => Hands(here, fighters), () => Weapons(fighters), () => Armour(fighters), () => Best(fighters),
            () => Helpers(map), () => Powers(here), () => Turrets(map), () => Mortars(map), () => Traps(map), () => Medicine(map, here),
        ]).Select(Safely).Where(line => line != "").Select(line => Text.Clean(line, LineLength));
    }

    private static string Safely(Func<string> write) => Briefing.Safely("a line in DEFENCES", write) ?? "";

    private static string Hands(List<Pawn> here, List<Pawn> fighters)
    {
        int away = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count(pawn => !here.Contains(pawn));
        string cannot = Grouped(here.Select(WhyNot).Where(why => why != null).Select(why => why == "a child" ? "still children" : why), things: false);
        return $"{fighters.Count} of {here.Count} can fight{(cannot == "" ? "" : $" ({cannot})")}{(away > 0 ? $", {away} more are away" : "")}.";
    }

    private static string Weapons(List<Pawn> fighters)
    {
        if (fighters.Count == 0) return "";
        var weapons = fighters.Select(pawn => pawn.equipment?.Primary).Where(weapon => weapon != null).ToList();
        var qualities = weapons.Select(weapon => weapon.TryGetQuality(out var quality) ? (QualityCategory?)quality : null).Where(quality => quality != null).Order().ToList();
        return $"Weapons: {Grouped(fighters.Select(Weapon))}."
            + (qualities.Count > 0 ? $" Usual quality {qualities[qualities.Count / 2].Value.GetLabel()}." : "")
            + (weapons.Count > 0 ? $" Technology up to {weapons.Max(weapon => weapon.def.techLevel).ToStringHuman()}." : "");
    }

    // As a share of what a flak vest gives in this game, because some mods measure armour in other units.
    private static float Protection(Thing piece) =>
        piece.GetStatValue(StatDefOf.ArmorRating_Sharp) / Math.Max(0.01f, DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_FlakVest")?.GetStatValueAbstract(StatDefOf.ArmorRating_Sharp) ?? 1);

    // By the best piece they wear: a flak vest, plate or power armour is heavy, leather and dusters are light.
    private static string ArmourOf(Pawn pawn) =>
        (pawn.apparel?.WornApparel.Select(Protection).DefaultIfEmpty().Max() ?? 0) switch { >= 0.8f => "heavy", >= 0.25f => "light", _ => "none" };

    private static string Armour(List<Pawn> fighters)
    {
        if (fighters.Count == 0) return "";
        var worn = fighters.ToLookup(ArmourOf);
        int shields = fighters.Count(pawn => pawn.apparel?.WornApparel.Any(piece => piece.GetComp<CompShield>() != null) == true);
        return $"Armour: {worn["heavy"].Count()} heavy (flak vest or better), {worn["light"].Count()} light, {worn["none"].Count()} none{(shields > 0 ? $"; {shields} with a shield belt" : "")}.";
    }

    private static int Level(Pawn pawn, SkillDef skill) => pawn.skills?.GetSkill(skill)?.Level ?? 0;
    private static int Skill(Pawn pawn) => Math.Max(Level(pawn, SkillDefOf.Shooting), Level(pawn, SkillDefOf.Melee));
    private static string Skills(Pawn pawn) => $"shooting {Level(pawn, SkillDefOf.Shooting)}, melee {Level(pawn, SkillDefOf.Melee)}";

    private static string Best(List<Pawn> fighters) => fighters.Count == 0 ? "" :
        $"Best fighters: {string.Join("; ", fighters.OrderByDescending(Skill).Take(3).Select(pawn => $"{Colony.Tag(pawn)} {Skills(pawn)}"))}. The average of all is {fighters.Average(Skill):0}.";

    private static string Helpers(Map map)
    {
        string mechs = Grouped(map.mapPawns.SpawnedColonyMechs.Where(mech => !mech.RaceProps.IsWorkMech && !mech.Downed).Select(mech => Text.Clean(mech.kindDef.label, 30)));
        string animals = Grouped(map.mapPawns.SpawnedColonyAnimals.Where(animal => !animal.Downed && animal.training is { } training
            && (training.HasLearned(TrainableDefOf.Release) || ModsConfig.OdysseyActive && training.HasLearned(TrainableDefOf.AttackTarget))).Select(animal => Text.Clean(animal.kindDef.label, 30)));
        return string.Join(" ", new[] { mechs == "" ? "" : $"Combat mechs: {mechs}.", animals == "" ? "" : $"Animals trained to attack: {animals}." }.Where(part => part != ""));
    }

    private static string Powers(List<Pawn> here)
    {
        var people = here.Select(pawn => (pawn, level: pawn.GetPsylinkLevel(),
            other: pawn.abilities?.AllAbilitiesForReading.Where(ability => ability.def.hostile && !ability.def.IsPsycast).Select(ability => Text.Clean(ability.def.label, 30)).Distinct().Take(3).ToList() ?? []))
            .Where(each => each.level > 0 || each.other.Count > 0).OrderByDescending(each => each.level).ToList();
        return people.Count == 0 ? "" : "Special powers: " + string.Join("; ", people.Take(5).Select(each => Colony.Tag(each.pawn) + " "
            + string.Join(", ", each.other.Prepend(each.level > 0 ? $"psycaster of level {each.level}" : "").Where(part => part != "")))) + (people.Count > 5 ? $"; {people.Count - 5} others" : "") + ".";
    }

    // What keeps a turret from firing, or null.
    private static string Broken(Building_Turret turret) =>
        turret.GetComp<CompBreakdownable>()?.BrokenDown == true ? "broken down"
        : turret.GetComp<CompPowerTrader>() is { PowerOn: false } ? "without power"
        : turret.GetComp<CompRefuelable>() is { HasFuel: false } ? "without ammunition or barrel" : null;

    private static string Guns(Map map, bool mortars) => string.Join("; ", map.listerBuildings.allBuildingsColonistCombatTargets.OfType<Building_Turret>()
        .Where(turret => turret.IsEverThreat && turret.def.building.IsMortar == mortars).GroupBy(turret => turret.def).OrderByDescending(kind => kind.Count()).Take(6).Select(kind =>
        {
            var broken = kind.Select(Broken).Where(why => why != null).ToList();
            return Grouped(kind.Select(_ => Text.Clean(kind.Key.label, 30))) + (broken.Count == 0 ? ", all working" : $", {kind.Count() - broken.Count} working ({Grouped(broken, things: false)})");
        }));

    private static string Turrets(Map map) => Guns(map, false) is { Length: > 0 } guns ? $"Turrets: {guns}." : "No turrets.";

    private static string Mortars(Map map)
    {
        string guns = Guns(map, true);
        if (guns == "") return "";
        string shells = Stock(map, ThingRequestGroup.Shell);
        return $"Mortars: {guns}. Shells: {(shells == "" ? "none" : shells)}.";
    }

    private static string Stock(Map map, ThingRequestGroup group) => string.Join(", ", map.listerThings.ThingsInGroup(group).Where(thing => !thing.IsForbidden(Faction.OfPlayer) && !thing.Fogged())
        .GroupBy(thing => thing.def).Select(kind => (kind.Key, count: kind.Sum(thing => thing.stackCount))).OrderByDescending(kind => kind.count).Take(5).Select(kind => $"{kind.count} {Text.Clean(kind.Key.label, 30)}"));

    private static string Traps(Map map) => Grouped(map.listerBuildings.allBuildingsColonist.OfType<Building_Trap>().Select(trap => Text.Clean(trap.def.label, 30))) is { Length: > 0 } traps ? $"Traps: {traps}." : "";

    private static string Medicine(Map map, List<Pawn> here)
    {
        string medicine = Stock(map, ThingRequestGroup.Medicine);
        var doctor = here.Where(pawn => !pawn.Downed && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)).OrderByDescending(pawn => Level(pawn, SkillDefOf.Medicine)).FirstOrDefault();
        return $"For the wounded: {(medicine == "" ? "no medicine" : medicine)}, {map.listerBuildings.allBuildingsColonist.Count(building => building is Building_Bed { Medical: true })} hospital beds, "
            + (doctor == null ? "nobody who can doctor." : $"best doctor {Colony.Tag(doctor)} (medicine {Level(doctor, SkillDefOf.Medicine)}).");
    }

    // ---- Lookup ----

    public static string Lookup(string query)
    {
        if (Colony.Home is not { } map) return "nobody is home";
        var everyone = map.mapPawns.FreeColonistsSpawned.OrderBy(pawn => WhyNot(pawn) != null).ThenByDescending(Skill).Select(pawn => Safely(() => Fighter(pawn)));
        return Fit(everyone.Concat(Report(map)).Where(line => line != "" && Has(line, query)));
    }

    private static string Fighter(Pawn pawn)
    {
        string quality = pawn.equipment?.Primary.TryGetQuality(out var level) == true ? $" ({level.GetLabel()})" : "";
        string worn = Grouped(pawn.apparel?.WornApparel.Where(piece => Protection(piece) >= 0.25f || piece.GetComp<CompShield>() != null).Select(piece => Text.Clean(piece.def.label, 30)) ?? [], 4);
        return $"{Colony.Tag(pawn)}: {Weapon(pawn)}{quality}, {(worn == "" ? "no armour" : worn)}, {Skills(pawn)}, health {pawn.health.summaryHealth.SummaryHealthPercent:P0}{(WhyNot(pawn) is { } why ? ", can't fight: " + why : "")}";
    }

    // Whether all search words are in there.
    public static bool Has(string text, string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    // As many whole lines as fit in the answer to a lookup, and how many did not.
    public static string Fit(IEnumerable<string> lines)
    {
        var all = lines.ToList();
        int size = 0, shown = all.TakeWhile(line => (size += line.Length + 1) <= 2350).Count();
        return all.Count == 0 ? "nothing found" : string.Join("\n", all.Take(shown)) + (shown < all.Count ? $"\n(and {all.Count - shown} more: search for a word to find them)" : "");
    }
}
