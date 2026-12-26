using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Unwritten;

// Every event and quest the AI may start, read from whatever is loaded. No event is named here, so other mods' events just work.
public static class Catalog
{
    private static List<IncidentDef> known;
    private static List<IncidentDef> events;
    private static int eventsTick = -1;
    private static HashSet<IncidentDef> started;
    private static List<QuestScriptDef> quests;
    private static readonly Dictionary<Type, bool> takesFaction = [];
    private static Dictionary<HediffDef, HediffGiver> illnessGivers;
    private static Dictionary<HediffDef, List<BodyPartDef>> illnesses;

    // Events and quests of mods that failed with an error since the game was started. The AI isn't offered them again.
    public static readonly HashSet<Def> Broken = [];

    // The one whose personality the player can write. All of ours run the same parts, so it also stands for the others.
    public static StorytellerDef Ours => DefDatabase<StorytellerDef>.GetNamedSilentFail("Unwritten_Muffalo");

    // The AI plays these.
    public static bool IsOurs(StorytellerDef def) => def.HasModExtension<Personality>();
    public static string PersonalityOf(StorytellerDef def) => Text.Clean(def.GetModExtension<Personality>()?.text, Personality.MaxLength, lines: true);

    // Asked again every tick it is needed, because other mods can change an event's chance during a game, for example once somebody was kidnapped.
    public static List<IncidentDef> Events
    {
        get
        {
            int tick = Find.TickManager?.TicksGame ?? 0;
            if (events == null || eventsTick != tick) (events, eventsTick) = (FindEvents(), tick);
            return events;
        }
    }

    public static List<QuestScriptDef> Quests => (quests ??= DefDatabase<QuestScriptDef>.AllDefs.Where(quest => quest.IsRootRandomSelected || quest.IsEpic).ToList()).FindAll(quest => !Broken.Contains(quest));

    // Illness -> the body parts it goes for. Diseases the game spreads, plus what it gives people at random, such as heart attacks.
    public static Dictionary<HediffDef, List<BodyPartDef>> Illnesses
    {
        get
        {
            if (illnesses != null) return illnesses;
            illnesses = [];
            foreach (var incident in DefDatabase<IncidentDef>.AllDefs.Where(def => def.diseaseIncident != null && def.category == IncidentCategoryDefOf.DiseaseHuman))
                illnesses[incident.diseaseIncident] = incident.diseasePartsToAffect;
            foreach (var (hediff, giver) in IllnessGivers) illnesses.TryAdd(hediff, giver.partsToAffect);
            return illnesses;
        }
    }

    public static Dictionary<HediffDef, HediffGiver> IllnessGivers
    {
        get
        {
            if (illnessGivers != null) return illnessGivers;
            illnessGivers = [];
            foreach (var giver in (ThingDefOf.Human.race.hediffGiverSets ?? []).SelectMany(set => set.hediffGivers))
                if (giver is HediffGiver_Random or HediffGiver_RandomAgeCurved && giver.hediff != null) illnessGivers[giver.hediff] = giver;
            return illnessGivers;
        }
    }

    private static List<IncidentDef> FindEvents()
    {
        known ??= Known();
        return known.Where(def =>
        {
            // With no chance of its own, an event is normally started by its mod. Not ours to pick, unless a storyteller lists it.
            try { return !Broken.Contains(def) && (started.Contains(def) || !def.mtbDaysByBiome.NullOrEmpty() || def.diseaseIncident != null || def.Worker.BaseChanceThisGame > 0); }
            catch (Exception e)
            {
                Log.WarningOnce($"[Unwritten] Skipping the event {def.defName}: {e.Message}", def.shortHash ^ 0x51A9);
                return false;
            }
        }).ToList();
    }

    private static List<IncidentDef> Known()
    {
        // Endings, one-time story quests and the last rescue: our storyteller already runs these. Allies come by themselves too, but the AI may still send them.
        var kept = StartedBy(Ours).Where(def => def.Worker is not IncidentWorker_RaidFriendly).ToHashSet();
        started = DefDatabase<StorytellerDef>.AllDefs.Where(def => !IsOurs(def)).SelectMany(StartedBy).ToHashSet();
        return DefDatabase<IncidentDef>.AllDefs.Where(def =>
        {
            try
            {
                return !kept.Contains(def) && def.category != null && !AnyQuest(def);
            }
            catch (Exception e)
            {
                Log.Warning($"[Unwritten] Skipping the event {def.defName}: {e.Message}");
                return false;
            }
        }).ToList();
    }

