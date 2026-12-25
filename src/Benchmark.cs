#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

// test.ps1 -Bench: how long each part of the mod keeps the game waiting, in a colony with a long history. Measures only, never fails for being slow.
public partial class SelfTest
{
    private static readonly bool Bench = Environment.GetCommandLineArgs().Contains("-unwrittenbench");

    private static readonly Dictionary<string, (int calls, double total, double worst, long bytes)> Timed = [];
    private static string timing = "";

    private static void Start(out (long time, long bytes) __state) => __state = (Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());

    private static void Stop(MethodBase __originalMethod, (long time, long bytes) __state)
    {
        double ms = Stopwatch.GetElapsedTime(__state.time).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - __state.bytes;
        string name = $"{timing}{__originalMethod.DeclaringType.Name}.{__originalMethod.Name}";
        var so = Timed.GetValueOrDefault(name);
        Timed[name] = (so.calls + 1, so.total + ms, Math.Max(so.worst, ms), so.bytes + bytes);
    }

    private static IEnumerable<int> Benchmark()
    {
        Set.program = Environment.GetEnvironmentVariable("UNWRITTEN_PROGRAM");
        (Set.callLimit, Set.timeoutSeconds) = (1000, 30);
        for (int i = 0; i < 25; i++) GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer), CellFinder.RandomClosewalkCellNear(Map.Center, Map, 20), Map);
        var foods = DefDatabase<ThingDef>.AllDefs.Where(def => Steps.IsItem(def) && def.IsNutritionGivingIngestible).Take(20).ToList();
        for (int i = 0; i < 600; i++) GenPlace.TryPlaceThing(ThingMaker.MakeThing(foods[i % foods.Count]), Map.Center, Map, ThingPlaceMode.Near);
        foreach (int _ in Ticks(200)) yield return 0;

        // As after many years: full lists, with lines as long as real ones.
        string words = string.Join(" ", Enumerable.Repeat("Raiders came from the east, and Ann #123 held the door until help arrived.", 3));
        for (int i = 0; i < 5000; i++) Master.Record($"Line {i}: {words}", told: true);
        // Fifty a day, and those older than a week still wait to be condensed.
        for (int i = 0; i < 5000; i++) Master.Log[i].tick -= (5000 - i) * GenDate.TicksPerDay / 50;
        AccessTools.Field(typeof(GameMaster), "condensedUntil").SetValue(Master, Master.Log[0].tick);
        for (int i = 0; i < 200; i++) Master.Decide($"Decision {i}: {words}");
        for (int i = 0; i < 60; i++) Master.Milestone($"Moment {i}: {words}");
        for (int i = 0; i < 1000; i++) ((List<long>)AccessTools.Field(typeof(Settings), "callTimes").GetValue(Set)).Add(DateTime.UtcNow.AddDays(-3).Ticks);

        var harmony = new Harmony("Sy101.Unwritten.Bench");
        MethodBase[] parts =
        [
            AccessTools.Method(typeof(GameMaster), nameof(GameMaster.GameComponentTick)), AccessTools.Method(typeof(GameMaster), nameof(GameMaster.GameComponentUpdate)),
            AccessTools.Method(typeof(GameMaster), nameof(GameMaster.ExposeData)), AccessTools.Constructor(typeof(Scan)), AccessTools.Method(typeof(Scan), nameof(Scan.Tick)),
            AccessTools.GetDeclaredConstructors(typeof(Conversation), false).Single(), AccessTools.Method(typeof(Briefing), nameof(Briefing.Write)), AccessTools.Method(typeof(Briefing), nameof(Briefing.Lookup)),
            AccessTools.Method(typeof(Conversation), "Read"), AccessTools.Method(typeof(Settings), nameof(Settings.TryUseCall)), AccessTools.Method(typeof(Programs), nameof(Programs.Find)),
            AccessTools.Method(typeof(MainTabWindow_Story), nameof(MainTabWindow_Story.DoWindowContents)), AccessTools.Method(typeof(UnwrittenMod), nameof(UnwrittenMod.DoSettingsWindowContents)),
            AccessTools.Method(typeof(Alert_StandIn), nameof(Alert_StandIn.GetReport)),
            AccessTools.Method(typeof(Fights), nameof(Fights.Look)), AccessTools.Method(typeof(Fights), nameof(Fights.PawnEvent)), AccessTools.Method(typeof(Defences), nameof(Defences.Lookup)),
        ];
        foreach (var part in parts) harmony.Patch(part, new HarmonyMethod(typeof(SelfTest), nameof(Start)), new HarmonyMethod(typeof(SelfTest), nameof(Stop)));

        for (int round = 0; round < 3; round++)
        {
            timing = round == 0 ? "first plan: " : "later plan: ";
            Say(JsonNode.Parse("""{"lookups":[{"kind":"items","query":"some herbal medicine please"},{"kind":"events","query":"trader caravan arrives"},{"kind":"log","query":"raiders"},{"kind":"colonist","query":"nobody"}],"events":[],"rolls":[],"notes":"","reason":""}"""));
            for (int i = 0; i < 2; i++)
                Say(Answer("""[{"title":"Gifts","in_hours":1,"steps":[{"do":"items","name":"herbal medicin","amount":3},{"do":"items","name":"simple meals","amount":3},{"do":"items","name":"steal","amount":9},{"do":"event","name":"RaidEnmy"},{"do":"illness","who":"random","name":"the flu"}]},{"title":"Fine","in_hours":20,"steps":[{"do":"letter","title":"Fine","text":"This part is fine."}]}]"""));
            foreach (int _ in PlanRound()) yield return 0;
        }

        timing = "playing: ";
        foreach (int _ in Ticks(3 * GenDate.TicksPerHour)) yield return 0;
        foreach (int _ in Frames(60)) yield return 0;

        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("Unwritten_Story"));
        foreach (var page in Enum.GetValues<MainTabWindow_Story.Page>())
        {
            (MainTabWindow_Story.page, MainTabWindow_Story.spoilers) = (page, true);
            foreach (int _ in Frames(5)) yield return 0;
            timing = $"{page}: ";
            foreach (int _ in Frames(120)) yield return 0;
            timing = "";
        }
        Find.MainTabsRoot.EscapeCurrentTab(false);
        Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        foreach (var page in Enum.GetValues<UnwrittenMod.Page>())
        {
            UnwrittenMod.Instance.page = page;
            foreach (int _ in Frames(5)) yield return 0;
            timing = $"{page}: ";
            foreach (int _ in Frames(120)) yield return 0;
            timing = "";
        }
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);

        timing = "saving: ";
        for (int i = 0; i < 3; i++) GameDataSaveLoader.SaveGame("unwritten-bench");
        timing = "loading: ";
        GameDataSaveLoader.LoadGame("unwritten-bench");
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        timing = "after loading: ";
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;

        // A raid of 80 on 28 colonists, for two hours.
        timing = "fighting: ";
        var enemy = Find.FactionManager.AllFactionsVisible.First(faction => faction.def.permanentEnemy && faction.def.humanlikeFaction);
        var raiders = Enumerable.Range(0, 80).Select(_ => (Pawn)GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Pirate, enemy), CellFinder.RandomEdgeCell(Map), Map)).ToList();
        Verse.AI.Group.LordMaker.MakeNewLord(enemy, new LordJob_AssaultColony(enemy), Map, raiders);
        foreach (int _ in Ticks(2 * GenDate.TicksPerHour)) yield return 0;
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Defences.Lookup("");
        harmony.UnpatchAll(harmony.Id);

        Check(Master.Log.Count == 5000 && Master.Problem == "", $"measured with {DefDatabase<ThingDef>.DefCount} things, {Catalog.Events.Count} events, {Map.mapPawns.FreeColonistsCount} colonists. Calls, average ms, worst ms, KB for each call:");
        foreach (var (name, (calls, total, worst, bytes)) in Timed.OrderBy(pair => pair.Key))
            Results.Add($"     {name,-60} {calls,7} {total / calls,10:0.0000} {worst,10:0.00} {bytes / 1024.0 / calls,10:0.0}");
    }
}
#endif
