#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimSlop;

// Debug builds only. test.ps1 starts the game with -rimsloptest and reads selftest.txt from the save folder.
// -rimslopfake=<exe> is the stand-in for Claude Code. -rimsloplive=<days> plays that many days with the real one instead.
public class SelfTest(Game game) : GameComponent
{
    private static readonly string[] Args = Environment.GetCommandLineArgs();
    private static readonly bool Enabled = Args.Contains("-rimsloptest");
    private static readonly string LiveDays = Arg("-rimsloplive=");
    private static readonly List<string> results = [];
    private static readonly List<string> prompts = [];
    private static readonly Queue<Func<string>> answers = new();
    private static IEnumerator<Func<bool>> script; // static, because loading a save replaces this component
    private static Func<bool> waitFor;
    private static float waitUntil;
    private readonly Game game = game;

    private static string Arg(string start) => Args.FirstOrDefault(arg => arg.StartsWith(start))?[start.Length..];
    private static string Folder => GenFilePaths.SaveDataFolderPath;
    private static Director D => Director.Current;
    private static Settings S => RimSlopMod.Settings;
    private static int Now => Find.TickManager.TicksGame;

    public override void StartedNewGame()
    {
        if (!Enabled || script != null) return;
        game.storyteller.def = StorytellerComp_RimSlop.Def;
        game.storyteller.Notify_DefChanged();
        Check("the mod loaded and a colony started", true);
        script = LiveDays == null ? Script() : Live(float.Parse(LiveDays));
    }

    public override void GameComponentUpdate()
    {
        if (script == null || Find.CurrentMap == null) return;
        try
        {
            if (waitFor != null)
            {
                if (!waitFor())
                {
                    if (Time.realtimeSinceStartup > waitUntil) throw new Exception($"waited too long at tick {Now}, speed {Find.TickManager.CurTimeSpeed}, windows: {string.Join(", ", Find.WindowStack.Windows.Select(window => window.GetType().Name))}");
                    return;
                }
                waitFor = null;
            }
            if (script.MoveNext())
            {
                waitFor = script.Current;
                waitUntil = Time.realtimeSinceStartup + (LiveDays == null ? 180 : 900);
                return;
            }
        }
        catch (Exception e) { Check($"finished without error: {e}", false); }
        Finish();
    }

    private static void Finish()
    {
        script = null;
        var errors = Log.Messages.Where(message => message.type == LogMessageType.Error).Select(message => message.text).ToList();
        Check($"no errors in the log ({errors.Count}) {errors.FirstOrDefault()}", errors.Count == 0);
        bool ok = results.All(line => line.StartsWith("ok"));
        File.WriteAllText(Path.Combine(Folder, "selftest.txt"), $"{(ok ? "PASS" : "FAIL")}\n{string.Join("\n", results)}\n");
        File.WriteAllText(Path.Combine(Folder, "prompts.txt"), string.Join("\n\n=====================\n\n", prompts));
        Root.Shutdown();
    }

    private static void Check(string what, bool ok)
    {
        results.Add($"{(ok ? "ok  " : "FAIL")} {what}");
        File.WriteAllLines(Path.Combine(Folder, "progress.txt"), results);
    }

    // ---- Waiting ----

    private static Func<bool> Frames(int count)
    {
        int end = Time.frameCount + count;
        return () => { Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; return Time.frameCount >= end; };
    }

    private static Func<bool> Hours(float hours) => Until(null, Now + (int)(hours * Director.Hour));
    private static Func<bool> Until(Func<bool> condition, int tick = int.MaxValue) => () =>
    {
        bool done = Now >= tick || condition != null && condition();
        Find.TickManager.CurTimeSpeed = done ? TimeSpeed.Paused : TimeSpeed.Ultrafast;
        return done;
    };

    private static void Shot(string name) => ScreenshotTaker.TakeNonSteamShot(name);

    // ---- The fake AI ----

    private static string Fake(string prompt)
    {
        prompts.Add(prompt);
        return answers.Count > 0 ? answers.Dequeue()() : Empty;
    }