    // Brings whatever quest the dice pick, unless the storyteller it was made for says which. The AI picks quests by name instead.
    private static bool AnyQuest(IncidentDef def) => def.questScriptDef == null && def.Worker is IncidentWorker_GiveQuest
        && AccessTools.Method(def.Worker.GetType(), "TryExecuteWorker").DeclaringType == typeof(IncidentWorker_GiveQuest);

    private static IEnumerable<IncidentDef> StartedBy(StorytellerDef storyteller) =>
        storyteller.comps.SelectMany(comp => comp.GetType().GetFields().Where(field => field.FieldType == typeof(IncidentDef))
            .Select(field => (IncidentDef)field.GetValue(comp))).Where(incident => incident != null);

    // Whether the one who starts an event can say which faction comes. The game's raids and groups of visitors keep a faction they are given,
    // and so do other mods' events built on them, unless their own code puts another one in its place, as the tribute collector does.
    public static bool TakesFaction(IncidentDef def)
    {
        if (def.Worker is not IncidentWorker_PawnsArrive) return false;
        var worker = def.Worker.GetType();
        if (takesFaction.TryGetValue(worker, out bool takes)) return takes;
        try { takes = KeepsFaction(worker); }
        catch (Exception e) { Log.Warning($"[Unwritten] Could not read who comes with {def.defName}, so the AI can't choose: {e.Message}"); }
        return takesFaction[worker] = takes;
    }

    private static bool KeepsFaction(Type worker)
    {
        var field = AccessTools.Field(typeof(IncidentParms), nameof(IncidentParms.faction));
        for (var type = worker; type != null; type = type.BaseType)
        {
            if (type == typeof(IncidentWorker_RaidEnemy) || type == typeof(IncidentWorker_RaidFriendly) || type == typeof(IncidentWorker_NeutralGroup)) return true;
            // FactionCanBeGroupSource only tries factions out and puts the old one back.
            if (AccessTools.GetDeclaredMethods(type).Any(method => method.Name != nameof(IncidentWorker_PawnsArrive.FactionCanBeGroupSource) && method.GetMethodBody() != null
                && PatchProcessor.ReadMethodBody(method).Any(code => code.Key != OpCodes.Ldfld && field.Equals(code.Value)))) return false;
        }
        return false;
    }

    public static bool IsBigThreat(IncidentDef def) => def.category == IncidentCategoryDefOf.ThreatBig;

    // While the ship starts up, the game sends raids of its own, and no storyteller adds other big threats to them.
    public static bool ShipSiege(Map map) => map.IncidentTargetTags().Contains(IncidentTargetTagDefOf.Map_RaidBeacon);

    public static int SiegeEnd(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.Ship_Reactor).Select(reactor => reactor.TryGetComp<CompHibernatable>())
        .Where(ship => ship?.State == HibernatableStateDefOf.Starting).Select(ship => (int)AccessTools.Field(typeof(CompHibernatable), "endStartupTick").GetValue(ship)).DefaultIfEmpty().Max();

    // Never pile a big threat on top of a fight that is still going on, or on that siege.
    public static bool NoBigThreatNow(IIncidentTarget target) => target is Map map && (map.dangerWatcher.DangerRating == StoryDanger.High || ShipSiege(map));

    // With none of the player's free people on the map, the game says yes to some events and then does nothing (IncidentWorker.TryExecute).
    public static bool NobodyThere(IncidentDef def, IIncidentTarget target) => def.requireColonistsPresent && target is Map map && map.mapPawns.FreeColonistsSpawnedCount == 0;

