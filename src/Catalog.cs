using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimSlop;

// Every event and quest the AI may use, read from whatever the game and other mods loaded.
public class Catalog
{
    public class Entry
    {
        public Def def;
        public bool canFire;
        public string Name => def.defName;
        public IncidentDef Incident => def as IncidentDef;
        public bool BigThreat => Incident?.category == IncidentCategoryDefOf.ThreatBig;

        public string Line
        {
            get
            {
                string text = Incident == null ? def.description : Incident.diseaseIncident != null ? null : Incident.letterText ?? def.description;
                string about = string.IsNullOrEmpty(text) ? "" : ": " + Words.Clean(text, 90);
                string kind = Incident?.category.defName ?? "Quest";
                string mod = def.modContentPack is { IsOfficialMod: false } pack ? ", from mod " + Words.Clean(pack.Name, 30) : "";
                string place = canFire && Incident != null && TargetFor(Incident) is Caravan ? ", hits a caravan" : "";
                string label = string.IsNullOrEmpty(def.label) ? "" : " \"" + Words.Clean(def.label, 40) + "\"";
                return $"{Name}{label} ({kind}{mod}{place}){about}";
            }
        }
    }

    private static List<Def> allowed;
    public readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private int next;

    public bool Done => next >= Allowed.Count;

    // One storyteller's mod can break an event. Events that threw are left out for the rest of the session.
    public static readonly HashSet<Def> Broken = [];

    public static List<Def> Allowed => allowed ??= DefDatabase<IncidentDef>.AllDefs.Where(IsAllowed).Cast<Def>()
        .Concat(DefDatabase<QuestScriptDef>.AllDefs.Where(quest => quest.IsRootRandomSelected || quest.IsEpic)).ToList();

    private static HashSet<IncidentDef> timedByOthers, timedByUs;

    // Events with a base chance of 0 are normally started by their own mod, so they are left out,
    // unless a storyteller fires them on a timer. We removed those timers, so the AI decides instead.
    private static bool IsAllowed(IncidentDef def)
    {
        timedByUs ??= FiredBy(StorytellerComp_RimSlop.Def.comps);
        timedByOthers ??= FiredBy(DefDatabase<StorytellerDef>.AllDefs.Where(teller => teller != StorytellerComp_RimSlop.Def).SelectMany(teller => teller.comps));
        if (def.category == null || def.workerClass == null || def.targetTags.NullOrEmpty() || timedByUs.Contains(def)) return false;
        if (def == IncidentDefOf.GiveQuest_Random) return false; // the AI names the quest instead
        return def.Worker.BaseChanceThisGame > 0 || def.diseaseIncident != null || !def.mtbDaysByBiome.NullOrEmpty() || timedByOthers.Contains(def);
    }

    private static HashSet<IncidentDef> FiredBy(IEnumerable<StorytellerCompProperties> comps) => comps
        .SelectMany(comp => comp.GetType().GetFields().Select(field => field.GetValue(comp)))
        .SelectMany(value => value is IncidentDef one ? [one] : (value as IEnumerable)?.OfType<IncidentDef>() ?? [])
        .ToHashSet();

    // The game trusts a faction it is given, so it would let friends raid and enemies come to trade.
    public static bool Suits(IncidentDef def, Faction faction) =>
        def.category == IncidentCategoryDefOf.ThreatBig || def.category == IncidentCategoryDefOf.ThreatSmall ? faction.HostileTo(Faction.OfPlayer)
        : def.category?.defName != "FactionArrival" || !faction.HostileTo(Faction.OfPlayer);

    // The colony first, then other places the player has people, then the world.
    public static IIncidentTarget TargetFor(IncidentDef def)
    {
        var maps = Find.Maps.OrderByDescending(map => map.IsPlayerHome).ThenByDescending(map => map.mapPawns.FreeColonistsSpawnedCount);
        return maps.Cast<IIncidentTarget>().Concat(Find.WorldObjects.Caravans.Where(caravan => caravan.IsPlayerControlled)).Append(Find.World)
            .FirstOrDefault(def.TargetAllowed);
    }

    // The game remembers one CanFireNow answer per event per tick, and some quest checks are slow,
    // so each event is asked once, a few per tick.
    public void ScanSome()
    {
        for (int i = 0; i < 8 && !Done; i++)
        {
            var def = Allowed[next++];
            var entry = new Entry { def = def };
            if (Broken.Contains(def)) continue;
            try { entry.canFire = def is IncidentDef incident ? CanFire(incident) : CanFire((QuestScriptDef)def); }
            catch (Exception e)
            {
                Broken.Add(def);
                Log.Warning($"[Rim Slop] {def.defName} failed its own check and won't be used: {e.Message}");
                continue;
            }
            entries[def.defName] = entry;
            if (def is QuestScriptDef) break;
        }
    }

    private static bool CanFire(IncidentDef def)
    {
        var target = TargetFor(def);
        return target != null && def.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(def.category, target));
    }

    private static bool CanFire(QuestScriptDef quest)
    {
        float points = StorytellerUtility.DefaultThreatPointsNow(Find.World);
        if (quest.IsEpic)
        {
            if (Find.QuestManager.QuestsListForReading.Any(other => other.root.IsEpic && other.State is QuestState.NotYetAccepted or QuestState.Ongoing)) return false;
        }
        else if (NaturalRandomQuestChooser.GetNaturalRandomSelectionWeight(quest, points, Find.World.StoryState) <= 0) return false;
        return GenDate.DaysPassedSinceSettle >= IncidentDefOf.GiveQuest_Random.earliestDay && quest.CanRun(points, Find.World);
    }

    public IEnumerable<Entry> Available => entries.Values.Where(entry => entry.canFire);

    // Replaces a plan item that stayed invalid after the AI had a chance to repair it.
    public Entry NaturalPick() => Available
        .Where(entry => entry.Incident != null && !entry.BigThreat && entry.Incident.category != IncidentCategoryDefOf.DeepDrillInfestation)
        .RandomElementByWeightWithFallback(entry => entry.Incident.Worker.BaseChanceThisGame);
}
