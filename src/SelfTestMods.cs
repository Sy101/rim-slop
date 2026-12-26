#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

public partial class SelfTest
{
    private static readonly bool Mods = Environment.GetCommandLineArgs().Contains("-unwrittenmods");
    private static readonly StringBuilder Found = new();
    private static readonly List<string> Errors = [];

    private static void NoteError(string text) => Errors.Add(Text.Clean(text.Split('\n')[0], 260));
    private static void NoteWarning(string text) { if (text.Contains("Unwritten")) Errors.Add("(warning) " + Text.Clean(text.Split('\n')[0], 260)); }

    private static string NewErrors()
    {
        string text = string.Join(" | ", Errors.Distinct());
        Errors.Clear();
        return text;
    }

    private static void Say(string line) => Found.AppendLine(line);
    private static bool OfMod(Def def) => !Catalog.FromTheGame(def) && def.modContentPack != UnwrittenMod.Instance.Content;
    private static List<T> OfMods<T>() where T : Def => DefDatabase<T>.AllDefs.Where(OfMod).ToList();
    private static string From(Def def) => Text.Clean(def.modContentPack.Name, 30);
    private static string Short(Exception e) => $"{e.GetBaseException().GetType().Name}: {Text.Clean(e.GetBaseException().Message, 120)}";