    public static string Describe(Def def)
    {
        string line = def.defName;
        string label = Text.Clean(def.label, 50);
        if (label != "" && Text.Plain(label) != Text.Plain(def.defName)) line += " - " + label;
        if (def is IncidentDef incident)
        {
            line += incident.category == IncidentCategoryDefOf.ThreatBig ? " [big threat]"
                : incident.category == IncidentCategoryDefOf.ThreatSmall ? " [small threat]"
                : incident.diseaseIncident != null ? " [disease]" : "";
            if (TakesFaction(incident)) line += " [faction]";
            if (!FromTheGame(def)) line += $" (mod: {Text.Clean(def.modContentPack?.Name, 40)}) {Text.Clean(incident.letterText, 90)}";
        }
        else if (!FromTheGame(def)) line += $" (mod: {Text.Clean(def.modContentPack?.Name, 40)})";
        return line.Trim();
    }

    public static bool FromTheGame(Def def) => def.modContentPack == null || def.modContentPack.IsOfficialMod;
}

// Finds out what can happen right now, a little per tick so the game never stutters.
public sealed class Scan
{
    private const double MillisecondsPerTick = 1.0;

    public readonly Map Map = Colony.Home; // The "home" in Events.
    public readonly Service Service = Settings.Current.Service; // The one the player's click was for.
    public readonly List<(string place, IncidentDef def)> Events = [];
    public readonly List<QuestScriptDef> Quests = [];
    private readonly Queue<(string place, IIncidentTarget target, Def def)> left = new();
    private readonly Dictionary<IIncidentTarget, float> points = [];

    public Scan()
    {
        // One place after the other: the game remembers an event's last answer for the rest of the tick, whatever the place.
        foreach (var (key, target) in Colony.Places(Map))
        {
            points[target] = StorytellerUtility.DefaultThreatPointsNow(target);
            foreach (var def in Catalog.Events.Where(def => def.TargetAllowed(target))) left.Enqueue((key, target, def));
        }
        foreach (var def in Catalog.Quests) left.Enqueue(("world", Find.World, def));
    }

    public bool Has(Def def) => def is QuestScriptDef quest ? Quests.Contains(quest) : Events.Any(option => option.def == def);

    // True when finished.
    public bool Tick()
    {
        var clock = Stopwatch.StartNew();
        string place = left.Count > 0 ? left.Peek().place : null;
        while (left.Count > 0 && left.Peek().place == place && clock.Elapsed.TotalMilliseconds < MillisecondsPerTick)
        {
            var (key, target, def) = left.Dequeue();
            try
            {
                if (def is IncidentDef incident)
                {
                    if (CanHappen(incident, target)) Events.Add((key, incident));
                }
                else if (def is QuestScriptDef quest && CanHappen(quest, points[target])) Quests.Add(quest);
            }
            catch (Exception e)
            {
                Log.WarningOnce($"[Unwritten] {def.defName} failed while checking if it can happen, skipping it: {e.Message}", def.shortHash ^ 0x51A0);
            }
        }
        return left.Count == 0;
    }

    private bool CanHappen(IncidentDef incident, IIncidentTarget target)
    {
        if (Catalog.NobodyThere(incident, target)) return false;
        if (incident.diseaseIncident != null)
        {
            var biome = target is Map map ? map.Biome : Find.WorldGrid[target.Tile]?.PrimaryBiome;
            if (biome == null || biome.CommonalityOfDisease(incident) <= 0) return false;
        }
        var parms = StorytellerUtility.DefaultParmsNow(incident.category, target);
        return (Find.Storyteller.difficulty.allowBigThreats || !Catalog.IsBigThreat(incident)) && incident.Worker.CanFireNow(parms);
    }

    private static bool CanHappen(QuestScriptDef quest, float points)
    {
        if (GenDate.DaysPassedSinceSettle < IncidentDefOf.GiveQuest_Random.earliestDay) return false;
        if (quest.IsEpic)
        {
            if (Find.QuestManager.QuestsListForReading.Any(active => active.root.IsEpic && active.State is QuestState.NotYetAccepted or QuestState.Ongoing)) return false;
        }
        else if (NaturalRandomQuestChooser.GetNaturalRandomSelectionWeight(quest, points, Find.World.StoryState) <= 0) return false;
        return quest.CanRun(points, Find.World);
    }

    // A plain event to use instead of a made-up one that did not pass the checks.
    public IncidentDef NormalEvent() =>
        Events.Where(found => found.place == "home" && found.def.category == IncidentCategoryDefOf.Misc).Select(found => found.def)
            .RandomElementByWeightWithFallback(def => def.Worker.BaseChanceThisGame);
}
