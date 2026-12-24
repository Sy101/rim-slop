#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

// Debug builds only. test.ps1 starts the game with -rimslopfake=<fake claude> or -rimslopreal=<model>
// and reads selftest.txt from the save folder. Each step waits until its condition holds, or fails after a while.
public class SelfTest(Game game) : GameComponent
{
    private static readonly string Fake = Arg("-rimslopfake="), RealModel = Arg("-rimslopreal=");
    private static IEnumerator<Func<bool>> script;
    private static float waitingSince;
    private static string step = "start";
    private static readonly StringBuilder Report = new();
    private static int failed;
    private static bool shooting;
    private readonly Game game = game;

    private static string Arg(string name) => Environment.GetCommandLineArgs().FirstOrDefault(arg => arg.StartsWith(name))?[name.Length..];

    private static Director D => Director.Instance;
    private static int Now => Find.TickManager.TicksGame;
    private static RimSlopSettings S => RimSlopMod.Settings;

    public override void StartedNewGame()
    {
        if (Fake == null && RealModel == null) return;
        S.claudePath = Fake ?? "";
        S.model = RealModel ?? "sonnet";
        game.storyteller.def = Takeover.Def;
        game.storyteller.Notify_DefChanged();
        if (Fake != null) // now, because the first plan starts before the script does
        {
            Def<IncidentDef>("RimSlopTestThrowsRun", typeof(ThrowsWhenRun));
            Def<IncidentDef>("RimSlopTestThrowsCheck", typeof(ThrowsWhenChecked));
        }
        script = Fake != null ? FakeScript() : RealScript();
    }

    public override void GameComponentUpdate()
    {
        if (script == null || Find.CurrentMap == null || LongEventHandler.AnyEventNowOrWaiting) return;
        DebugViewSettings.neverForceNormalSpeed = true;
        Find.TickManager.CurTimeSpeed = shooting ? TimeSpeed.Paused : TimeSpeed.Ultrafast;
        // Nobody is there to answer when a letter runs out and the game insists
        if (RealModel != null && !shooting && Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().FirstOrDefault(l => l.LastTickBeforeTimeout) is { } due
            && due.Choices.FirstOrDefault(option => !option.disabled) is { } pick)
        {
            pick.action?.Invoke();
            Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
            Report.AppendLine($"    answered \"{due.Label.RawText}\"");
        }
        try
        {
            if (script.Current is { } ready && !ready())
            {
                if (Time.realtimeSinceStartup - waitingSince < (RealModel != null ? 200f : 40f)) return;
                Check(false, $"waited too long: {step}");
            }
            waitingSince = Time.realtimeSinceStartup;
            if (!script.MoveNext()) Finish();
        }
        catch (Exception e)
        {
            Check(false, $"{step}: {e}");
            Finish();
        }
    }