    private static Scan FullScan()
    {
        var scan = new Scan();
        // The game remembers an event's last answer for the rest of the tick.
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 1);
        while (!scan.Tick()) { }
        return scan;
    }

    private static string Play(Scan scan, JsonObject step)
    {
        var check = new Check(scan, Map);
        JsonArray steps = [step];
        Steps.CheckList(steps, check);
        if (check.Errors.Count > 0) return "refused: " + string.Join("; ", check.Errors);
        int told = Master.Decisions.Count;
        var item = new Planned { title = "Mod test", promised = true, tick = Find.TickManager.TicksGame, giveUpTick = Find.TickManager.TicksGame, mapId = Map.uniqueID };
        Rolls.Releasing = true;
        try { Steps.RunList(steps, new Scene(Master, Map, item)); }
        finally { Rolls.Releasing = false; }
        return Master.Decisions.Count > told ? "failed: " + string.Join("; ", Master.Decisions.Skip(told).Select(line => line.text)) : null;
    }

    private static IEnumerable<int> ModScript()
    {
        var harmony = new Harmony("Sy101.Unwritten.ModTest");
        harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Error), [typeof(string)]), prefix: new HarmonyMethod(typeof(SelfTest), nameof(NoteError)));
        harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Warning), [typeof(string)]), prefix: new HarmonyMethod(typeof(SelfTest), nameof(NoteWarning)));
        Set.program = Environment.GetEnvironmentVariable("UNWRITTEN_PROGRAM");
        Set.callLimit = 1000;
        Set.aiOn = false;
        Say("LOADED: " + string.Join(", ", LoadedModManager.RunningMods.Select(mod => mod.Name)));
        Say("ERRORS WHILE STARTING: " + string.Join(" | ", Log.Messages.Where(message => message.type == LogMessageType.Error).Select(message => Text.Clean(message.text.Split('\n')[0], 260)).Distinct()));
        IncidentWorker_Broken.CheckBreaks = false;
        BuildColony(Map);
        AddFactions();
        foreach (int _ in Ticks(300)) yield return 0;
        Say($"COLONY: {Map.Biome.defName}, {Map.mapTemperature.OutdoorTemp:0} C, {string.Join(", ", Map.TileInfo.Mutators.Select(each => each.defName))}, {StorytellerUtility.DefaultThreatPointsNow(Map):0} points, wealth {Map.wealthWatcher.WealthTotal:0}. {NewErrors()}");

        foreach (var part in (IEnumerable<int>[])[ModReport(), ModEvents(), ModQuests(), ModItems(), ModFactions(), ModOthers(), ModStorytellers(), ModKidnapped()])
        {
            using var steps = part.GetEnumerator();
            while (true)
            {
                bool more;
                try { more = steps.MoveNext(); }
                catch (Exception e) { Check(false, "a part of the mod test broke: " + e); break; }
                if (!more) break;
                yield return 0;
            }
            File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "mods.txt"), Found.ToString());
        }
        harmony.UnpatchAll(harmony.Id);
    }

    private static void AddFactions()
    {
        foreach (var def in OfMods<FactionDef>().Where(def => !def.isPlayer && !def.hidden && def.humanlikeFaction && Find.FactionManager.FirstFactionOfDef(def) == null))
        {
            try
            {
                FactionGenerator.CreateFactionAndAddToManager(def);
                var faction = Find.FactionManager.FirstFactionOfDef(def);
                if (faction != null && !Find.WorldObjects.Settlements.Any(home => home.Faction == faction)) SettleUtility.AddNewHome(TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, faction), faction);
            }
            catch (Exception e) { Say($"Could not add {def.defName}: {Short(e)}"); }
        }
    }

    private static IEnumerable<int> OddEvents()
    {
        var odd = DefDatabase<IncidentDef>.GetNamed("UnwrittenTest_Odd");
        int tick = Find.TickManager.TicksGame;
        bool Known(float chance)
        {
            IncidentWorker_Odd.Chance = chance;
            Find.TickManager.DebugSetTicksGame(++tick);
            return Catalog.Events.Contains(odd);
        }
        bool[] known = [Known(0), Known(1), Known(0), Known(1)];
        Check(known is [false, true, false, true], "an event is there for the AI as long as its mod gives it a chance: " + string.Join(", ", known));
        Check(!Catalog.Events.Any(def => def.defName == "UnwrittenTest_AnyQuest"), "an event that brings just any quest is not for the AI, which picks quests by name");

        void Run(string name, float strength = 1) => Steps.RunList([new JsonObject { ["do"] = "event", ["name"] = name, ["target"] = "home", ["strength"] = strength, ["title"] = "Odd title", ["text"] = "Odd text." }],
            new Scene(Master, Map, new Planned { title = "Odd", promised = true, giveUpTick = Find.TickManager.TicksGame }));
        int Told() => Find.LetterStack.LettersListForReading.Count(letter => letter.Label.Resolve() == "Odd title");
        void Forget() { foreach (var letter in Find.LetterStack.LettersListForReading.Where(letter => letter.Label.Resolve() == "Odd title").ToList()) Find.LetterStack.RemoveLetter(letter); }

        IncidentWorker_Odd.Does = null;
        Run(odd.defName);
        Check(Told() == 0 && Master.Decisions[^1].text.Contains("nothing came of it") && !Master.Log.TakeLast(3).Any(line => line.text.Contains("[UnwrittenTest_Odd")), "an event that did nothing is not told as if it had happened: " + Master.Decisions[^1].text);
        IncidentWorker_Odd.Does = _ => GenSpawn.Spawn(ThingDefOf.Steel, Map.Center, Map);
        Run(odd.defName);
        Check(Told() == 1, "one that does something without a letter still is");
        Forget();

        int Written() => Master.Log.Count(line => line.text.StartsWith("[UnwrittenTest_Odd, "));
        void Break(Action<IncidentParms> does)
        {
            IncidentWorker_Odd.Does = does;
            using (Log.LockMessages()) Run(odd.defName);
        }
        var script = new QuestScriptDef { defName = "UnwrittenTest_Quest", root = new QuestNode_Broken(), autoAccept = true };
        odd.modContentPack = UnwrittenMod.Instance.Content;
        foreach (bool throws in (bool[])[true, false])
        {
            QuestNode_Broken.Throws = throws;
            Quest quest = null;
            int written = Written(), letters = Find.LetterStack.LettersListForReading.Count;
            Break(_ => QuestUtility.SendLetterQuestAvailable(quest = QuestUtility.GenerateQuestAndMakeAvailable(script, 100)));
            Check(quest != null && !Find.QuestManager.Contains(quest) && Find.LetterStack.LettersListForReading.Count == letters && Written() == written && Master.Decisions[^1].text.Contains("because of an error in it") && StorytellerUtilityPopulation.AdjustedPopulationIncludingQuests >= 0,
                $"a quest that breaks while it is made{(throws ? "" : ", without a word,")} is neither told nor left behind: {Master.Decisions[^1].text}");
            Check(!Known(1), "and its event is not offered again");
            Catalog.Broken.Clear();
        }
        Break(_ => Log.Error("nobody can get in"));
        Check(Told() == 0 && Master.Decisions[^1].text.Contains("because of an error in it") && Known(1), "one that did nothing but write an error down can be tried again: " + Master.Decisions[^1].text);
        odd.modContentPack = null;
        var foreign = Quest.MakeRaw();
        foreign.AddPart(new QuestPart_PawnsArrive { pawns = [null] });
        Find.QuestManager.Add(foreign);
        Check(StorytellerUtilityPopulation.AdjustedPopulationIncludingQuests >= 0, "a broken quest that a mod started by itself doesn't stop the others");
        Find.QuestManager.Remove(foreign);
        foreach (string how in (string[])["throws after it brought something", "logs an error but works"])
        {
            Thing guest = null;
            int written = Written();
            Break(_ =>
            {
                guest = GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDef.Named("Hare")), Map.Center, Map);
                if (how.StartsWith("throws")) throw new InvalidOperationException("broken late");
                Log.Error("harmless");
            });
            Check(Told() == 1 && Written() == written + 1, $"an event that {how} did happen, once: told {Told()}, written down {Written() - written}");
            guest?.Destroy();
            Forget();
        }

        foreach (string answer in (string[])["letter", "silent", "no"])
        {
            Action yes = answer switch
            {
                "letter" => () => Find.LetterStack.ReceiveLetter("Mod letter", "Mod facts.", LetterDefOf.NeutralEvent),
                "silent" => () => GenSpawn.Spawn(ThingDefOf.Steel, Map.Center, Map),
                _ => () => { },
            };
            IncidentWorker_Odd.Does = _ => Find.WindowStack.Add(new Dialog_NodeTree(new DiaNode("May they come?") { options = { new DiaOption("Answer") { action = yes, resolveTree = true } } }));
            Run(odd.defName);
            foreach (int _ in Frames(5)) yield return 0;
            var window = Find.WindowStack.Windows.OfType<Dialog_NodeTree>().FirstOrDefault();
            int early = Told();
            if (window != null) AccessTools.Method(typeof(DiaOption), "Activate").Invoke(((DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(window)).options[0], null);
            Find.TickManager.TickManagerUpdate(); // Time goes on and somebody starts a job, which must not count as something the event did.
            Find.UniqueIDsManager.GetNextJobID();
            foreach (int _ in Frames(5)) yield return 0;
            string text = (Letter("Odd title") as ChoiceLetter)?.Text.Resolve() ?? "";
            Check(window != null && early == 0 && Told() == (answer == "no" ? 0 : 1) && text.Contains("Mod facts") == (answer == "letter"), $"when a mod asks the player first, the AI's words wait for the answer ({answer}): {early} before, {Told()} after. {text.Replace('\n', ' ')}");
            Forget();
        }

        IncidentWorker_Odd.Does = _ => Find.WindowStack.Add(new Dialog_NodeTree(new DiaNode("May they come?") { options = { new DiaOption("No") { resolveTree = true } } }));
        Steps.RunList([JsonNode.Parse("{\"do\":\"event\",\"name\":\"UnwrittenTest_Odd\",\"target\":\"home\",\"title\":\"Odd title\",\"text\":\"Odd text.\"}"), JsonNode.Parse("{\"do\":\"letter\",\"title\":\"Odd rest\",\"text\":\"The rest.\"}")],
            new Scene(Master, Map, new Planned { title = "Odd", promised = true, giveUpTick = Find.TickManager.TicksGame }));
        Find.LetterStack.ReceiveLetter("Other letter", "Other facts.", LetterDefOf.NeutralEvent);
        foreach (int _ in Frames(2)) yield return 0;
        bool waits = Letter("Odd rest") == null && Letter("Other letter") != null && Told() == 0;
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), false);
        foreach (int _ in Frames(5)) yield return 0;
        foreach (int _ in Ticks(70)) yield return 0;
        Check(waits && Letter("Odd rest") != null && Told() == 0, $"the rest of the plan waits for the answer, and no other letter takes the words: {waits}");
        IncidentWorker_Odd.Does = _ => { GenSpawn.Spawn(ThingDefOf.Steel, Map.Center, Map); Find.WindowStack.Add(new Dialog_NodeTree(new DiaNode("They are here.") { options = { new DiaOption("Move on") { resolveTree = true } } })); };
        Run(odd.defName);
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), false);
        Check(Told() == 1, "a window about something that is already there does not hold the words back");
        foreach (string later in (string[])["letter", "silent", "broken"])
        {
            Forget();
            IncidentWorker_Odd.Does = _ =>
            {
                Find.UniqueIDsManager.GetNextSignalTagID();
                LongEventHandler.QueueLongEvent(() =>
                {
                    if (later == "letter") Find.LetterStack.ReceiveLetter("Mod letter", "Mod facts.", LetterDefOf.NeutralEvent);
                    if (later == "broken") throw new InvalidOperationException("broken later");
                }, "GeneratingMapForNewEncounter", false, null);
            };
            using (Log.LockMessages())
            {
                Run(odd.defName);
                Find.LetterStack.ReceiveLetter("Between", "Other facts.", LetterDefOf.NeutralEvent);
                bool early = Told() > 0;
                while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
                Find.LetterStack.ReceiveLetter("Afterwards", "Other facts.", LetterDefOf.NeutralEvent);
                string text = (Letter("Odd title") as ChoiceLetter)?.Text.Resolve() ?? "";
                Check(!early && Told() == (later == "broken" ? 0 : 1) && text.Contains("Mod facts") == (later == "letter") && !text.Contains("Other"), $"when an event goes on after loading ({later}), the AI's words come then, once: {early}, {Told()}. {text.Replace('\n', ' ')}");
            }
            foreach (string label in (string[])["Between", "Afterwards", "Mod letter"]) if (Letter(label) is { } extra) Find.LetterStack.RemoveLetter(extra);
        }
        foreach (string label in (string[])["Odd rest", "Other letter"]) if (Letter(label) is { } extra) Find.LetterStack.RemoveLetter(extra);
        Forget();

        float scale = Find.Storyteller.difficulty.threatScale, came = 0;
        Find.Storyteller.difficulty.threatScale = 5;
        float usual = StorytellerUtility.DefaultThreatPointsNow(Map);
        IncidentWorker_Odd.Does = _ => { came = StorytellerUtility.DefaultThreatPointsNow(Map); Find.UniqueIDsManager.GetNextSignalTagID(); };
        Run(odd.defName, 0.5f);
        Check(Math.Abs(came / usual - 0.5f) < 0.05f && StorytellerUtility.DefaultThreatPointsNow(Map) > usual * 0.9f, $"an event that measures the colony itself still comes at the AI's strength: {came:0} of {usual:0}");
        Run("UnwrittenTest_OddRaid", 0.5f);
        Check(Math.Abs(IncidentWorker_OddRaid.Came / usual - 0.5f) < 0.05f, $"so does a raid that sets its own points: {IncidentWorker_OddRaid.Came:0} of {usual:0}");
        DefDatabase<IncidentDef>.GetNamed("UnwrittenTest_OddRaid").Worker.TryExecute(new IncidentParms { target = Map, points = 100 });
        Check(IncidentWorker_OddRaid.Came > usual * 2.7f, $"but not when the AI didn't send it: {IncidentWorker_OddRaid.Came:0}");
        Find.Storyteller.difficulty.threatScale = scale;
        Forget();

        var home = Map;
        var travellers = Enumerable.Range(0, 2).Select(_ => PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer)).ToList();
        TileFinder.TryFindNewSiteTile(out var tile, home.Tile, 3, 12);
        var caravan = CaravanMaker.MakeCaravan(travellers, Faction.OfPlayer, tile, true);
        Find.Storyteller.difficulty.threatScale = 5;
        Steps.RunList(Json.Array($$"""[{"do":"event","name":"ManhunterAmbush","target":"caravan{{caravan.ID}}","title":"Odd title","text":"Odd text."},{"do":"letter","title":"Odd rest","text":"The rest."}]"""),
            new Scene(Master, home, new Planned { title = "Odd", promised = true, giveUpTick = Find.TickManager.TicksGame + 60_000 }));
        bool first = Told() == 0 && Letter("Odd rest") == null;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        var ambush = Letter("Odd title") as ChoiceLetter;
        Check(first && Told() == 1 && ambush.def != LetterDefOf.NeutralEvent && Letter("Odd rest") == null && Master.Plans.Any(item => item.steps.Contains("Odd rest")), $"an ambush on a caravan is one letter, and what follows it waits: {first}, {Told()}, {ambush?.def}, {Master.Decisions[^1].text}");
        ((List<Planned>)Master.Plans).RemoveAll(item => item.steps.Contains("Odd rest"));
        Find.Storyteller.difficulty.threatScale = scale;
        if (travellers[0].Map is { } field)
        {
            Current.Game.CurrentMap = home;
            var place = field.Parent;
            foreach (var pawn in field.mapPawns.AllPawnsSpawned.ToList()) pawn.Destroy();
            Current.Game.DeinitAndRemoveMap(field, false);
            if (!place.Destroyed) place.Destroy();
        }
        Forget();

        var one = Map.mapPawns.FreeColonistsSpawned.First();
        var skill = one.skills.skills.First(skill => !skill.TotallyDisabled);
        var before = skill.passion;
        var harmony = new Harmony("Sy101.Unwritten.OddTest");
        harmony.Patch(AccessTools.Method(typeof(SkillUI), nameof(SkillUI.GetLabel)), prefix: new HarmonyMethod(typeof(SelfTest), nameof(OddLabel)));
        harmony.Patch(AccessTools.Method(typeof(SkillUI), nameof(SkillUI.GetLearningFactor)), prefix: new HarmonyMethod(typeof(SelfTest), nameof(OddFactor)));
        skill.passion = (Passion)7;
        string skills = Character.File("#" + one.thingIDNumber).Split('\n').First(line => line.StartsWith("Skills"));
        (skill.passion, IncidentWorker_Odd.Does) = (before, null);
        harmony.UnpatchAll(harmony.Id);
        Check(skills.Contains("(dread, learns at 20% speed)"), "a passion of a mod is described as the mod does: " + skills);

        var (backup, own) = (Master.Backup, new StorytellerDef { defName = "UnwrittenTest_Teller", label = "test", listVisible = false, comps = [], modContentPack = UnwrittenMod.Instance.Content });
        DefDatabase<StorytellerDef>.Add(own);
        Check(OtherMods.DefOf(Find.Storyteller) == Find.Storyteller.def, "with a backup of the game, mods see our storyteller");
        Master.Backup = own;
        Check(OtherMods.DefOf(Find.Storyteller) == own && OtherMods.CompsOf(Find.Storyteller).Count == 0 && Catalog.IsOurs(Find.Storyteller.def), "with one of a mod, the code of that mod sees it");
        Master.Backup = backup;
        AccessTools.Method(typeof(DefDatabase<StorytellerDef>), "Remove").Invoke(null, [own]);

        var timer = Find.Storyteller.storytellerComps.FirstOrDefault(comp => comp is StorytellerComp_OnOffCycle or StorytellerComp_RandomMain);
        float asked = timer?.GenerateParms(IncidentCategoryDefOf.ThreatBig, Map).points ?? 0, normal = StorytellerUtility.DefaultThreatPointsNow(Map);
        int now = Find.TickManager.TicksGame, sent = 0;
        for (int i = 0; i < 300; i++)
        {
            Find.TickManager.DebugSetTicksGame(now + i * Storyteller.CheckInterval);
            sent += timer?.MakeIntervalIncidents(Map).Count() ?? 0;
        }
        Find.TickManager.DebugSetTicksGame(now);
        Check(Math.Abs(asked / normal - 1) < 0.05f && sent == 0, $"mods that ask our storyteller's threat timer get normal points, and it sends nothing: {asked:0} of {normal:0}, {sent} sent");
    }

    private static bool OddLabel(Passion passion, ref string __result) { if (passion <= Passion.Major) return true; __result = "dread"; return false; }
    private static bool OddFactor(Passion passion, ref float __result) { if (passion <= Passion.Major) return true; __result = 0.2f; return false; }

    private static IEnumerable<int> ModReport()
    {
        var clock = Stopwatch.StartNew();
        var scan = FullScan();
        double scanned = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        string report = Briefing.Write(Master, scan, Map, out _);
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "report.txt"), report);
        var events = scan.Events.Select(option => option.def).Distinct().Where(OfMod).ToList();
        var missing = events.Where(def => !report.Contains("\n" + def.defName)).ToList();
        Say($"\n=== REPORT ===\n{report.Length} characters, scan {scanned:0} ms, report {clock.Elapsed.TotalMilliseconds:0} ms. Mod events possible now: {events.Count}, not in the list for lack of room: {string.Join(", ", missing.Select(def => def.defName))}. {NewErrors()}");
        var lost = OfMods<IncidentDef>().Where(Catalog.Events.Contains).Where(def => !Search("events", def, scan)).Select(def => def.defName).ToList();
        Check(lost.Count == 0, "the AI finds every usable mod event by name: " + string.Join(", ", lost));
        var things = OfMods<ThingDef>().Where(Steps.IsItem).ToList();
        lost = things.Where(def => !Search("items", def, scan)).Select(def => $"{def.defName} ({def.label})").ToList();
        Check(lost.Count == 0, $"the AI finds all {things.Count} mod items by name, except {lost.Count}: {string.Join(", ", lost.Take(30))}");
        yield return 0;
    }

    private static bool Search(string kind, Def def, Scan scan) =>
        Briefing.Lookup(new JsonObject { ["kind"] = kind, ["query"] = def.label ?? def.defName }, Master, scan).Contains(def.defName);

    private static string WhyLeftOut(IncidentDef def)
    {
        if (def.category == null) return "no category";
        try { return $"chance {def.Worker.BaseChanceThisGame:0.##}, no storyteller lists it"; }
        catch (Exception e) { return "breaks: " + Short(e); }
    }

    private static IEnumerable<int> ModEvents()
    {
        Say("\n=== EVENTS ===");
        int good = 0, all = 0;
        var settled = AccessTools.Field(typeof(TickManager), "lastSettleTicksInt");
        var first = FullScan(); // The others are often big attacks, so they come last.
        foreach (var def in OfMods<IncidentDef>().OrderByDescending(first.Has).ThenBy(def => def.modContentPack.Name).ThenBy(def => def.defName))
        {
            string about = $"{From(def)} / {def.defName} ({def.label}) [{def.category?.defName}]{(Catalog.Events.Contains(def) && Catalog.TakesFaction(def) ? " [faction]" : "")}";
            if (!Catalog.Events.Contains(def)) { Say($"LEFT OUT  {about}: {WhyLeftOut(def)}"); continue; }
            all++;
            foreach (int _ in Quiet()) yield return 0;
            var tile = Map.TileInfo;
            var (biome, temperature) = (tile.PrimaryBiome, tile.temperature);
            var needs = Mutators(def).Where(each => !tile.Mutators.Contains(each)).Take(1).ToList();
            var mutators = tile.mutatorsNullable?.ToList();
            string changed = "";
            Map.StoryState.lastFireTicks.Clear();
            var scan = FullScan();
            if (!scan.Has(def))
            {
                if (!def.allowedBiomes.NullOrEmpty() && !def.allowedBiomes.Contains(biome)) (tile.PrimaryBiome, changed) = (def.allowedBiomes[0], $" [as if in {def.allowedBiomes[0].defName}]");
                foreach (var each in needs) { tile.AddMutator(each); changed += $" [as if with {each.defName}]"; }
                foreach (float degrees in (float[])[temperature, 5, 20, -10, 35, 60])
                {
                    tile.temperature = degrees;
                    Find.World.tileTemperatures.ClearCaches();
                    scan = FullScan();
                    if (!scan.Has(def)) continue;
                    if (degrees != temperature) changed += $" [as if {degrees} C on average]";
                    break;
                }
            }
            var (day, scale) = (Find.TickManager.SettleTick, Find.Storyteller.difficulty.threatScale);
            var peaceful = new List<(Faction faction, int goodwill)>();
            if (!scan.Has(def))
            {
                settled.SetValue(Find.TickManager, day - 200 * GenDate.TicksPerDay);
                Find.Storyteller.difficulty.threatScale = 25;
                peaceful = Find.FactionManager.AllFactions.Where(faction => faction.def.modContentPack == def.modContentPack && !faction.IsPlayer && !faction.HostileTo(Faction.OfPlayer)).Select(faction => (faction, faction.PlayerGoodwill)).ToList();
                foreach (var (faction, _) in peaceful) Goodwill(faction, -100);
                scan = FullScan();
                if (scan.Has(def)) changed += " [as if in an old, rich colony at war with this mod's factions]";
            }
            var pawns = Map.mapPawns.AllPawnsSpawned.ToHashSet();
            var letters = Find.LetterStack.LettersListForReading.ToHashSet();
            NewErrors();
            float points = StorytellerUtility.DefaultThreatPointsNow(Map);
            string problem = !scan.Has(def) ? "not possible now" : Play(scan, new JsonObject { ["do"] = "event", ["name"] = def.defName, ["strength"] = 0.5, ["title"] = "AI title", ["text"] = "AI text." });
            string windows = string.Join(", ", Find.WindowStack.Windows.Where(window => window is Dialog_NodeTree or FloatMenu).Select(window => window.GetType().Name));
            foreach (int _ in Ticks(300)) yield return 0;
            var came = Map.mapPawns.AllPawnsSpawned.Where(pawn => !pawns.Contains(pawn)).ToList();
            string who = string.Join(", ", came.GroupBy(pawn => pawn.kindDef.defName + (pawn.Faction == null ? "" : " of " + pawn.Faction.def.defName)).Select(group => $"{group.Count()} {group.Key}"));
            string sent = string.Join(", ", Find.LetterStack.LettersListForReading.Where(letter => !letters.Contains(letter)).Select(letter => $"\"{Text.Clean(letter.Label.Resolve(), 50)}\""));
            string errors = NewErrors();
            if (problem == null && errors == "") good++;
            Say($"{(problem == null ? "HAPPENED " : "NO       ")} {about}{changed}: {problem} came: {who} (power {came.Where(pawn => pawn.HostileTo(Faction.OfPlayer)).Sum(pawn => pawn.kindDef.combatPower):0} of {points:0} points at half strength); letters: {sent}{(windows == "" ? "" : "; opened " + windows)}{(errors == "" ? "" : "; ERRORS: " + errors)}");
            settled.SetValue(Find.TickManager, day);
            Find.Storyteller.difficulty.threatScale = scale;
            foreach (var (faction, goodwill) in peaceful) Goodwill(faction, goodwill);
            (tile.PrimaryBiome, tile.temperature) = (biome, temperature);
            Find.World.tileTemperatures.ClearCaches();
            tile.mutatorsNullable = mutators;
        }
        foreach (int _ in Quiet()) yield return 0;
        Results.Add($"     {good} of {all} usable mod events happened without an error");
    }

    private static void Goodwill(Faction faction, int goodwill)
    {
        if (faction.HasGoodwill) faction.TryAffectGoodwillWith(Faction.OfPlayer, goodwill - faction.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
        else faction.SetRelationDirect(Faction.OfPlayer, goodwill <= -75 ? FactionRelationKind.Hostile : FactionRelationKind.Neutral, canSendHostilityLetter: false);
    }

    // Some mods keep the kind of land an event needs in an extension of their own.
    private static IEnumerable<TileMutatorDef> Mutators(IncidentDef def) => (def.modExtensions ?? []).SelectMany(extension =>
        AccessTools.Field(extension.GetType(), "requiredTileMutations")?.GetValue(extension) as List<TileMutatorDef> ?? []);

    private static IEnumerable<int> Quiet()
    {
        foreach (var window in Find.WindowStack.Windows.Where(window => window is Dialog_NodeTree or FloatMenu).ToList()) Find.WindowStack.TryRemove(window, false);
        foreach (var pawn in Map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.Faction != Faction.OfPlayer && !pawn.IsPrisonerOfColony).ToList()) pawn.Destroy();
        foreach (var condition in Map.gameConditionManager.ActiveConditions.ToList()) condition.End();
        foreach (var fire in Map.listerThings.ThingsOfDef(ThingDefOf.Fire).ToList()) fire.Destroy();
        foreach (var pawn in Map.mapPawns.FreeColonistsSpawned) HealthUtility.FixWorstHealthCondition(pawn);
        NoThreats();
        foreach (int _ in Ticks(60)) yield return 0;
    }

    private static IEnumerable<int> ModQuests()
    {
        Say("\n=== QUESTS ===");
        foreach (var def in OfMods<QuestScriptDef>())
        {
            if (!Catalog.Quests.Contains(def)) { Say($"LEFT OUT  {From(def)} / {def.defName}: the game never offers it at random"); continue; }
            var scan = FullScan();
            NewErrors();
            int quests = Find.QuestManager.QuestsListForReading.Count;
            string problem = !scan.Has(def) ? "not possible now" : Play(scan, new JsonObject { ["do"] = "quest", ["name"] = def.defName });
            foreach (int _ in Ticks(10)) yield return 0;
            var offered = Find.QuestManager.QuestsListForReading.Skip(quests).ToList();
            Say($"{(problem == null && offered.Any(quest => quest.root == def) ? "OFFERED  " : "NO       ")} {From(def)} / {def.defName}: {problem} {string.Join(", ", offered.Select(quest => $"\"{Text.Clean(quest.name, 60)}\""))} {NewErrors()}");
        }
    }

    private static string WhyNoItem(ThingDef def) => !def.EverHaulable ? "can't be carried" : def.IsCorpse ? "corpse" : def.destroyOnDrop ? "vanishes when dropped" : def.Minifiable ? "furniture"
        : def.tradeability == Tradeability.None ? "can't be traded" : def.BaseMarketValue <= 0 ? "worth nothing" : "other";

    private static IEnumerable<int> ModItems()
    {
        Say("\n=== ITEMS ===");
        foreach (int _ in Quiet()) yield return 0;
        var things = OfMods<ThingDef>();
        foreach (var group in things.Where(def => def.category == ThingCategory.Item && !Steps.IsItem(def)).GroupBy(WhyNoItem))
            Say($"NOT FOR THE AI, {group.Key}: {group.Count()}{(group.Key == "corpse" ? "" : ": " + string.Join(", ", group.Select(def => def.defName).Take(80)))}");
        Say($"BUILDINGS (the AI can't give any, also not the game's own): {things.Count(def => def.category == ThingCategory.Building)}, of which {things.Count(def => def.category == ThingCategory.Building && def.Minifiable)} could be carried");
        var items = things.Where(Steps.IsItem).ToList();
        float limit = Steps.GiftLimit(Map);
        Say($"FOR THE AI: {items.Count}. Too precious as a gift for this colony (limit {limit:0} silver): {string.Join(", ", items.Where(def => def.BaseMarketValue > limit).Select(def => $"{def.defName} {def.BaseMarketValue:0}"))}");
        var scan = FullScan();
        var (wrongName, notThere, notTaken, broken) = (new List<string>(), new List<string>(), new List<string>(), new List<string>());
        foreach (var batch in items.Chunk(30))
        {
            var again = new List<ThingDef>();
            var before = batch.ToDictionary(def => def, def => Colony.Stock(Map, def).Sum(thing => thing.stackCount));
            foreach (var def in batch)
            {
                NewErrors();
                if (Colony.Match(def.label, DefDatabase<ThingDef>.AllDefs.Where(Steps.IsItem), out _) is var named && named != def) wrongName.Add($"{def.label} ({def.defName}) gives {named?.defName ?? "nothing"} of {named?.modContentPack?.Name}");
                Steps.RunList([new JsonObject { ["do"] = "items", ["name"] = def.defName, ["amount"] = 2 }], new Scene(Master, Map, new Planned { title = "Gift" }));
                if (NewErrors() is { Length: > 0 } text) broken.Add($"{def.defName}: {text}");
            }
            foreach (int _ in Ticks(700)) yield return 0;
            if (NewErrors() is { Length: > 0 } later) broken.Add($"one of {batch[0].defName} to {batch[^1].defName}: {later}");
            foreach (var def in batch)
            {
                if (Map.listerThings.ThingsOfDef(def).Sum(thing => thing.stackCount) < before[def] + 2) again.Add(def);
                Steps.RunList([new JsonObject { ["do"] = "take_items", ["name"] = def.defName, ["amount"] = 5000 }], new Scene(Master, Map, new Planned { title = "Price" }));
                int left = Colony.Stock(Map, def).Sum(thing => thing.stackCount);
                if (left > 0) notTaken.Add($"{def.defName} {left}");
                foreach (var rest in Map.listerThings.ThingsOfDef(def).ToList()) if (!rest.Destroyed) rest.Destroy();
            }
            foreach (var def in again)
            {
                Steps.RunList([new JsonObject { ["do"] = "items", ["name"] = def.defName, ["amount"] = 2 }], new Scene(Master, Map, new Planned { title = "Gift" }));
                int most = 0;
                for (int i = 0; i < 70; i++)
                {
                    foreach (int _ in Ticks(10)) yield return 0;
                    most = Math.Max(most, Map.listerThings.ThingsOfDef(def).Sum(thing => thing.stackCount));
                }
                if (most < 2) notThere.Add($"{def.defName} {most}");
                foreach (var rest in Map.listerThings.ThingsOfDef(def).ToList()) if (!rest.Destroyed) rest.Destroy();
            }
            if (NewErrors() is { Length: > 0 } taking) broken.Add($"taking one of {batch[0].defName} to {batch[^1].defName}: {taking}");
        }
        Check(notThere.Count == 0, $"every mod item arrives: {items.Count - notThere.Count} of {items.Count}. Not all there: {string.Join(", ", notThere)}");
        Check(notTaken.Count == 0, "and can be taken as a price, except: " + string.Join(", ", notTaken));
        Check(broken.Count == 0, "without errors: " + string.Join(" | ", broken.Take(20)));
        Say($"SAME NAME AS ANOTHER ITEM ({wrongName.Count}): {string.Join("; ", wrongName)}");
    }

    private static IEnumerable<int> ModFactions()
    {
        Say("\n=== FACTIONS ===");
        foreach (int _ in Quiet()) yield return 0;
        var scan = FullScan();
        foreach (var def in OfMods<FactionDef>().Where(def => !def.isPlayer))
        {
            var faction = Find.FactionManager.FirstFactionOfDef(def);
            if (faction == null) { Say($"{From(def)} / {def.defName}: not in this world"); continue; }
            var can = new List<string>();
            bool Fits(JsonObject step, string what)
            {
                var check = new Check(scan, Map);
                Steps.CheckList([step], check);
                can.Add(check.Errors.Count == 0 ? what : $"NOT {what} ({string.Join("; ", check.Errors.Select(error => error.Split("): ")[^1]))})");
                return check.Errors.Count == 0;
            }
            Fits(new JsonObject { ["do"] = "event", ["name"] = "RaidEnemy", ["faction"] = faction.Name }, "raid");
            Fits(new JsonObject { ["do"] = "event", ["name"] = "TraderCaravanArrival", ["faction"] = faction.Name }, "trade");
            Fits(new JsonObject { ["do"] = "event", ["name"] = "VisitorGroup", ["faction"] = faction.Name }, "visit");
            Fits(new JsonObject { ["do"] = "goodwill", ["name"] = faction.Name, ["amount"] = 5 }, "goodwill");
            Fits(new JsonObject { ["do"] = "camp", ["name"] = faction.Name, ["kind"] = "outpost", ["title"] = "t", ["text"] = "t" }, "outpost");
            Fits(new JsonObject { ["do"] = "settlement", ["action"] = "found", ["faction"] = faction.Name, ["title"] = "t", ["text"] = "t" }, "settlement");
            Say($"{From(def)} / {def.defName} \"{faction.Name}\"{(faction.Hidden ? " (hidden)" : "")}, {faction.PlayerRelationKind}: {string.Join(", ", can)}. {NewErrors()}");
        }
    }

    private static IEnumerable<int> ModOthers()
    {
        Say("\n=== OTHER CONTENT ===");
        void List<T>(string what, Func<T, bool> usable) where T : Def
        {
            var defs = OfMods<T>();
            if (defs.Count > 0) Say($"{what}: {string.Join(", ", defs.Select(def => def.defName + (usable(def) ? "" : " (NOT usable)")))}");
        }
        var illnesses = Catalog.Illnesses;
        List<WeatherDef>("Weather, only when it fits the place", def => Rolls.PossibleWeather(Map).Contains(def));
        Say("Illnesses of mods: " + string.Join(", ", illnesses.Keys.Where(OfMod).Select(def => def.defName)));
        List<MentalBreakDef>("Mental breaks", _ => true);
        List<InspirationDef>("Inspirations", _ => true);
        List<RaidStrategyDef>("Tactics", _ => true);
        List<PawnsArrivalModeDef>("Arrivals", _ => true);
        List<SitePartDef>("Places on the world map, as a camp", def => def.defName is "BanditCamp" or "Outpost" || typeof(SitePartWorker_WorkSite).IsAssignableFrom(def.workerClass));
        List<GameConditionDef>("Conditions, only through their event", def => Catalog.Events.Any(incident => incident.gameCondition == def));
        List<TraderKindDef>("Traders, only as the game picks them", _ => true);
        Say($"Creatures and people, only through events: {OfMods<PawnKindDef>().Count}");

        var one = Map.mapPawns.FreeColonistsSpawned.First();
        NewErrors();
        foreach (var weapon in OfMods<ThingDef>().Where(def => def.IsWeapon && def.equipmentType == EquipmentType.Primary).Take(200))
        {
            one.equipment.DestroyAllEquipment();
            one.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(weapon, weapon.MadeFromStuff ? GenStuff.DefaultStuffFor(weapon) : null));
            if (!Defences.Lookup("").Contains(Text.Clean(weapon.label, 20), StringComparison.OrdinalIgnoreCase)) Say($"A fighter's {weapon.defName} is not in the defences");
        }
        foreach (var trait in OfMods<TraitDef>().Take(60)) if (!one.story.traits.HasTrait(trait)) one.story.traits.GainTrait(new Trait(trait, trait.degreeDatas[0].degree));
        Say("A FILE:\n" + Character.File("#" + one.thingIDNumber) + "\n" + NewErrors());
        // Kinds of passion that a mod adds come after the game's own three.
        var kinds = GenDefDatabase.GetAllDefsInDatabaseForDef(typeof(Def).Assembly.GetType("RimWorld.PassionDef") ?? GenTypes.GetTypeInAnyAssembly("VSE.Passions.PassionDef") ?? typeof(TraitDef)).Where(def => def.GetType().Name == "PassionDef").ToList();
        foreach (var (kind, skill) in kinds.Zip(one.skills.skills.Where(skill => !skill.TotallyDisabled))) skill.passion = (Passion)kind.index;
        if (kinds.Count > 0) Say($"PASSIONS: {string.Join(", ", kinds.Zip(one.skills.skills.Where(skill => !skill.TotallyDisabled), (kind, skill) => $"{skill.def.label} = {kind.label}"))}\n{Character.File("#" + one.thingIDNumber).Split('\n').FirstOrDefault(line => line.StartsWith("Skills"))}");
        Map.StoryState.lastFireTicks.Clear();
        var visit = FullScan();
        Say("Visitors: " + Play(visit, new JsonObject { ["do"] = "event", ["name"] = "VisitorGroup" }));
        if (Find.WindowStack.Windows.OfType<Dialog_NodeTree>().FirstOrDefault() is { } asked)
        {
            var node = (DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(asked);
            Say("The mod asks the player first: " + string.Join(" / ", node.options.Select(option => (string)AccessTools.Field(typeof(DiaOption), "text").GetValue(option))) + ". Letters so far: " + string.Join(", ", Find.LetterStack.LettersListForReading.TakeLast(2).Select(letter => letter.Label.Resolve())));
            node.options[0].action?.Invoke();
            Find.WindowStack.TryRemove(asked, false);
        }
        foreach (int _ in Ticks(300)) yield return 0;
        var guest = Map.mapPawns.AllPawnsSpawned.FirstOrDefault(pawn => pawn.RaceProps.Humanlike && pawn.Faction is { IsPlayer: false } && !pawn.IsPrisoner && !pawn.HostileTo(Faction.OfPlayer));
        if (guest != null) Say($"A VISITOR, a guest in the report: {Colony.Guests().Contains(guest)}\n{Text.Clean(Character.File(guest.LabelShort), 700, lines: true)}");
        Say(NewErrors());
        foreach (int _ in Quiet()) yield return 0;
    }

    private static readonly Dictionary<string, int> Sent = [];

    private static bool OnlyCount(FiringIncident fi, ref bool __result)
    {
        string size = fi.def.category == IncidentCategoryDefOf.ThreatBig ? "big threats" : fi.def.category == IncidentCategoryDefOf.ThreatSmall ? "small threats" : OfMod(fi.def) ? "events of mods" : "other events";
        Sent[size] = Sent.GetValueOrDefault(size) + 1;
        return __result = false;
    }

    private static IEnumerable<int> ModStorytellers()
    {
        Say("\n=== STORYTELLERS AS BACKUP ===");
        var tellers = OfMods<StorytellerDef>();
        var options = StorytellerScreen.Options.ToList();
        Say("Offered: " + string.Join(", ", options.Select(def => $"{def.label} ({(OfMod(def) ? From(def) : "game")})")));
        Check(tellers.All(def => options.Contains(def) || !def.listVisible), $"every visible mod storyteller can be chosen as the backup: {tellers.Count(options.Contains)} of {tellers.Count}. Not: {string.Join(", ", tellers.Where(def => !options.Contains(def)).Select(def => $"{def.defName} (visible: {def.listVisible})"))}");
        foreach (int _ in Quiet()) yield return 0;
        var harmony = new Harmony("Sy101.Unwritten.ModTest.Count");
        harmony.Patch(AccessTools.Method(typeof(Storyteller), nameof(Storyteller.TryFire)), prefix: new HarmonyMethod(typeof(SelfTest), nameof(OnlyCount)) { priority = Priority.First });
        int now = Find.TickManager.TicksGame;
        foreach (var def in options)
        {
            NewErrors();
            Sent.Clear();
            Master.Backup = def;
            var rhythm = Master.Rhythm;
            var stand = new StandIn();
            for (int i = 1; i <= 60 * GenDate.TicksPerDay / Storyteller.CheckInterval; i++)
            {
                Find.TickManager.DebugSetTicksGame(now + i * Storyteller.CheckInterval);
                stand.Run(Master);
                if (i % 300 == 0) yield return 0;
            }
            Find.TickManager.DebugSetTicksGame(now);
            string own = string.Join(", ", def.comps.Select(comp => comp.GetType()).Where(type => type.Assembly != typeof(StorytellerDef).Assembly).Select(type => type.Name).Distinct().Concat((def.modExtensions ?? []).Select(extension => extension.GetType().Name)));
            string errors = NewErrors();
            bool ok = Master.Backup == def && Sent.Values.Sum() > 0 && errors == "";
            Results.Add($"{(ok ? "ok   " : "FAIL ")}{def.label} as the backup sends events: {Sent.Values.Sum()} in 60 days. {errors}");
            Say($"{def.label} ({(OfMod(def) ? From(def) : "game")}): in 60 days {string.Join(", ", Sent.Select(each => $"{each.Value} {each.Key}"))}. Rhythm{(rhythm.Borrowed ? " BORROWED FROM CASSANDRA" : "")}: from day {rhythm.FirstDay:0.#}, {rhythm.GapDays:0.#} days apart, strength up to {rhythm.MaxStrength:0.#}, big: {rhythm.Big(Map)}; small: {rhythm.Small(Map)}. Parts of its own: {(own == "" ? "none" : own)}. {errors}");
        }
        harmony.UnpatchAll(harmony.Id);

        var readers = Harmony.GetAllPatchedMethods().Where(method => Harmony.GetPatchInfo(method).Transpilers.Any(patch => patch.owner == "Sy101.Unwritten.OtherMods")).ToList();
        Say($"Code that sees the backup storyteller: {string.Join(", ", readers.Select(method => method.DeclaringType.Name + "." + method.Name))}");
        foreach (var method in readers.OfType<System.Reflection.MethodInfo>().Where(method => method.IsStatic && method.GetParameters().Length == 0 && method.ReturnType != typeof(void)))
            Say($"{method.DeclaringType.Name}.{method.Name}: {string.Join(", ", options.Select(def => { Master.Backup = def; return $"{def.label} = {method.Invoke(null, null) ?? "nothing"}"; }))}");
        foreach (var project in DefDatabase<ResearchProjectDef>.AllDefs.Where(project => !project.IsFinished).Take(1))
            Say($"Cost of {project.defName}: {string.Join(", ", options.Select(def => { Master.Backup = def; return $"{def.label} = {project.CostApparent:0}"; }))}");
        Check(tellers.Count(options.Contains) == 0 || readers.Count > 0, $"the code of mods sees the backup storyteller, in {readers.Count} places");

        if (tellers.FirstOrDefault(options.Contains) is { } chosen)
        {
            Master.Backup = chosen;
            Find.WindowStack.Add(new Page_SelectStorytellerInGame());
            foreach (int _ in Frames(90)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot("backup-chosen");
            foreach (int _ in Frames(20)) yield return 0;
            Find.WindowStack.Add(new FloatMenu(options.Select(def => new FloatMenuOption(def.LabelCap, () => Master.Backup = def)).ToList()) { vanishIfMouseDistant = false });
            foreach (int _ in Frames(30)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot("backup-menu");
            foreach (int _ in Frames(20)) yield return 0;
            Find.WindowStack.TryRemove(typeof(FloatMenu), false);
            Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
            GameDataSaveLoader.SaveGame("unwritten-mods");
            Master.Backup = StorytellerDefOf.Cassandra;
            foreach (int _ in Load("unwritten-mods")) yield return 0;
            Check(Master.Backup == chosen, $"after loading the backup is still {Master.Backup.label}");
            Say("After saving and loading: " + NewErrors());
        }
    }

    private static IEnumerable<int> ModKidnapped()
    {
        Say("\n=== AFTER A KIDNAPPING ===");
        List<IncidentDef> Sleeping() => OfMods<IncidentDef>().Where(def => !Catalog.Events.Contains(def) && !Catalog.Broken.Contains(def) && Briefing.Safely(def.defName, () => def.Worker.BaseChanceThisGame) > 0).ToList();
        var before = Sleeping();
        var enemy = Find.FactionManager.AllFactionsVisible.First(faction => faction.HostileTo(Faction.OfPlayer) && faction.def.humanlikeFaction);
        var victim = Map.mapPawns.FreeColonistsSpawned.Last();
        victim.DeSpawn();
        enemy.kidnapped.Kidnap(victim, null);
        foreach (int _ in Ticks(60)) yield return 0;
        var after = Sleeping();
        Say($"Left out although they now have a chance: before {string.Join(", ", before.Select(def => def.defName))}; after {string.Join(", ", after.Select(def => def.defName))}. {NewErrors()}");
        Check(after.Count == 0, "events that become possible during the game are noticed. Missed: " + string.Join(", ", after.Select(def => def.defName)));
    }
}
#endif
