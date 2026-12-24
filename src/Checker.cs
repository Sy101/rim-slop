using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimSlop;

// What the AI may name, looked up in the live game.
public static class Names
{
    public const string Everyone = "everyone";

    public static Map Home => Find.Maps.Where(map => map.IsPlayerHome).MaxByWithFallback(map => map.mapPawns.FreeColonistsSpawnedCount);
    public static List<Pawn> Colonists => PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists_NoSuspended.ToList();
    public static List<Pawn> Prisoners => Find.Maps.SelectMany(map => map.mapPawns.PrisonersOfColony).ToList();
    public static List<Pawn> Slaves => Find.Maps.SelectMany(map => map.mapPawns.SlavesOfColonySpawned).ToList();
    public static List<Faction> Factions => Find.FactionManager.AllFactionsListForReading
        .Where(faction => !faction.IsPlayer && !faction.Hidden && !faction.temporary && !faction.defeated).ToList();
    public static List<IncidentDef> Illnesses => DefDatabase<IncidentDef>.AllDefs
        .Where(def => def.diseaseIncident != null && def.category == IncidentCategoryDefOf.DiseaseHuman).ToList();
    public static List<GatheringDef> Gatherings => DefDatabase<GatheringDef>.AllDefs.Where(def => def.IsRandomSelectable).ToList();
    public static List<InspirationDef> Inspirations => DefDatabase<InspirationDef>.AllDefs.Where(def => def.baseCommonality > 0).ToList();
    public static List<WeatherDef> Weathers(Map map) => map.Biome.baseWeatherCommonalities
        .Where(record => record.commonality > 0 && record.weather.temperatureRange.Includes(map.mapTemperature.OutdoorTemp))
        .Select(record => record.weather).Distinct().ToList();
    public static List<MentalBreakDef> Breaks(Pawn pawn) => DefDatabase<MentalBreakDef>.AllDefs.Where(def =>
        def.intensity <= WorstBreak(pawn) && !def.anomalousBreak && def.Worker.CommonalityFor(pawn, true) > 0 && def.Worker.BreakCanOccur(pawn)).ToList();

    // The AI may start a break by itself, but a content colonist never has a serious one.
    private static MentalBreakIntensity WorstBreak(Pawn pawn)
    {
        var breaker = pawn.mindState.mentalBreaker;
        return breaker.CurMood < breaker.BreakThresholdExtreme ? MentalBreakIntensity.Extreme
            : breaker.CurMood < breaker.BreakThresholdMajor ? MentalBreakIntensity.Major : MentalBreakIntensity.Minor;
    }

    private static HashSet<ThingDef> items;
    public static HashSet<ThingDef> Items => items ??= DefDatabase<ThingDef>.AllDefs.Where(def =>
        def.category == ThingCategory.Item && def.BaseMarketValue > 0 && def.PlayerAcquirable && def.tradeability != Tradeability.None
        && !def.IsCorpse && !def.destroyOnDrop && !def.isUnfinishedThing && def.thingClass != typeof(MinifiedThing) && def.GetCompProperties<CompProperties_Book>() == null).ToHashSet();

    public static string Of(Pawn pawn) => Words.Clean(pawn.LabelShort, 40);
    public static string Of(Faction faction) => Words.Clean(faction.Name, 60);
    public static T Named<T>(IEnumerable<T> all, string name, Func<T, string> label) =>
        all.FirstOrDefault(one => string.Equals(label(one), name?.Trim(), StringComparison.OrdinalIgnoreCase));
    public static T Named<T>(IEnumerable<T> defs, string name) where T : Def => Named(defs, name, def => def.defName);
}

// Has the final say: nothing the AI wrote reaches the game without passing here. Collects every problem
// in words the AI can use to repair its plan, cuts text to size and clamps strengths to the player's limit.
public class Checker(Catalog catalog, float maxStrength, float bigThreatGapHours, IEnumerable<float> bigThreatHours)
{
    public const int MaxEntries = 8, MaxSteps = 6, MaxChoices = 4;
    private const float MinStrength = 0.3f;
    public readonly List<string> errors = [];
    private readonly List<float> bigThreats = bigThreatHours.ToList();