    private const string Empty = """{"schedule":[],"chronicle":"","notes":"","comment":""}""";
    private static void Say(string json) => answers.Enqueue(() => json);

    // Asks for a plan now and waits until the answers were used.
    private static Func<bool> PlanRound()
    {
        D.PlanNow();
        int before = D.LastPlanTick, calls = D.totalCalls;
        return Until(() => (D.LastPlanTick != before || D.lastError != null && D.totalCalls > calls) && !D.Thinking);
    }

    // ---- Stand-ins for events from other, broken mods ----

    private class Throws : IncidentWorker
    {
        protected override bool TryExecuteWorker(IncidentParms parms) => throw new Exception("a broken mod event");
    }

    private class CheckThrows : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms) => throw new Exception("a broken mod check");
    }

    private static void AddDef(string name, Type worker, float chance)
    {
        var def = new IncidentDef
        {
            defName = name, label = name, workerClass = worker, category = IncidentCategoryDefOf.Misc, targetTags = [IncidentTargetTagDefOf.Map_PlayerHome], baseChance = chance,
        };
        def.ResolveDefNameHash(); // without it, all made-up defs count as equal
        DefDatabase<IncidentDef>.Add(def);
    }

    private static bool LetterThere(string label) => Find.LetterStack.LettersListForReading.Any(letter => letter.Label.RawText == label);
    private static int Silver => Names.Home.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(thing => thing.stackCount);
    private static bool Logged(string part) => D.log.Any(entry => entry.text.Contains(part));

    private static void Upset(Pawn who)
    {
        who.needs.mood.CurLevel = 0.01f;
        foreach (string field in new[] { "ticksBelowExtreme", "ticksBelowMajor", "ticksBelowMinor" }) Traverse.Create(who.mindState.mentalBreaker).Field(field).SetValue(3000);
        if (!who.Awake()) who.jobs.EndCurrentJob(JobCondition.InterruptForced);
    }

    private static void SkipTo(int day)
    {
        Find.TickManager.DebugSetTicksGame(day * Director.Day);
        // Otherwise the game stops to ask for these names.
        Faction.OfPlayer.Name = "Ashfield People";
        var home = (RimWorld.Planet.Settlement)Names.Home.Parent;
        home.Name = "Ashfield";
        home.namedByPlayer = true;
    }

    private static Pawn NewPerson(Faction faction)
    {
        var person = PawnGenerator.GeneratePawn(PawnKindDefOf.Villager, faction);
        GenSpawn.Spawn(person, CellFinder.RandomClosewalkCellNear(Names.Colonists[0].Position, Names.Home, 6), Names.Home);
        return person;
    }

    private static IEnumerator<Func<bool>> Script()
    {
        Claude.Fake = Fake;
        S.callsPerHour = 1000;
        S.callTimes.Clear();
        AddDef("Test_Throws", typeof(Throws), 1);
        AddDef("Test_CheckThrows", typeof(CheckThrows), 1);
        AddDef("Test_StartedByItsMod", typeof(Throws), 0);
        yield return Frames(60);
        string anna = Names.Of(Names.Colonists[0]), ben = Names.Of(Names.Colonists[1]);
        string friend = Names.Of(Names.Factions.First(faction => !faction.def.permanentEnemy));

        // 1. Lookups, a bad plan, its repair, and the first events.
        Say($$"""{"lookups":[{"kind":"colonist","query":"{{anna}}"},{"kind":"events","query":"Misc pod"},{"kind":"items","query":"medicine"},{"kind":"faction","query":"nobody"}]}""");
        string recipe = $$$"""
            {"hours":1,"why":"the first test","steps":[
              {"do":"letter","title":"A {0} stranger <color=red>calls</color>","text":"They ask for help. {BASETEXT} (*Name)x(/Name)","tone":"neutral","choices":[
                {"label":"Give them silver","costItem":"Silver","costCount":10,"steps":[
                  {"do":"mood","target":"everyone","title":"helped a stranger","amount":50,"hours":24},
                  {"do":"relations","target":"{{{friend}}}","amount":12},
                  {"do":"wait","hours":2},
                  {"do":"items","name":"MealSimple","amount":12,"title":"A thank you","text":"Pods with warm food."}]},
                {"label":"Send them away","steps":[]}]}]}
            """;
        Say($$"""
            {"schedule":[{{recipe}},
              {"hours":2,"why":"x","steps":[{"do":"event","name":"NoSuchEvent"}]},
              {"hours":3,"why":"x","steps":[{"do":"illness","name":"Flu","target":"Nobody"}]},
              {"hours":3,"why":"x","steps":[{"do":"items","name":"Silver","amount":999999},{"do":"summon_dragon"}]}],
             "chronicle":"","notes":"","comment":""}
            """);
        Say($$"""
            {"schedule":[{{recipe}},
              {"hours":1,"why":"a gift","steps":[{"do":"event","name":"ResourcePodCrash","title":"Falling {gift}","text":"Something burns in the sky."},{"do":"event","name":"FarmAnimalsWanderIn","title":"Strays","text":"Hooves in the mud."}]},
              {"hours":1,"why":"breaks","steps":[{"do":"event","name":"Test_Throws"},{"do":"items","name":"WoodLog","amount":5,"title":"After the broken event","text":"Still here."}]},
              {"hours":4,"why":"still wrong","steps":[{"do":"event","name":"NoSuchEvent"}]}],
             "chronicle":"Three people crashed here.","notes":"The stranger may return.","comment":"Let us begin."}
            """);
        yield return PlanRound();
        Check("three rounds: lookups, bad plan, repaired plan", prompts.Count == 3);
        Check("lookups answered from the live game", prompts[1].Contains("Possible mental breaks") && prompts[1].Contains("MedicineIndustrial") && prompts[1].Contains("no such faction"));
        Check("checker errors sent back", prompts[2].Contains("NoSuchEvent") && prompts[2].Contains("summon_dragon") && prompts[2].Contains("Nobody"));
        Check("events read from loaded defs", prompts[0].Contains("Test_Throws") && prompts[0].Contains("ResourcePodCrash"));
        Check("events with chance 0 left out", !prompts[0].Contains("Test_StartedByItsMod"));
        Check("an event whose own check throws is left out", !prompts[0].Contains("Test_CheckThrows"));
        Check("our removed timers are offered to the AI", D.Catalog.entries.ContainsKey("OrbitalTraderArrival") && !D.Catalog.entries.ContainsKey("GiveQuest_EndGame_ShipEscape"));
        Check($"briefing stays small ({prompts[0].Length} characters)", prompts[0].Length < 40000);
        Check($"four things scheduled, one of them a replacement ({D.scheduled.Count})", D.scheduled.Count == 4 && D.scheduled.Any(item => item.why.Contains("did not pass")));
        Check("chronicle and notes kept", D.chronicle.StartsWith("Three people") && D.notes.Contains("stranger"));

        // 2. They run, a broken event hurts nobody, and markup in AI text is harmless.
        yield return Hours(1.2f);
        const string letterTitle = "A (0) stranger calls";
        var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().FirstOrDefault();
        Check($"letter with choices arrived, markup removed ({letter?.Label.RawText})", letter?.Label.RawText == letterTitle && !letter.Text.RawText.Contains("{") && !letter.Text.RawText.Contains("(*"));
        Check("normal event fired with the AI's letter", LetterThere("Falling (gift)"));
        string strays = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().FirstOrDefault(one => one.Label.RawText == "Strays")?.Text.RawText;
        Check($"the AI's words come first, then the game's own ({strays})", strays?.StartsWith("Hooves in the mud.\n\n") == true && strays.Length > 40 && !strays.Contains("BASETEXT"));
        Check("the step after a throwing event still ran", LetterThere("After the broken event") && Catalog.Broken.Any(def => def.defName == "Test_Throws"));
        if (letter == null) yield break;
        letter.OpenLetter();
        yield return Frames(40);
        Shot("letter");
        yield return Frames(20);
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);

        // 3. Save and load in the middle of the story.
        int scheduled = D.scheduled.Count, logged = D.log.Count, due = D.scheduled[0].dueTick;
        GameDataSaveLoader.SaveGame("rimslop");
        D.chronicle = "lost";
        GameDataSaveLoader.LoadGame("rimslop");
        yield return () => Verse.Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting && Find.CurrentMap != null && D != null;
        yield return Frames(30);
        Check("schedule, memory and chronicle survive saving and loading", D.scheduled.Count == scheduled && D.scheduled[0].dueTick == due && D.log.Count >= logged && D.chronicle.StartsWith("Three people"));
        letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().FirstOrDefault();
        Check("the open letter survives with its choices", letter != null && letter.Choices.Count() == 3);
        if (letter == null) yield break;

        // 4. Choosing: price, mood, relations and a consequence later.
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, Names.Home.zoneManager);
        Names.Home.zoneManager.RegisterZone(zone);
        var spot = CellFinder.RandomClosewalkCellNear(Names.Colonists[0].Position, Names.Home, 8, cell => cell.GetZone(Names.Home) == null && cell.GetFirstItem(Names.Home) == null && cell.GetEdifice(Names.Home) == null);
        zone.AddCell(spot);
        var pay = ThingMaker.MakeThing(ThingDefOf.Silver);
        pay.stackCount = 50;
        GenSpawn.Spawn(pay, spot, Names.Home);
        int silver = Silver, goodwill = Names.Named(Names.Factions, friend, Names.Of).PlayerGoodwill;
        Traverse.Create(letter.Choices.First()).Field("action").GetValue<Action>()();
        var mood = Names.Colonists[0].needs.mood.thoughts.memories.Memories.OfType<Thought_Story>().FirstOrDefault();
        Check($"the price was paid ({silver} to {Silver})", Silver == silver - 10);
        Check($"mood changed and was limited ({mood?.LabelCap} {mood?.MoodOffset()})", mood?.LabelCap == "Helped a stranger" && mood.MoodOffset() == 12);
        Check("relations changed", Names.Named(Names.Factions, friend, Names.Of).PlayerGoodwill > goodwill);
        Check("the later consequence is scheduled", D.scheduled.Any(item => item.followUp));
        yield return Hours(2.3f);
        Check("the later consequence arrived", LetterThere("A thank you"));

        // 5. Mental breaks: held, dropped, and the game's own roll after two days.
        var pawn = Names.Colonists[0];
        Upset(pawn);
        bool broke = pawn.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak();
        var item1 = D.held.FirstOrDefault(item => item.kind == "mental_break");
        Check($"a mental break is held for the AI ({item1?.about})", !broke && !pawn.InMentalState && item1 != null && item1.deadline - Now == 2 * Director.Day);
        if (item1 == null) yield break;
        Say($$"""{"schedule":[],"held":[{"id":{{item1.id}},"decision":"drop"}],"chronicle":"","notes":"","comment":""}""");
        yield return PlanRound();
        Check("the AI saw it and dropped it", prompts[^1].Contains(item1.about) && D.held.All(item => item.id != item1.id));
        Upset(pawn);
        Check("dropping works for two days", !pawn.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak() && !pawn.InMentalState);
        var holds = Traverse.Create(D).Field("breakHolds").GetValue<Dictionary<int, int>>();
        holds[pawn.thingIDNumber] = Now - Director.BreakHoldTicks;
        Upset(pawn);
        Check("after two days the game's own roll takes over", pawn.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak());
        Check("the two days start fresh after a break", !holds.ContainsKey(pawn.thingIDNumber));
        pawn.mindState.mentalStateHandler.CurState?.RecoverFromState();

        // A change: the AI answers with something else. The random break may have made the first one catatonic or leave the colony.
        var fit = Names.Colonists.Where(one => !one.Downed && !one.InMentalState).ToList();
        pawn = fit[0];
        var second = fit[1];
        Upset(second);
        second.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak();
        var item2 = D.held.FirstOrDefault(item => item.kind == "mental_break");
        Check("a second colonist's break is held", item2 != null);
        if (item2 == null) yield break;
        Say($$"""{"schedule":[],"held":[{"id":{{item2.id}},"decision":"change","hours":0,"steps":[{"do":"letter","title":"A quiet talk","text":"{{ben}} sits down instead of breaking."}]}],"chronicle":"","notes":"","comment":""}""");
        yield return PlanRound();
        yield return Hours(0.3f);
        Check("the AI changed the break into a letter", LetterThere("A quiet talk") && D.held.All(item => item.id != item2.id));
        foreach (var one in Names.Colonists) one.needs.mood.CurLevel = 0.6f;

        // 6. Weather and the other rolls.
        var map = Names.Home;
        var before = map.weatherManager.curWeather;
        map.weatherManager.curWeatherAge = 999999;
        yield return Hours(0.2f);
        var weather = D.held.FirstOrDefault(item => item.kind == "weather");
        Check($"weather is held ({weather?.about})", weather != null && map.weatherManager.curWeather == before);
        var other = Names.Weathers(map).First(def => def != before);
        if (weather != null) Say($$"""{"schedule":[],"held":[{"id":{{weather.id}},"decision":"change","hours":0,"steps":[{"do":"weather","name":"{{other.defName}}","hours":10}]}],"chronicle":"","notes":"","comment":""}""");
        yield return PlanRound();
        yield return Hours(0.3f);
        Check($"the AI chose the weather ({other.defName})", map.weatherManager.curWeather == other);

        pawn.needs.mood.CurLevel = 1;
        for (int i = 0; i < 200000 && D.held.All(item => item.kind != "inspiration"); i++) Traverse.Create(pawn.mindState.inspirationHandler).Method("CheckStartRandomInspiration").GetValue();
        Check($"an inspiration is held ({Names.Of(pawn)}, colonist {pawn.IsFreeColonist}, state {pawn.MentalStateDef}, {pawn.Inspiration?.def})", D.held.Any(item => item.kind == "inspiration") && !pawn.Inspired);
        // Two new people, because the random colonists may be too young or too peaceful.
        Pawn fighter = null, rival = null;
        while (fighter == null || !fighter.interactions.SocialFightPossible(rival))
        {
            fighter?.Destroy();
            rival?.Destroy();
            fighter = NewPerson(Faction.OfPlayer);
            rival = NewPerson(Faction.OfPlayer);
        }
        for (int i = 0; i < 20000 && D.held.All(item => item.kind != "social_fight"); i++) fighter.interactions.CheckSocialFightStart(InteractionDefOf.Insult, rival);
        Check($"a social fight is held (chance {fighter.interactions.SocialFightChance(InteractionDefOf.Insult, rival)})", D.held.Any(item => item.kind == "social_fight") && !fighter.InMentalState);
        fighter.Destroy();
        rival.Destroy();

        var prisoner = NewPerson(null);
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        PrisonBreakUtility.StartPrisonBreak(prisoner);
        Check("a prison break is held", D.held.Any(item => item.kind == "prison_break") && !PrisonBreakUtility.IsPrisonBreaking(prisoner));
        SlaveRebellionUtility.StartSlaveRebellion(prisoner);
        Check("a slave rebellion is held", D.held.Any(item => item.kind == "slave_rebellion"));

        var stove = (ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("ElectricStove"));
        stove.SetFaction(Faction.OfPlayer);
        GenPlace.TryPlaceThing(stove, CellFinder.RandomClosewalkCellNear(pawn.Position, map, 12), map, ThingPlaceMode.Near);
        var machine = stove.GetComp<CompBreakdownable>();
        HoldBreakdown.Rolling = true;
        machine.DoBreakdown();
        HoldBreakdown.Rolling = false;
        var breakdown = D.held.FirstOrDefault(item => item.kind == "breakdown");
        Check("a breakdown is held", breakdown != null && !machine.BrokenDown);
        if (breakdown != null) breakdown.deadline = Now;
        yield return Hours(0.3f);
        Check("a held roll nobody decided on happens at its deadline", machine.BrokenDown);
        D.held.Clear();

        // 7. The pages of the Story tab.
        S.showPlans = true;
        Say($$"""{"schedule":[{"hours":20,"why":"The stranger keeps their promise.","steps":[{"do":"event","name":"TraderCaravanArrival","title":"Old debts","text":"x"}]}],"chronicle":"","notes":"","comment":"The wind is turning."}""");
        yield return PlanRound();
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlopC_Story"));
        var pages = Traverse.Create(typeof(MainTabWindow_Story)).Field("page");
        for (int i = 0; i < 3; i++)
        {
            pages.SetValue(Enum.ToObject(typeof(MainTabWindow_Story).GetNestedType("Page", AccessTools.all), i));
            yield return Frames(30);
            Shot("tab" + i);
            yield return Frames(20);
        }
        pages.SetValue(Enum.ToObject(typeof(MainTabWindow_Story).GetNestedType("Page", AccessTools.all), 0));
        Find.MainTabsRoot.EscapeCurrentTab();
        S.showPlans = false;

        // 8. Bad answers: the second one in a row brings in the normal storyteller, a good one brings the AI back.
        D.Hold("gathering", "a test", new Step { @do = "wait" }, 24);
        answers.Enqueue(() => "not JSON");
        yield return PlanRound();
        Check($"one failure is only retried ({D.lastError})", D.InCharge && D.lastError != null);
        answers.Enqueue(() => throw new Exception("the AI fell over"));
        yield return PlanAgain();
        Check("two failures: the normal storyteller takes over", !D.InCharge && D.Status.Contains("Cassandra"));
        yield return Hours(0.3f);
        Check("held rolls are let go", D.held.Count == 0);
        Upset(pawn);
        Check("mental breaks are the game's again", pawn.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak());
        pawn.mindState.mentalStateHandler.CurState?.RecoverFromState();
        var comp = Find.Storyteller.storytellerComps.OfType<StorytellerComp_RimSlop>().Single();
        int found = 0;
        for (int i = 0; i < 6000 && found == 0; i++) found += comp.MakeIntervalIncidents(map).Count() + comp.MakeIntervalIncidents(Find.World).Count();
        var endings = Traverse.Create(comp).Property("Fallback").GetValue<List<StorytellerComp>>();
        Check($"the normal storyteller makes events ({found})", found > 0);
        Check("the endings don't run twice", endings.All(one => one is not StorytellerComp_SingleOnceFixed and not StorytellerComp_RefiringUniqueQuest and not StorytellerComp_DeepDrillInfestation));
        yield return PlanRound();
        Check("a good answer puts the AI back in charge", D.InCharge && D.lastError == null);
        Check("then the normal storyteller is silent", !comp.MakeIntervalIncidents(map).Any());

        // 9. The real process handling, with a stand-in program.
        Claude.Fake = null;
        S.claudePath = Arg("-rimslopfake=");
        foreach (var (model, expected) in new[] { ("garbage", "could not be read"), ("limit", "session limit"), ("crash", "something broke"), ("hang", "did not answer") })
        {
            S.model = model;
            Claude.TimeoutSeconds = model == "hang" ? 3 : 30;
            Traverse.Create(D).Field("failures").SetValue(0);
            yield return PlanAgain();
            Check($"{model}: {D.lastError}", D.lastError?.Contains(expected) == true);
        }
        float killed = Time.realtimeSinceStartup;
        yield return () => Time.realtimeSinceStartup > killed + 5 || !System.Diagnostics.Process.GetProcessesByName("FakeClaude").Any();
        Check("a hanging program is stopped", !System.Diagnostics.Process.GetProcessesByName("FakeClaude").Any());
        S.claudePath = "C:\\nowhere\\claude.exe";
        yield return PlanAgain();
        Check($"missing program: {D.lastError}", D.lastError?.Contains("not found") == true);
        S.claudePath = Arg("-rimslopfake=");
        S.model = "sonnet";
        yield return PlanRound();
        Check($"a working program ({D.comment})", D.comment == "tools off: True, colony: True");

        // 10. The call limit.
        S.callsPerHour = S.CallsLastHour;
        D.PlanNow();
        int calls = D.totalCalls;
        yield return Hours(0.5f);
        Check($"at the limit no calls are made and the normal storyteller runs ({D.Status})", D.totalCalls == calls && !D.InCharge && D.Status.Contains("limit"));
        S.callsPerHour = 1000;
        yield return PlanRound();
        Check("after that the AI returns", D.InCharge);

        // 11. A letter nobody answers.
        Claude.Fake = Fake;
        Say("""{"schedule":[{"hours":0,"why":"x","steps":[{"do":"letter","title":"Ignore me","text":"x","choices":[{"label":"a","steps":[]},{"label":"last one","steps":[{"do":"mood","target":"everyone","title":"it was ignored","amount":-2}]}]}]}],"chronicle":"","notes":"","comment":""}""");
        yield return PlanRound();
        yield return Hours(0.2f);
        letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().FirstOrDefault();
        letter?.StartTimeout(60);
        yield return Until(() => Find.WindowStack.IsOpen<Dialog_NodeTreeWithFactionInfo>());
        Check("after a day the letter opens by itself and can't be postponed again", letter != null && letter.Choices.Count() == 3 && letter.Choices.Last().disabled);
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        if (letter != null) Find.LetterStack.RemoveLetter(letter);
        Check("a letter that goes away without an answer takes its last choice", Logged("with: last one") && second.needs.mood.thoughts.memories.Memories.OfType<Thought_Story>().Any(thought => thought.label == "it was ignored"));

        // 12. A death is remembered and brings a new plan soon.
        second.Kill(null);
        Check($"a death is a milestone ({string.Join("; ", D.milestones)})", D.milestones.Any(line => line.Contains($"{Names.Of(second)} died")));
        Check("a death brings the next plan forward", D.NextPlanTick <= D.LastPlanTick + 7 * Director.Hour);

        // 13. A raid and a quest, later in the game. Two raids close together are refused.
        foreach (var old in Find.LetterStack.LettersListForReading.ToList()) Find.LetterStack.RemoveLetter(old);
        SkipTo(20);
        yield return PlanRound(); // to see what is possible now
        string questName = D.Catalog.Available.First(entry => entry.def is QuestScriptDef).Name;
        string enemyFaction = Names.Of(Names.Factions.First(faction => faction.HostileTo(Faction.OfPlayer)));
        string raid = """{"hours":0,"why":"x","steps":[{"do":"event","name":"RaidEnemy","amount":0.5,"title":"They come at dusk","text":"Torches on the ridge."}]}""";
        Say($$"""{"schedule":[{{raid}},{"hours":9,"why":"x","steps":[{"do":"event","name":"RaidEnemy"}]},{"hours":1,"why":"x","steps":[{"do":"event","name":"VisitorGroup","target":"{{enemyFaction}}"}]}],"chronicle":"","notes":"","comment":""}""");
        Say($$"""{"schedule":[{{raid}},{"hours":0.1,"why":"x","steps":[{"do":"quest","name":"{{questName}}","title":"An offer","text":"A voice on the radio."}]}],"chronicle":"","notes":"","comment":""}""");
        int quests = Find.QuestManager.QuestsListForReading.Count;
        yield return PlanRound();
        Check("two big threats close together are refused", prompts[^1].Contains("too close to another big threat"));
        Check("enemies can't come as visitors", prompts[^1].Contains("not a faction that would do this"));
        yield return Until(() => LetterThere("They come at dusk"), Now + Director.Hour);
        var raiders = Names.Home.mapPawns.AllPawnsSpawned.Where(enemy => enemy.HostileTo(Faction.OfPlayer) && !enemy.IsPrisoner).ToList();
        Check($"a raid came ({raiders.Count} raiders; {string.Join(" / ", D.log.TakeLast(3).Select(entry => entry.text))})", LetterThere("They come at dusk") && raiders.Count > 0);
        Find.LetterStack.LettersListForReading.FirstOrDefault(one => one.Label.RawText == "They come at dusk")?.OpenLetter();
        yield return Frames(40);
        Shot("raid");
        yield return Frames(20);
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        foreach (var enemy in raiders) enemy.Destroy();
        yield return Hours(0.5f);
        Check($"a quest was offered ({questName})", LetterThere("An offer") && Find.QuestManager.QuestsListForReading.Count > quests);

        // 14. Run a few days to see that nothing piles up, then save and load once more.
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        yield return Hours(30);
        GameDataSaveLoader.SaveGame("rimslop");
        GameDataSaveLoader.LoadGame("rimslop");
        yield return () => Verse.Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting && Find.CurrentMap != null && D != null;
        yield return Frames(60);
        Check("a second save and load works", D.InCharge && D.log.Count > logged);
        Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        yield return Frames(40);
        Shot("storyteller");
        yield return Frames(20);
    }

    private static Func<bool> PlanAgain()
    {
        Traverse.Create(D).Field("retryAt").SetValue(0f);
        Traverse.Create(D).Field("nextPlanTick").SetValue(Now);
        int calls = D.totalCalls;
        return Until(() => D.totalCalls > calls && !D.Thinking);
    }

    // ---- With the real Claude ----

    private static IEnumerator<Func<bool>> Live(float days)
    {
        S.model = Arg("-rimslopmodel=") ?? "sonnet";
        S.callsPerHour = int.Parse(Arg("-rimslopcalls=") ?? "10");
        S.showPlans = true;
        yield return Frames(60);
        if (Args.Contains("-rimsloplate")) // a colony the game sends real threats to, with someone about to break
        {
            SkipTo(20);
            for (int i = 0; i < 3; i++) NewPerson(Faction.OfPlayer);
            Upset(Names.Colonists[0]);
            Names.Colonists[0].mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak();
        }
        int calls = -1, shots = 0;
        var seen = new HashSet<int>();
        int end = Now + (int)(days * Director.Day);
        D.PlanNow();
        while (Now < end)
        {
            yield return Until(() => D.totalCalls != calls && !D.Thinking || Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().Any(one => !seen.Contains(one.ID)), end);
            if (D.totalCalls != calls && !D.Thinking)
            {
                calls = D.totalCalls;
                string transcript = Traverse.Create(D).Field("transcript").GetValue<string>();
                prompts.Add($"DAY {GenDate.DaysPassedFloat:0.0}, {calls} calls, error: {D.lastError}\n{transcript}\n\nPLANNED:\n{string.Join("\n", D.scheduled.Select(item => $"{(item.dueTick - Now) / 2500f:0.0}h: {item.why}\n{item.steps}"))}" +
                    $"\n\nCHRONICLE: {D.chronicle}\nNOTES: {D.notes}\nCOMMENT: {D.comment}");
                File.WriteAllText(Path.Combine(Folder, "live.txt"), string.Join("\n\n=====================\n\n", prompts));
                Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlopC_Story"));
                yield return Frames(30);
                Shot("live_tab" + shots++);
                yield return Frames(20);
                Find.MainTabsRoot.EscapeCurrentTab();
            }
            foreach (var letter in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().Where(one => seen.Add(one.ID)).ToList())
            {
                letter.OpenLetter();
                yield return Frames(30);
                Shot("live_letter" + shots++);
                yield return Frames(20);
                Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
                Traverse.Create(letter.Choices.First(option => !option.disabled)).Field("action").GetValue<Action>()();
            }
        }
        prompts.Add(string.Join("\n", D.log.Select(entry => $"{entry.tick / 60000f:0.00} {entry.text}")));
        Check($"{days} days with the real Claude, {D.totalCalls} calls, last error: {D.lastError ?? "none"}", D.lastError == null && D.totalCalls > 0);
    }
}
#endif
