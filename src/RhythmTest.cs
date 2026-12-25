#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Unwritten;

// The backup storyteller, its rhythm as the reference, and how big threats keep their distance from each other.
public partial class SelfTest
{
    private static string ThreatsPart(Map map)
    {
        var scan = new Scan();
        return Briefing.Write(Master, scan, map, out _).Split("\n--- THREATS ---\n")[1].Split("\n--- ")[0].Trim();
    }

    private static readonly System.Reflection.FieldInfo LastBig = AccessTools.Field(typeof(StoryState), "lastThreatBigTick");

    // As if nothing bad had happened to the colony yet.
    private static void NoThreats()
    {
        ((List<PastThreat>)Master.Threats).Clear();
        LastBig.SetValue(Map.StoryState, -1);
    }

    // Built like the game's OnOffCycle and RandomMain, but not on them, as mods do it.
    private sealed class CopiedCycle(IncidentCategoryDef size) : StorytellerCompProperties
    {
        public float onDays = 3.1f, offDays = 4.9f, minSpacingDays = 1.3f;
        public FloatRange numIncidentsRange = new(1, 2);
        private readonly IncidentCategoryDef category = size;
    }

    private sealed class CopiedDice : StorytellerCompProperties
    {
        public float mtbDays = 2;
        public List<IncidentCategoryEntry> categoryWeights = null;
        public FloatRange randomPointsFactorRange = new(0.5f, 1.5f);
    }

    private static IEnumerable<int> RhythmAndBackup()
    {
        Set.aiOn = false; // Nothing is planned meanwhile.
        foreach (var pawn in Map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.HostileTo(Faction.OfPlayer)).ToList()) pawn.Destroy();
        var plans = (List<Planned>)Master.Plans;
        plans.Clear();
        var past = (List<PastThreat>)Master.Threats;
        NoThreats();