    private static void Finish()
    {
        script = null;
        var errors = Log.Messages.Where(message => message.type == LogMessageType.Error).Select(message => message.text).ToList();
        Check(errors.Count == 0, $"no errors in the log {string.Join(" || ", errors.Take(6))}");
        Report.AppendLine("     decisions:\n" + string.Join("\n", Director.Instance?.memory.decisions.Select(line => "       " + line) ?? []));
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "selftest.txt"), $"{(failed == 0 ? "PASS" : $"FAIL {failed}")}\n{Report}");
        Root.Shutdown();
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) failed++;
        Report.AppendLine($"{(ok ? "ok  " : "FAIL")} {what}");
        Log.Message($"[selftest] {(ok ? "ok" : "FAIL")} {what}");
    }

    private static Func<bool> Until(string what, Func<bool> condition)
    {
        step = what;
        return condition;
    }

    private static Func<bool> Frames(int count)
    {
        int end = Time.frameCount + count;
        return Until("frames", () => Time.frameCount >= end);
    }

    private static Func<bool> Ticks(int count)
    {
        int end = Now + count;
        return Until($"{count} ticks", () => Now >= end);
    }

    // ---- Helpers for the fake AI ----

    private static string FakeDir(string name) => Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Fake)!, name)).FullName;
    private static int answerNumber;
    private static void Answer(string text) => File.WriteAllText(Path.Combine(FakeDir("answers"), $"{++answerNumber:000}.txt"), text);
    private static int Requests => Directory.GetFiles(FakeDir("requests")).Length;
    private static string LastRequest => File.ReadAllText(Directory.GetFiles(FakeDir("requests")).OrderBy(file => file).Last());
    private static Letter Find_(string label) => Find.LetterStack.LettersListForReading.LastOrDefault(letter => letter.Label.RawText.Contains(label));

    private static string Plan(string happenings = "", string rolls = "", string more = "") =>
        $"{{\"plan\":{{\"happenings\":[{happenings}],\"rolls\":[{rolls}],\"chronicle\":\"\",\"notes\":\"\"{more}}}}}";

    private static string Beat(string title, float hours, string steps) =>
        $"{{\"in_hours\":{hours},\"title\":\"{title}\",\"why\":\"because of the test\",\"steps\":[{steps}]}}";

    private static Func<bool> Planned(string what)
    {
        int before = D.memory.decisions.Count(line => line.text.StartsWith("New plan"));
        D.PlanNow();
        return Until(what, () =>
        {
            if (D.Thinking || D.memory.decisions.Count(line => line.text.StartsWith("New plan")) <= before) return false;
            OnlyPlanWhenAsked();
            return true;
        });
    }

    // Otherwise a plan the game asks for by itself could use up the next test's answer.
    private static void OnlyPlanWhenAsked() => AccessTools.Field(typeof(Director), "retryAt").SetValue(D, float.MaxValue);

    private static T Def<T>(string name, Type worker) where T : IncidentDef, new()
    {
        var def = new T { defName = name, label = name, workerClass = worker, category = IncidentCategoryDefOf.Misc, baseChance = 1f, targetTags = [IncidentTargetTagDefOf.Map_PlayerHome] };
        DefDatabase<IncidentDef>.Add(def);
        return def;
    }

    private class ThrowsWhenRun : IncidentWorker { protected override bool TryExecuteWorker(IncidentParms parms) => throw new InvalidOperationException("test event breaks"); }
    private class ThrowsWhenChecked : IncidentWorker { protected override bool CanFireNowSub(IncidentParms parms) => throw new InvalidOperationException("test check breaks"); }

    // ---- The scripts ----

    private static IEnumerator<Func<bool>> FakeScript()
    {
        var map = Find.CurrentMap;
        var people = map.mapPawns.FreeColonistsSpawned.ToList();
        Pawn ann = people[0], bob = people[1];
        string annName = Colony.Name(ann), bobName = Colony.Name(bob);

        // Who is in charge
        var comps = Find.Storyteller.storytellerComps;
        Check(comps.Any(c => c is StorytellerComp_RimSlop) && comps.Any(c => c is StorytellerComp_SingleOnceFixed), "endings and our own part are there");
        Check(!comps.Any(c => c is StorytellerComp_OnOffCycle or StorytellerComp_FactionInteraction or StorytellerComp_WorkSite or StorytellerComp_NoxiousHaze), "random timers are gone");
        Check(Takeover.TimedByStorytellers.Any(d => d.defName == "NoxiousHaze") && Takeover.TimedByStorytellers.Any(d => d.defName == "GiveQuest_Beggars")
            && !Takeover.TimedByStorytellers.Any(d => d.defName.Contains("EndGame")), "the AI gets the timed events, not the endings");

        // First plan: lookups, then a bad plan, then a repaired one
        string giver = Find.FactionManager.AllFactionsVisible.First(f => !f.IsPlayer && f.HasGoodwill && !f.def.permanentEnemy).Name;
        giver = Clean.Plain(giver, 60);
        int goodwill = Colony.FindFaction(giver).PlayerGoodwill;
        var raid = Catalog.ParmsFor(IncidentDefOf.RaidEnemy);
        Check(Find.FactionManager.AllFactionsVisible.Any(f => f.HostileTo(Faction.OfPlayer) && Recipe.Fits(f, IncidentDefOf.RaidEnemy, raid))
            && !Find.FactionManager.AllFactionsVisible.Any(f => !f.HostileTo(Faction.OfPlayer) && Recipe.Fits(f, IncidentDefOf.RaidEnemy, raid)), "only enemies can be picked for a raid");
        Answer($"{{\"lookups\":[{{\"kind\":\"colonist\",\"query\":\"{annName}\"}},{{\"kind\":\"items\",\"query\":\"steel\"}},{{\"kind\":\"events\",\"query\":\"pod\"}},{{\"kind\":\"history\",\"query\":\"x\"}},{{\"kind\":\"faction\",\"query\":\"nobody\"}}]}}");
        Answer(Plan(Beat("Bad", 1, """{"do":"event","name":"DoesNotExist"},{"do":"items","name":"Silver","amount":999999},{"do":"letter","title":"x","text":"y","choices":[{"label":"only one","steps":[]}]},{"do":"letter","title":"x","text":"y","choices":[{"label":"a","steps":[]},{"label":"b","cost_item":"Silver","cost_amount":5,"steps":[]}]},{"do":"explode"}""")));
        Answer(Plan(
            Beat("Pods", 0, """{"do":"event","name":"ResourcePodCrash","title":"A {gift} <b>falls</b>","text":"Someone {0} up there (*Threat)cares(/Threat)."}""")
            + "," + Beat("A stranger asks", 0.5f, $$"""
                {"do":"letter","title":"The stranger","text":"A stranger asks for silver.","tone":"neutral","choices":[
                  {"label":"Pay","cost_item":"Silver","cost_amount":50,"steps":[{"do":"items","name":"Steel","amount":75},{"do":"goodwill","who":"{{giver}}","amount":5},{"do":"delay","hours":3},{"do":"letter","title":"The stranger returns","text":"With thanks.","tone":"good"}]},
                  {"label":"Refuse","steps":[{"do":"letter","title":"The stranger leaves","text":"Without a word.","tone":"bad"}]}]},
                {"do":"letter","title":"After the stranger","text":"This follows either way."}
                """)
            + "," + Beat("Broken event", 0, """{"do":"event","name":"RimSlopTestThrowsRun"},{"do":"letter","title":"After the broken event","text":"Still here."}"""),
            more: ",\"weather\":[{\"name\":\"Clear\",\"hours\":6}]"));
        yield return Until("first plan", () => !D.Thinking && D.happenings.Count > 0 || Find_("The stranger") != null);
        OnlyPlanWhenAsked();
        Check(Requests == 3, $"three rounds, got {Requests}");
        string request = LastRequest;
        Check(request.Contains("Childhood:") && request.Contains("Steel (steel") && request.Contains("No faction with that name"), "lookups were answered from the game");
        Check(request.Contains("'DoesNotExist' is not an event") && request.Contains("the most is") && request.Contains("2 to 4 choices") && request.Contains("last choice must be free") && request.Contains("unknown building block"), "checker errors went back");
        Check(request.Contains("event RimSlopTestThrowsRun") && !request.Contains("event RimSlopTestThrowsCheck"), "an event with a broken check is left out");
        Check(request.Contains("quest ") && request.Contains("Weather possible now"), "quests and weather are offered");
        Check(request.Contains("[arg] --tools\n[arg] \n") && request.Contains("[arg] --safe-mode"), "Claude's tools are off");
        Check(!request[..request.IndexOf("[stdin]")].Contains(annName), "colony text is not on the command line");
        Report.AppendLine($"     request size {request.Length} characters, events {D.memory.decisions.Count}");

        // Events, letters and the choice
        yield return Until("pods, broken event, choice", () => Find_("falls") != null && Find_("After the broken event") != null && Find_("The stranger") != null);
        var pods = (ChoiceLetter)Find_("falls");
        Check(pods.Label.RawText == "A (gift) falls" && pods.Text.RawText.Contains("Someone (0) up there cares.") && pods.Text.RawText.Length > 90, $"custom letter is safe and keeps the facts: {pods.Label} / {pods.Text.RawText}");
        Check(D.memory.decisions.Any(line => line.text.Contains("RimSlopTestThrowsRun failed")), "a throwing event is written down and skipped");
        var choice = (ChoiceLetter_Recipe)Find_("The stranger");
        shooting = true;
        choice.OpenLetter();
        yield return Frames(40);
        ScreenshotTaker.TakeNonSteamShot("choice");
        yield return Frames(20);
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        shooting = false;

        // Save and load with an open choice
        GameDataSaveLoader.SaveGame("rimslop1");
        GameDataSaveLoader.LoadGame("rimslop1");
        yield return Frames(10);
        yield return Until("loaded", () => Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null);
        map = Find.CurrentMap;
        ann = Colony.FindColonist(annName);
        bob = Colony.FindColonist(bobName);
        choice = (ChoiceLetter_Recipe)Find_("The stranger");
        OnlyPlanWhenAsked();
        Check(Director.Active != null && choice != null && D.memory.log.Count > 3 && D.weather.Count == 1, "choice, log and weather survive loading");
        Check(!Find.Storyteller.storytellerComps.Any(c => c is StorytellerComp_OnOffCycle), "random timers stay gone after loading");

        // Pay: silver goes, steel comes, goodwill rises, the delayed part follows
        var spot = map.areaManager.Home.ActiveCells.FirstOrDefault(c => c.Standable(map));
        if (!Recipe.CanPay(ThingDefOf.Silver, 50))
        {
            Check(choice.Choices.First().disabled, "a choice you can't afford is disabled");
            if (!spot.IsValid || spot == IntVec3.Zero) spot = ann.Position;
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            foreach (var cell in GenRadial.RadialCellsAround(spot, 4f, true).Where(c => c.InBounds(map) && c.Standable(map) && map.zoneManager.ZoneAt(c) == null)) zone.AddCell(cell);
            var silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 60;
            GenPlace.TryPlaceThing(silver, zone.Cells.First(c => c.GetFirstItem(map) == null), map, ThingPlaceMode.Direct);
        }
        int Silver() => map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);
        int silverBefore = Silver();
        choice.Choices.First().action();
        Check(Silver() == silverBefore - 50, $"paid 50 silver ({silverBefore} -> {Silver()})");
        Check(Colony.FindFaction(giver).PlayerGoodwill == Math.Min(100, goodwill + 5), "goodwill rose");
        Check(D.happenings.Any(h => h.started) && Find_("After the stranger") == null, "the rest waits behind the delay");
        yield return Until("the stranger returns", () => Find_("The stranger returns") != null && Find_("After the stranger") != null);
        Check(Find_("The stranger returns") != null && Find_("After the stranger") != null, "delayed consequences arrive in order after loading");

        // Dice: hold them all, then decide
        S.CountCall();
        var fan = ThingMaker.MakeThing(ThingDefOf.StandingLamp);
        GenSpawn.Spawn(fan, CellFinder.RandomClosewalkCellNear(ann.Position, map, 8), map);
        var breakable = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Cooler"));
        breakable.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(breakable, CellFinder.RandomClosewalkCellNear(ann.Position, map, 10), map);
        if (breakable.TryGetComp<CompPowerTrader>() is { } power) power.PowerOn = true;
        ann.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        bob.needs.mood.CurLevel = 1f;
        var inspire = AccessTools.Method(typeof(InspirationHandler), "CheckStartRandomInspiration");
        for (int i = 0; i < 400000 && !D.rolls.Any(r => r.kind == RollKind.Inspiration); i++) inspire.Invoke(bob.mindState.inspirationHandler, null);
        for (int i = 0; i < 400000 && !D.rolls.Any(r => r.kind == RollKind.Breakdown); i++) breakable.TryGetComp<CompBreakdownable>().CheckForBreakdown();
        for (int i = 0; i < 20000 && !D.rolls.Any(r => r.kind == RollKind.SocialFight); i++) ann.interactions.CheckSocialFightStart(InteractionDefOf.Insult, bob);
        ann.def.race.hediffGiverSets.SelectMany(s => s.hediffGivers).First(g => g is HediffGiver_RandomAgeCurved).TryApply(ann);
        AccessTools.Field(typeof(VoluntarilyJoinableLordsStarter), "startRandomGatheringASAP").SetValue(map.lordsStarter, true);
        AccessTools.Field(typeof(VoluntarilyJoinableLordsStarter), "lastLordStartTick").SetValue(map.lordsStarter, -9999999);
        var prisoner = PawnGenerator.GeneratePawn(PawnKindDefOf.Villager, Find.FactionManager.RandomEnemyFaction());
        GenSpawn.Spawn(prisoner, CellFinder.RandomClosewalkCellNear(ann.Position, map, 10), map);
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        PrisonBreakUtility.StartPrisonBreak(prisoner);
        Check(!PrisonBreakUtility.IsPrisonBreaking(prisoner), "prison break is held");
        Check(!bob.Inspired && !breakable.TryGetComp<CompBreakdownable>().BrokenDown && !ann.InMentalState && !ann.health.hediffSet.hediffs.Any(h => h.def.defName == "HeartAttack"), "nothing happened yet");
        ann.mindState.mentalBreaker = new Verse.AI.MentalBreaker(ann);
        float lowMood() => ann.needs.mood.CurLevel = 0.01f;
        yield return Until("party and mental break are held", () => { lowMood(); if (!ann.Awake()) RestUtility.WakeUp(ann); ann.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak(); return D.rolls.Any(r => r.kind == RollKind.Party) && D.rolls.Any(r => r.Same(RollKind.MentalBreak, ann)); });
        Check(!ann.InMentalState, "mental break is held");
        Report.AppendLine($"     prisoner: spawned {prisoner.Spawned}, dead {prisoner.Dead}, destroyed {prisoner.Destroyed}, prisoner {prisoner.IsPrisonerOfColony}; {ann.LabelShort}: downed {ann.Downed}, day {Now / 60000f:0.00}");
        Report.AppendLine("     waiting: " + D.rolls.Select(r => r.ToString()).ToCommaList());
        foreach (var kind in new[] { RollKind.Inspiration, RollKind.Breakdown, RollKind.SocialFight, RollKind.HeartAttack, RollKind.Party, RollKind.PrisonBreak, RollKind.MentalBreak })
            Check(D.rolls.Any(r => r.kind == kind), $"{kind} became a proposal");

        // Save and load with waiting rolls
        GameDataSaveLoader.SaveGame("rimslop2");
        GameDataSaveLoader.LoadGame("rimslop2");
        yield return Frames(10);
        yield return Until("loaded again", () => Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null);
        map = Find.CurrentMap;
        ann = Colony.FindColonist(annName);
        bob = Colony.FindColonist(bobName);
        OnlyPlanWhenAsked();
        Check(D.rolls.Count(r => r.pawn != null || r.thing != null || r.map != null) >= 7, "waiting rolls survive loading");
        int Id(RollKind kind) => D.rolls.First(r => r.kind == kind && (kind != RollKind.MentalBreak || r.pawn == ann)).id;
        var dropped = new[] { Id(RollKind.SocialFight), Id(RollKind.HeartAttack), Id(RollKind.Party), Id(RollKind.PrisonBreak) };
        var sky = DefDatabase<WeatherDef>.AllDefs.First(w => w != map.weatherManager.curWeather && Rolls.WeatherPossible(map, w));
        var broken = D.rolls.First(r => r.kind == RollKind.Breakdown).thing;
        yield return Until("low mood sinks in", () => { ann.needs.mood.CurLevel = 0.01f; if (!ann.Awake()) RestUtility.WakeUp(ann); return Rolls.Options(ann).Count > 0; });
        var options = Rolls.Options(ann);
        var other = options.FirstOrDefault(o => o.intensity == MentalBreakIntensity.Minor) ?? options.FirstOrDefault();
        Report.AppendLine($"     mental break options: {options.Select(o => o.defName).ToCommaList()}");
        Answer(Plan(rolls: string.Join(",",
            $"{{\"id\":{Id(RollKind.Inspiration)},\"decision\":\"release\",\"why\":\"earned\"}}",
            $"{{\"id\":{Id(RollKind.Breakdown)},\"decision\":\"delay\",\"hours\":2,\"why\":\"later\"}}",
            $"{{\"id\":{Id(RollKind.SocialFight)},\"decision\":\"drop\",\"why\":\"not today\"}}",
            $"{{\"id\":{Id(RollKind.HeartAttack)},\"decision\":\"drop\",\"why\":\"too soon\"}}",
            $"{{\"id\":{Id(RollKind.Party)},\"decision\":\"drop\",\"why\":\"no reason to party\"}}",
            $"{{\"id\":{Id(RollKind.PrisonBreak)},\"decision\":\"drop\",\"why\":\"locked up well\"}}",
            $"{{\"id\":{Id(RollKind.MentalBreak)},\"decision\":\"{(other != null ? "change" : "release")}\",\"to\":\"{other?.defName}\",\"why\":\"milder\"}}"),
            more: $",\"weather\":[{{\"name\":\"{sky.defName}\",\"hours\":10}}]"));
        yield return Planned("decisions on the dice");
        Check(!D.rolls.Any(r => dropped.Contains(r.id)), "dropped rolls are gone");
        yield return Until("inspiration", () => bob.Inspired);
        yield return Until("mental break", () => { if (!ann.InMentalState) { ann.needs.mood.CurLevel = 0.01f; if (!ann.Awake()) RestUtility.WakeUp(ann); } return ann.InMentalState; });
        Check(other == null || ann.MentalStateDef == other.mentalState, $"the changed break happened: {ann.MentalStateDef?.defName}, wanted {other?.mentalState?.defName}");
        yield return Until("weather", () => map.weatherManager.curWeather == sky);
        Check(map.weatherManager.curWeather == sky, $"the AI's weather came: {sky.defName}");
        yield return Until("breakdown", () => broken.TryGetComp<CompBreakdownable>().BrokenDown);
        ann.MentalState?.RecoverFromState();

        // A dropped break returns to the game after two days
        ann.mindState.mentalBreaker = new Verse.AI.MentalBreaker(ann);
        ann.needs.mood.CurLevel = 0.01f;
        Check(!ann.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak() && D.rolls.Any(r => r.Same(RollKind.MentalBreak, ann)), "a second break is held");
        var held = D.rolls.First(r => r.Same(RollKind.MentalBreak, ann));
        held.dropped = true;
        held.firstTick = Now - 119000;
        Check(!Rolls.Allow(RollKind.MentalBreak, ann, _ => { }), "still held just before two days");
        held.firstTick = Now - 120000;
        Check(Rolls.Allow(RollKind.MentalBreak, ann, _ => { }), "free after two days");
        D.rolls.Clear();

        // The unanswered letter: the game opens it and insists on an answer
        Answer(Plan(Beat("Second stranger", 0, """{"do":"letter","title":"Second stranger","text":"Hello?","choices":[{"label":"Yes","steps":[]},{"label":"No","steps":[{"do":"letter","title":"Nobody answered","text":"So they left."}]}]}""")));
        yield return Planned("second stranger plan");
        yield return Until("second stranger", () => Find_("Second stranger") != null);
        ((ChoiceLetter_Recipe)Find_("Second stranger")).disappearAtTick = Now + 100;
        yield return Until("timeout", () => Find.WindowStack.IsOpen<Dialog_NodeTreeWithFactionInfo>());
        var refusal = ((ChoiceLetter_Recipe)Find_("Second stranger")).Choices.ElementAt(1);
        Check(!refusal.disabled, "the game insists on an answer, and refusing is possible");
        refusal.action();
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        Check(Find_("Second stranger") == null && Find_("Nobody answered") != null, "refusing has its consequence");

        // A plan that stays wrong falls back to a normal event
        Answer(Plan(Beat("Nonsense", 0, """{"do":"nonsense"}""")));
        Answer(Plan(Beat("Nonsense", 0, """{"do":"nonsense"}""")));
        yield return Planned("nonsense twice");
        Check(D.happenings.Count > 0 && D.happenings.All(h => h.title != "Nonsense"), $"a normal event replaces a useless plan: {D.happenings.Select(h => h.title).ToCommaList()}");
        D.happenings.Clear();

        // The window, while all is well
        shooting = true;
        D.memory.chronicle = "Day 0: Three strangers crashed here and dug in.\nDay 2: The colony paid a stranger who had nothing, and was thanked for it.";
        D.happenings.Add(new Happening { id = 900, title = "The stranger's friends", why = "They heard the colony is generous.", dueTick = Now + 20000, steps = "[]" });
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlopB"));
        yield return Frames(40);
        ScreenshotTaker.TakeNonSteamShot("window-decisions");
        yield return Frames(20);
        foreach (string page in new[] { "Story", "Planned" })
        {
            var window = DefDatabase<MainButtonDef>.GetNamed("RimSlopB").TabWindow;
            var field = AccessTools.Field(typeof(MainTabWindow_RimSlop), "page");
            field.SetValue(window, Enum.Parse(field.FieldType, page));
            yield return Frames(40);
            ScreenshotTaker.TakeNonSteamShot("window-" + page.ToLowerInvariant());
            yield return Frames(20);
        }
        Find.MainTabsRoot.EscapeCurrentTab();
        shooting = false;
        D.happenings.Clear();

        // The AI is unavailable, in every way we know
        foreach (string trouble in new[] { "garbage", "crash", "login", "[1,2]", "{\"plan\":\"no\"}", "sleep" })
        {
            ClaudeCli.TimeoutSeconds = trouble == "sleep" ? 3 : 150;
            Answer(trouble);
            if (trouble.StartsWith('{')) Answer(trouble);
            int before = D.memory.decisions.Count(line => line.text.StartsWith("No plan"));
            float started = Time.realtimeSinceStartup;
            int frames = Time.frameCount;
            D.PlanNow();
            yield return Until($"trouble: {trouble}", () => !D.Thinking && D.memory.decisions.Count(line => line.text.StartsWith("No plan")) > before);
            Check(D.LastError != null, $"{trouble}: {D.LastError} ({(Time.frameCount - frames) / (Time.realtimeSinceStartup - started):0} frames per second meanwhile)");
        }
        ClaudeCli.TimeoutSeconds = 150;
        Check(!D.FallbackActive, "the running plan carries on until it ends");
        D.rolls.Add(new Roll { id = 901, kind = RollKind.Inspiration, pawn = people.Count > 2 ? Colony.FindColonist(Colony.Name(people[2])) : bob, firstTick = Now });
        AccessTools.Field(typeof(Director), "planUntilTick").SetValue(D, Now - 1);
        AccessTools.Field(typeof(Director), "retryAt").SetValue(D, Time.realtimeSinceStartup + 600f);
        yield return Ticks(200);
        Check(D.FallbackActive && D.rolls.Count == 0, "Cassandra stands in and waiting rolls are let go");
        Check(Rolls.Allow(RollKind.Party, map, _ => { }), "the game's own dice are free");
        var stand = (StorytellerComp_RimSlop)Find.Storyteller.storytellerComps.First(c => c is StorytellerComp_RimSlop);
        int today = Now;
        var made = new List<string>();
        for (int i = 0; i < 60 * 40; i++)
        {
            Find.TickManager.DebugSetTicksGame(today - today % 1000 + 60000 * 12 + i * 1000);
            foreach (var target in Find.Storyteller.AllIncidentTargets.ToList()) made.AddRange(stand.MakeIntervalIncidents(target).Select(f => f.def.defName));
        }
        Find.TickManager.DebugSetTicksGame(today);
        Check(made.Count > 10, $"Cassandra makes events: {made.Count} in 40 days, such as {made.Distinct().Take(8).ToCommaList()}");
        shooting = true;
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlopB"));
        yield return Frames(40);
        ScreenshotTaker.TakeNonSteamShot("window-standin");
        yield return Frames(20);
        Find.MainTabsRoot.EscapeCurrentTab();
        shooting = false;

        // Recovery, then the call limit
        yield return Planned("recovery");
        yield return Ticks(200);
        Check(!D.FallbackActive && D.memory.decisions.Any(line => line.text.Contains("back in charge")), "Claude is back in charge");
        // Someone dies while stories about them are open
        var victim = Colony.Colonists.Last(p => p != ann);
        string lost = Colony.Name(victim);
        Answer(Plan(
            Beat("Open question", 0, $$"""{"do":"letter","title":"A drawing","text":"{{lost}} drew something.","choices":[{"label":"Look","steps":[]},{"label":"No","steps":[]}]}""")
            + "," + Beat("Only about them", 30, $$"""{"do":"delay","hours":1},{"do":"inspiration","who":"{{lost}}"},{"do":"letter","title":"Happy","text":"Look at {{lost}}'s work."}""")
            + "," + Beat("A paid gift", 30, $$"""{"do":"letter","title":"For {{lost}}","text":"Enjoy."},{"do":"items","name":"Steel","amount":5}""")));
        yield return Planned("plans about a colonist");
        yield return Until("a drawing", () => Find_("A drawing") != null);
        victim.Kill(null);
        Check(Find_("A drawing") == null && !D.happenings.Any(h => h.title == "Only about them"), "stories about the dead are withdrawn");
        Check(D.happenings.FirstOrDefault(h => h.title == "A paid gift")?.steps is { } gift && gift.Contains("Steel") && !gift.Contains(lost), "but the gift still comes");
        D.happenings.Clear();

        int limit = S.callsPerDay, asked = Requests;
        S.callsPerDay = S.CallsToday;
        D.PlanNow();
        yield return Ticks(600);
        Check(Requests == asked && !D.FallbackActive, "no call beyond the limit");
        AccessTools.Field(typeof(Director), "planUntilTick").SetValue(D, Now - 1);
        yield return Ticks(200);
        Check(D.FallbackActive, "Cassandra stands in at the limit");
        S.callsPerDay = limit;

        // The other screens
        shooting = true;
        Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        yield return Frames(60);
        ScreenshotTaker.TakeNonSteamShot("storyteller");
        yield return Frames(20);
        Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
        shooting = false;

        // Another storyteller: we keep out of everything
        Find.Storyteller.def = StorytellerDefOf.Cassandra;
        Find.Storyteller.Notify_DefChanged();
        Check(Director.Active == null && Rolls.Allow(RollKind.Party, map, _ => { }), "silent under another storyteller");
        yield return Ticks(300);
    }

    // Lets the real Claude run the colony for a few plans. Costs one to four calls per plan.
    private static IEnumerator<Func<bool>> RealScript()
    {
        S.planEveryDays = 1f;
        S.callsPerDay = 9;
        int Plans() => D.memory.decisions.Count(line => line.text.StartsWith("New plan"));
        for (int plan = 1; plan <= 3; plan++)
        {
            int wanted = plan;
            yield return Until($"plan {plan}", () => Plans() >= wanted || S.LimitReached && !D.Thinking);
            Report.AppendLine($"--- day {Now / 60000f:0.0}, notes: {D.memory.notes}");
            foreach (var h in D.happenings) Report.AppendLine($"    in {(h.dueTick - Now) / 2500f:0.0} h: {h.title} ({h.why}) {h.steps}");
            Report.AppendLine($"    weather: {D.weather.Select(w => w.name).ToCommaList()}");
        }
        Check(Plans() >= 3, $"three real plans, got {Plans()}");
        yield return Ticks(40000);
        foreach (var letter in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>()) Report.AppendLine($"letter: {letter.Label.RawText}: {letter.Text.RawText.Replace("\n", " ")}");
        foreach (var line in D.memory.decisions) Report.AppendLine(line.ToString());
        Report.AppendLine("chronicle: " + D.memory.chronicle);
        shooting = true;
        var choice = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Recipe>().FirstOrDefault()
            ?? Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().FirstOrDefault();
        choice?.OpenLetter();
        yield return Frames(40);
        ScreenshotTaker.TakeNonSteamShot("real-letter");
        yield return Frames(20);
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlopB"));
        yield return Frames(40);
        ScreenshotTaker.TakeNonSteamShot("real-window");
        yield return Frames(20);
    }
}
#endif