    // The most a gift may be worth: something, but never a colony's fortune.
    public static float GiftLimit => Math.Clamp((Names.Home?.wealthWatcher.WealthTotal ?? 0) * 0.03f, 300f, 3000f);

    public bool Entry(PlanEntry entry, string path)
    {
        int before = errors.Count;
        entry.hours = Clamp(entry.hours, 0, 48);
        entry.why = Words.Clean(entry.why, 300);
        Steps(entry.steps, path + ".steps", 0, entry.hours);
        return errors.Count == before;
    }

    public bool Steps(List<Step> steps, string path, int level, float hours)
    {
        int before = errors.Count;
        if (steps.NullOrEmpty()) errors.Add($"{path}: needs at least one step");
        else if (steps.Count > MaxSteps) errors.Add($"{path}: at most {MaxSteps} steps");
        else for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step == null) errors.Add($"{path}[{i}]: empty step");
            else One(step, $"{path}[{i}]", level, ref hours);
        }
        return errors.Count == before;
    }

    private void One(Step step, string path, int level, ref float hours)
    {
        void Wrong(string problem) => errors.Add($"{path} ({step.@do}): {problem}");
        step.title = Words.Clean(step.title, 60);
        step.text = Words.Clean(step.text, 900, keepLines: true);
        if (step.@do != "letter") step.choices = null;
        var map = Names.Home;
        if (map == null) { Wrong("there is no colony map"); return; }

        switch (step.@do)
        {
            case "event":
            case "quest":
                step.amount = Clamp(step.amount ?? 1, MinStrength, maxStrength);
                bool quest = step.@do == "quest";
                bool found = catalog.entries.TryGetValue(step.name ?? "", out var entry) && entry.def is QuestScriptDef == quest;
                // Later steps and consequences run in a changed colony, so only the first moment must fit it now.
                bool now = level == 0 && hours < 24;
                if (!found || now && !entry.canFire)
                    Wrong($"\"{Words.Clean(step.name, 60)}\" is {(found ? "not possible right now" : $"not a known {step.@do}")}; "
                        + Words.Closest(step.name, catalog.Available.Where(other => other.def is QuestScriptDef == quest).Select(other => other.Name)));
                else
                {
                    step.name = entry.Name;
                    if (entry.BigThreat) BigThreat(level, hours, Wrong);
                }
                if (!string.IsNullOrEmpty(step.target) && !quest) Need(Names.Factions.Where(faction => entry?.Incident == null || Catalog.Suits(entry.Incident, faction)), Names.Of, "faction that would do this (enemies raid, others visit)");
                else step.target = null;
                break;
            case "letter":
                if (step.title == "" || step.text == "") Wrong("needs title and text");
                if (step.choices.NullOrEmpty()) { step.choices = null; break; }
                if (level >= 2) Wrong("choices can only be nested two deep");
                if (step.choices.Count > MaxChoices) Wrong($"at most {MaxChoices} choices");
                for (int i = 0; i < step.choices.Count; i++) Choice(step.choices[i], $"{path}.choices[{i}]", level, hours, i == step.choices.Count - 1);
                break;
            case "items":
                NeedDef(Names.Items);
                if (step.amount < 1) Wrong("can only give items; to take some, use costItem on a choice");
                step.amount = Clamp(step.amount ?? 1, 1, 5000);
                if (Names.Named(Names.Items, step.name) is { } item && item.BaseMarketValue * step.amount > GiftLimit)
                {
                    int most = (int)(GiftLimit / item.BaseMarketValue);
                    if (most < 1) Wrong($"{item.defName} is worth more than a gift may be ({GiftLimit:F0} silver)");
                    else step.amount = most;
                }
                break;
            case "illness":
                if (Names.Named(Names.Illnesses, step.name, def => def.diseaseIncident.defName) == null)
                    Wrong("unknown illness; " + Words.Closest(step.name, Names.Illnesses.Select(def => def.diseaseIncident.defName)));
                Need(Names.Colonists, Names.Of, "colonist");
                break;
            case "relations":
                Need(Names.Factions.Where(faction => !faction.def.permanentEnemy), Names.Of, "faction that can change its mind");
                step.amount = Clamp(step.amount ?? 0, -30, 30);
                break;
            case "weather":
                NeedDef(Names.Weathers(map));
                step.hours = Clamp(step.hours ?? 12, 2, 48);
                break;
            case "mood":
                if (step.title == "") Wrong("needs a title, shown as the reason for the mood");
                if (!string.Equals(step.target, Names.Everyone, StringComparison.OrdinalIgnoreCase)) Need(Names.Colonists, Names.Of, "colonist (or \"everyone\")");
                step.amount = Clamp(step.amount ?? 0, -12, 12);
                step.hours = Clamp(step.hours ?? 24, 6, 72);
                break;
            case "wait":
                step.hours = Clamp(step.hours ?? 6, 0.5f, 120);
                hours += step.hours.Value;
                break;
            case "mental_break":
                if (Need(Names.Colonists, Names.Of, "colonist") is { } unstable) NeedDef(Names.Breaks(unstable));
                break;
            case "inspiration":
                NeedDef(Names.Inspirations);
                Need(Names.Colonists, Names.Of, "colonist");
                break;
            case "gathering":
                NeedDef(Names.Gatherings);
                break;
            case "social_fight":
                if (Need(Names.Colonists, Names.Of, "colonist") is { } first
                    && Names.Named(Names.Colonists.Where(pawn => pawn != first), step.other, Names.Of) == null) Wrong("\"other\" must be a second colonist");
                break;
            case "prison_break":
                Need(Names.Prisoners, Names.Of, "prisoner");
                break;
            case "slave_rebellion":
                Need(Names.Slaves, Names.Of, "slave");
                break;
            case "breakdown":
                break; // the target is optional: any machine will do
            default:
                Wrong("unknown \"do\"; use one of " + string.Join(", ", Plan.Blocks));
                break;
        }

        void NeedDef<T>(IEnumerable<T> defs) where T : Def
        {
            if (Names.Named(defs, step.name) is { } def) step.name = def.defName;
            else Wrong($"\"{Words.Clean(step.name, 60)}\" is not possible; " + Words.Closest(step.name, defs.Select(one => one.defName)));
        }

        T Need<T>(IEnumerable<T> all, Func<T, string> label, string what) where T : class
        {
            var one = Names.Named(all, step.target, label);
            if (one == null) Wrong($"target \"{Words.Clean(step.target, 60)}\" is not a {what}; " + Words.Closest(step.target, all.Select(label)));
            return one;
        }
    }

    private void Choice(Choice choice, string path, int level, float hours, bool last)
    {
        if (choice == null) { errors.Add($"{path}: empty choice"); return; }
        choice.label = Words.Clean(choice.label, 90);
        if (choice.label == "") errors.Add($"{path}: needs a label");
        if (string.IsNullOrWhiteSpace(choice.costItem)) choice.costItem = null;
        else if (last) errors.Add($"{path}: the last choice must be free, so the player always has a way out");
        else if (Names.Named(Names.Items, choice.costItem) is not { } item) errors.Add($"{path}: unknown costItem; " + Words.Closest(choice.costItem, Names.Items.Select(def => def.defName)));
        else
        {
            choice.costItem = item.defName;
            choice.costCount = Clamp(choice.costCount ?? 1, 1, 5000);
        }
        // "Nothing happens" is a fine consequence.
        if (choice.steps.NullOrEmpty()) choice.steps = [];
        else Steps(choice.steps, path + ".steps", level + 1, hours);
    }

    private void BigThreat(int level, float hours, Action<string> wrong)
    {
        if (!Find.Storyteller.difficulty.allowBigThreats) wrong("big threats are off at this difficulty");
        // A consequence the player chose may come on top; the plan's own threats may not.
        else if (level > 0) return;
        else if (bigThreats.Any(other => Math.Abs(other - hours) < bigThreatGapHours))
            wrong($"too close to another big threat; the player wants at least {bigThreatGapHours:F0} hours between them, so pick a later hour or something smaller");
        else bigThreats.Add(hours);
    }

    private static float Clamp(float value, float min, float max) => float.IsNaN(value) ? min : Math.Clamp(value, min, max);
}