        // What the storytellers' defs say, and how the difficulty keeps their threats further apart.
        float scale = Find.Storyteller.difficulty.threatScale;
        Find.Storyteller.difficulty.threatScale = 1;
        StorytellerDef Named(string name) => DefDatabase<StorytellerDef>.GetNamed(name);
        var texts = new List<string>();
        foreach (var (name, first, gap, cycle, top, words) in ((string, float, float, float, float, string)[])[
            ("Cassandra", 11, 1.9f, 10.6f, 1.3f, "1 to 2 per 10.6 days (within 4.6 days, then 6 quiet ones)"),
            ("Phoebe", 13, 8, 16, 1.3f, "1 per 16 days (within 8 days, then 8 quiet ones)"),
            ("Randy", 1, 1, 7.1f, 1.5f, "one about every 7.1 days, at random, and after 13 quiet days the next one is due")])
        {
            Master.Backup = Named(name);
            var rhythm = Master.Rhythm;
            string part = ThreatsPart(Map);
            texts.Add($"===== {name} =====\n{part}");
            Check(!rhythm.Borrowed && (rhythm.FirstDay, rhythm.GapDays, rhythm.MaxStrength) == (first, gap, top) && System.Math.Abs(rhythm.CycleDays - cycle) < 0.05f && part.Contains(words) && GameMaster.Gap(Rare.BigThreat) == (int)(System.Math.Max(gap, 3) * GenDate.TicksPerDay),
                $"{name}'s rhythm is read from the game: day {rhythm.FirstDay}, {rhythm.GapDays} days apart, {rhythm.CycleDays:0.0} days, up to {rhythm.MaxStrength}, {rhythm.Big(Map)}. Small ones: {rhythm.Small(Map)}");
        }
        string Gaps(string backup)
        {
            Master.Backup = Named(backup);
            return string.Join(" ", ((float[])[0, 0.3f, 0.6f, 1, 1.55f, 2.2f, 5]).Select(each =>
            {
                Find.Storyteller.difficulty.threatScale = each;
                return ThreatsPart(Map).Split("at least ")[1].Split(' ')[0];
            }));
        }
        string gaps = $"{Gaps("Cassandra")} / {Gaps("Phoebe")} / {Gaps("Randy")}";
        Check(gaps == "6 6 5 3 1.9 1.9 1.9 / 8 8 8 8 8 8 8 / 6 6 5 3 1.9 1.4 1", "the easier the difficulty, the further apart: " + gaps);
        Find.Storyteller.difficulty.threatScale = scale;
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "threats.txt"), string.Join("\n\n", texts));
        Check(texts[2].Contains("at strength 0.5 to 1.5") && texts[0].Contains("at strength 1.") && texts.All(text => text.Contains("No big threat so far.") && text.Contains("possible from now on")), "the report tells the strength, and that nothing happened yet");

        // Storytellers of other mods: one without anything readable, one with a timer of another kind, and one with bad numbers.
        var silent = new Rhythm(new StorytellerDef { defName = "Silent", label = "silent" });
        Check(silent.Borrowed && (silent.FirstDay, silent.GapDays) == (11, 1.9f), "a storyteller without usable parts is measured by Cassandra's");
        var modded = new Rhythm(new StorytellerDef { defName = "Modded", comps = [new StorytellerCompProperties_CategoryMTB { category = IncidentCategoryDefOf.ThreatBig, mtbDays = 5, minDaysPassed = 3 }, new StorytellerCompProperties_RandomMain()] });
        Check(!modded.Borrowed && (modded.FirstDay, modded.GapDays, modded.CycleDays) == (3, 1, 5) && modded.Small(Map) == "none", $"one of a mod is read too: {modded.Big(Map)}");
        var big = IncidentCategoryDefOf.ThreatBig;
        StorytellerCompProperties[] odd = [new CopiedCycle(null), new CopiedCycle(big) { onDays = 0 }, new CopiedCycle(big) { offDays = 99999 }, new CopiedCycle(big) { minDaysPassed = 99999 }, new CopiedCycle(big) { numIncidentsRange = FloatRange.Zero }, new CopiedDice()];
        var copied = new Rhythm(new StorytellerDef { defName = "Copied", comps = [.. odd, new CopiedCycle(big) { minDaysPassed = 5 }] });
        Check(!copied.Borrowed && (copied.FirstDay, copied.GapDays, copied.CycleDays, copied.MaxStrength) == (5, 1.3f, 8, 1.3f) && copied.Big(Map) == "1 to 2 per 8 days (within 3.1 days, then 4.9 quiet ones)", $"a mod's own copy of a timer is read like the game's: {copied.Big(Map)}");
        var both = new Rhythm(new StorytellerDef { defName = "Both", comps = [new CopiedCycle(big), .. StorytellerDefOf.Cassandra.comps] });
        Check((both.FirstDay, both.GapDays) == (11, 1.9f), $"next to a timer of the game's it changes nothing: {both.Big(Map)}");
        var wrong = odd.Select(comp => new Rhythm(new StorytellerDef { defName = "Odd", comps = [comp] })).ToList();
        Check(wrong.All(rhythm => rhythm.Borrowed && (rhythm.FirstDay, rhythm.GapDays) == (11, 1.9f)), "but one with nonsense in it is measured by Cassandra's: " + string.Join(", ", wrong.Select(rhythm => rhythm.Borrowed)));

        // The choice is saved with the colony, and the last one is the default for the next.
        Master.Backup = Named("Phoebe");
        AccessTools.Field(typeof(GameMaster), "threatsInAll").SetValue(Master, 0);
        Master.RecordThreat("RaidEnemy", PastThreat.ByAi, Map);
        Master.OwnPersonality = "You are <b>Bo</b>.\n- Voice: \"dry\" {0}";
        string pictures = Path.Combine(GenFilePaths.SaveDataFolderPath, "portrait-test.png"), broken = Path.ChangeExtension(pictures, ".jpg");
        var drawn = new Texture2D(2000, 1000, TextureFormat.RGBA32, false);
        drawn.SetPixels32(Enumerable.Range(0, 2000 * 1000).Select(i => i % 2000 is < 500 or >= 1500 ? new Color32(255, 0, 0, 255) : i < 1000 * 1000 ? new Color32(20, 60, 140, 255) : new Color32(230, 190, 90, 128)).ToArray()); // Red at the sides, blue at the bottom, see-through yellow at the top.
        File.WriteAllBytes(pictures, drawn.EncodeToPNG());
        File.WriteAllText(broken, "no picture");
        Master.Portrait = Portrait.Add(pictures);
        string portrait = Master.Portrait;
        GameDataSaveLoader.SaveGame("unwritten-backup");
        Check(Find.Storyteller.def == Catalog.Ours, "saving leaves the AI in charge: " + Find.Storyteller.def);
        Master.Backup = Named("Randy");
        Master.OwnPersonality = Protocol.Balanced;
        Master.Portrait = "";
        Check(Master.OwnPersonality == "" && Master.Personality == Protocol.Balanced, "the balanced personality doesn't count as one of the player's own");
        var restarted = LoadedModManager.ReadModSettings<Settings>(UnwrittenMod.Instance.Content.FolderName, nameof(UnwrittenMod));
        Check(restarted.backup == "Randy", "the last choice is remembered");
        var ours = Master;
        var instance = AccessTools.Field(typeof(GameMaster), "instance");
        Check(new GameMaster(Current.Game).Backup.defName == "Randy", "and a new colony begins with it");
        instance.SetValue(null, ours);
        bool OursTells() => Find.Storyteller.def == Catalog.Ours && Find.Storyteller.storytellerComps.Count == Catalog.Ours.comps.Count(comp => comp.Enabled);
        IEnumerable<int> Load(string name)
        {
            GameDataSaveLoader.LoadGame(name);
            yield return 0;
            while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
            foreach (int _ in Frames(5)) yield return 0;
            Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
        }
        foreach (int _ in Load("unwritten-backup")) yield return 0;
        Check(OursTells(), "and so does loading: " + Find.Storyteller.def);
        Check(Master.Backup.defName == "Phoebe" && Master.Threats is [{ what: "RaidEnemy", by: "you", place: "home" }] && Master.ThreatsInAll == 1, $"the colony keeps its own backup storyteller and its threats: {Master.Backup.defName}, {Master.Threats.Count}");
        Check(Master.Personality.ReplaceLineEndings("\n") == "You are Bo.\n- Voice: \"dry\" (0)", "and the personality the player wrote: " + Master.Personality);
        var (normal, small) = (Catalog.Ours.portraitLargeTex, Catalog.Ours.portraitTinyTex);
        Portrait.Show(Master.Portrait, true);
        var cut = new Texture2D(2, 2);
        cut.LoadImage(File.ReadAllBytes(Path.Combine(GenFilePaths.SaveDataFolderPath, "UnwrittenPortraits", portrait)));
        Color32 upper = cut.GetPixel(290, 600), lower = cut.GetPixel(290, 20), side = cut.GetPixel(3, 20);
        bool Near(Color32 a, Color32 b) => Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) + Math.Abs(a.a - b.a) < 12;
        Check(Master.Portrait == portrait && (cut.width, cut.height) == (580, 620) && Near(upper, new Color32(230, 190, 90, 128)) && Near(lower, new Color32(20, 60, 140, 255)) && Near(side, lower), $"and the portrait, cut to size with its colours: {Master.Portrait}, {cut.width} x {cut.height}, {upper}, {lower}, {side}");
        Check(Catalog.Ours.portraitLargeTex != normal && Catalog.Ours.portraitTinyTex != small, "the storyteller screen gets the portrait");
        Color32 faded = Catalog.Ours.portraitLargeTex.GetPixel(40, 20), kept = Catalog.Ours.portraitLargeTex.GetPixel(290, 20), whole = Catalog.Ours.portraitTinyTex.GetPixel(40, 20);
        Check(faded.a == 0 && kept.a == 255 && whole.a == 255, $"only the large one is clear where the game writes its text: {faded}, {kept}, {whole}");
        Portrait.Show("gone.png", true);
        var plain = ContentFinder<Texture2D>.Get("Unwritten/Placeholder");
        Check(plain != normal && Catalog.Ours.portraitLargeTex == plain && Catalog.Ours.portraitTinyTex == plain, "without a picture, a storyteller the player wrote has the placeholder");
        Portrait.Show("", false);
        Check(Catalog.Ours.portraitLargeTex == normal && Catalog.Ours.portraitTinyTex == small, "and the balanced one its normal portraits");
        string refused = "";
        try { Portrait.Add(broken); } catch (InvalidDataException e) { refused = e.Message; }
        Check(refused != "", "a file that is no picture is refused: " + refused);

        // A save and settings from before all this.
        string save = GenFilePaths.FilePathForSavedGame("unwritten-backup"), text = File.ReadAllText(save);
        Check(text.Contains("<backup>Phoebe</backup>"), "the save holds the choice");
        var teller = System.Xml.Linq.XDocument.Parse(text).Descendants("storyteller").Single();
        Check(teller.Element("def")?.Value == "Phoebe" && teller.Element("unwrittenStoryteller")?.Value == "Unwritten_Muffalo", "without the mod, the game would find the backup storyteller in it");
        text = text.Replace("<def>Phoebe</def>", "<def>Unwritten_Muffalo</def>");
        File.WriteAllText(save, System.Text.RegularExpressions.Regex.Replace(text, @"<unwrittenStoryteller>\w+</unwrittenStoryteller>|<backup>\w+</backup>|<threatsInAll>\d+</threatsInAll>|<threats>.*?</threats>|<personality>.*?</personality>|<portrait>.*?</portrait>", "", System.Text.RegularExpressions.RegexOptions.Singleline));
        string file = Directory.GetFiles(GenFilePaths.ConfigFolderPath, "Mod_*_UnwrittenMod.xml").Single(), own = File.ReadAllText(file);
        File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(own, @"<standIn>\w+</standIn>", "<harshness>Harsh</harshness><standIn>Randy</standIn>"));
        var old = LoadedModManager.ReadModSettings<Settings>(UnwrittenMod.Instance.Content.FolderName, nameof(UnwrittenMod));
        Check(old.backup == "Randy" && old.callLimit == Set.callLimit, "old settings with a harshness still load");
        foreach (var (written, limit, period) in new[] { ("", 40, Period.Hour), ("<callPeriod>Day</callPeriod>", 20, Period.Day), ("<callLimit>35</callLimit>", 35, Period.Hour), ("<callLimit>40</callLimit><callPeriod>Week</callPeriod>", 40, Period.Week) })
        {
            File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(own, @"<callLimit>\d+</callLimit>|<callPeriod>\w+</callPeriod>", "").Replace("<standIn>", written + "<standIn>"));
            old = LoadedModManager.ReadModSettings<Settings>(UnwrittenMod.Instance.Content.FolderName, nameof(UnwrittenMod));
            Check((old.callLimit, old.callPeriod) == (limit, period), $"settings with \"{written}\" give {limit} requests per {period}: {old.callLimit} per {old.callPeriod}");
        }
        File.WriteAllText(file, own);
        Find.StoryWatcher.statsRecord.numThreatBigs = 7;
        foreach (int _ in Load("unwritten-backup")) yield return 0;
        Check(OursTells(), "a save from before still loads our storyteller: " + Find.Storyteller.def);
        Check(Master.Backup.defName == "Randy" && Master.Threats.Count == 0 && Master.ThreatsInAll == Find.StoryWatcher.statsRecord.numThreatBigs, $"an old save takes over the value of the settings, and the game's own count: {Master.Backup.defName}, {Master.ThreatsInAll}");
        Check(Master.Personality == Protocol.Balanced, "and an old colony stays with the balanced personality");
        Check(Master.Portrait == "", "and with the normal portrait");

        // An ambush on a caravan keeps the next big threat away from the colony, though the game itself forgets it.
        (plans, past) = ((List<Planned>)Master.Plans, (List<PastThreat>)Master.Threats);
        Master.Backup = Named("Cassandra");
        NoThreats();
        var picky = DefDatabase<IncidentDef>.GetNamed("UnwrittenTest_Picky");
        var category = picky.category;
        picky.category = IncidentCategoryDefOf.ThreatBig;
        IncidentWorker_Picky.Needs = 0;
        int now = Find.TickManager.TicksGame;
        var traveller = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
        var caravan = CaravanMaker.MakeCaravan([traveller], Faction.OfPlayer, Map.Tile, true);
        picky.Worker.TryExecute(new IncidentParms { target = caravan, points = 100, forced = true });
        string ambushed = ThreatsPart(Map);
        Check(past is [{ place: "a caravan" }] && Master.AllowedTick(Map, Rare.BigThreat) == now + GameMaster.Gap(Rare.BigThreat) && ambushed.Contains("0 days ago: UnwrittenTest_Picky, a caravan, sent by the game") && ambushed.Contains($"{Conversation.Hours(GameMaster.Gap(Rare.BigThreat))} hours from now"), "an ambush on a caravan counts for the gap: " + ambushed.Split('\n').Last());

        // So a planned one has to wait, unless the player chose it.
        const string Steps1 = """[{"do":"event","name":"UnwrittenTest_Picky","target":"home"}]""";
        Planned Due(bool promised) => new() { title = "Due", steps = Steps1, tick = now, giveUpTick = now + GenDate.TicksPerDay / 2, promised = promised };
        void Run(Planned item) => Steps.RunList(Json.Array(item.steps), new Scene(Master, Map, item));
        IncidentWorker_Picky.Fired.Clear();
        Run(Due(false));
        Check(IncidentWorker_Picky.Fired.Count == 0 && plans.RemoveAll(item => item.title == "Due") == 1, "a planned big threat that comes due right after another one waits");
        Run(Due(true));
        Check(IncidentWorker_Picky.Fired.Count == 1 && past.Count == 2 && past[1] is { by: PastThreat.ByAi, place: "home" }, "what the player chose comes all the same");
        foreach (var threat in past) threat.tick -= GameMaster.Gap(Rare.BigThreat);
        LastBig.SetValue(Map.StoryState, -1);
        Run(Due(false));
        Check(IncidentWorker_Picky.Fired.Count == 2 && !Master.Plans.Any(item => item.title == "Due"), "and once the gap is over, planned ones do too");

        // The backup storyteller keeps away from the AI's threats, but not from its own.
        var eager = new StorytellerDef { defName = "UnwrittenTest_Eager", label = "eager", comps = [new StorytellerCompProperties_CategoryMTB { category = IncidentCategoryDefOf.ThreatBig, mtbDays = 0.0001f, allowedTargetTags = [IncidentTargetTagDefOf.Map_PlayerHome] }] };
        DefDatabase<StorytellerDef>.Add(eager);
        var before = Master.Backup;
        Master.Backup = eager;
        var others = DefDatabase<IncidentDef>.AllDefs.Where(def => def.category == IncidentCategoryDefOf.ThreatBig && def != picky).ToList();
        var chances = others.Select(def => (def, def.baseChance, def.baseChanceWithRoyalty)).ToList();
        foreach (var def in others) (def.baseChance, def.baseChanceWithRoyalty) = (0, 0); // Only the harmless one is left.
        var stand = new StandIn();
        Find.TickManager.DebugSetTicksGame(now + 1); // The game remembers for a tick what can happen.
        IncidentWorker_Picky.Fired.Clear();
        stand.Run(Master);
        int near = IncidentWorker_Picky.Fired.Count;
        foreach (var threat in past) threat.by = "the backup storyteller eager";
        foreach (int i in Enumerable.Range(2, 3)) { Find.TickManager.DebugSetTicksGame(now + i); stand.Run(Master); }
        Check(near == 0 && IncidentWorker_Picky.Fired.Count == 3, $"right after the AI's big threat the backup sends none: {near}. After its own it goes on as usual: {IncidentWorker_Picky.Fired.Count}");
        foreach (var (def, chance, royalty) in chances) (def.baseChance, def.baseChanceWithRoyalty) = (chance, royalty);
        Master.Backup = before;
        stand.Run(Master);
        Check(AccessTools.Field(typeof(StandIn), "def").GetValue(stand) == before, "a new choice counts at once");
        AccessTools.Method(typeof(DefDatabase<StorytellerDef>), "Remove").Invoke(null, [eager]);
        picky.category = category;
        caravan.Destroy();
        Find.WorldPawns.RemoveAndDiscardPawnViaGC(traveller); // Left alive without a caravan, the game sometimes fails on it.

        // The history stays short, however long the colony lasts.
        for (int i = 0; i < 200; i++) Master.RecordThreat(new string('x', 200), "the game, a quest or a mod", Map);
        string longest = ThreatsPart(Map);
        Check(past.Count == 50 && Master.ThreatsInAll > 200 && longest.Length < 1800 && longest.Contains("Next big threat"), $"fifty threats are kept, and their part of the report stays small: {longest.Length}");
        NoThreats();

        // The game's storyteller screen.
        Check(Harmony.GetPatchInfo(AccessTools.Method(typeof(StorytellerUI), nameof(StorytellerUI.DrawStorytellerSelectionInterface)))?.Transpilers.Count == 1, "the storyteller screen has the choice");
        Check(StorytellerScreen.Options.Select(def => def.defName).Take(3).SequenceEqual(["Cassandra", "Phoebe", "Randy"]) && !StorytellerScreen.Options.Any(def => Catalog.IsOurs(def) || def.defName == "Tutor"), "it offers every visible storyteller but ours: " + string.Join(", ", StorytellerScreen.Options.Select(def => def.label)));
        var (difficulty, values) = (Find.Storyteller.difficultyDef, Find.Storyteller.difficulty);
        foreach (string shot in (string[])["storyteller", "storyteller-custom", "storyteller-cassandra"])
        {
            if (shot == "storyteller-custom") Find.Storyteller.difficultyDef = DefDatabase<DifficultyDef>.AllDefs.First(def => def.isCustom);
            if (shot == "storyteller-cassandra") (Find.Storyteller.def, Find.Storyteller.difficultyDef) = (StorytellerDefOf.Cassandra, difficulty);
            Find.WindowStack.Add(new Page_SelectStorytellerInGame());
            foreach (int _ in Frames(120)) yield return 0; // The screen may still fade in after loading.
            ScreenshotTaker.TakeNonSteamShot(shot);
            foreach (int _ in Frames(20)) yield return 0;
            Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
        }
        (Find.Storyteller.difficultyDef, Find.Storyteller.difficulty) = (difficulty, values);

        // The storytellers with a personality of their own.
        var all = DefDatabase<StorytellerDef>.AllDefs.Where(Catalog.IsOurs).OrderBy(def => def.listOrder).ToList();
        Check(all.Count == 6 && all[0] == Catalog.Ours && all.All(def => def.comps.Count == Catalog.Ours.comps.Count), "six storytellers are ours, with the same parts: " + string.Join(", ", all.Select(def => def.label)));
        Set.aiOn = true;
        Find.Storyteller.def = Catalog.Ours;
        foreach (int _ in PlanRound()) yield return 0;
        Find.Storyteller.def = all[1];
        int later = Master.NextPlanTick;
        foreach (int _ in Ticks(250)) yield return 0;
        Check(Master.NextPlanTick < later && Master.NextPlanTick <= Find.TickManager.TicksGame + GenDate.TicksPerDay / 4, $"a new storyteller of ours plans soon: {later} to {Master.NextPlanTick}");
        foreach (var def in all)
        {
            Find.Storyteller.def = def;
            Find.Storyteller.Notify_DefChanged();
            int asked = Asked;
            foreach (int _ in PlanRound()) yield return 0;
            string told = File.ReadAllText(Directory.GetFiles(Fake, "args-*.txt").Order().Last()).ReplaceLineEndings("\n"), who = Master.Personality.ReplaceLineEndings("\n");
            Check(Master.Active && Master.AiInCharge && Asked == asked + 1 && told.Contains(who) && (def == Catalog.Ours) == (who == Protocol.Balanced.ReplaceLineEndings("\n")), $"the AI plays {def.label}: {who.Split('\n')[0]} {Master.Problem}");
            Find.WindowStack.Add(new Page_SelectStorytellerInGame());
            foreach (int _ in Frames(40)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot("personality-" + def.defName);
            foreach (int _ in Frames(10)) yield return 0;
            Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
        }
        Find.Storyteller.def = Catalog.Ours;
        Find.Storyteller.Notify_DefChanged();
        foreach (int _ in PlanRound()) yield return 0; // So that nothing is planned because of the switch in the tests after this.
        Master.Portrait = Portrait.Add(Path.Combine(GenFilePaths.SaveDataFolderPath, "portrait-test.png"));
        Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("portrait-own");
        foreach (int _ in Frames(10)) yield return 0;
        (Master.Portrait, Master.OwnPersonality) = ("", "You are Bo.");
        foreach (int _ in Frames(10)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("portrait-placeholder");
        foreach (int _ in Frames(10)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
        Master.OwnPersonality = "";
        Find.WindowStack.Add(new Dialog_Personality(Master));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("personality-own");
        foreach (int _ in Frames(10)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_Personality), false);
    }
}
#endif
