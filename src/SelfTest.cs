#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RimSlop;

// Debug builds only. test.ps1 starts the game with -rimsloptest (fake Claude), -rimsloplive (the real one) or -rimsloplong (LongRun.cs) and reads selftest.txt.
public partial class SelfTest(Game game) : GameComponent
{
    private static readonly bool Enabled = Environment.GetCommandLineArgs().Contains("-rimsloptest");
    private static readonly bool Live = Environment.GetCommandLineArgs().Contains("-rimsloplive");
    private static readonly bool Custom = Environment.GetCommandLineArgs().Contains("-rimslopcustom");
    private static bool On => Enabled || Live || Bench || Long;
    private static readonly string Idea = Environment.GetEnvironmentVariable("RIMSLOP_LIVE_IDEA") ?? "";
    private static readonly string Fake = Environment.GetEnvironmentVariable("RIMSLOP_FAKE");
    private static readonly List<string> Results = [];
    private static IEnumerator<int> script;
    private static int answers;
    private readonly Game game = game;

    private static Map Map => Find.CurrentMap;
    private static GameMaster Master => GameMaster.Current;
    private static Settings Set => Settings.Current;

    public override void StartedNewGame()
    {
        if (!On) return;
        Set.welcomed = true; // Its window would cover the screenshots.
        game.storyteller.def = Catalog.Ours;
        game.storyteller.Notify_DefChanged();
        Prefs.PauseOnLoad = false;
        Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
    }

    public override void GameComponentUpdate()
    {
        if (!On || Map == null || LongEventHandler.AnyEventNowOrWaiting) return;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; // The script moves time itself.
        script ??= (Long ? LongRun() : Bench ? Benchmark() : Live ? Idea != "" ? LiveIdea() : LiveScript() : Custom ? CustomEvents() : OnlyPrayers != "" ? PrayersAlone() : Script()).GetEnumerator();
        bool more = false;
        try { more = script.MoveNext(); }
        catch (Exception e) { Results.Add("FAIL the test itself broke: " + e); }
        if (!more) Finish();
    }

    private static void Finish()
    {
        var errors = Log.Messages.Where(message => message.type == LogMessageType.Error).Select(message => message.text.Split('\n')[0]).Distinct().ToList();
        if (!Long) Check(errors.Count == 0, $"no errors in the log: {string.Join(" | ", errors.Take(8))}"); // In weeks of play the game has errors of its own. Those about the mod are checked there.
        bool ok = !Results.Any(line => line.StartsWith("FAIL"));
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "selftest.txt"), $"{(ok ? "PASS" : "FAIL")} {Results.Count} checks\n{string.Join("\n", Results)}\n");
        Root.Shutdown();
    }

    // ---- Tools ----

    private static void Check(bool ok, string what) => Results.Add((ok ? "ok   " : "FAIL ") + what);

    private static void Say(JsonNode answer, string mode = "answer") =>
        File.WriteAllText(Path.Combine(Fake, $"answer-{++answers:000}.json"), new JsonObject { ["mode"] = mode, ["answer"] = answer }.ToJsonString());

    private static JsonObject Answer(string events = "[]", string more = "") =>
        JsonNode.Parse($$"""{"lookups":[],"events":{{events}},"rolls":[],"notes":"n","reason":"test"{{more}}}""").AsObject();

    private static int Asked => Directory.GetFiles(Fake, "prompt-*.txt").Length;
    private static string LastReport => File.ReadAllText(Directory.GetFiles(Fake, "prompt-*.txt").Order().Last());

    private static IEnumerable<int> Ticks(int count)
    {
        while (count > 0)
        {
            var clock = Stopwatch.StartNew();
            while (count-- > 0 && clock.ElapsedMilliseconds < 60) Find.TickManager.DoSingleTick();
            yield return 0;
        }
    }

    private static IEnumerable<int> Frames(int count)
    {
        while (count-- > 0)
        {
            Messages.Clear(); // They would cover the screenshots, also the one about the last screenshot.
            yield return 0;
        }
    }

    // Moves time until the AI starts to think, then waits in real time until it is done.
    private static IEnumerable<int> PlanRound()
    {
        Master.PlanNow();
        for (int i = 0; i < 200 && !Master.Thinking; i++) foreach (int _ in Ticks(10)) yield return 0;
        for (int i = 0; i < 3000 && AccessTools.Field(typeof(GameMaster), "talk").GetValue(Master) == null; i++) foreach (int _ in Ticks(1)) yield return 0;
        var clock = Stopwatch.StartNew();
        while (Master.Thinking && clock.Elapsed.TotalSeconds < 300) yield return 0;
    }

    private static void Mood(Pawn pawn, float level) => pawn.needs.mood.CurLevel = level;

    private static bool RollBreak(Pawn pawn)
    {
        // Only a minor break: the worst ones can knock someone out or make them leave, which would spoil the rest of the test.
        foreach (string field in (string[])["ticksBelowExtreme", "ticksBelowMajor", "ticksBelowMinor"]) AccessTools.Field(typeof(MentalBreaker), field).SetValue(pawn.mindState.mentalBreaker, field == "ticksBelowMinor" ? 3000 : 0);
        return pawn.mindState.mentalBreaker.TryDoRandomMoodCausedMentalBreak();
    }

    private static Letter Letter(string label) => Find.LetterStack.LettersListForReading.FirstOrDefault(letter => letter.Label.Resolve().Contains(label));

    private static void WakeAll()
    {
        foreach (var pawn in Map.mapPawns.FreeColonistsSpawned.ToList()) if (!pawn.Awake()) RestUtility.WakeUp(pawn);
    }

    // ---- The test with the fake Claude ----

    // The model and reasoning level of each request so far.
    private static List<string> UsedModels() => Directory.GetFiles(Fake, "args-*.txt").Order().Select(File.ReadAllLines).Select(args => args[Array.IndexOf(args, "--model") + 1] + " " + args[Array.IndexOf(args, "--effort") + 1]).ToList();

    private static IEnumerable<int> Script()
    {
        Set.program = Environment.GetEnvironmentVariable("RIMSLOP_PROGRAM");
        (Set.model, Set.effort, Set.timeoutSeconds) = ("claude-opus-5-5", "high", 5);
        (Set.correctionModel, Set.correctionEffort) = ("claude-haiku-5-5", "max");
        Set.callLimit = 1000;
        foreach (var def in DefDatabase<FactionDef>.AllDefs) def.allowedArrivalTemperatureRange = new FloatRange(-300, 300); // The random map can be too hot or cold for raiders and allies.
        var people = Map.mapPawns.FreeColonistsSpawned.ToList();
        var (one, two, three) = (people[0], people[1], people[2]);
        one.Name = new NameTriple("Ann", "<b>Ann</b> {0}", "Smith"); // A name that tries to break things.

        Check(Master.Active && Find.Storyteller.storytellerComps.All(comp => comp is not (StorytellerComp_OnOffCycle or StorytellerComp_CategoryMTB)), "our storyteller runs, without the game's random timers");
        Check(Catalog.Events.Any(def => !Catalog.FromTheGame(def)), $"events of other mods are found: {Catalog.Events.Count(def => !Catalog.FromTheGame(def))} of {Catalog.Events.Count}, quests {Catalog.Quests.Count}");

        // Which weather is possible depends on the random map. The current one is kept going, so that it doesn't end by itself meanwhile.
        string sky = Rolls.PossibleWeather(Map).First(def => def != Map.weatherManager.curWeather && def.defName != "Clear").defName;
        AccessTools.Field(typeof(WeatherDecider), "curWeatherDuration").SetValue(Map.weatherDecider, 10 * GenDate.TicksPerDay);

        // 1. Lookup, then a plan with mistakes, then a corrected plan.
        Say(JsonNode.Parse($$"""{"lookups":[{"kind":"colonist","query":"#{{two.thingIDNumber}}"},{"kind":"items","query":"herbal medicine"},{"kind":"events","query":"trader"},{"kind":"nonsense","query":"x"}],"events":[],"rolls":[],"notes":"","reason":""}"""));
        Say(Answer("""[{"title":"Bad","in_hours":2,"steps":[{"do":"event","name":"RaidEnmy"},{"do":"items","name":"gold","amount":4000},{"do":"take_items","name":"steel","amount":5}]},{"title":"Fine","in_hours":1,"steps":[{"do":"letter","title":"Fine","text":"This part is fine."}]}]"""));
        Say(Answer($$"""
            [{"title":"Pods","in_hours":1,"steps":[{"do":"event","name":"resource pod crash","title":"A <i>gift</i> {0}","text":"Someone up {there} likes you."}]},
             {"title":"Stranger","in_hours":2,"steps":[{"do":"letter","title":"A stranger asks","text":"He wants steel.","tone":"neutral","hours":10,"choices":[
                {"label":"Pay him","steps":[{"do":"take_items","name":"steel","amount":30},{"do":"delay","hours":1},{"do":"items","name":"herbal medicine","amount":7},{"do":"mood","who":"all","amount":4,"hours":24,"text":"helped a stranger"},{"do":"chance","percent":99,"steps":[{"do":"letter","title":"He was grateful","text":"He waves.\nThen he leaves.","tone":"good"}],"otherwise":[{"do":"letter","title":"He was grateful","text":"He nods."}]}]},
                {"label":"Pay with gold","steps":[{"do":"take_items","name":"gold","amount":4999}]},
                {"label":"Send him away","steps":[]}]}]},
             {"title":"Broken mod event","in_hours":1,"steps":[{"do":"event","name":"RimSlopTest_Throws"},{"do":"letter","title":"After the crash","text":"The story goes on."}]}]
            """, ""","weather":[{"name":"SKY","hours":5},{"name":"clear","hours":9},{"name":"SKY","hours":7}],"chronicle_add":"They landed." """.Replace("SKY", sky)));
        foreach (int _ in PlanRound()) yield return 0;

        var reports = Directory.GetFiles(Fake, "prompt-*.txt").Order().Select(File.ReadAllText).ToList();
        Check(reports.Count == 3 && Master.AiInCharge, $"lookup, plan and correction took 3 calls: {reports.Count} {Master.Problem}");
        Check(UsedModels().SequenceEqual(["claude-opus-5-5 high", "claude-opus-5-5 high", "claude-haiku-5-5 max"]), "planning and correcting each use their own model and reasoning level: " + string.Join(", ", UsedModels()));
        (Set.correctionModel, Set.correctionEffort) = ("", "");
        Check(Set.Correcting == Set.Planning, "without a choice, a correction is done like the planning");
        Check(reports[0].Contains("Ann (0)") && !reports[0].Contains("<b>"), "colonist names are cleaned in the report");
        Check(reports[0].Length < 30_000, $"the report is small: {reports[0].Length} characters");
        Check(reports[1].Contains("MedicineHerbal") && reports[1].Contains(two.LabelShort) && reports[1].Contains("unknown kind"), "lookups are answered from the game");
        Check(reports[2].Contains("RaidEnmy") && reports[2].Contains("gifts in this event are worth 40") && reports[2].Contains("only allowed inside a choice"), "mistakes are sent back with reasons");
        IncidentWorker_Broken.CheckBreaks = false;
        Check(!reports[0].Contains("RimSlopTest_BadCheck") && reports[0].Contains("RimSlopTest_Throws"), "an event that breaks while checked is left out");
        Check(Master.Plans.Count == 3 && Master.Sky.Count == 2, $"three events and two more weathers are planned: {Master.Plans.Count}, {Master.Sky.Count}");
        string Sky() => Map.weatherManager.curWeather.defName;
        Check(Sky() == sky, "the first weather starts with the plan: " + Sky());
        Set.leftToGame.Add("weather");
        bool started = Rolls.StartPlannedWeather(Map);
        Set.leftToGame.Remove("weather");
        var storm = GameConditionMaker.MakeCondition(DefDatabase<GameConditionDef>.AllDefs.First(def => def.conditionClass == typeof(GameCondition_ForceWeather)), 1000);
        ((GameCondition_ForceWeather)storm).weather = WeatherDefOf.Clear;
        Map.gameConditionManager.RegisterCondition(storm);
        started |= Rolls.StartPlannedWeather(Map);
        Map.gameConditionManager.ActiveConditions.Remove(storm);
        Check(!started && Sky() == sky && Master.Sky.Count == 2, "but not while weather is left to the game or something forces it");
        Map.weatherDecider.StartNextWeather();
        Check(Sky() == "Clear", "the AI's weather replaces the game's roll: " + Sky());
        // A torrential rain that goes on keeps its flood.
        var flood = DefDatabase<ThingDef>.GetNamed("TorrentialRainFlood");
        var rain = DefDatabase<WeatherDef>.GetNamed("TorrentialRain");
        Map.weatherManager.TransitionTo(rain);
        Map.weatherManager.curWeatherAge = 5000;
        int floods = Map.listerThings.ThingsOfDef(flood).Count; // None on a map without open water.
        bool goesOn = Rolls.StartWeather(Map, rain, 5 * GenDate.TicksPerHour) && Map.listerThings.ThingsOfDef(flood).Count == floods;
        int lasts = (int)AccessTools.Field(typeof(WeatherDecider), "curWeatherDuration").GetValue(Map.weatherDecider);
        Check(goesOn && Map.weatherManager.curWeatherAge == 5000 && Map.weatherManager.lastWeather != rain && lasts == 5000 + 5 * GenDate.TicksPerHour && Rolls.WeatherHoursLeft(Map) == 5, $"weather that is already there goes on for the planned time: {lasts}, floods {floods}");
        Rolls.StartWeather(Map, WeatherDefOf.Clear, 9 * GenDate.TicksPerHour);
        Check(Sky() == "Clear" && Map.listerThings.ThingsOfDef(flood).Count == 0, "and ends with everything that came with it");
        var bar = ThingMaker.MakeThing(ThingDefOf.Steel);
        bar.stackCount = 60;
        GenPlace.TryPlaceThing(bar, one.Position, Map, ThingPlaceMode.Near);
        int steel = Colony.Stock(Map, ThingDefOf.Steel).Sum(thing => thing.stackCount);
        foreach (int _ in Ticks(3 * GenDate.TicksPerHour)) yield return 0;
        var gift = Letter("gift") as ChoiceLetter;
        Check(gift != null && gift.Label.Resolve() == "A gift (0)" && gift.Text.Resolve().StartsWith("Someone up (there) likes you."), "the event carries the AI's letter, cleaned: " + gift?.Label.Resolve());
        Check(Letter("After the crash") != null && !Master.Plans.Any(item => item.title == "Broken mod event"), "an event that throws is skipped, the rest goes on, and it never comes back");
        var question = Letter("A stranger asks") as ChoiceLetter_Story;
        var options = question?.Choices.ToList() ?? [];
        Check(options.Count == 4 && !options[0].disabled && options[1].disabled, $"the choice letter shows its options, and one is too expensive: {options.Count}");
        Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().FirstOrDefault()?.OpenLetter();
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("choice");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);

        // 2. Save and load with an open question, planned events, held rolls and weather.
        WakeAll();
        Mood(three, 0.01f);
        Check(!RollBreak(three) && !three.InMentalState && Master.Held.Count(roll => roll.kind == "mental_break") == 1, "a mental break is held for the AI");
        Check(!RollBreak(three) && Master.Held.Count(roll => roll.kind == "mental_break") == 1, "rolling again does not add a second one");
        string Snapshot() => string.Join("|", Master.Plans.Select(item => $"{item.id},{item.tick},{item.title},{item.steps}")) + "#" + string.Join("|", Master.Held.Select(roll => $"{roll.id},{roll.what},{roll.step}"))
            + "#" + string.Join("|", Master.Sky.Select(entry => entry.weather)) + "#" + Master.Notes + "#" + Master.Log.Count + "#" + string.Join("|", Master.Chronicle.Select(line => line.text)) + "#" + Master.NextPlanTick + "#" + Master.lastSettlementTick
            + "#" + Master.Log.Count(line => line.told) + "#" + Master.MarkedFrom + "#" + string.Join("|", Master.Chapters.Select(line => line.text.Replace("\r", "")));
        Master.lastSettlementTick = 123;
        ((List<LogLine>)Master.Chapters).Add(new LogLine { tick = Find.TickManager.TicksGame, text = "The Landing\nThey fell.\n\nThey got up." });
        string before = Snapshot();
        for (int round = 0; round < 2; round++) // Twice, because a line break in a saved text changes again the second time.
        {
            GameDataSaveLoader.SaveGame("rimslop");
            GameDataSaveLoader.LoadGame("rimslop");
            yield return 0;
            while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
            foreach (int _ in Frames(5)) yield return 0;
        }
        Check(before == Snapshot(), "plans, held rolls, weather and memory survive saving and loading" + (before == Snapshot() ? "" : $"\n  {before}\n  {Snapshot()}"));
        Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
        people = Map.mapPawns.FreeColonistsSpawned.ToList();
        (one, two, three) = (people.Find(pawn => pawn.thingIDNumber == one.thingIDNumber), people.Find(pawn => pawn.thingIDNumber == two.thingIDNumber), people.Find(pawn => pawn.thingIDNumber == three.thingIDNumber));
        question = Letter("A stranger asks") as ChoiceLetter_Story;
        options = question?.Choices.ToList() ?? [];
        Check(options.Count == 4, "the open question survives too");
        if (options.Count > 0) options[0].action();
        foreach (int _ in Ticks(GenDate.TicksPerHour * 3 / 2)) yield return 0;
        int steelLeft = Colony.Stock(Map, ThingDefOf.Steel).Sum(thing => thing.stackCount);
        string feeling = string.Join(", ", one.needs.mood.thoughts.memories.Memories.OfType<Thought_Story>().Select(thought => $"{thought.LabelCap} {thought.MoodOffset()}"));
        Check(steelLeft == steel - 30 && Letter("He was grateful") != null && feeling == "Helped a stranger 4", $"the consequences inside the choice happen after loading: steel {steel} to {steelLeft}, mood {feeling}");

        // A question that lost its choices, at the moment the game opens it by itself.
        foreach (string kind in (string[])["RimSlop_Choice", "RimSlop_CustomChoice"])
        {
            var empty = (ChoiceLetter)LetterMaker.MakeLetter("Nothing to choose", "x", DefDatabase<LetterDef>.GetNamed(kind));
            empty.StartTimeout(1);
            Find.LetterStack.ReceiveLetter(empty);
            if (empty is ChoiceLetter_Custom blank)
            {
                blank.options = [" "];
                Check(blank.Choices.Count(option => !option.disabled) == 2, "a question with only a blank choice has a way out that can be seen");
                blank.options = [];
            }
            empty.Choices.FirstOrDefault(option => !option.disabled)?.action();
            Check(Letter("Nothing to choose") == null, "a question without choices can be closed: " + kind);
            if (Letter("Nothing to choose") != null) Find.LetterStack.RemoveLetter(empty);
        }

        // 3. The AI decides held rolls. First every kind of roll is caught.
        WakeAll();
        Mood(three, 0.01f);
        foreach (int _ in RollEverything(one, two, three)) yield return 0;
        var kinds = Master.Held.Select(roll => roll.kind).ToHashSet();
        Check(new[] { "mental_break", "inspiration", "party", "social_fight", "illness", "breakdown", "prison_break" }.All(kinds.Contains), "held kinds: " + string.Join(", ", kinds));
        var rolls = new JsonArray();
        foreach (var roll in Master.Held)
            rolls.Add(roll.kind switch
            {
                "mental_break" => new JsonObject { ["id"] = roll.id, ["action"] = "change", ["to"] = Steps.BreaksFor(three).Where(name => name != (string)JsonNode.Parse(roll.step)["name"]).OrderByDescending(name => name.Contains("Wander")).First() },
                "inspiration" => new JsonObject { ["id"] = roll.id, ["action"] = "release" },
                "breakdown" => new JsonObject { ["id"] = roll.id, ["action"] = "delay", ["hours"] = 3 },
                _ => new JsonObject { ["id"] = roll.id, ["action"] = "drop" },
            });
        string changed = (string)rolls.First(roll => (string)roll["action"] == "change")["to"];
        var decided = Answer();
        decided["rolls"] = rolls;
        Say(decided);
        WakeAll();
        foreach (int _ in PlanRound()) yield return 0;
        Check(LastReport.Contains("is about to have a mental break"), "held rolls are in the report");
        Mood(three, 0.01f);
        WakeAll();
        foreach (int _ in Ticks(130)) yield return 0;
        Check(Master.Held.Count == 0 && three.MentalStateDef == DefDatabase<MentalBreakDef>.GetNamed(changed).mentalState, $"the changed break happens: {changed}, now {three.MentalStateDef?.defName}");
        Check(two.Inspired, "the released inspiration happens");
        var machine = Map.listerBuildings.allBuildingsColonist.Select(building => building.GetComp<CompBreakdownable>()).First(comp => comp != null);
        Check(!machine.BrokenDown, "the delayed breakdown waits");
        foreach (int _ in Ticks(3 * GenDate.TicksPerHour + 100)) yield return 0;
        Check(machine.BrokenDown, "and then happens");

        // 4. Two days is the limit for a held mental break.
        three.mindState.mentalStateHandler.CurState?.RecoverFromState();
        AccessTools.Field(typeof(MentalBreaker), "ticksUntilCanDoMentalBreak").SetValue(three.mindState.mentalBreaker, 0);
        WakeAll();
        Mood(three, 0.01f);
        RollBreak(three);
        Check(Master.Held.Count(roll => roll.kind == "mental_break") == 1, $"a new break is held again: {three.LabelShort} downed {three.Downed}, awake {three.Awake()}, state {three.MentalStateDef}, mood allows {Colony.MoodAllows(three)}, in charge {Master.AiInCharge}, plans {string.Join("; ", Master.Plans.Select(item => item.rollKey))}");
        var since = (Dictionary<int, int>)AccessTools.Field(typeof(GameMaster), "breakHeldSince").GetValue(Master);
        since[three.thingIDNumber] -= GameMaster.MaxHoldTicks;
        foreach (var roll in Master.Held.Where(roll => roll.kind == "mental_break")) roll.since -= GameMaster.MaxHoldTicks;
        foreach (int _ in Ticks(251)) { Mood(three, 0.01f); yield return 0; }
        Check(!Master.Held.Any(roll => roll.kind == "mental_break") && !three.InMentalState, "after two days the held break is given back to the game");
        WakeAll();
        Mood(three, 0.01f);
        Check(RollBreak(three) && three.InMentalState && !since.ContainsKey(three.thingIDNumber), "and the game's own roll goes through");

        three.mindState.mentalStateHandler.CurState?.RecoverFromState();
        WakeAll();
        Mood(three, three.mindState.mentalBreaker.BreakThresholdMinor - 0.01f);
        Steps.RunList([new JsonObject { ["do"] = "mental_break", ["who"] = "#" + three.thingIDNumber, ["name"] = "Berserk" }], new Scene(Master, Map, new Planned { title = "Too much" }));
        Check(three.InMentalState && three.MentalStateDef.defName != "Berserk", $"a break that no longer fits becomes a similar one: {three.MentalStateDef?.defName}");

        // Memory: notes as long as they may be, and a full chronicle that is shortened while days wait to be condensed.
        var chronicle = (List<LogLine>)Master.Chronicle;
        chronicle.Add(new LogLine { tick = Find.TickManager.TicksGame, text = new string('x', 3100) });
        var full = Answer("[]", ""","chronicle_rewrite":"In short, they landed.","chronicle_add":"Then it snowed." """);
        full["notes"] = new string('n', 3000);
        Say(full);
        foreach (int _ in PlanRound()) yield return 0;
        Check(!chronicle.Any(line => line.text.Contains("xxx")) && chronicle.TakeLast(2).Select(line => line.text).SequenceEqual(["In short, they landed.", "Then it snowed."]), "a shorter chronicle and the condensed days are both kept: " + string.Join(" / ", chronicle.Select(line => line.text)));

        // Asking a third time is no plan, a quiet day is one.
        string notes = Master.Notes;
        for (int i = 0; i < 3; i++) Say(JsonNode.Parse("""{"lookups":[{"kind":"log","query":"x"}],"events":[],"rolls":[],"weather":[{"name":"clear","hours":5}],"notes":"","chronicle_add":"Asking.","reason":"I need more."}"""));
        int asks = Asked;
        foreach (int _ in PlanRound()) yield return 0;
        Check(notes.Length == GameMaster.MaxNotes && LastReport.Contains(notes), "long notes are in the next report");
        Check(LastReport.Contains("The player's language is English."), "the report says which language to write in");
        Check(System.Text.RegularExpressions.Regex.IsMatch(LastReport, @"WEATHER \(now: \w+, for \d+ more hours\)"), "the report says how long the weather lasts, because the AI may have promised it to the player");
        Check(Asked == asks + 3 && Master.Problem.Contains("kept asking") && Master.Notes == notes, "a third question is a failed try and keeps the notes: " + Master.Problem);
        Say(JsonNode.Parse("{}"));
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Problem.Contains("empty") && Master.Notes == notes, "so is an empty answer: " + Master.Problem);
        Say(JsonNode.Parse("""{"weather":[{"name":"nonsense"}]}"""));
        Say(null, "crash");
        asks = Asked;
        foreach (int _ in PlanRound()) yield return 0;
        Check(Asked == asks + 2 && Master.Problem != "" && Master.Notes == notes, "and one with nothing right in it, when the correction never comes: " + Master.Problem);
        Say(JsonNode.Parse("""{"lookups":[],"events":[],"rolls":[],"notes":"","reason":"A quiet day."}"""));
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Problem == "" && Master.AiInCharge, "a quiet day is a plan: " + Master.Problem);

        // 5. Bad answers and failures.
        int errorsBefore = Log.Messages.Count(message => message.type == LogMessageType.Error);
        Say(null, "wrong");
        Say(null, "wrong");
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.AiInCharge && Master.Problem == "", "an answer full of wrong types does no harm: " + Master.Problem);
        foreach (string mode in (string[])["garbage", "crash", "limit", "hang"])
        {
            Say(null, mode);
            var clock = Stopwatch.StartNew();
            foreach (int _ in PlanRound()) yield return 0;
            Check(Master.Problem != "" && clock.Elapsed.TotalSeconds < 12, $"{mode}: {Master.Problem}");
        }
        int next = Master.NextPlanTick;
        Master.PlanSoon();
        Check(Master.NextPlanTick == next && next > Find.TickManager.TicksGame + 4 * GenDate.TicksPerHour, $"after failures a big moment doesn't bring the next try forward: {next - Find.TickManager.TicksGame} ticks left");
        Check(Master.AiInCharge, "the last good plan still counts after a failure");
        AccessTools.Field(typeof(GameMaster), "coveredUntil").SetValue(Master, 0);
        Check(!Master.AiInCharge, "when it runs out, the stand-in takes over");
        three.mindState.mentalStateHandler.CurState?.RecoverFromState();
        AccessTools.Field(typeof(MentalBreaker), "ticksUntilCanDoMentalBreak").SetValue(three.mindState.mentalBreaker, 0);
        WakeAll();
        Mood(three, 0.01f);
        Check(RollBreak(three), "and the game's own dice count again");
        int fired = 0;
        var standIn = new StandIn();
        standIn.Run(Master);
        var comps = (List<StorytellerComp>)AccessTools.Field(typeof(StandIn), "comps").GetValue(standIn);
        Check(comps.Any(comp => comp is StorytellerComp_OnOffCycle) && !comps.Any(comp => comp is StorytellerComp_DeepDrillInfestation or StorytellerComp_SingleOnceFixed or StorytellerComp_ThreatsGenerator or StorytellerComp_Triggered
            || comp.props is StorytellerCompProperties_FactionInteraction { incident.Worker: IncidentWorker_RaidFriendly }), $"the stand-in has the normal parts, without doubles: {comps.Count}");
        var ours = Find.Storyteller.storytellerComps;
        Find.Storyteller.storytellerComps = comps;
        int now = Find.TickManager.TicksGame;
        for (int day = 0; day < 25 * 60; day++)
        {
            Find.TickManager.DebugSetTicksGame(now + day * 1000);
            foreach (var comp in comps) fired += Find.Storyteller.MakeIncidentsForInterval(comp, Find.Storyteller.AllIncidentTargets.ToList()).Count();
            if (day % 100 == 0) yield return 0;
        }
        Find.TickManager.DebugSetTicksGame(now);
        Find.Storyteller.storytellerComps = ours;
        Check(fired > 5, $"in 25 days the stand-in would bring {fired} events");

        // While the ship starts up, raids come one after the other. Only from our own storyteller, also when the stand-in helps out.
        int Raids()
        {
            int raids = 0;
            for (int hour = 0; hour < 15 * 60; hour++)
            {
                Find.TickManager.DebugSetTicksGame(now + hour * 1000);
                raids += ours.Sum(comp => Find.Storyteller.MakeIncidentsForInterval(comp, [Map]).Count(incident => incident.def == IncidentDefOf.RaidEnemy));
            }
            Find.TickManager.DebugSetTicksGame(now);
            return raids;
        }
        int calm = Raids();
        var reactor = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Ship_Reactor), new IntVec3(10, 0, 10), Map, WipeMode.Vanish);
        reactor.SetFaction(Faction.OfPlayer);
        reactor.TryGetComp<CompHibernatable>().State = HibernatableStateDefOf.Starting;
        int siege = Raids();
        reactor.Destroy();
        Check(calm == 0 && siege >= 8, $"in 15 days with the ship starting up there are {siege} raids, and {calm} without it");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("standin");
        foreach (int _ in Frames(20)) yield return 0;
        // The last failure was one without any answer.
        string copied = ProblemReport.Write();
        Check(copied.Contains("Problem: " + Master.Problem) && copied.Contains("nothing came back") && copied.Contains("CAN HAPPEN NOW") && copied.Contains("- 0 hours ago: No new plan.") && NothingPrivate(copied), $"a problem report has the problem, the request and no user name: {copied.Length} characters");

        // 6. The call limit, and coming back.
        int asked = Asked;
        (Set.callLimit, Set.callPeriod) = (1, Period.Week);
        foreach (int _ in PlanRound()) yield return 0;
        Check(Asked == asked && Master.Problem.Contains("limit") && Master.Problem.Contains("week"), "at the limit, Claude is not started: " + Master.Problem);
        int lines = Master.Decisions.Count;
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Decisions.Count == lines, "the limit is written down once, not every hour");
        (Set.callLimit, Set.callPeriod) = (1000, Period.Hour);
        var times = (List<long>)AccessTools.Field(typeof(Settings), "callTimes").GetValue(Set);
        int hour = Set.CallsUsed;
        times.Add(DateTime.UtcNow.AddHours(-2).Ticks);
        times.Add(DateTime.UtcNow.AddDays(-2).Ticks);
        int Used(Period period) { Set.callPeriod = period; return Set.CallsUsed - hour; }
        Check((Used(Period.Week), Used(Period.Day), Used(Period.Hour)) == (2, 1, 0), "requests are counted per hour, day or week");
        Check(new[] { "sonnet", "claude-opus-5-6", "us.anthropic.x-v1:0", "opus[1m]" }.All(Settings.ModelName.IsMatch) && !new[] { "", "--tools", "a b" }.Any(Settings.ModelName.IsMatch), "a model name can't be an option");

        // Switched off in the middle of a plan. No Say here: a cancelled talk may or may not take its answer, and a leftover would reach the next check.
        var paid = new Planned { id = -6, title = "Paid for", tick = Find.TickManager.TicksGame + GenDate.TicksPerDay, giveUpTick = Find.TickManager.TicksGame + 2 * GenDate.TicksPerDay, steps = """[{"do":"letter","title":"Paid for","text":"As agreed."}]""" };
        ((List<Planned>)AccessTools.Field(typeof(GameMaster), "plans").GetValue(Master)).Add(paid);
        var talk = AccessTools.Field(typeof(GameMaster), "talk");
        Master.PlanNow();
        for (int i = 0; i < 6000 && talk.GetValue(Master) == null; i++) Find.TickManager.DoSingleTick();
        var asking = (Task)AccessTools.Field(typeof(Conversation), "waiting").GetValue(talk.GetValue(Master));
        string State() => $"{AccessTools.Field(typeof(GameMaster), "failures").GetValue(Master)} failures, {Master.Decisions.Count} decisions, {Master.Problem}";
        string state = State();
        Set.aiOn = false;
        foreach (int _ in Frames(5)) yield return 0;
        Check(!Master.Thinking && State() == state && Master.Plans.Contains(paid), $"switching the AI off stops a plan at once, also while paused, and keeps what was planned: {state} / {State()}");
        while (!asking.IsCompleted) yield return 0; // Until then the old fake Claude could still take the next answer.
        paid.tick = Find.TickManager.TicksGame;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(Letter("Paid for") != null, "what was planned still happens while the AI is off");
        Set.aiOn = true;
        for (int i = 0; i < 600 && !Master.Thinking; i++) Find.TickManager.DoSingleTick();
        bool again = Master.Thinking;
        Set.aiOn = false;
        for (int i = 0; i < 6000 && Master.Thinking; i++) Find.TickManager.DoSingleTick(); // All in one frame, so the report is finished and not just dropped.
        Check(again && !Master.Thinking, "switched on again it plans soon, and a report finished after switching off is not sent");
        Set.aiOn = true;

        Say(Answer("""[{"title":"Rain of gifts","in_hours":3,"steps":[{"do":"event","name":"ResourcePodCrash"}]}]""", ""","weather":[{"name":"Clear","hours":20}]"""));
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.AiInCharge && Master.Problem == "", "one good answer puts the AI back in charge");
        var held = (List<HeldRoll>)AccessTools.Field(typeof(GameMaster), "held").GetValue(Master);
        held.Add(new HeldRoll { id = -5, kind = "party", key = "test", step = """{"do":"party"}""", what = "A test roll", since = Find.TickManager.TicksGame });
        int due = Master.NextPlanTick;
        foreach (int _ in Ticks(GenDate.TicksPerHour + 300)) yield return 0;
        Check(Master.NextPlanTick < due && Master.NextPlanTick >= due - GenDate.TicksPerDay + 20_000, $"a roll that waits an hour brings the next plan forward: {due - Master.NextPlanTick} ticks");
        held.Clear();
        held.Add(new HeldRoll { id = -5, kind = "illness", key = "test", step = """{"do":"letter","title":"Nobody decided","text":"It happens anyway."}""", what = "A test roll", since = Find.TickManager.TicksGame - GameMaster.MaxHoldTicks });
        foreach (int _ in Ticks(400)) yield return 0;
        Check(!held.Any(roll => roll.id == -5) && Letter("Nobody decided") != null, $"a roll that nobody decided for two days happens after all: letter {Letter("Nobody decided") != null}, held {string.Join(", ", held.Select(roll => roll.kind))}");
        held.Clear();
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story");
        foreach (int _ in Frames(20)) yield return 0;
        foreach (bool shown in new[] { false, true })
        {
            MainTabWindow_Story.page = MainTabWindow_Story.Page.Plans;
            MainTabWindow_Story.spoilers = shown;
            foreach (int _ in Frames(40)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot(shown ? "story-spoilers" : "story-coming");
            foreach (int _ in Frames(20)) yield return 0;
        }
        MainTabWindow_Story.page = MainTabWindow_Story.Page.Chronicle;
        var shownLines = (List<LogLine>)Master.Chronicle;
        var realLines = shownLines.ToList();
        shownLines.Clear();
        int today = Find.TickManager.TicksGame;
        shownLines.Add(new LogLine { tick = today - 9 * GenDate.TicksPerDay, text = "Three strangers crawled out of their pods and slept under a half-built roof. Rain put out their only fire." });
        shownLines.Add(new LogLine { tick = today - 5 * GenDate.TicksPerDay, text = "Greta #987654321 and Osei #987654322 got married", lasting = true });
        shownLines.Add(new LogLine { tick = today - 2 * GenDate.TicksPerDay, text = "Raiders came at dawn. The wall held, but the storehouse burned with most of the rice." });
        shownLines.Add(new LogLine { tick = today, text = "Osei #987654322 died", lasting = true });
        string history = MainTabWindow_Story.History(Master);
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "history.txt"), history);
        Check(history.StartsWith(Faction.OfPlayer.Name) && !history.Contains('#') && history.IndexOf("Greta and Osei got married") is > 0 and var wedding && history.EndsWith("Osei died") && history.IndexOf("Three strangers") < wedding,
            "the copied history has the colony's name and is in order, without the AI's numbers: " + history);
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-history");
        foreach (int _ in Frames(20)) yield return 0;
        shownLines.Clear();
        shownLines.AddRange(realLines);

        // A chapter: the player's click is one request, it tells only what the player saw, and a failure is not tried again.
        Set.askFirst = true;
        string hero = Colony.Tag(Colony.People()[0]);
        Master.Record("You cancelled \"Secret raid\"");
        Master.Record($"{hero} planted a tree", told: true);
        int chapters = Master.Chapters.Count, sent = Asked;
        Say(null, "crash");
        Master.WriteChapter();
        while (Master.WritesChapter) yield return 0;
        foreach (int _ in Frames(20)) yield return 0;
        Check(Asked == sent + 1 && Master.Chapters.Count == chapters && ChapterWriter.WhyNot(Master) == null, "a chapter that fails is not tried again by itself, and the player may");
        Check(ProblemReport.Write().Contains("REQUEST: Writing a chapter, at "), "the problem report has the failed chapter");
        Say(JsonNode.Parse($$"""{"title":"The Tree","text":"{{hero}} dug a hole.\n\nBy evening there was a tree in it, no taller than a hand, and everybody had an opinion about where it should have gone."}"""));
        Set.service = "claude-key"; // Paid, to see that it is counted.
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "api_key");
        Master.WriteChapter();
        Master.WriteChapter();
        while (Master.WritesChapter) yield return 0;
        string request = LastReport;
        Check(Set.UsageDetails?.Contains(": 12,000 tokens sent and 800 written") == true, "a chapter is in the cost: " + Set.Usage);
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", null);
        Set.service = "claude";
        ((Dictionary<string, Spent>)AccessTools.Field(typeof(Settings), "spent").GetValue(Set)).Clear(); // The test of the cost begins at zero.
        Check(Asked == sent + 2 && Master.Chapters.Count == chapters + 1 && !Master.Chapters[^1].text.Contains('#'), $"a chapter takes one request, also with a double click: {Asked - sent - 1}, {Master.Chapters[^1].text}");
        Check(request.Contains($"{Text.ForPlayer(hero)} planted a tree") && request.Contains($"{Text.ForPlayer(hero)}: ") && request.Contains("They fell.") && !request.Contains("Secret raid") && !request.Contains("started by") && !request.Contains("Prevented: "),
            "it gets what the player saw, who is who and the last chapter, but none of the AI's secrets");
        Check(ChapterWriter.WhyNot(Master) != null, "without news there is no next one: " + ChapterWriter.WhyNot(Master));
        Set.askFirst = false;
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "chapter-request.txt"), request);
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-chapters");
        foreach (int _ in Frames(20)) yield return 0;
        ChapterWriter.Read(Master.Chapters[^1]);
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-chapter-open");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_MessageBox), false);
        MainTabWindow_Story.page = MainTabWindow_Story.Page.Decisions;
        Find.MainTabsRoot.EscapeCurrentTab(false);

        // The welcome waits for another window that pauses the game, and comes only once.
        Set.welcomed = false;
        Find.WindowStack.Add(new Dialog_MessageBox("The scenario's introduction"));
        foreach (int _ in Frames(5)) yield return 0;
        bool patient = !Find.WindowStack.IsOpen<Dialog_Welcome>();
        foreach (var window in Find.WindowStack.Windows.Where(window => window.forcePause).ToList()) Find.WindowStack.TryRemove(window, false); // Also a question the game happens to ask, which the welcome would wait for too.
        foreach (int _ in Frames(40)) yield return 0;
        var welcome = Find.WindowStack.WindowOfType<Dialog_Welcome>();
        Check(patient && welcome != null && welcome.height > 100 && welcome.height <= welcome.Room, $"the welcome comes after the introduction, and its text fits: {welcome?.height:0} of {welcome?.Room:0}");
        Check(!RimSlopMod.Instance.Works && Dialog_Welcome.Status(Set).Contains("not tested yet"), "it says that the AI was found, and no more: " + Dialog_Welcome.Status(Set));
        ScreenshotTaker.TakeNonSteamShot("welcome");
        foreach (int _ in Frames(20)) yield return 0;
        var (service, model) = (Set.service, Set.model);
        foreach (var each in Service.All)
        {
            (Set.service, Set.model) = (each.Id, each.DefaultModel);
            foreach (int _ in Frames(3)) yield return 0;
            Check(welcome.height <= welcome.Room, $"what the welcome says about {each.Id} fits in its box: {welcome.height:0}");
        }
        (Set.service, Set.model) = (service, model);
        string real = Set.program;
        Set.program = @"C:\nowhere\claude.exe";
        var usual = Find.Storyteller.def;
        Find.Storyteller.def = StorytellerDefOf.Cassandra;
        bool picked = Set.serviceChosen;
        Set.serviceChosen = true;
        Check(Dialog_Welcome.Status(Set) == "Claude Code was not found on this computer.", "it says what is missing for the service the player chose: " + Dialog_Welcome.Status(Set));
        Set.serviceChosen = picked;
        foreach (int _ in Frames(5)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("welcome-nothing");
        foreach (int _ in Frames(20)) yield return 0;
        Set.program = real;
        Find.Storyteller.def = usual;
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "none");
        RimSlopMod.Instance.TestConnection(Set);
        while (!RimSlopMod.Instance.test.IsCompleted) yield return 0;
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", null);
        Check(RimSlopMod.Instance.Failed && Dialog_Welcome.Status(Set).Contains("found a problem"), "after a test that failed it doesn't say that nothing was tested: " + Dialog_Welcome.Status(Set));
        // As the player does it: into the settings, test, and back.
        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        RimSlopMod.Instance.TestConnection(Set);
        while (!RimSlopMod.Instance.test.IsCompleted) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        foreach (int _ in Frames(5)) yield return 0;
        Check(RimSlopMod.Instance.Works && Dialog_Welcome.Status(Set) == "Claude Code is signed in with your Claude plan.", "after the test the welcome shows what it found: " + Dialog_Welcome.Status(Set));
        ScreenshotTaker.TakeNonSteamShot("welcome-tested");
        foreach (int _ in Frames(20)) yield return 0;
        welcome?.Close(false);
        Check(RimSlopMod.Instance.test == null, "and it is forgotten once the welcome is closed");
        foreach (int _ in Frames(5)) yield return 0;
        Check(!Find.WindowStack.IsOpen<Dialog_Welcome>() && LoadedModManager.ReadModSettings<Settings>(RimSlopMod.Instance.Content.FolderName, nameof(RimSlopMod)).welcomed, "once closed, the welcome never comes again");

        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        foreach (var page in Enum.GetValues<RimSlopMod.Page>())
        {
            RimSlopMod.Instance.page = page;
            foreach (int _ in Frames(40)) yield return 0;
            if (page == RimSlopMod.Page.AI)
            {
                asked = Asked;
                while (!RimSlopMod.Instance.plan.IsCompleted) yield return 0;
                foreach (int _ in Frames(5)) yield return 0;
                Check(RimSlopMod.Instance.plan.Result?.Count == 3 && Asked == asked, "the settings know how much of the plan is used, without a request");
            }
            ScreenshotTaker.TakeNonSteamShot("settings-" + page.ToString().ToLowerInvariant());
            Check(RimSlopMod.Instance.height is > 100 and <= 528, $"the {page} settings fit without scrolling: {RimSlopMod.Instance.height:0}"); // The room a page has in the game's settings window.
            foreach (int _ in Frames(20)) yield return 0;
            if (page != RimSlopMod.Page.Advanced) continue;
            (Set.customEvents, Set.correctionModel, Set.repairModel, Set.repairEffort, RimSlopMod.Instance.typing) = (true, "claude-haiku-5-5", "--no", "xhigh", "Fix custom events");
            foreach (int _ in Frames(40)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot("settings-typing");
            Check(RimSlopMod.Instance.height <= 528 && Set.Repairing.model == Set.Writing.model, $"while a model name is typed they still fit, and what can't be one is not used: {RimSlopMod.Instance.height:0}");
            foreach (int _ in Frames(20)) yield return 0;
            (Set.customEvents, Set.correctionModel, Set.repairModel, Set.repairEffort, RimSlopMod.Instance.typing) = (false, "", "", "", null);
        }
        RimSlopMod.Instance.page = RimSlopMod.Page.AI;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);

        // A program that is installed while the settings are open.
        string typed = Set.program;
        Set.program = Path.Combine(GenFilePaths.SaveDataFolderPath, "RimSlop-late.exe");
        File.Delete(Set.program);
        bool early = RimSlopMod.ShownPath(Set) != null;
        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-not-installed");
        Check(RimSlopMod.Instance.height <= 528, $"the settings fit when nothing is installed: {RimSlopMod.Instance.height:0}");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);

        // What is found on this computer replaces only what the player has not touched.
        var codex = new Found(Service.Get("codex"), "", "gpt-6.2-sol");
        var local = new Found(Service.Get("local"), Service.LmStudioAddress, "qwen3:8b");
        Settings With(Action<Settings> choose, Found found)
        {
            var player = new Settings();
            choose(player);
            player.Take(found);
            return player;
        }
        Check(With(_ => { }, codex) is { service: "codex", model: "gpt-6.2-sol", serviceChosen: false } && With(_ => { }, local) is { service: "local", model: "qwen3:8b", address: Service.LmStudioAddress }, "a new player starts with the AI that is on their computer");
        Check(new Action<Settings>[] { s => s.serviceChosen = true, s => s.model = "opus", s => s.program = "x", s => s.customModel = "haiku", s => ((List<long>)AccessTools.Field(typeof(Settings), "callTimes").GetValue(s)).Add(1) }.All(choose => With(choose, codex).service == "claude"), "whatever the player chose stays");
        Check(With(s => (s.service, s.model, s.serviceChosen) = ("local", "", true), local) is { model: "qwen3:8b", address: Service.LmStudioAddress } && With(s => (s.service, s.model, s.address) = ("local", "", "http://other:1/v1"), local).model == "",
            "for a local model the address and the only model are filled in, but never over an address the player typed");
        File.WriteAllText(Set.program, "");
        bool planning = Set.Missing == null;
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 1.2;) yield return 0;
        Check(!early && planning && RimSlopMod.ShownPath(Set) == Set.program, "planning finds a new program at once, the settings within a second");
        File.Delete(Set.program);
        Set.program = typed;
        Check(RimSlopMod.ShownPath(Set) == typed, "and a typed location counts at once");

        // Signed out, the connection test says so, and nothing is asked until the player has fixed it.
        var failures = AccessTools.Field(typeof(GameMaster), "failures");
        var mod = RimSlopMod.Instance;
        asked = Asked;
        int used = Set.CallsUsed;
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "none");
        Find.WindowStack.Add(new Dialog_ModSettings(mod));
        mod.TestConnection(Set);
        while (!mod.test.IsCompleted) yield return 0;
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-signed-out");
        foreach (int _ in Frames(20)) yield return 0;
        Check(mod.test?.Result?.Contains("not signed in") == true && mod.height <= 528, $"the connection test says that Claude Code is signed out, and the settings still fit: {mod.height:0}");
        string chosen = Set.model;
        Set.model = "haiku";
        foreach (int _ in Frames(5)) yield return 0;
        Check(mod.test == null, "its result is gone once something changes");
        Set.model = chosen;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        foreach (int _ in PlanRound()) yield return 0;
        lines = Master.Decisions.Count;
        foreach (int _ in PlanRound()) yield return 0;
        int wait = Master.NextPlanTick - Find.TickManager.TicksGame;
        Check(Master.Problem.Contains("not signed in") && Asked == asked && Set.CallsUsed == used && Master.Decisions.Count == lines && (int)failures.GetValue(Master) == 1 && wait <= 4 * GenDate.TicksPerHour,
            $"signed out, no request is used, it is written down once, and the wait stays short: {wait} ticks, {Set.CallsUsed - used} requests, {Master.Problem}");
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", null);
        Find.WindowStack.Add(new Dialog_ModSettings(mod));
        mod.TestConnection(Set);
        while (!mod.test.IsCompleted) yield return 0;
        Check(mod.test.Result == null && Set.CallsUsed == used, "signed in again, the test finds nothing wrong: " + mod.test.Result);
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-signed-in");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        Check(Master.NextPlanTick <= Find.TickManager.TicksGame, "closing the settings after a failure plans again at once");
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Problem == "" && Asked == asked + 1, "and the AI is back: " + Master.Problem);
        int planned = Master.NextPlanTick;
        mod.WriteSettings();
        Check(Master.NextPlanTick == planned, "without a failure, closing the settings changes nothing");

        // The player sends every request: one click, one request.
        asked = Asked;
        Set.askFirst = true;
        Say(JsonNode.Parse("""{"lookups":[{"kind":"log","query":"x"}],"events":[],"rolls":[],"notes":"","reason":""}"""));
        Say(Answer());
        Master.PlanNow();
        foreach (int _ in Ticks(600)) yield return 0;
        Check(Asked == asked && !Master.Thinking && Master.AwaitsClick && new Alert_Send().GetReport().active, "nothing is sent before the click, and an alert asks for it");
        ChoiceLetter_Send[] Ready() => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Send>().ToArray();
        Check(Ready().Length == 1 && !Master.Log.Any(line => line.text.Contains("AI request ready")), "one letter asks for it too, and the AI's history says nothing of it");
        Set.service = "openai";
        foreach (int _ in Frames(5)) yield return 0;
        bool renamed = Ready() is [var other] && other.Text.Resolve().Contains("OpenAI");
        Set.service = "claude";
        foreach (int _ in Frames(5)) yield return 0;
        Check(renamed && Ready() is [var back] && back.Text.Resolve().Contains("Claude plan"), "the letter always names the service that would get it");
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-send");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        var talking = AccessTools.Field(typeof(GameMaster), "talk");
        Ready()[0].Choices.First().action();
        Check(Ready().Length == 0 && !Find.Archive.ArchivablesListForReading.OfType<ChoiceLetter_Send>().Any(), "sent from the letter, it is gone, also from the list of old ones");
        for (int i = 0; i < 3000 && talking.GetValue(Master) == null; i++) foreach (int _ in Ticks(1)) yield return 0;
        for (var clock = Stopwatch.StartNew(); !Master.AwaitsClick && Master.Thinking && clock.Elapsed.TotalSeconds < 60;) yield return 0;
        foreach (int _ in Frames(20)) yield return 0;
        Check(Asked == asked + 1 && Master.Thinking && Master.AwaitsClick, $"what the AI looked up needs a click of its own: {Asked - asked} requests");
        bool second = Ready().Length == 1;
        Ready().FirstOrDefault()?.OpenLetter();
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("send-letter");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        foreach (var letter in Ready()) Find.LetterStack.RemoveLetter(letter);
        foreach (int _ in Frames(10)) yield return 0;
        Check(second && Ready().Length == 0 && Master.AwaitsClick && new Alert_Send().GetReport().active, "it gets a letter of its own, which doesn't come back once dismissed, but the alert stays");
        var covered = AccessTools.Field(typeof(GameMaster), "coveredUntil");
        object until = covered.GetValue(Master);
        covered.SetValue(Master, 0);
        Check(!Master.AiInCharge, "without a click, the backup storyteller takes over once the last plan has run out");
        covered.SetValue(Master, until);
        Master.Click();
        for (var clock = Stopwatch.StartNew(); Master.Thinking && clock.Elapsed.TotalSeconds < 60;) yield return 0;
        Check(Asked == asked + 2 && Master.Problem == "" && !Master.AwaitsClick, $"and after that the plan is there: {Asked - asked} requests, {Master.Problem}");
        Master.Click(); // As with a double click on the alert.
        Master.PlanNow();
        foreach (int _ in Ticks(600)) yield return 0;
        Check(Asked == asked + 2 && Master.AwaitsClick && !Master.Thinking, "a click too many does not send the next one");
        while (Master.JustClicked) yield return 0;
        Master.Click();
        Set.aiOn = false;
        foreach (int _ in Frames(5)) yield return 0;
        Set.aiOn = true;
        foreach (int _ in Ticks(600)) yield return 0;
        Check(Asked == asked + 2 && Master.AwaitsClick, "nor does one from before the AI was switched off");
        // The next talk waits with its second request: once until another service is chosen, once for too long.
        foreach (bool late in new[] { false, true })
        {
            Say(JsonNode.Parse("""{"lookups":[{"kind":"log","query":"x"}],"events":[],"rolls":[],"notes":"","reason":""}"""));
            int had = Asked;
            Master.PlanNow(byPlayer: true);
            for (int i = 0; i < 3000 && talking.GetValue(Master) == null; i++) foreach (int _ in Ticks(1)) yield return 0;
            for (var clock = Stopwatch.StartNew(); !Master.AwaitsClick && Master.Thinking && clock.Elapsed.TotalSeconds < 60;) yield return 0;
            bool waits = Master.Thinking && Master.AwaitsClick && Asked == had + 1;
            var giveUp = AccessTools.Field(typeof(Conversation), "giveUpTick");
            if (late) giveUp.SetValue(talking.GetValue(Master), Find.TickManager.TicksGame - 1);
            else Set.service = "claude-key";
            foreach (int _ in Frames(5)) yield return 0;
            Set.service = "claude";
            Check(waits && !Master.Thinking && Asked == had + 1 && Master.Problem.Contains(late ? "not sent in time" : "Another AI service"), $"a waiting request is dropped {(late ? "after half a day" : "when another service is chosen")}: {Master.Problem}");
        }
        Set.askFirst = false;
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Problem == "", "without the option the AI plans by itself again: " + Master.Problem);

        foreach (int _ in BrokenReports()) yield return 0;

        foreach (int _ in EveryBlock()) yield return 0;
        foreach (int _ in WhatTheAiKnows()) yield return 0;

        foreach (int _ in WhoComes()) yield return 0;

        foreach (int _ in TwoColonies()) yield return 0;
        three = Map.mapPawns.FreeColonistsSpawned.First(pawn => pawn.thingIDNumber == three.thingIDNumber); // The game was loaded again.

        foreach (int _ in WebService()) yield return 0;

        foreach (int _ in FightRecords()) yield return 0;
        three = Map.mapPawns.FreeColonistsSpawned.Find(pawn => pawn.thingIDNumber == three.thingIDNumber); // It loads the game once.

        // 8. With another storyteller the mod keeps out of the way.
        Find.Storyteller.def = StorytellerDefOf.Cassandra;
        three.mindState.mentalStateHandler.CurState?.RecoverFromState();
        AccessTools.Field(typeof(MentalBreaker), "ticksUntilCanDoMentalBreak").SetValue(three.mindState.mentalBreaker, 0);
        WakeAll();
        Mood(three, 0.01f);
        asked = Asked;
        Check(RollBreak(three), "with Cassandra the game's dice are untouched");
        foreach (int _ in Ticks(600)) yield return 0;
        Check(Asked == asked && !Master.Thinking, "and Claude is not started");
        Find.Storyteller.def = Catalog.Ours;

        foreach (int _ in PrayersTest()) yield return 0;

        // 9. When nobody is left standing, the man in black comes.
        bool Rescue()
        {
            foreach (QueuedIncident queued in Find.Storyteller.incidentQueue) if (queued.FiringIncident.def.defName == "StrangerInBlackJoin") return true;
            return false;
        }
        var standing = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction.Where(pawn => pawn.RaceProps.Humanlike && !pawn.Downed).ToList();
        foreach (var pawn in standing.Skip(1)) pawn.health.AddHediff(HediffDefOf.Anesthetic);
        bool tooSoon = Rescue();
        standing[0].health.AddHediff(HediffDefOf.Anesthetic);
        Check(!tooSoon && Rescue(), $"the man in black is on his way once all {standing.Count} are down");
        foreach (int _ in Ticks(240)) yield return 0;
        Check(!Rescue() && Map.mapPawns.FreeColonistsSpawned.Any(pawn => pawn.kindDef.defName == "StrangerInBlack" && !pawn.Downed), "and he arrives");

        foreach (int _ in RhythmAndBackup()) yield return 0;
    }

    private static bool NothingPrivate(string report) => !new[] { Environment.UserName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "sk-test" }.Any(each => report.Contains(each, StringComparison.OrdinalIgnoreCase));

    // 7. One plan from a web service, played by a small server of our own, and the settings that go with it.
    private static IEnumerable<int> WebService()
    {
        const string Secret = "sk-test-0123456789wxyz";
        var times = (List<long>)AccessTools.Field(typeof(Settings), "callTimes").GetValue(Set);
        int asked = Asked;
        (Set.service, Set.model) = ("openai", "gpt-6.2-sol");
        foreach (int _ in PlanRound()) yield return 0;
        Check(Asked == asked && Master.Problem.Contains("no API key for OpenAI"), "without a key nothing is asked: " + Master.Problem);
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-no-key");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-no-key");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);

        (Set.Key, Set.program) = (Secret, @"D:\npm\node.exe");
        (Set.correctionModel, Set.correctionEffort, Set.customEffort, Set.repairModel, Set.repairEffort) = ("gpt-6-luna", "medium", "xhigh", "gpt-6.3-astra", "high");
        Set.Write();
        // What the game does when it starts.
        var loaded = LoadedModManager.ReadModSettings<Settings>(RimSlopMod.Instance.Content.FolderName, nameof(RimSlopMod));
        Check(loaded.Service.Id == "openai" && loaded.Model == "gpt-6.2-sol" && loaded.Key == Secret && loaded.Missing == null && loaded.program == Set.program && loaded.CallsUsed == Set.CallsUsed && Set.CallsUsed > 0, "service, model, key, a typed path and the requests used are still there after a restart");
        Check(loaded.Correcting == Set.Correcting && loaded.Writing == ("gpt-6.2-sol", "xhigh", TimeSpan.FromSeconds(840)) && loaded.Repairing == ("gpt-6.3-astra", "high", TimeSpan.FromSeconds(480)), $"so are the models for each job: {loaded.Correcting}, {loaded.Writing}, {loaded.Repairing}");
        (Set.correctionModel, Set.correctionEffort, Set.customEffort, Set.repairModel, Set.repairEffort) = ("", "", "medium", "", "");

        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-openai");
        foreach (int _ in Frames(20)) yield return 0;
        Set.program = Environment.GetEnvironmentVariable("RIMSLOP_PROGRAM");
        foreach (string id in (string[])["antigravity", "claude-key"])
        {
            (Set.service, Set.model) = (id, Service.Get(id).DefaultModel);
            foreach (int _ in Frames(40)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot("settings-" + id);
            Check(RimSlopMod.Instance.height <= 528, $"the settings of {id} fit without scrolling: {RimSlopMod.Instance.height:0}");
            foreach (int _ in Frames(20)) yield return 0;
        }
        int port; // A free one, because several tests can run at once.
        using (var any = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { any.Start(); port = ((System.Net.IPEndPoint)any.LocalEndpoint).Port; }
        (Set.service, Set.model, Set.address) = ("local", "", $"http://localhost:{port}");
        Check(Set.Key == "" && Set.Missing.Contains("No local model"), "another service does not get that key, and a local one needs a model");
        Check(Set.Address == $"http://localhost:{port}/v1", "an address without /v1 is completed");
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-local");
        Check(RimSlopMod.Instance.height <= 528, $"the settings fit while no local model is chosen: {RimSlopMod.Instance.height:0}");
        foreach (int _ in Frames(20)) yield return 0;
        Set.model = "qwen3:8b";
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-other");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);

        const string Ok = """{"usage":{"prompt_tokens":10000,"completion_tokens":500,"total_tokens":12000},"choices":[{"message":{"content":"{\"ok\":true}"}}]}""";
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(Set.Address + "/");
        server.Start();
        int used = Set.CallsUsed;
        RimSlopMod.Instance.TestConnection(Set);
        var test = server.GetContextAsync();
        while (!test.IsCompleted) yield return 0;
        test.Result.Response.Close(System.Text.Encoding.UTF8.GetBytes(Ok), false);
        while (!RimSlopMod.Instance.test.IsCompleted) yield return 0;
        Check(RimSlopMod.Instance.Works && Set.CallsUsed == used + 1, "the connection test of a web service sends one request, which counts: " + RimSlopMod.Instance.test.Result);
        var body = Task.Run(async () =>
        {
            var context = await server.GetContextAsync();
            string sent = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
            string plan = Answer("""[{"title":"From the web","in_hours":5,"steps":[{"do":"letter","title":"Web","text":"Hello."}]}]""").ToJsonString();
            context.Response.Close(System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = plan } }) }.ToJsonString()), false);
            return sent;
        });
        foreach (int _ in PlanRound()) yield return 0;
        Check(Asked == asked && Master.Problem == "" && Master.Plans.Any(item => item.title == "From the web"), "a web service makes the plan, without Claude Code: " + Master.Problem);
        Check(body.IsCompletedSuccessfully && JsonNode.Parse(body.Result) is { } request && (string)request["model"] == "qwen3:8b" && ((string)request["messages"][1]["content"]).Contains("CAN HAPPEN NOW"), "it got the model name and the report");
        Check(Set.UsageDetails == null && Set.Usage.EndsWith("in the last hour."), "a local model has no cost: " + Set.Usage);

        // What a key costs: a connection test at OpenAI, played by the same server, with no window open to see it end.
        var harmony = new Harmony("Sy101.RimSlop.Address");
        string local = Set.Address;
        harmony.Patch(AccessTools.PropertyGetter(typeof(Settings), nameof(Settings.Address)), postfix: new HarmonyMethod(typeof(SelfTest), nameof(OurServer)));
        ourServer = local;
        (Set.service, Set.model) = ("openai", "gpt-6.2-sol");
        Check(Set.UsageDetails == null, "before the first request there is no cost");
        RimSlopMod.Instance.TestConnection(Set);
        test = server.GetContextAsync();
        while (!test.IsCompleted) yield return 0;
        test.Result.Response.Close(System.Text.Encoding.UTF8.GetBytes(Ok), false);
        while (!RimSlopMod.Instance.test.IsCompleted) yield return 0;
        Check(Set.Usage.EndsWith(" 12,000 tokens so far, about $0.04 (estimate)."), "a connection test at OpenAI costs what its tokens do: " + Set.Usage);
        harmony.UnpatchAll(harmony.Id);

        // Through Claude Code with a key: a lookup, a plan with a mistake and its correction.
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "api_key");
        (Set.service, Set.model) = ("claude-key", "sonnet");
        asked = Asked;
        Say(JsonNode.Parse("""{"lookups":[{"kind":"events","query":"trader"}],"events":[],"rolls":[],"notes":"","reason":""}"""));
        Say(Answer("""[{"title":"Bad","in_hours":2,"steps":[{"do":"event","name":"RaidEnmy"}]}]"""));
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", null);
        Check(Asked == asked + 3 && Set.Usage.EndsWith(" 38,400 tokens so far, about $0.10 (estimate).") && Set.UsageDetails.Contains(": 36,000 tokens sent and 2,400 written"), $"lookup, plan and correction all count: {Asked - asked} requests. {Set.Usage} {Set.UsageDetails}");
        // As a player sees it: the normal limit, and without the game asking for a name in front of it.
        Set.callLimit = new Settings().callLimit;
        AccessTools.Field(typeof(RimSlopMod), "limitText").SetValue(RimSlopMod.Instance, null);
        times.RemoveRange(0, times.Count - 3);
        foreach (var window in Find.WindowStack.Windows.OfType<Dialog_GiveName>().ToList()) window.Close(false);
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-cost");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-cost");
        Check(RimSlopMod.Instance.height <= 528, $"with the cost, the settings still fit: {RimSlopMod.Instance.height:0}");
        foreach (int _ in Frames(20)) yield return 0;
        Set.Answered(Set.Service, new AiReply(null, "x", Used: new Used(1_234_567, 80_000, null)));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("settings-cost-unknown");
        Check(Set.Usage.EndsWith(" 1,352,967 tokens so far, about $0.10 (estimate). The price of 1,314,567 of them is not known.") && RimSlopMod.Instance.height <= 528, $"a model without a price adds only its tokens: {Set.Usage} {RimSlopMod.Instance.height:0}");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("story-cost-unknown");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        loaded = LoadedModManager.ReadModSettings<Settings>(RimSlopMod.Instance.Content.FolderName, nameof(RimSlopMod));
        Check(loaded.Usage == Set.Usage && loaded.UsageDetails == Set.UsageDetails, "the cost is still there after a restart: " + loaded.Usage);
        loaded.service = "openai";
        Check(loaded.Usage.EndsWith(" 12,000 tokens so far, about $0.04 (estimate)."), "and each service has its own: " + loaded.Usage);
        loaded.service = "claude";
        Check(loaded.UsageDetails == null, "but a plan has none");
        Set.callLimit = 1000;

        // A service that repeats the key and names a folder of the player, in an answer that is no plan.
        (Set.service, Set.model) = ("local", "qwen3:8b");
        Set.Key = Secret;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Log.Warning($"[Rim Slop] A test: {home} {Secret}");
        var refusing = Task.Run(async () => (await server.GetContextAsync()).Response.Close(System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["note"] = $"No plan for {Secret} in {home}\\models. The end." }.ToJsonString()), false));
        foreach (int _ in PlanRound()) yield return 0;
        string report = ProblemReport.Write();
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "problem-report.txt"), report);
        Check(report.Contains("(200) {\"note\":\"No plan for (key) in ") && report.Contains("models. The end.") && report.Contains("A test: ") && report.Contains("CAN HAPPEN NOW") && NothingPrivate(report), $"an answer that can't be read is in the problem report word for word, without the key and the user name: {report.Length} characters");
        (Set.service, Set.model) = ("claude", "sonnet");
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        report = ProblemReport.Write();
        Check(Master.Problem == "" && report.Contains("(200) {\"note\"") && report.Contains("\"reason\": \"test\"") && report.Split("CAN HAPPEN NOW").Length == 3 && NothingPrivate(report), $"the next try doesn't push the failed one out: {report.Length} characters");
        // A plan that fails while a custom event is being written, and a key right where a long line of the log is cut.
        var (early, late) = (ProblemReport.Sent("A plan", Set.Service, null, "x", "low", "THE PLAN"), ProblemReport.Sent("An event", Set.Service, null, "x", "low", "THE EVENT"));
        early.Reply = late.Reply = Task.FromResult(new AiReply(null, "No."));
        early.Problem = "Too late.";
        Set.keys["mistral"] = "Zq8abcdefghijklmnop0pLm";
        Log.Warning("[Rim Slop] " + new string('x', 481) + Set.keys["mistral"] + new string('x', 1000));
        report = ProblemReport.Write();
        Set.keys.Remove("mistral");
        Check(report.Contains("THE PLAN") && report.Contains("THE EVENT") && report.Contains("Problem: Too late."), "a request that fails after a later one was sent is in the report too");
        Check(!report.Contains("Zq8") && report.Contains("characters left out"), "a key is taken out of a long line before that is cut");
        ProblemReport.Sent("A long one", Set.Service, null, "x", "low", "THE START" + new string('x', 200_000) + "THE END").Reply = Task.FromResult(new AiReply(null, "No."));
        report = ProblemReport.Write();
        Check(report.Length is > 55_000 and <= 60_100 && report.Contains("THE START") && report.Contains("THE END") && report.Contains("characters left out"), $"a long report is cut in the middle, so it fits into an issue on GitHub: {report.Length} characters");
        // The real clipboard, only if what is on it can be put back.
        if (UnityEngine.GUIUtility.systemCopyBuffer is { Length: > 0 } before)
        {
            UnityEngine.GUIUtility.systemCopyBuffer = report;
            bool same = UnityEngine.GUIUtility.systemCopyBuffer.ReplaceLineEndings() == report.ReplaceLineEndings();
            UnityEngine.GUIUtility.systemCopyBuffer = before;
            Check(same, "a report of full length fits on the clipboard");
        }
        (Set.service, Set.model) = ("claude", "sonnet");
    }

    private static string ourServer;
    private static void OurServer(ref string __result) => __result = ourServer;

    private static int tried, stoodIn;
    private static void Break() => throw new InvalidOperationException($"broken report {++tried}");
    private static bool StandInstead() { stoodIn++; return false; }

    // Whatever breaks before the AI is asked, the player hears of it and the stand-in takes over.
    private static IEnumerable<int> BrokenReports()
    {
        void Put(string name, object value) => AccessTools.Field(typeof(GameMaster), name).SetValue(Master, value);
        var harmony = new Harmony("Sy101.RimSlop.Broken");
        var breaks = new HarmonyMethod(typeof(SelfTest), nameof(Break));
        harmony.Patch(AccessTools.Method(typeof(StandIn), nameof(StandIn.Run)), new HarmonyMethod(typeof(SelfTest), nameof(StandInstead))); // Only counted, so that no raid spoils the rest.
        foreach (var part in (MethodBase[])[AccessTools.Constructor(typeof(Scan)), AccessTools.Method(typeof(Scan), nameof(Scan.Tick)), AccessTools.Method(typeof(Briefing), nameof(Briefing.Write))])
        {
            Put("failures", 0);
            Put("problem", "");
            Put("coveredUntil", 0);
            tried = 0;
            int asked = Asked;
            harmony.Patch(part, breaks);
            Master.PlanNow();
            for (int i = 0; i < 6000 && tried == 0; i++) Find.TickManager.DoSingleTick();
            int next = Master.NextPlanTick - Find.TickManager.TicksGame;
            stoodIn = 0;
            foreach (int _ in Ticks(Storyteller.CheckInterval + 10)) yield return 0;
            harmony.Unpatch(part, HarmonyPatchType.Prefix, harmony.Id);
            Check(tried == 1 && Asked == asked && next >= GenDate.TicksPerHour && Master.Problem.Contains("broken report 1"), $"when {part.DeclaringType.Name}{part.Name} breaks, the player is told and it is not tried again at once: {tried} times, next in {next} ticks. {Master.Problem}");
            Check(!Master.Thinking && !Master.AiInCharge && stoodIn > 0 && new Alert_StandIn().GetReport().active, $"and the stand-in runs, with an alert: {stoodIn}");
        }
        harmony.UnpatchAll(harmony.Id);
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Problem == "" && Master.AiInCharge, "once the report works again, the AI is back: " + Master.Problem);

        harmony.Patch(AccessTools.Method(typeof(Briefing), nameof(Briefing.ForWriter)), breaks);
        Set.customEvents = true;
        Workshop.Add(new Draft { id = -4, title = "Never begun", idea = "x", due = Find.TickManager.TicksGame + 3 * GenDate.TicksPerDay });
        Workshop.Update();
        Set.customEvents = false;
        harmony.UnpatchAll(harmony.Id);
        Check(Workshop.Drafts.Count == 0 && Master.Decisions[^1].text.Contains("Never begun"), "a custom event that breaks before it is written is given up: " + Master.Decisions[^1].text);
    }

    private static (Settlement place, Map map) SecondColony()
    {
        TileFinder.TryFindNewSiteTile(out var tile, Map.Tile, 7, 20, selectLandmarkChance: 0, validator: free => TileFinder.IsValidTileForNewSettlement(free));
        var place = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        return (place, GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), null));
    }

    // Two colonies: first the second one has nobody in it, then it becomes the bigger one.
    private static IEnumerable<int> TwoColonies()
    {
        var plans = (List<Planned>)Master.Plans;
        plans.Clear();
        var runDue = AccessTools.Method(typeof(GameMaster), "RunDue");
        void Due(string title) // Without letting any time pass.
        {
            foreach (var item in Master.Plans.Where(item => item.title == title)) item.tick = Find.TickManager.TicksGame;
            runDue.Invoke(Master, null);
        }
        var home = Map;
        var (colony, away) = SecondColony();
        yield return 0;
        int homeId = home.uniqueID, awayId = away.uniqueID;

        var picky = DefDatabase<IncidentDef>.GetNamed("RimSlopTest_Picky");
        IncidentWorker_Picky.Needs = 0;
        IncidentWorker_Picky.Fired.Clear();
        picky.requireColonistsPresent = true;
        const string Visit = """[{"do":"event","name":"RimSlopTest_Picky","target":"home","title":"Odd strangers","text":"They wave.","if_not":"They found nobody."}]""";
        int Logged() => Master.Log.Count(line => line.text.StartsWith("[RimSlopTest_Picky, "));
        int logged = Logged();
        void Come(int giveUpTick) => Steps.RunList(Json.Array(Visit), new Scene(Master, away, new Planned { title = "Far guests", mapId = awayId, giveUpTick = giveUpTick }));
        Come(Find.TickManager.TicksGame + 60_000);
        Check(plans is [{ title: "Far guests" } waiting] && waiting.mapId == awayId && IncidentWorker_Picky.Fired.Count == 0 && Letter("Odd strangers") == null && Letter("Far guests") == null && Logged() == logged, "an event that needs people waits while nobody is there, and nothing is told");
        plans.Clear();
        Come(Find.TickManager.TicksGame);
        Check(plans.Count == 0 && IncidentWorker_Picky.Fired.Count == 0 && Letter("Odd strangers") == null && Letter("Far guests") is ChoiceLetter { Text: var sorry } && sorry.Resolve() == "They found nobody." && Logged() == logged, "in the end the player hears why it never came");
        bool saysYes = picky.Worker.TryExecute(StorytellerUtility.DefaultParmsNow(picky.category, away));
        Check(saysYes && IncidentWorker_Picky.Fired.Count == 0 && Logged() == logged, "one that the game or a mod starts there is not written down either");
        var scan = new Scan();
        while (!scan.Tick()) yield return 0;
        Check(scan.Events.Contains(("home", picky)) && !scan.Events.Contains(("map" + awayId, picky)), "and the AI is not told that it can happen there");
        Pawn Settler() => (Pawn)GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer), CellFinder.RandomClosewalkCellNear(away.Center, away, 10), away);
        var only = Settler();
        IncidentWorker_Picky.Then = () => only.Destroy();
        picky.Worker.TryExecute(StorytellerUtility.DefaultParmsNow(picky.category, away));
        IncidentWorker_Picky.Then = null;
        Check(only.Destroyed && IncidentWorker_Picky.Fired.Count == 1 && Logged() == logged + 1, "one that takes the last person away did happen");
        picky.requireColonistsPresent = false;

        // The second colony becomes the main one while the AI is still thinking about the first.
        string sky = Rolls.PossibleWeather(home)[0].defName;
        Say(Answer("""
            [{"title":"Deal","in_hours":20,"steps":[{"do":"letter","title":"A deal","text":"Pay?","choices":[{"label":"Yes","steps":[{"do":"take_items","name":"Steel","amount":10},{"do":"delay","hours":20},{"do":"items","name":"Steel","amount":7}]},{"label":"No","steps":[]}]}]},
             {"title":"Gift","in_hours":20,"steps":[{"do":"delay","hours":20},{"do":"items","name":"Steel","amount":3}]}]
            """, ""","weather":[{"name":"SKY","hours":5},{"name":"SKY","hours":5}]""".Replace("SKY", sky)));
        Master.PlanNow();
        var talk = AccessTools.Field(typeof(GameMaster), "talk");
        for (int i = 0; i < 6000 && talk.GetValue(Master) == null; i++) Find.TickManager.DoSingleTick();
        int settlers = home.mapPawns.FreeColonistsSpawnedCount + 1;
        for (int i = 0; i < settlers; i++) Settler();
        while (Master.Thinking) yield return 0;
        Check(Colony.Home == away && Master.Problem == "" && plans.Count == 2 && plans.All(item => item.mapId == homeId) && Master.Sky.Any(entry => entry.mapId == homeId) && Master.Sky.All(entry => entry.mapId != awayId), "a plan and its weather belong to the colony the report was about: " + Master.Problem);
        int Steel(Map map) => Colony.Stock(map, ThingDefOf.Steel).Sum(thing => thing.stackCount) + map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).OfType<IThingHolder>().Sum(pod => ThingOwnerUtility.GetAllThingsRecursively(pod).Where(thing => thing.def == ThingDefOf.Steel).Sum(thing => thing.stackCount));
        foreach (var thing in Colony.Stock(away, ThingDefOf.Steel).ToList()) thing.Destroy();
        var bar = ThingMaker.MakeThing(ThingDefOf.Steel);
        bar.stackCount = 60;
        GenPlace.TryPlaceThing(bar, home.mapPawns.FreeColonistsSpawned.First().Position, home, ThingPlaceMode.Near);
        int had = Steel(home);
        Due("Deal");
        Due("Gift");

        GameDataSaveLoader.SaveGame("rimslop-two");
        GameDataSaveLoader.LoadGame("rimslop-two");
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
        plans = (List<Planned>)Master.Plans;
        (home, away) = (Find.Maps.Find(map => map.uniqueID == homeId), Find.Maps.Find(map => map.uniqueID == awayId));
        colony = (Settlement)away.Parent;

        var deal = (ChoiceLetter_Story)Letter("A deal");
        Check(Colony.Home == away && deal.mapId == homeId && Steel(home) == had && Steel(away) == 0 && !deal.Choices.First().disabled, $"after loading, the letter still asks the first colony, which can pay: {deal.mapId}, steel {Steel(home)} and {Steel(away)}");
        deal.Choices.First().action();
        Check(Steel(home) == had - 10 && plans.Any(item => item.title == "A deal" && item.mapId == homeId && item.promised), $"it pays, and what it paid for is meant for it: steel {had} to {Steel(home)}");
        Due("A deal");
        Due("A deal"); // After the delay.
        Due("Gift");
        Check(plans.Count == 0 && Steel(home) == had && Steel(away) == 0, $"and the delayed gifts land there: steel {Steel(home)} and {Steel(away)}, still planned {plans.Count}");

        IIncidentTarget Where(string target, Map map)
        {
            IncidentWorker_Picky.At = null;
            Steps.RunList(Json.Array($$"""[{"do":"event","name":"RimSlopTest_Picky","target":"{{target}}"}]"""), new Scene(Master, map, new Planned { title = "Where", giveUpTick = Find.TickManager.TicksGame }));
            return IncidentWorker_Picky.At;
        }
        Check(Where("home", home) == home && Where("home", away) == away && Where("map" + awayId, home) == away && Where("map" + homeId, away) == home, "events go to the colony the plan meant, whichever is the main one now");
        var check = new Check(scan, home) { At = "test", InChoice = true };
        Steps.CheckList(Json.Array($$"""[{"do":"event","name":"RimSlopTest_Picky","target":"map{{awayId}}"},{"do":"event","name":"RimSlopTest_Picky","target":"home"}]"""), check);
        Check(check.Errors.Count == 0, "and are checked with the names from the report: " + string.Join("; ", check.Errors));

        // A question to the second colony, which is then given up.
        Steps.RunList(Json.Array("""[{"do":"letter","title":"Last deal","text":"Pay?","choices":[{"label":"Yes","steps":[{"do":"take_items","name":"Steel","amount":10},{"do":"items","name":"Steel","amount":4}]},{"label":"No","steps":[]}]}]"""), new Scene(Master, away, new Planned { title = "Last deal" }));
        var last = (ChoiceLetter_Story)Letter("Last deal");
        Check(last.mapId == awayId && last.Choices.First().disabled, "a colony can't pay with what another one has");
        foreach (var pawn in away.mapPawns.FreeColonistsSpawned.ToList()) pawn.Destroy();
        bool empty = Colony.HomeOf(awayId) == away; // Nobody there right now, but still the player's.
        colony.SetFaction(Find.FactionManager.RandomEnemyFaction());
        bool left = Colony.HomeOf(awayId) == home;
        Current.Game.DeinitAndRemoveMap(away, false);
        if (!colony.Destroyed) colony.Destroy();
        Check(empty && left && Colony.HomeOf(awayId) == home && Colony.HomeOf(-1) == home, $"when a colony is gone, the main one takes its place, but not while it is only empty: {empty}, {left}");
        last.Choices.First().action();
        Due("Last deal");
        Check(Steel(home) == had - 6 && plans.Count == 0, $"and pays and gets what was meant for it: steel {had} to {Steel(home)}");
        Check(Map == home, "the test goes on at home");
    }

    // Every building block passes the check and does its thing in the game. Delay and chance are covered by the choice above.
    private static IEnumerable<int> EveryBlock()
    {
        foreach (var condition in Map.gameConditionManager.ActiveConditions.ToList()) condition.End(); // An earlier event may be forcing the weather.
        // The game allows no quests or raids in the first days.
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 20 * GenDate.TicksPerDay);
        Pawn New(PawnKindDef kind, Faction faction)
        {
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, fixedBiologicalAge: 30, canGeneratePawnRelations: false, mustBeCapableOfViolence: true));
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(Map.mapPawns.FreeColonistsSpawned.First().Position, Map, 8), Map);
            return pawn;
        }
        Pawn[] fresh = [New(PawnKindDefOf.Colonist, Faction.OfPlayer), New(PawnKindDefOf.Colonist, Faction.OfPlayer), New(PawnKindDefOf.Colonist, Faction.OfPlayer)];
        New(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction()).guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
        // A prison break needs a cell with a door.
        CellFinder.TryFindRandomCellNear(fresh[0].Position, Map, 40, cell => CellRect.CenteredOn(cell, 3).Cells.All(near => near.InBounds(Map) && near.Standable(Map) && !near.Fogged(Map) && near.GetFirstPawn(Map) == null), out var middle);
        foreach (var cell in CellRect.CenteredOn(middle, 2).EdgeCells)
        {
            var part = ThingMaker.MakeThing(cell == middle + new IntVec3(0, 0, 2) ? ThingDefOf.Door : ThingDefOf.Wall, ThingDefOf.Steel);
            part.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(part, cell, Map);
        }
        var prisoner = PawnGenerator.GeneratePawn(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction());
        GenSpawn.Spawn(prisoner, middle, Map);
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        foreach (var building in Map.listerBuildings.allBuildingsColonist) building.GetComp<CompBreakdownable>()?.Notify_Repaired();
        var scan = new Scan();
        while (!scan.Tick()) yield return 0;
        string Id(int i) => "#" + fresh[i].thingIDNumber;
        var friend = Find.FactionManager.AllFactionsVisible.First(faction => !faction.IsPlayer && faction.HasName && faction.CanEverGiveGoodwillRewards && !faction.HostileTo(Faction.OfPlayer));
        int goodwill = friend.PlayerGoodwill, quests = Find.QuestManager.QuestsListForReading.Count;
        var sky = Rolls.PossibleWeather(Map).First(def => def != Map.weatherManager.curWeather);
        bool Has(int i, string illness) => fresh[i].health.hediffSet.hediffs.Any(hediff => hediff.def.defName == illness);
        Mood(fresh[2], fresh[2].mindState.mentalBreaker.BreakThresholdMinor - 0.01f);
        string gloom = Steps.BreaksFor(fresh[2]).OrderByDescending(name => name.StartsWith("Wander")).First();

        // The player decides how much the report tells.
        var (peopleBefore, daysBefore) = (Set.peopleListed, Set.recentDays);
        var everyone = Colony.People();
        string PeoplePart(int most)
        {
            Set.peopleListed = most;
            return Briefing.Write(Master, scan, Map, out _).Split("\n--- PEOPLE")[1].Split("\n--- ")[0];
        }
        int Listed(string part) => everyone.Count(pawn => part.Contains($"#{pawn.thingIDNumber}:"));
        string some = PeoplePart(2), full100 = PeoplePart(100);
        Check(Listed(some) == 2 && some.Contains($"(and {everyone.Count - 2} more") && Listed(full100) == everyone.Count && !full100.Contains("(and "), $"the report lists as many people as the player wants, and counts the rest: {Listed(some)} and {Listed(full100)} of {everyone.Count}");
        (Set.peopleListed, Set.recentDays, Set.settlementsListed) = (9999, 12, 9999);
        Set.Write();
        var saved = LoadedModManager.ReadModSettings<Settings>(RimSlopMod.Instance.Content.FolderName, nameof(RimSlopMod));
        Check((saved.peopleListed, saved.recentDays, saved.settlementsListed) == (100, 12, 40), $"these settings are saved, and a number that is too high is lowered: {saved.peopleListed}, {saved.recentDays}, {saved.settlementsListed}");
        Set.settlementsListed = 10;
        // Fewer recent days make many lines old at once.
        Set.recentDays = 3;
        var log = (List<LogLine>)AccessTools.Field(typeof(GameMaster), "log").GetValue(Master);
        int covered = Master.CondensedUntil;
        var news = Enumerable.Range(1, 60).Select(i => new LogLine { tick = covered + i, text = $"Old news {i}. {new string('x', 80)}", told = true }).ToList();
        var secret = new LogLine { tick = covered + 1, text = "A secret of the AI" };
        log.InsertRange(0, news);
        log.Insert(0, secret);
        string crowded = Briefing.Write(Master, scan, Map, out int until);
        var markedFrom = AccessTools.Field(typeof(GameMaster), "markedFrom");
        object marked = markedFrom.GetValue(Master);
        markedFrom.SetValue(Master, covered + 2);
        bool oldSave = Briefing.Write(Master, scan, Map, out _).Contains(secret.text);
        markedFrom.SetValue(Master, marked);
        log.RemoveRange(0, news.Count + 1);
        Check(!crowded.Contains(secret.text) && oldSave, "what the player didn't see is not condensed for the history they read, except from before lines were marked");
        Check(until > covered + 1 && until <= covered + 60 && news.All(line => crowded.Contains(line.text) == line.tick < until), $"old lines that don't fit wait for the next plan: {until - covered - 1} of {news.Count} shown");
        var many = Enumerable.Range(1, 60).Select(i => new HediffDef { defName = "RimSlopTest_Illness" + i }).ToList();
        foreach (var illness in many) Catalog.Illnesses.Add(illness, []);
        string sick = Briefing.Write(Master, scan, Map, out _).Split("\n--- ILLNESSES")[1];
        foreach (var illness in many) Catalog.Illnesses.Remove(illness);
        Check(sick.Contains("Flu") && sick.Contains("RimSlopTest_Illness60"), "the illnesses of many mods fit in the report");
        (Set.peopleListed, Set.recentDays) = (peopleBefore, daysBefore);
        Set.Write();

        // Rules for whole events.
        string Problems(string steps, params int[] others)
        {
            var check = new Check(scan, Map) { At = "test", Rares = [.. others.Select(hours => (Rare.BigThreat, Find.TickManager.TicksGame + Steps.Hours(hours)))] };
            Steps.CheckList(JsonNode.Parse(steps).AsArray(), check);
            return string.Join("; ", check.Errors);
        }
        const string Raid = """{"do":"event","name":"RaidEnemy"}""";
        Check(Problems($$"""[{{Raid}},{"do":"delay","hours":5},{{Raid}}]""").Contains("too close"), "a second big threat after a short delay is refused");
        Check(Problems($$"""[{{Raid}},{"do":"delay","hours":100},{{Raid}}]""") == "", "after a long one it is fine: " + Problems($$"""[{{Raid}},{"do":"delay","hours":100},{{Raid}}]"""));
        Check(Problems($$"""[{"do":"chance","percent":50,"steps":[{{Raid}}],"otherwise":[{"do":"delay","hours":2},{{Raid}}]}]""") == "", "either one or the other is one threat");
        Check(Problems($$"""[{"do":"chance","percent":50,"steps":[{{Raid}}]},{"do":"delay","hours":2},{{Raid}}]""").Contains("too close"), "but the steps after them count it");
        string Maybe(string steps, string otherwise = "") => $$"""{"do":"chance","percent":50,"steps":[{{steps}}],"otherwise":[{{otherwise}}]}""";
        const string Wait = """{"do":"delay","hours":100}""", NoOtherwise = """{"do":"chance","percent":50,"steps":[{"do":"delay","hours":100}]}""";
        Check(new[] { Maybe(Wait), Maybe(Wait, Maybe(Wait)), NoOtherwise }.All(chance => Problems($"[{Raid},{chance},{Raid}]").Contains("too close")), "a delay that may not happen doesn't keep big threats apart");
        Check(Problems($"[{Raid},{Maybe(Wait, Wait)},{Raid}]") == "" && Problems($"[{Maybe(Wait)},{Raid},{Wait},{Raid}]") == "", "one that happens either way does");
        Check(Problems($"[{Maybe(Wait + "," + Raid)},{Maybe(Wait)},{Raid}]").Contains("too close"), "two chances in a row can bring two big threats together");
        Check(Problems($"[{NoOtherwise},{Raid}]", 5).Contains("too close") && Problems($"[{NoOtherwise},{Raid}]", 105).Contains("too close") && Problems($"[{NoOtherwise},{Raid}]", 200) == "", "after a chance, other big threats count for the earliest and the latest time");
        int from = 0, to = 0;
        Check(Steps.RareTicks(Json.Array($"[{NoOtherwise},{Raid}]"), ref from, ref to).SequenceEqual([(Rare.BigThreat, 0), (Rare.BigThreat, Steps.Hours(100))]), "and a planned one is kept in mind for both");
        int tooEarly = GameMaster.FirstBigThreatTick - GenDate.TicksPerHour;
        var young = new Check(scan, Map) { At = "test", Tick = tooEarly, Latest = tooEarly };
        Steps.CheckList(Json.Array($"[{NoOtherwise},{Raid}]"), young);
        Check(string.Join("; ", young.Errors).Contains("the first one may come"), "a delay that may not happen doesn't get past the first days");
        string Deal(string first, string last) => Problems($$"""[{"do":"letter","title":"Deal","text":"Pay?","choices":[{"label":"Yes","steps":[{{first}}]},{"label":"No","steps":[{{last}}]}]}]""");
        const string Pay = """{"do":"take_items","name":"steel","amount":5}""";
        Check(Deal(Pay, "") == "" && Deal("", Pay).Contains("last choice must be free"), "the last choice must be free");
        Check(Deal($$"""{"do":"chance","percent":50,"steps":[{{Pay}}]}""", "").Contains("see the price"), "no hidden price inside chance");
        int most = (int)(Steps.GiftLimit(Map) * 0.8f / ThingDefOf.Silver.BaseMarketValue);
        string gift = $$"""{"do":"items","name":"silver","amount":{{most}}}""";
        Check(Deal(gift, gift) == "" && Deal(gift + "," + gift, "").Contains("gifts in this event"), "gifts in different choices don't add up, in the same one they do");
        string later = Catalog.Events.First(def => def.TargetAllowed(Map) && !scan.Has(def) && !Catalog.IsBigThreat(def)).defName;
        string Later(string before) => Problems($$"""[{{before}}{"do":"event","name":"{{later}}"}]""");
        Check(Later("").Contains("can happen now") && Later("""{"do":"delay","hours":30},""") == "" && Deal($$"""{"do":"event","name":"{{later}}"}""", "") == "", $"{later} is not possible now, but may be planned for later or in a choice: {Later("")} / {Later("""{"do":"delay","hours":30},""")}");
        Check(Later(NoOtherwise + ",").Contains("can happen now"), "if it may come at once, it has to be possible now");

        var weak = JsonNode.Parse("""{"strength":0.5}""").AsObject();
        Check((Steps.Points(500, weak, 400), Steps.Points(500, weak), Steps.Points(300, weak, 400)) == (400, 250, 300), "a weak event still gets the least it needs, but never more than normal");

        // An event that works out for itself how many points it needs. More threat, so that weak and normal are far apart.
        var picky = DefDatabase<IncidentDef>.GetNamed("RimSlopTest_Picky");
        float scale = Find.Storyteller.difficulty.threatScale;
        Find.Storyteller.difficulty.threatScale = 5;
        float usual = StorytellerUtility.DefaultThreatPointsNow(Map);
        var (low, full) = (Steps.Points(usual, weak), Steps.Points(usual, new JsonObject()));
        void RunPicky(string steps) => Steps.RunList(Json.Array(steps), new Scene(Master, Map, new Planned { title = "Picky", giveUpTick = Find.TickManager.TicksGame + 60_000 }));
        IncidentWorker_Picky.Needs = (low + full) / 2;
        IncidentWorker_Picky.Dice.Clear();
        RunPicky("""[{"do":"event","name":"RimSlopTest_Picky","target":"home","strength":0.5}]""");
        Check(low < full && IncidentWorker_Picky.Fired.SequenceEqual([full]), $"an event that is only too weak happens at normal strength: {low:0} to {full:0}, fired with {string.Join(", ", IncidentWorker_Picky.Fired)}");
        Check(IncidentWorker_Picky.Dice.Count == 2 && IncidentWorker_Picky.Dice.Distinct().Count() == 1, "weak and normal are compared with the same dice: " + string.Join(", ", IncidentWorker_Picky.Dice));
        // Now it happened too recently as well.
        picky.minRefireDays = 1;
        RunPicky("""[{"do":"event","name":"RimSlopTest_Picky","target":"home","strength":0.5}]""");
        string waiting = Master.Plans.FirstOrDefault(item => item.title == "Picky")?.steps ?? "[]";
        ((List<Planned>)Master.Plans).RemoveAll(item => item.title == "Picky");
        (picky.minRefireDays, IncidentWorker_Picky.Needs) = (0, 0);
        RunPicky(waiting);
        Check(IncidentWorker_Picky.Fired.SequenceEqual([full, low]), $"a weak event that has to wait for another reason stays weak: {waiting}, fired with {string.Join(", ", IncidentWorker_Picky.Fired)}");
        Find.Storyteller.difficulty.threatScale = scale;

        // While the ship starts up, the game's own raids are enough.
        var category = picky.category;
        picky.category = IncidentCategoryDefOf.ThreatBig;
        IncidentWorker_Picky.Fired.Clear();
        var reactor = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Ship_Reactor), new IntVec3(10, 0, 10), Map, WipeMode.Vanish);
        reactor.SetFaction(Faction.OfPlayer);
        reactor.TryGetComp<CompHibernatable>().Startup();
        RunPicky("""[{"do":"event","name":"RimSlopTest_Picky","target":"home"}]""");
        int during = IncidentWorker_Picky.Fired.Count;
        string held = Master.Plans.FirstOrDefault(item => item.title == "Picky")?.steps ?? "[]";
        ((List<Planned>)Master.Plans).RemoveAll(item => item.title == "Picky"); // Or it would count as the next big threat itself.
        int wait = Master.AllowedTick(Map, Rare.BigThreat) - Find.TickManager.TicksGame;
        var taken = Master.RareTicks(Map, []).Where(rare => rare.what == Rare.BigThreat).Select(rare => rare.tick - Find.TickManager.TicksGame).ToList();
        bool gapless = Enumerable.Range(0, 14 * 24).All(hour => taken.Any(tick => Math.Abs(tick - Steps.Hours(hour)) < GameMaster.Gap(Rare.BigThreat)));
        reactor.Destroy();
        RunPicky(held);
        Check(during == 0 && gapless && wait >= 14 * GenDate.TicksPerDay + GameMaster.Gap(Rare.BigThreat) && IncidentWorker_Picky.Fired.Count == 1, $"no big threat is added while the ship starts up: {during}, the next one is {wait} ticks away. Afterwards it comes: {IncidentWorker_Picky.Fired.Count}");
        picky.category = category;

        // The player paid for something that then can't happen: they hear why.
        JsonObject Offer(string price, string more = "") => JsonNode.Parse($$"""{"do":"letter","title":"Offer","text":"Pay?","choices":[{"label":"Yes","steps":[{{price}}{"do":"event","name":"RimSlopTest_Picky"}]{{more}}},{"label":"No","steps":[]}]}""").AsObject();
        JsonArray Checked(JsonObject offer)
        {
            Steps.CheckList([offer], new Check(scan, Map) { At = "test" });
            return (JsonArray)Json.List(offer, "choices").First()["steps"];
        }
        string Excuse(JsonArray steps) => Json.Str((JsonObject)steps[^1], "if_not");
        var promised = Checked(Offer(Pay + ",", ""","if_not":"The <b>bridge</b> was out, Rose says." """));
        Check(Excuse(promised) == "The bridge was out, Rose says." && Excuse(Checked(Offer(Pay + ","))) != "" && Excuse(Checked(Offer(""))) == "", "what the player pays for always has a reason ready, in case it can't come");
        var inner = Checked(JsonNode.Parse($$"""{"do":"letter","title":"Offer","text":"Pay?","choices":[{"label":"Yes","if_not":"Lost.","steps":[{{Pay}},{{Offer("").ToJsonString()}}]},{"label":"No","steps":[]}]}""").AsObject());
        Check(!inner.ToJsonString().Contains("\"if_not\":\"Lost.\""), "a question inside a choice does not borrow the reason of the outer one");
        IncidentWorker_Picky.Needs = float.MaxValue;
        var late = new Planned { title = "Caravan", giveUpTick = Find.TickManager.TicksGame };
        Steps.RunList([promised[^1].DeepClone()], new Scene(Master, Map, late));
        Check(Letter("Caravan") is ChoiceLetter { Text: var reason } && reason.Resolve() == "The bridge was out, Rose says." && !Master.Plans.Any(item => item.title == "Caravan"), "and the player reads it when the right moment never came");
        late = new Planned { title = "Patient", giveUpTick = Find.TickManager.TicksGame + 60_000 };
        Steps.RunList([promised[^1].DeepClone()], new Scene(Master, Map, late));
        Check(Letter("Patient") == null && ((List<Planned>)Master.Plans).RemoveAll(item => item.title == "Patient") == 1, "but not while it can still come");
        Steps.RunList([JsonNode.Parse("""{"do":"event","name":"RimSlopTest_Throws","target":"home","if_not":"They turned back."}""")], new Scene(Master, Map, new Planned { title = "Broken deal" }));
        Check(Letter("Broken deal") != null, "nor is it silent when the event breaks");
        int Told(string title) => Find.LetterStack.LettersListForReading.Count(letter => letter.Label.Resolve() == title);
        const string Breaks = """{"do":"event","name":"RimSlopTest_Throws","target":"home","if_not":"They turned back."}""", Comes = """{"do":"event","name":"RimSlopTest_Picky","target":"home","if_not":"They turned back."}""";
        IncidentWorker_Picky.Needs = 0;
        Steps.RunList(Json.Array($$"""[{{Comes}},{"do":"chance","percent":99,"steps":[{{Breaks}}],"otherwise":[{{Breaks}}]}]"""), new Scene(Master, Map, new Planned { title = "Half a deal" }));
        Steps.RunList(Json.Array($"[{Breaks},{Breaks}]"), new Scene(Master, Map, new Planned { title = "No deal" }));
        Check((Told("Half a deal"), Told("No deal")) == (0, 1), $"no excuse once something came of the choice, and never the same one twice: {Told("Half a deal")}, {Told("No deal")}");
        // The same when a step waited in vain. What comes after it still happens.
        IncidentWorker_Picky.Needs = float.MaxValue;
        const string Bye = """{"do":"letter","title":"Goodbye","text":"They wave."}""";
        void InVain(string title, string steps) => Steps.RunList(Json.Array($"[{steps}]"), new Scene(Master, Map, new Planned { title = title, giveUpTick = Find.TickManager.TicksGame }));
        int Steel() => Colony.Stock(Map, ThingDefOf.Steel).Sum(thing => thing.stackCount) + Map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).OfType<IThingHolder>().Sum(pod => ThingOwnerUtility.GetAllThingsRecursively(pod).Where(thing => thing.def == ThingDefOf.Steel).Sum(thing => thing.stackCount));
        int steelBefore = Steel();
        InVain("Late but fine", Comes + """,{"do":"items","name":"Steel","amount":5}""");
        Check(Steel() == steelBefore + 5 && Told("Late but fine") == 1, $"a step that waited in vain doesn't cancel the gift after it, and the player hears what is missing: steel {steelBefore} to {Steel()}, told {Told("Late but fine")}");
        InVain("Only words", Comes + $$""",{{Bye}},{"do":"goodwill","name":"{{friend.Name}}","amount":1}""");
        Check(Letter("Goodbye") != null && Told("Only words") == 1, $"nor a letter after it, and some goodwill doesn't replace what was promised: told {Told("Only words")}");
        InVain("Bad luck", Comes + $$""",{"do":"chance","percent":0,"steps":[{{Breaks}}],"otherwise":[{{Bye}}]}""");
        InVain("Lucky", Comes + $$""",{"do":"chance","percent":99,"steps":[{{Breaks}}],"otherwise":[{{Breaks}}]}""");
        Check((Told("Bad luck"), Told("Lucky")) == (1, 1), $"the excuse is told once, also after a chance: {Told("Bad luck")}, {Told("Lucky")}");
        InVain("Two waits", $"{Comes},{Comes}");
        var patient = Master.Plans.FirstOrDefault(item => item.title == "Two waits");
        Check(patient != null && Json.Array(patient.steps).Count == 1 && patient.giveUpTick > Find.TickManager.TicksGame + GenDate.TicksPerHour && Told("Two waits") == 0, "the step after it gets its own time to wait: " + patient?.steps);
        ((List<Planned>)Master.Plans).RemoveAll(item => item.title == "Two waits");
        IncidentWorker_Picky.Needs = 0;

        // The world map. Two factions of our own, because every test world is different. South keeps the one settlement it starts with.
        Faction Fresh(string def)
        {
            FactionGenerator.CreateFactionAndAddToManager(FactionDef.Named(def));
            return Find.FactionManager.AllFactionsListForReading.Last();
        }
        var (north, south, pirates) = (Fresh("OutlanderCivil"), Fresh("OutlanderCivil"), Fresh("Pirate"));
        (north.Name, south.Name, pirates.Name) = ("Northern Pact", "Southern League", "Red Knives");
        north.TryAffectGoodwillWith(south, -north.GoodwillWith(south), canSendMessage: false, canSendHostilityLetter: false);
        Settlement Build(string name)
        {
            TileFinder.TryFindNewSiteTile(out var tile, Map.Tile, 7, 20, selectLandmarkChance: 0, validator: free => TileFinder.IsValidTileForNewSettlement(free));
            var built = SettleUtility.AddNewHome(tile, north);
            built.Name = name;
            return built;
        }
        var (east, old) = (Build("Eastwatch"), Build("Oldbridge"));
        var last = Find.WorldObjects.Settlements.First(place => place.Faction == south);
        last.Name = "Lonely Hill";
        string World(string fields) => $$"""{{{fields}},"title":"Far away","text":"News from the road."}""";
        string Change(string action, string name, string owner = "") => World($"\"do\":\"settlement\",\"action\":\"{action}\",\"name\":\"{name}\",\"faction\":\"{owner}\"");
        string Relate(string one, string other, string to = "hostile") => World($"\"do\":\"relations\",\"name\":\"{one}\",\"faction\":\"{other}\",\"to\":\"{to}\"");
        string Camp(string name, string kind) => World($"\"do\":\"camp\",\"name\":\"{name}\",\"kind\":\"{kind}\",\"hours\":100");
        void Refused(string step, string because, string what)
        {
            string problems = Problems($"[{step}]");
            Check(problems.Contains(because), $"{what}: {problems}");
        }
        Refused(Change("destroy", "Lonely Hill"), "last one", "the last settlement of a faction is safe");
        Refused(Change("destroy", "East Wach Hill"), "Did you mean: Eastwatch", "an unknown settlement gives suggestions");
        var longer = Build("Eastwatch Hill");
        Check(Colony.Settlement("eastwatch", Map, out string unclear) == east, "a settlement is found although another name contains its name: " + unclear);
        longer.Destroy();
        north.Name = "Greater Southern League"; // Comes first in the list.
        Check(Colony.Faction("southern league") == south, "and so is a faction");
        north.Name = "Northern Pact";
        Refused(Change("take", "Eastwatch", "Northern Pact"), "already belongs", "a settlement can't be taken by its owner");
        Refused(Relate("Red Knives", "Northern Pact", "ally"), "nothing can change", "a permanent enemy stays one");
        Refused(Relate("Northern Pact", Faction.OfPlayer.Name), "goodwill", "relations are not about the player");
        Refused(Relate("Northern Pact", "Northern Pact"), "two different", "a faction has no relation with itself");
        Refused(Relate("Northern Pact", "Southern League", "neutral"), "already are neutral", "nothing to change is a mistake");
        Refused(Relate("Nothern Crowd", "Southern League"), "Northern Pact", "an unknown faction gives suggestions");
        Refused("""{"do":"relations","name":"Northern Pact","faction":"Southern League","to":7},{"do":"settlement","action":["x"]},{"do":"camp","name":"Red Knives","kind":"castle"}""", "kind must be", "wrong kinds of values are mistakes, not crashes");
        if (Find.FactionManager.AllFactionsVisible.FirstOrDefault(faction => faction.def.layerWhitelist?.Count > 0) is { } orbital)
            Refused(Change("found", "", orbital.Name), "on the ground", "who lives in orbit builds nothing on the ground");
        // What the player would lose something by.
        var request = east.GetComponent<TradeRequestComp>();
        request.expiration = Find.TickManager.TicksGame + 1000;
        Refused(Change("destroy", "Eastwatch"), "waiting for goods", "a settlement that waits for goods stays");
        request.Disable();
        var travellers = CaravanMaker.MakeCaravan([PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer)], Faction.OfPlayer, Find.WorldGrid.Surface.GetClosestTile_NewTemp(Map.Tile), true);
        if (travellers.pather.StartPath(east.Tile, null)) Refused(Change("destroy", "Eastwatch"), "caravan is on its way", "one the player's caravan walks to stays too");
        var traveller = travellers.PawnsListForReading[0];
        travellers.Destroy();
        Find.WorldPawns.RemoveAndDiscardPawnViaGC(traveller); // Left alive without a caravan, the game sometimes fails on it.
        var wanted = Quest.MakeRaw();
        wanted.AddPart(new QuestPart_SpawnWorldObject { worldObject = east });
        Find.QuestManager.Add(wanted);
        Refused(Change("take", "Eastwatch", "Southern League"), "a quest needs it", "so does one that a quest needs");
        Find.QuestManager.Remove(wanted);
        var pods = (TravellingTransporters)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.TravellingTransporters);
        (pods.Tile, pods.destinationTile) = (Map.Tile, east.Tile);
        pods.SetFaction(Faction.OfPlayer);
        Find.WorldObjects.Add(pods);
        Refused(Change("destroy", "Eastwatch"), "transport pods", "and one that pods are flying to");
        pods.Destroy();
        var crowd = Enumerable.Range(1, 12).Select(i => Build("Crowd " + i)).ToList();
        Refused(Change("found", "", "Southern League"), "enough settlements", "a crowded neighbourhood gets no more settlements");
        foreach (var place in crowd) place.Destroy();
        string Two(int hours) => Problems($$"""[{{Change("destroy", "Eastwatch")}},{"do":"delay","hours":{{hours}}},{{Change("take", "Oldbridge", "Southern League")}}]""");
        Check(Two(5).Contains("too close to another settlement change") && Two(73) == "", $"settlement changes keep their distance: {Two(5)} / {Two(73)}");
        string MaybeTwo(string chance) => Problems($"[{Change("destroy", "Eastwatch")},{chance},{Change("take", "Oldbridge", "Southern League")}]");
        Check(MaybeTwo(Maybe(Wait)).Contains("too close to another settlement change") && MaybeTwo(Maybe(Wait, Wait)) == "", "a delay that may not happen doesn't keep them apart either");
        string chosen = $$"""[{"do":"delay","hours":1},{{Change("destroy", "Eastwatch")}},{"do":"letter","title":"Help?","text":"Well?","choices":[{"label":"Yes","steps":[{{Change("take", "Oldbridge", "Southern League")}}]},{"label":"No","steps":[]}]}]""";
        int start = 0, end = 0;
        var planned = Steps.RareTicks(Json.Array(chosen), ref start, ref end).Distinct().ToList();
        Check(Problems(chosen) == "" && planned.SequenceEqual([(Rare.Settlement, GenDate.TicksPerHour)]), $"what the player chooses is exempt, and only what comes anyway counts as planned: {string.Join(", ", planned)} {Problems(chosen)}");
        Check(Problems($$"""[{{Relate("Northern Pact", "Southern League")}},{"do":"delay","hours":60},{{Relate("Northern Pact", "Southern League", "neutral")}}]""") == "", "a war and a later peace fit in one event");
        Check(Problems($$"""[{{Relate("Northern Pact", "Southern League")}},{"do":"letter","title":"Peace?","text":"Well?","choices":[{"label":"Yes","steps":[{{Relate("Northern Pact", "Southern League", "neutral")}}]},{"label":"No","steps":[]}]}]""") == ""
            && Problems($$"""[{{Change("take", "Eastwatch", "Southern League")}},{"do":"letter","title":"Help?","text":"Well?","choices":[{"label":"Yes","steps":[{{Change("take", "Eastwatch", "Northern Pact")}}]},{"label":"No","steps":[]}]}]""") == "", "the player may end a war or win a settlement back in the same event");
        Refused(Change("found", "Eastwatch", "Southern League"), "already is a settlement called", "a new settlement needs a name of its own");
        Refused(Camp("Red Knives", "work site"), "only: ", "a camp a faction can't have tells what it can have");
        var campDeal = JsonNode.Parse($$"""{"do":"letter","title":"Tip","text":"Pay?","choices":[{"label":"Yes","steps":[{{Pay}},{{Camp("Red Knives", "bandit camp")}}]},{"label":"No","steps":[]}]}""").AsObject();
        Check(Excuse(Checked(campDeal)) != "", "a paid tip about a camp has a reason ready too");
        void RunWorld(string step) => Steps.RunList(Json.Array($"[{step}]"), new Scene(Master, Map, new Planned { title = "World" }));
        RunWorld(Change("destroy", "Lonely Hill"));
        Check(!last.Destroyed && Letter("Far away") == null && Master.Decisions[^1].text.Contains("last one") && Master.lastSettlementTick < Find.TickManager.TicksGame, "the same is asked again when it happens, and then there is no letter: " + Master.Decisions[^1].text);
        var similar = Build("Stonefield 2");
        RunWorld(Change("destroy", "Stonefield"));
        Check(!similar.Destroyed && Letter("Far away") == null && Master.Decisions[^1].text.Contains("no longer there"), "and one that is gone by then is not replaced by one with a similar name: " + Master.Decisions[^1].text);
        similar.Destroy();
        bool Links(string title, WorldObject place) => place != null && Letter(title) is { } letter && letter.lookTargets.PrimaryTarget.WorldObject == place;
        float Tiles(WorldObject place) => Find.WorldGrid.ApproxDistanceInTiles(Map.Tile, place.Tile);
        string Titled(string step, string title) => step.Replace("Far away", title);
        Site CampOf(Faction owner) => Find.WorldObjects.Sites.FirstOrDefault(site => site.Faction == owner);
        bool Stays(Site site) => site != null && site.GetComponent<TimeoutComp>().TicksLeft is > 0 and <= 100 * GenDate.TicksPerHour && Tiles(site) is >= 7 and <= 28;
        var known = Find.WorldObjects.Settlements.ToHashSet();
        Settlement Founded() => Find.WorldObjects.Settlements.FirstOrDefault(place => !known.Contains(place) && place.Tile != old.Tile);

        // The raid comes last: while there is fighting, other things may have to wait.
        (string step, Func<bool> worked)[] blocks =
        [
            ("""{"do":"letter","title":"Block letter","text":"Hello."}""", () => Letter("Block letter") != null),
            ("""{"do":"items","name":"silver","amount":50}""", () => true),
            ($$"""{"do":"goodwill","name":"{{friend.Name}}","amount":7}""", () => friend.PlayerGoodwill > goodwill),
            ($$"""{"do":"mood","who":"{{Id(0)}}","amount":5,"hours":10,"text":"block"}""", () => fresh[0].needs.mood.thoughts.memories.Memories.OfType<Thought_Story>().Any()),
            ($$"""{"do":"illness","who":"{{Id(0)}}","name":"Flu"}""", () => Has(0, "Flu")),
            ($$"""{"do":"weather","name":"{{sky.defName}}","hours":5}""", () => Map.weatherManager.curWeather == sky),
            ($$"""{"do":"mental_break","who":"{{Id(2)}}","name":"{{gloom}}"}""", () => fresh[2].InMentalState),
            ("""{"do":"inspiration","who":"random","name":"Frenzy_Work"}""", () => Map.mapPawns.FreeColonistsSpawned.Any(pawn => pawn.InspirationDef?.defName == "Frenzy_Work")),
            ("""{"do":"party"}""", null), // Depends on the hour and the people, so waiting is fine too.
            ($$"""{"do":"social_fight","who":"{{Id(0)}}","with":"{{Id(1)}}"}""", () => fresh[0].MentalStateDef == MentalStateDefOf.SocialFighting),
            ("""{"do":"breakdown"}""", () => Map.listerBuildings.allBuildingsColonist.Any(building => building.GetComp<CompBreakdownable>() is { BrokenDown: true })),
            ("""{"do":"prison_break","who":"PRISONER"}""".Replace("PRISONER", "#" + prisoner.thingIDNumber), () => PrisonBreakUtility.IsPrisonBreaking(prisoner)),
            ("""{"do":"slave_rebellion","who":"random"}""", () => Map.mapPawns.AllPawnsSpawned.Any(pawn => pawn.IsSlave && SlaveRebellionUtility.IsRebelling(pawn))),
            ($$"""{"do":"quest","name":"{{scan.Quests.First(quest => Catalog.FromTheGame(quest)).defName}}"}""", () => Find.QuestManager.QuestsListForReading.Count > quests),
            ("""{"do":"event","name":"FarmAnimalsWanderIn","title":"Block animals","text":"They look lost."}""", () => Letter("Block animals") is ChoiceLetter letter
                && letter.Text.Resolve() is var words && words.StartsWith("They look lost.") && words.Length > 20 && !words.Contains("BASETEXT")),
            ("""{"do":"event","name":"ShipChunkDrop","title":"Block chunk","text":"Something burns up."}""", () => Letter("Block chunk") is ChoiceLetter { Text: var words } && words.Resolve() == "Something burns up."),
            (Titled(Relate("northern pact", "Southern League"), "Block war"), () => north.RelationKindWith(south) == FactionRelationKind.Hostile && south.RelationKindWith(north) == FactionRelationKind.Hostile && Letter("Block war")?.relatedFaction == north),
            (Titled(Relate("Southern League", "Northern Pact", "ally"), "Block alliance"), () => north.RelationKindWith(south) == FactionRelationKind.Ally && south.RelationKindWith(north) == FactionRelationKind.Ally && Letter("Block alliance") != null),
            (Titled(Change("destroy", "Eastwatch"), "Block ruins"), () => east.Destroyed && Find.WorldObjects.DestroyedSettlementAt(east.Tile) is { } ruins && ruins.Faction == north && Links("Block ruins", ruins)),
            (Titled(Change("take", "Oldbridge", "Southern League"), "Block taken"), () => Find.WorldObjects.SettlementAt(old.Tile) is { Name: "Oldbridge" } taken && taken != old && taken.Faction == south && !Find.WorldObjects.AnyDestroyedSettlementAt(old.Tile) && Links("Block taken", taken)),
            (Titled(Change("found", "New Haven", "Southern League"), "Block founded"), () => Founded() is { Name: "New Haven" } built && built.Faction == south && Tiles(built) is >= 7 and <= 28 && Links("Block founded", built)),
            (Titled(Camp("Red Knives", "bandit camp"), "Block bandits"), () => Stays(CampOf(pirates)) && CampOf(pirates).ActualThreatPoints > 0 && Links("Block bandits", CampOf(pirates))),
            (Titled(Camp("Northern Pact", "work site"), "Block work site"), () => Stays(CampOf(north)) && Links("Block work site", CampOf(north))),
            // The weakest raid there is must still bring someone.
            ("""{"do":"event","name":"RaidEnemy","strength":0.3,"title":"Block raid","text":"They come."}""", () => Letter("Block raid") != null && Map.attackTargetsCache.TargetsHostileToColony.Any()),
        ];
        // Who is protected in the game stays well here too.
        string Sick(string name) => $$"""{"do":"illness","who":"{{Id(1)}}","name":"{{name}}"}""";
        void Infect(string name)
        {
            Rolls.Releasing = true;
            Steps.RunList(Json.Array($"[{Sick(name)}]"), new Scene(Master, Map, new Planned { title = "Protected" }));
            Rolls.Releasing = false;
        }
        Check(Problems($"[{Sick("Malaria")}]") == "", "an illness for someone healthy is fine: " + Problems($"[{Sick("Malaria")}]"));
        var pill = fresh[1].health.AddHediff(HediffDef.Named("PenoxycylineHigh"));
        Refused(Sick("Malaria"), "not someone in the colony who can get that illness", "medicine protects from an illness");
        Infect("Malaria");
        Check(!Has(1, "Malaria"), "also when it was planned before the medicine");
        fresh[1].health.RemoveHediff(pill);
        if (ModsConfig.BiotechActive)
        {
            var gene = fresh[1].genes.AddGene(DefDatabase<GeneDef>.GetNamed("DiseaseFree"), true);
            Refused(Sick("HeartAttack"), "not someone in the colony who can get that illness", "genes protect too");
            Infect("HeartAttack");
            Check(!Has(1, "HeartAttack"), "and genes protect from a heart attack");
            fresh[1].genes.RemoveGene(gene);
        }

        var run = AccessTools.Method(typeof(GameMaster), "Run");
        foreach (var (step, worked) in blocks)
        {
            WakeAll();
            NoThreats();
            var steps = new JsonArray(JsonNode.Parse(step));
            var check = new Check(scan, Map) { At = "test", InChoice = true };
            Steps.CheckList(steps, check);
            string kind = (string)steps[0]["do"], title = "Block test " + kind;
            if (kind == "quest")
            {
                // As if another quest had just been impossible, in the same tick.
                AccessTools.Field(typeof(IncidentWorker), "lastCheckCanRunTick").SetValue(IncidentDefOf.GiveQuest_Random.Worker, Find.TickManager.TicksGame);
                AccessTools.Field(typeof(IncidentWorker), "lastCanRunResult").SetValue(IncidentDefOf.GiveQuest_Random.Worker, false);
            }
            run.Invoke(Master, [new Planned { title = title, steps = steps.ToJsonString(), giveUpTick = Find.TickManager.TicksGame + 60_000 }]);
            bool waits = Master.Plans.Any(item => item.title == title);
            string trouble = string.Join("; ", check.Errors.Concat(Master.Decisions.Where(line => line.text.Contains(title)).Select(line => line.text)));
            Check(check.Errors.Count == 0 && (worked == null ? !trouble.Contains("broke and") : trouble == "" && !waits && worked()), $"building block {kind}{(waits ? " (waits for a better moment)" : "")} {trouble}");
            yield return 0;
        }
        // What the AI then reads about the world.
        RunWorld(Camp("Southern League", "outpost"));
        Refused(Camp("Red Knives", "outpost"), "3 camps", "a fourth camp is too many");
        string world = Briefing.Write(Master, scan, Map, out _);
        string PartOf(string title) => world.Split("\n--- " + title)[1].Split("\n--- ")[0];
        Check(PartOf("SETTLEMENTS NEARBY").Contains("Oldbridge: ") && !world.Contains("Eastwatch: ") && PartOf("CAMPS AND").Contains("bandit camp: ") && PartOf("CAMPS AND").Contains("Red Knives, gone in 100 hours"), "the report shows settlements and camps nearby: " + PartOf("SETTLEMENTS NEARBY") + PartOf("CAMPS AND"));
        Check(PartOf("FACTIONS AMONG").Contains("Northern Pact and Southern League: allies") && PartOf("FACTIONS AMONG").Contains("Red Knives with everyone"), "and how factions stand with each other:" + PartOf("FACTIONS AMONG"));
        Check(world.Contains("The next settlement change may come 72 hours from now"), "and when the next settlement change is allowed: " + world.Split('\n')[^1]);
        string league = Briefing.Lookup(JsonNode.Parse("""{"kind":"faction","query":"southern league"}""").AsObject(), Master, scan);
        Check(league.Contains("Oldbridge: ") && league.Contains("Allies: Northern Pact") && league.Contains("Red Knives"), "a lookup tells the same about one faction: " + league);
        Set.settlementsListed = 1;
        world = Briefing.Write(Master, scan, Map, out _);
        Set.settlementsListed = 10;
        Check(PartOf("SETTLEMENTS NEARBY").Contains(" more not listed)") && PartOf("SETTLEMENTS NEARBY").Trim().Split('\n').Length == 3, "and lists as many settlements as the player wants");
        foreach (var pawn in Map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.HostileTo(Faction.OfPlayer)).ToList()) pawn.Destroy();
        foreach (var pawn in Map.mapPawns.FreeColonistsSpawned) pawn.mindState.mentalStateHandler.CurState?.RecoverFromState();

        // A second colony has its own machines, parties and raids.
        var home = Map;
        var (colony, away) = SecondColony();
        yield return 0;
        var distant = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.AllDefs.First(def => def.HasComp(typeof(CompBreakdownable)) && def.size.Area == 1 && !def.MadeFromStuff)), away.Center, away);
        distant.SetFaction(Faction.OfPlayer);
        Steps.RunList([new JsonObject { ["do"] = "breakdown", ["name"] = distant.ThingID }], new Scene(Master, home, new Planned { title = "Far machine", rollKey = "breakdown:" + distant.ThingID }));
        Check(Colony.Home == home && distant.GetComp<CompBreakdownable>().BrokenDown, "a held breakdown happens in the colony it is about: " + Master.Decisions[^1].text);
        Steps.RunList([new JsonObject { ["do"] = "party" }], new Scene(Master, home, new Planned { title = "Far party", rollKey = "party:map-1", giveUpTick = Find.TickManager.TicksGame + 60_000 }));
        Check(Master.Decisions[^1].text.Contains("the place for it is gone") && !Master.Plans.Any(item => item.title == "Far party"), "a held party is never moved to another colony: " + Master.Decisions[^1].text);
        var lastThreat = AccessTools.Field(typeof(StoryState), "lastThreatBigTick");
        object threatAtHome = lastThreat.GetValue(home.StoryState);
        lastThreat.SetValue(home.StoryState, -1); // The raid from above would count as well.
        lastThreat.SetValue(away.StoryState, Find.TickManager.TicksGame);
        Check(Master.AllowedTick(home, Rare.BigThreat) >= Find.TickManager.TicksGame + GameMaster.Gap(Rare.BigThreat), "a raid on one colony keeps the next one away from the other too");
        lastThreat.SetValue(away.StoryState, -1);
        var ship = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Ship_Reactor), new IntVec3(10, 0, 10), away, WipeMode.Vanish);
        ship.SetFaction(Faction.OfPlayer);
        ship.TryGetComp<CompHibernatable>().Startup();
        Check(Master.AllowedTick(home, Rare.BigThreat) >= Find.TickManager.TicksGame + 14 * GenDate.TicksPerDay + GameMaster.Gap(Rare.BigThreat), "and so does a ship that starts up there");
        lastThreat.SetValue(home.StoryState, threatAtHome);
        Current.Game.DeinitAndRemoveMap(away, false);
        if (!colony.Destroyed) colony.Destroy();
        Check(Map == home, "the test goes on at home");

        // Each reason for a mood counts on its own, however many there are. Only the same one stacks, as in the game.
        var sad = fresh[2];
        var feelings = sad.needs.mood.thoughts;
        void Feel(string reason, int amount) => Steps.RunList([new JsonObject { ["do"] = "mood", ["who"] = Id(2), ["amount"] = amount, ["hours"] = 10, ["text"] = reason }], new Scene(Master, Map, new Planned { title = "Moods" }));
        string Rows()
        {
            var rows = new List<Thought>();
            feelings.GetDistinctMoodThoughtGroups(rows);
            return string.Join(", ", rows.OfType<Thought_Story>().Select(row => $"{row.LabelCap} x{feelings.memories.NumMemoriesInGroup(row)} {feelings.MoodOffsetOfGroup(row):0}"));
        }
        Feel("helped a stranger", 6);
        float moodBefore = feelings.TotalMoodOffset();
        Feel("bad omen", -10);
        Check(Rows() == "Helped a stranger x1 6, Bad omen x1 -10" && Math.Abs(feelings.TotalMoodOffset() - moodBefore + 10) < 0.01f, "two story moods are two rows with their full effect: " + Rows());
        for (int i = 0; i < 6; i++) Feel("bad omen", -10);
        for (int i = 1; i <= 5; i++) Feel("reason " + i, i);
        Check(Rows().StartsWith("Helped a stranger x1 6, Bad omen x5 ") && Rows().EndsWith(", Reason 1 x1 1, Reason 2 x1 2, Reason 3 x1 3, Reason 4 x1 4, Reason 5 x1 5"), "no reason pushes out another: " + Rows());
        feelings.memories.RemoveMemoriesOfDef(DefDatabase<ThoughtDef>.GetNamed("RimSlop_StoryMood"));

        // A random breakdown finds the one unhappy person. A single hit could be luck, so it has to work every time.
        var moods = Colony.People().Where(pawn => pawn.needs?.mood != null).ToDictionary(pawn => pawn, pawn => pawn.needs.mood.CurLevel);
        foreach (var pawn in moods.Keys) Mood(pawn, 1);
        Mood(sad, sad.mindState.mentalBreaker.BreakThresholdMinor - 0.01f);
        void RandomBreak() => Steps.RunList([new JsonObject { ["do"] = "mental_break", ["who"] = "random", ["name"] = gloom }], new Scene(Master, Map, new Planned { title = "Random break", giveUpTick = Find.TickManager.TicksGame + 60_000 }));
        int hits = 0;
        for (int i = 0; i < 10; i++)
        {
            sad.mindState.mentalStateHandler.CurState?.RecoverFromState();
            WakeAll();
            RandomBreak();
            if (sad.InMentalState) hits++;
        }
        Check(hits == 10 && moods.Count > 3, $"a random breakdown hits the one unhappy person of {moods.Count}: {hits} of 10 times");
        RandomBreak();
        Check(((List<Planned>)Master.Plans).RemoveAll(item => item.title == "Random break") == 1, "and waits while that person already has one");
        sad.mindState.mentalStateHandler.CurState?.RecoverFromState();
        Mood(sad, 1);
        RandomBreak();
        Check(!sad.InMentalState && Master.Decisions.Any(line => line.text == "\"Random break\": nobody could have a breakdown"), "with nobody unhappy the player can read that it did not happen");
        foreach (var (pawn, level) in moods) Mood(pawn, level);

        fresh[1].Name = new NameTriple("Rose", "Rose", "Smith");
        // The AI's #numbers of people are for us, not for the player.
        string rose = Id(1);
        string shown = Colony.ForPlayer($"Rose {rose}'s bed, Rose Smith {rose}, Rose ({rose}). Ask {rose}! {rose} in room #5, #99999999");
        Check(shown == "Rose's bed, Rose Smith, Rose. Ask Rose! Rose in room #5, #99999999", "people's numbers are not shown, other numbers stay: " + shown);
        Check(Colony.ForPlayer($"They chose a primrose {rose}") == "They chose a primrose Rose", "a word that only ends like a name is not the name");
        shown = Colony.ForPlayer($"昨晚Rose {rose}在Rose{rose}的床上，Rose（{rose}）问{rose}是否。Roses {rose} Bett, Rose {rose}s Bett");
        Check(shown == "昨晚Rose在Rose的床上，Rose问Rose是否。Roses Bett, Roses Bett", "nor in languages without spaces or with other endings: " + shown);
        var body = New(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction());
        body.Kill(null);
        Check(body.Corpse?.Spawned == true && Colony.ForPlayer($"{Colony.Tag(body)} was buried") == $"{Text.Clean(body.LabelShort, 30)} was buried", "nor are those of the dead who are not in the chronicle");
        body.Corpse?.Destroy();
        var buried = new LogLine { text = "Greta #987654321 died", lasting = true }; // In a grave, only the chronicle knows her.
        ((List<LogLine>)Master.Chronicle).Add(buried);
        Check(Colony.ForPlayer("For Greta #987654321, room #987654321") == "For Greta, room #987654321", "nor of those in a grave");
        ((List<LogLine>)Master.Chronicle).Remove(buried);
        var stranger = Find.WorldPawns.AllPawnsAlive.First(pawn => pawn.RaceProps.Humanlike && pawn.Name != null);
        Check(Colony.ForPlayer($"{Colony.Tag(stranger)} left room #{stranger.thingIDNumber}") == $"{Text.Clean(stranger.LabelShort, 30)} left room #{stranger.thingIDNumber}", "nor are those of people who left, but only after their name");
        Steps.RunList([JsonNode.Parse($$"""{"do":"letter","title":"Old Smith {{rose}} asks","text":"Smith {{rose}} waits.","choices":[{"label":"Hug Rose {{rose}}","steps":[]},{"label":"Leave","steps":[]}]}""")], new Scene(Master, Map, new Planned { title = "Numbers" }));
        Steps.RunList(Json.Array($$"""[{"do":"mood","who":"{{rose}}","amount":1,"hours":5,"text":"misses Rose {{rose}}"},{"do":"event","name":"FarmAnimalsWanderIn","target":"home","title":"Herd for Rose {{rose}}","text":"Rose {{rose}} smiles."},{"do":"letter","title":"Plain for Rose {{rose}}","text":"Rose {{rose}} nods."}]"""), new Scene(Master, Map, new Planned { title = "Numbers" }));
        var asksRose = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().FirstOrDefault(letter => letter.about.Contains("Smith"));
        var seen = new[] { Letter("Herd for"), Letter("Plain for"), asksRose }.OfType<ChoiceLetter>().SelectMany(letter => new[] { letter.Label.Resolve(), letter.title ?? "", letter.Text.Resolve() }.Concat(letter.Choices.Select(option => (string)AccessTools.Field(typeof(DiaOption), "text").GetValue(option))))
            .Concat(fresh[1].needs.mood.thoughts.memories.Memories.OfType<Thought_Story>().Select(thought => thought.LabelCap)).ToList();
        Check(seen.Count > 12 && seen.Contains("Hug Rose") && seen.Contains("Misses Rose") && seen.All(text => !text.Contains(rose)), "nor in letters, choices and moods: " + string.Join(" / ", seen));
        if (asksRose != null) asksRose.choices = """[{"label":"Yes","steps":[]},{"label":"No","steps":[]}]""";

        // Someone dies while there are stories about them.
        Say(Answer($$"""
            [{"title":"Drawing","in_hours":0,"why":"Rose needs a hobby.","steps":[{"do":"letter","title":"A drawing","text":"Rose drew something.","choices":[{"label":"Look","steps":[]},{"label":"No","steps":[]}]}]},
             {"title":"Only Rose","in_hours":30,"steps":[{"do":"delay","hours":1},{"do":"inspiration","who":"{{Id(1)}}","name":"Frenzy_Work"}]},
             {"title":"Paid gift","in_hours":30,"steps":[{"do":"letter","title":"For Rose","text":"Enjoy."},{"do":"letter","title":"Morning","text":"The sun rose."},{"do":"items","name":"steel","amount":5}]}]
            """));
        foreach (int _ in PlanRound()) yield return 0;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(Letter("A drawing") != null && Master.Decisions.Any(line => line.text == "Drawing: Rose needs a hobby."), $"the reason is shown once it happened: {Master.Problem}");
        string about = $$"""{"do":"inspiration","who":"{{Id(1)}}","name":"Frenzy_Work"}""";
        const string Price = """{"do":"take_items","name":"Steel","amount":5}""", Gift = """{"do":"items","name":"Steel","amount":5}""";
        string Option(string label, string steps = "") => $$"""{"label":"{{label}}","steps":[{{steps}}]}""";
        string Ask(string title, params string[] options) => $$"""{"do":"letter","title":"{{title}}","text":"What now?","choices":[{{string.Join(",", options)}}]}""";
        string few = Ask("Too few", Option("Train Rose"), Option("No"));
        foreach (string letter in (string[])[few, Ask("Not free", Option("Buy", Price + "," + Gift), Option("Sell", Price + "," + Gift), Option("Ask Rose")),
            Ask("Four ways", Option("Train Rose", Gift), Option("Pay a teacher", $$"""{{Price}},{"do":"delay","hours":1},{"do":"chance","percent":50,"steps":[{{about}}]}"""), Option("Pay for a feast", $"{Price},{about},{Gift}"), Option("Watch as the sun rose"))])
            Steps.RunList([JsonNode.Parse(letter)], new Scene(Master, Map, new Planned { title = "Choices" }));
        int far = Find.TickManager.TicksGame + GenDate.TicksPerDay;
        foreach (var (title, steps) in ((string, string)[])[("Only a question", few), ("Gift and question", Gift + "," + few), ("Question in a question", Ask("Outer", Option("Pay", Price + "," + few), Option("Wait", Gift), Option("No")))])
            ((List<Planned>)Master.Plans).Add(new Planned { id = -8, title = title, tick = far, giveUpTick = far, steps = $"[{steps}]" });
        ((List<Planned>)Master.Plans).Add(new Planned { id = -8, title = "昨晚", tick = far, giveUpTick = far, steps = $$"""[{"do":"letter","title":"昨晚","text":"她{{rose}}在哭。"}]""" });
        fresh[1].Kill(null);
        Check(!Master.Plans.Any(item => item.title == "昨晚"), "a story that names the dead by number is withdrawn in a language without spaces too");
        Check(asksRose != null && !Find.LetterStack.LettersListForReading.Contains(asksRose), "a letter that only names the dead by number is withdrawn");
        Check(Colony.ForPlayer($"Rose {rose} is gone. Remember {rose}.") == $"Rose is gone. Remember {rose}.", "the numbers of the dead are not shown either");
        string rest = Master.Plans.FirstOrDefault(item => item.title == "Paid gift")?.steps ?? "";
        Check(Letter("A drawing") == null && !Master.Plans.Any(item => item.title == "Only Rose"), "stories about the dead are withdrawn");
        var trade = Json.Array("""[{"do":"event","name":"TraderCaravanArrival","if_not":"Rose scared them off."}]""");
        Check(Steps.Strip(trade, fresh[1]) && trade.Count == 1 && !trade.ToJsonString().Contains("Rose"), "a reason that names the dead is replaced, and the event still comes");
        Check(rest.Contains("Steel") && rest.Contains("sun rose") && !rest.Contains("Rose"), "but the gift still comes: " + rest);

        // And the choices about her.
        string Left(IEnumerable<JsonObject> choices) => string.Join("; ", choices.Select(choice => $"{Json.Str(choice, "label")}: {string.Join(", ", Json.List(choice, "steps").Select(step => Json.Str(step, "do")))}"));
        var ways = Letter("Four ways") as ChoiceLetter_Story;
        string open = Left(Json.Array(ways?.choices).OfType<JsonObject>());
        Check(open == "Pay for a feast: take_items, items; Watch as the sun rose: ", "a choice that names the dead or did nothing else goes, one with another effect stays: " + open);
        Check(Letter("Too few") == null && Letter("Not free") == null && Master.Decisions.Count(line => line.text.Contains("Too few\" was withdrawn") || line.text.Contains("Not free\" was withdrawn")) == 2, "a letter without two choices or a free last one is withdrawn");
        JsonArray Coming(string title) => Json.Array(Master.Plans.FirstOrDefault(item => item.title == title)?.steps);
        string outer = Left(Coming("Question in a question").OfType<JsonObject>().SelectMany(step => Json.List(step, "choices")));
        Check(!Master.Plans.Any(item => item.title == "Only a question") && Coming("Gift and question") is [JsonObject only] && Json.Str(only, "do") == "items" && outer == "Wait: items; No: ", "the same goes for planned letters, and for letters inside choices: " + outer);
        ((List<Planned>)Master.Plans).RemoveAll(item => item.id == -8);
        if (ways != null) Find.LetterStack.RemoveLetter(ways);

        // The same while Claude is still thinking about a report in which she lived.
        fresh[0].Name = new NameTriple("Lily", "Lily", "Smith");
        Say(Answer("""[{"title":"Too late","in_hours":30,"steps":[{"do":"letter","title":"Lily","text":"Lily looks at the graves."}]},{"title":"Still fine","in_hours":30,"steps":[{"do":"letter","title":"Quiet","text":"Nothing moves."}]},{"title":"Farewell","in_hours":0,"steps":[{"do":"letter","title":"A grave for Rose","text":"Rose is dead.","choices":[{"label":"Bury Rose","steps":[]},{"label":"Say nothing","steps":[]}]}]}]"""));
        Master.PlanNow();
        var talk = AccessTools.Field(typeof(GameMaster), "talk");
        for (int i = 0; i < 6000 && talk.GetValue(Master) == null; i++) Find.TickManager.DoSingleTick();
        fresh[0].Kill(null);
        while (Master.Thinking) yield return 0;
        Check(Master.Problem == "" && !Master.Plans.Any(item => item.title == "Too late") && Master.Plans.Any(item => item.title == "Still fine"), "a plan made before a death says nothing about the dead: " + Master.Problem);
        Check(Master.NextPlanTick <= Find.TickManager.TicksGame + GenDate.TicksPerDay / 4, "and the next plan comes soon");
        foreach (int _ in Ticks(120)) yield return 0;
        var grave = Letter("A grave for Rose") as ChoiceLetter_Story;
        Check(grave != null && Left(Json.Array(grave.choices).OfType<JsonObject>()) == "Bury Rose: ; Say nothing: ", "a letter about a death, planned after it, comes with its choices");
        if (grave != null) Find.LetterStack.RemoveLetter(grave);

        // The same for everyone who leaves, but not for those who stay.
        var trader = new TradeShip(DefDatabase<TraderKindDef>.AllDefs.First(kind => kind.orbital), null);
        var pod = new ActiveTransporterInfo();
        foreach (var (way, leaves, kind, action) in ((string, bool, GuestStatus?, Action<Pawn>)[])[
            ("sold", true, GuestStatus.Prisoner, pawn => pawn.PreTraded(TradeAction.PlayerSells, fresh[2], trader)),
            ("released", true, GuestStatus.Prisoner, GenGuest.PrisonerRelease),
            ("a released slave", true, GuestStatus.Slave, GenGuest.SlaveRelease),
            ("banished", true, null, pawn => PawnBanishUtility.Banish(pawn)),
            ("banished from a caravan, to die there", true, null, pawn =>
            {
                pawn.DeSpawn();
                pawn.inventory.DestroyAll();
                var caravan = CaravanMaker.MakeCaravan([pawn], Faction.OfPlayer, Map.Tile, true);
                pawn.health.AddHediff(HediffDefOf.Anesthetic); // Those who can't walk mostly die at once.
                PawnBanishUtility.Banish(pawn);
                if (!caravan.Destroyed) caravan.Destroy();
            }),
            ("sent away in a pod", true, GuestStatus.Prisoner, pawn => { pawn.DeSpawn(); pod.innerContainer.TryAdd(pawn); FactionGiftUtility.GiveGift([pod], Colony.Settlements[0]); }),
            ("recruited", false, GuestStatus.Prisoner, pawn => RecruitUtility.Recruit(pawn, Faction.OfPlayer)),
            ("enslaved", false, GuestStatus.Prisoner, pawn => pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave)),
            ("a colonist let out of prison", false, null, pawn => { pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner); GenGuest.PrisonerRelease(pawn); })])
        {
            var person = New(kind == null ? PawnKindDefOf.Colonist : PawnKindDefOf.Pirate, kind == null ? Faction.OfPlayer : Find.FactionManager.RandomEnemyFaction());
            person.Name = new NameTriple("Violet", "Violet", "Smith");
            if (kind is { } status) person.guest.SetGuestStatus(Faction.OfPlayer, status);
            ((List<Planned>)Master.Plans).Add(new Planned { id = -9, title = "About Violet", tick = far, giveUpTick = far, steps = """[{"do":"letter","title":"Violet","text":"Violet sings."}]""" });
            action(person);
            int kept = ((List<Planned>)Master.Plans).RemoveAll(item => item.id == -9);
            bool told = Master.Log.Any(line => line.text.StartsWith(Colony.Tag(person) + " was "));
            Check(kept == (leaves ? 0 : 1) && told == leaves && Colony.People().Contains(person) != leaves, $"{way}: what was planned about them {(leaves ? "is withdrawn, and the AI is told" : "stays")}");
            if (!person.Destroyed) person.Destroy();
        }

        // Only children of the colony belong in its history.
        int Births() => Master.Chronicle.Count(line => line.text.EndsWith(" had a child"));
        int births = Births();
        var dog = New(DefDatabase<PawnKindDef>.GetNamed("Husky"), Faction.OfPlayer);
        var guest = New(PawnKindDefOf.Colonist, Find.FactionManager.RandomNonHostileFaction());
        Hediff_Pregnant.DoBirthSpawn(dog, null);
        TaleRecorder.RecordTale(TaleDefOf.GaveBirth, guest, fresh[2]);
        Check(Births() == births, "animals and guests who give birth are no milestone");
        TaleRecorder.RecordTale(TaleDefOf.GaveBirth, fresh[2], guest);
        Check(Births() == births + 1 && Master.Chronicle[^1].text.StartsWith(Colony.Tag(fresh[2])), "a colonist who gives birth is");
        foreach (var pawn in Map.mapPawns.AllPawnsSpawned.Where(pawn => pawn == guest || pawn.def == dog.def).ToList()) pawn.Destroy();

        // The game says nothing when somebody gives birth or dies in captivity, so the player must not read it in the history.
        var captive = New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        captive.DeSpawn();
        Find.WorldPawns.PassToWorld(captive);
        string tag = Colony.Tag(captive);
        TaleRecorder.RecordTale(TaleDefOf.GaveBirth, captive, guest);
        captive.Kill(null);
        Check(captive.Dead && !Master.Chronicle.Concat(Master.Log).Any(line => line.text.Contains(tag)), "a birth or death far away that the game keeps quiet about is not written down");

        // Allies help in a good share of serious fights, and only then.
        var help = Find.Storyteller.storytellerComps.Find(comp => comp is StorytellerComp_AlliedHelp);
        var arrivals = Map.StoryState.lastFireTicks;
        int Help()
        {
            AccessTools.Field(typeof(DangerWatcher), "lastUpdateTick").SetValue(Map.dangerWatcher, -10000);
            AccessTools.Field(typeof(IncidentWorker), "lastCheckCanRunTick").SetValue(((StorytellerCompProperties_FactionInteraction)help.props).incident.Worker, -1);
            return Enumerable.Range(0, 2000).Sum(_ => Find.Storyteller.MakeIncidentsForInterval(help, [Map]).Count(incident => incident.def.defName == "RaidFriendly"));
        }
        void SetTie(Faction faction, FactionRelationKind kind) => faction.RelationWith(Faction.OfPlayer).kind = Faction.OfPlayer.RelationWith(faction).kind = kind;
        var kinds = Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer).ToDictionary(faction => faction, faction => faction.PlayerRelationKind);
        foreach (var faction in kinds.Keys.Where(faction => kinds[faction] == FactionRelationKind.Ally)) SetTie(faction, FactionRelationKind.Neutral);
        var enemy = Find.FactionManager.AllFactionsVisible.First(faction => faction.def.permanentEnemy && faction.def.humanlikeFaction);
        var fighters = Enumerable.Range(0, 6).Select(_ => New(DefDatabase<PawnKindDef>.GetNamed("Mercenary_Gunner"), enemy)).ToList();
        LordMaker.MakeNewLord(enemy, new LordJob_AssaultColony(enemy), Map, fighters);
        arrivals.Remove(IncidentDefOf.RaidFriendly);
        int friendless = Help();
        var ally = kinds.Keys.First(faction => faction.def.CanEverBeNonHostile && faction.def.humanlikeFaction && !faction.temporary && faction.HostileTo(enemy));
        SetTie(ally, FactionRelationKind.Ally);
        int helped = Help();
        arrivals[IncidentDefOf.RaidFriendly] = Find.TickManager.TicksGame - GenDate.TicksPerDay;
        int again = Help();
        arrivals.Remove(IncidentDefOf.RaidFriendly);
        foreach (var fighter in fighters) fighter.Destroy();
        // Two who only stand around: enough for the game's own check, but no high danger.
        AccessTools.Field(typeof(DangerWatcher), "lastColonistHarmedTick").SetValue(Map.dangerWatcher, -10000);
        var idle = Enumerable.Range(0, 2).Select(_ => New(DefDatabase<PawnKindDef>.GetNamed("Mercenary_Gunner"), enemy)).ToList();
        int small = Help();
        bool possible = IncidentDefOf.RaidFriendly.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(IncidentDefOf.RaidFriendly.category, Map));
        foreach (var fighter in idle) fighter.Destroy();
        Check(helped is > 60 and < 230 && (friendless, again, small) == (0, 0, 0) && possible, $"allies come in {helped} of 2000 moments of a fight. Without allies {friendless}, a day after the last time {again}, without high danger {small}, though the game would allow it: {possible}");
        foreach (var (faction, kind) in kinds) SetTie(faction, kind);

        // The correction fails, but the first answer had a good part.
        Say(Answer("""[{"title":"Good part","in_hours":30,"steps":[{"do":"letter","title":"Quiet","text":"Nothing moves."}]},{"title":"Bad part","in_hours":30,"steps":[{"do":"nonsense"}]}]"""));
        Say(null, "crash");
        int before = Asked;
        foreach (int _ in PlanRound()) yield return 0;
        Check(Asked == before + 2 && Master.Problem == "" && Master.Plans.Any(item => item.title == "Good part") && !Master.Plans.Any(item => item.title == "Bad part"), "without a correction the good part of a plan is used: " + Master.Problem);

        // The AI may drop its own ideas, but not what the player picked.
        int day = Find.TickManager.TicksGame + GenDate.TicksPerDay;
        var plans = (List<Planned>)Master.Plans;
        plans.Add(new Planned { id = -7, title = "Own idea", tick = day, giveUpTick = day, steps = """[{"do":"letter","title":"Idea","text":"x"}]""" });
        Steps.RunList([JsonNode.Parse("""{"do":"letter","title":"Paid deal","text":"Pay?","choices":[{"label":"Yes","steps":[{"do":"delay","hours":30},{"do":"items","name":"Steel","amount":5}]},{"label":"No","steps":[]}]}""")], new Scene(Master, Map, new Planned { title = "Paid deal" }));
        ((ChoiceLetter_Story)Letter("Paid deal")).Choices.First().action();
        foreach (int _ in Ticks(120)) yield return 0; // Now only the part after the delay is left.
        var deal = plans.Find(item => item.title == "Paid deal");
        Say(Answer("[]", $",\"cancel\":[-7,{deal.id}]"));
        foreach (int _ in PlanRound()) yield return 0;
        Check(!plans.Any(item => item.id == -7) && deal.tick > Find.TickManager.TicksGame && plans.Remove(deal) && LastReport.Contains("Paid deal (the player chose this"), "the AI can cancel its own ideas, but not what the player picked: " + Master.Problem);

        // Time goes on while Claude thinks. A plan is checked for the time it is accepted.
        int gap = GameMaster.Gap(Rare.BigThreat);
        var lastBig = AccessTools.Field(typeof(StoryState), "lastThreatBigTick");
        object realLastBig = lastBig.GetValue(Map.StoryState);
        NoThreats();
        void StartTalk()
        {
            plans.Clear();
            Master.PlanNow();
            for (int i = 0; i < 6000 && talk.GetValue(Master) == null; i++) Find.TickManager.DoSingleTick();
        }
        void HalfADay() => Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 12 * GenDate.TicksPerHour);

        Say(Answer($$"""[{"title":"Far enough","in_hours":30,"steps":[{{Raid}}]}]"""));
        before = Asked;
        AccessTools.Field(typeof(GameMaster), "failures").SetValue(Master, 1);
        StartTalk();
        lastBig.SetValue(Map.StoryState, Find.TickManager.TicksGame + 36 * GenDate.TicksPerHour - gap); // Six hours too close, if the answer came at once.
        Master.PlanSoon();
        HalfADay();
        while (Master.Thinking) yield return 0;
        Check(Asked == before + 1 && plans.Any(item => item.title == "Far enough" && item.tick == Find.TickManager.TicksGame + 30 * GenDate.TicksPerHour), "a big threat that is far enough away once the answer is here is fine: " + Master.Problem);
        Check(Master.NextPlanTick <= Find.TickManager.TicksGame + GenDate.TicksPerDay / 4, "a big moment while Claude thinks is remembered, also when the try before failed");

        // Here it was fine when the first answer came, but not any more once the correction has failed.
        Say(Answer($$"""[{"title":"Second raid","in_hours":30,"steps":[{{Raid}}]},{"title":"Bad part","in_hours":30,"steps":[{"do":"nonsense"}]}]"""));
        Say(null, "crash");
        before = Asked;
        lastBig.SetValue(Map.StoryState, -1);
        StartTalk();
        int other = Find.TickManager.TicksGame + 36 * GenDate.TicksPerHour + gap;
        plans.Add(new Planned { id = -8, title = "Other raid", tick = other, giveUpTick = other, steps = $"[{Raid}]" });
        var corrected = AccessTools.Field(typeof(Conversation), "corrected");
        while (talk.GetValue(Master) is { } running && !(bool)corrected.GetValue(running)) yield return 0;
        HalfADay();
        while (Master.Thinking) yield return 0;
        Check(Asked == before + 2 && Master.Problem == "" && LastReport.Contains("unknown step") && !LastReport.Contains("too close to another") && !plans.Any(item => item.title == "Second raid"), "without a correction, the first answer is checked again for the time it is used: " + Master.Problem);
        plans.Clear();
        lastBig.SetValue(Map.StoryState, realLastBig);

        // Two letters, and enough for only one of them. No time passes from here on.
        var gold = ThingMaker.MakeThing(ThingDefOf.Gold);
        gold.stackCount = 60;
        GenPlace.TryPlaceThing(gold, Map.mapPawns.FreeColonistsSpawned.First().Position, Map, ThingPlaceMode.Near);
        int Gold() => Colony.Stock(Map, ThingDefOf.Gold).Sum(thing => thing.stackCount);
        int had = Gold();
        foreach (string title in (string[])["First deal", "Second deal"])
            Steps.RunList([JsonNode.Parse($$"""
                {"do":"letter","title":"{{title}}","text":"Pay?","choices":[
                    {"label":"Yes","steps":[{"do":"take_items","name":"Gold","amount":{{had - 20}}},{"do":"delay","hours":1},{"do":"take_items","name":"Gold","amount":10},{"do":"letter","title":"Thanks","text":"Done."}]},
                    {"label":"No","steps":[]}]}
                """)], new Scene(Master, Map, new Planned { title = title }));
        var (first, second) = ((ChoiceLetter_Story)Letter("First deal"), (ChoiceLetter_Story)Letter("Second deal"));
        var early = second.Choices.ToList(); // As if the window had been open all along.
        Check(!early[0].disabled && !first.Choices.First().disabled, "each of two letters can be paid on its own");
        first.Choices.First().action();
        string after = Master.Plans.LastOrDefault(item => item.title == "First deal")?.steps ?? "";
        Check(Gold() == 10 && after.Contains("Thanks") && !after.Contains("take_items"), $"the whole price is taken at once and only once: gold {had} to {Gold()}, still to come {after}");
        Check(second.Choices.First().disabled, "what paid for the first letter can't pay for the second");
        early[0].action();
        Check(Gold() == 10 && Letter("Second deal") != null && !Master.Plans.Any(item => item.title == "Second deal") && Find.WindowStack.IsOpen<Dialog_NodeTreeWithFactionInfo>(), "an option that can't be paid any more gives nothing, and the letter opens again");
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        second.Choices.ElementAt(1).action();
        Check(Letter("Second deal") == null && Gold() == 10 && Master.Log.Any(line => line.text.Contains("\"Second deal\" with: No")), "the free choice still works");
        foreach (var thing in Colony.Stock(Map, ThingDefOf.Gold).ToList()) thing.Destroy();
    }

    // Makes the game's own code roll each kind for real.
    private static IEnumerable<int> RollEverything(Pawn one, Pawn two, Pawn three)
    {
        RollBreak(three);
        Mood(two, 1);
        var inspire = AccessTools.Method(typeof(InspirationHandler), "CheckStartRandomInspiration");
        for (int i = 0; i < 200_000 && !Master.Held.Any(roll => roll.kind == "inspiration"); i++) inspire.Invoke(two.mindState.inspirationHandler, null);
        Check(!two.Inspired, "the inspiration waits");
        Map.lordsStarter.TryStartRandomGathering();
        DebugSettings.alwaysSocialFight = true;
        bool fought = one.interactions.CheckSocialFightStart(InteractionDefOf.Insult, two);
        DebugSettings.alwaysSocialFight = false;
        Check(!fought && !one.InMentalState && !two.InMentalState, "the social fight waits, and the log does not claim one");
        var giver = Catalog.IllnessGivers.First(pair => pair.Key.defName == "HeartAttack");
        if (ModsConfig.BiotechActive)
        {
            var gene = one.genes.AddGene(DefDatabase<GeneDef>.GetNamed("DiseaseFree"), true);
            Check(!giver.Value.TryApply(one) && !Master.Held.Any(roll => roll.kind == "illness"), "a heart attack that genes prevent is not held");
            one.genes.RemoveGene(gene);
        }
        var bionic = one.health.AddHediff(HediffDef.Named("BionicHeart"), one.RaceProps.body.AllParts.First(part => part.def.defName == "Heart"));
        Check(!giver.Value.TryApply(one) && !Master.Held.Any(roll => roll.kind == "illness"), "nor one that a bionic heart prevents");
        one.health.RemoveHediff(bionic);
        Check(!giver.Value.TryApply(one) && !one.health.hediffSet.HasHediff(giver.Key), "the heart attack waits");
        var building = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Battery") is var battery && battery.HasComp(typeof(CompBreakdownable)) ? battery
            : DefDatabase<ThingDef>.AllDefs.First(def => def.HasComp(typeof(CompBreakdownable)) && def.size.Area == 1 && !def.MadeFromStuff)), CellFinder.RandomClosewalkCellNear(one.Position, Map, 8), Map);
        building.SetFaction(Faction.OfPlayer);
        var comp = building.GetComp<CompBreakdownable>();
        AccessTools.Field(typeof(CompBreakdownable), "powerComp").SetValue(comp, null); // So that it counts as running.
        for (int i = 0; i < 2_000_000 && !Master.Held.Any(roll => roll.kind == "breakdown"); i++) comp.CheckForBreakdown();
        Check(!comp.BrokenDown, "the breakdown waits");
        var prisoner = PawnGenerator.GeneratePawn(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction());
        GenSpawn.Spawn(prisoner, CellFinder.RandomClosewalkCellNear(one.Position, Map, 8), Map);
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        PrisonBreakUtility.StartPrisonBreak(prisoner);
        Check(!PrisonBreakUtility.IsPrisonBreaking(prisoner), "the prison break waits");
        yield return 0;
    }

    // ---- The test with the real Claude: a few days of real play ----

    // ---- Custom events ----

    private static Workshop Workshop => Master.Workshop;

    // From an idea in a plan to the event itself, with a real rehearsal in a second copy of the game.
    private static IEnumerable<int> CustomEvents()
    {
        Set.program = Environment.GetEnvironmentVariable("RIMSLOP_PROGRAM");
        (Set.callLimit, Set.timeoutSeconds, Set.customModel, Set.repairModel, Set.repairEffort) = (1000, 5, "claude-haiku-5-5", "claude-sonnet-5-6", "high");
        Set.service = "claude-key"; // Paid, to see that these requests are counted too.
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "api_key");
        Set.Key = "sk-not-for-the-copy";
        void Write(string code, string more = "[]") => Say(new JsonObject { ["look_up"] = JsonNode.Parse(more), ["code"] = code });

        // Switched off, the AI hears nothing of it.
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Check(!File.ReadAllText(Path.Combine(Fake, "args-01.txt")).Contains("in_days") && !LastReport.Contains("CUSTOM EVENTS"), "switched off, custom events are not offered");
        Set.customEvents = true;

        Say(Answer("[]", ""","custom":{"missing":"","title":"A raid","in_days":3,"why":"x","idea":"Raiders come."}"""));
        foreach (int _ in PlanRound()) yield return 0;
        Check(Workshop.Drafts.Count == 0, "an idea without a reason why nothing else can do it is not taken");

        Say(Answer("[]", ""","custom":{"missing":"No step can bring in a hurt stranger.","title":"The hunted stranger","in_days":1,"why":"Mercy has a price.","idea":"A hurt stranger asks for shelter.\nThose who hunt them get in touch soon after."}"""));
        Write("", """["PawnGenerator","ThingDef: steel","Settings"]""");
        Write("public class Event : StoryEvent { public override void Start() { System.IO.File.Delete(\"x\"); Def<ThingDef>(\"Steeel\"); } }");
        Write("public class Event : StoryEvent { public override void Start() { Def<ThingDef>(\"Steeel\"); End(); } }");
        Write("public class Event : StoryEvent { public override void Start() { } public override void EveryHour() { if (HoursPassed > 30) Letter(Kept<Pawn>(\"nobody\").LabelShort, \"x\"); } }");
        Write("```csharp\nusing System;\n" + Protocol.WriterExample + "\n```");
        foreach (int _ in PlanRound()) yield return 0;
        Check(Workshop.Drafts.Count == 1 && Workshop.Drafts[0].due - Find.TickManager.TicksGame > 2.9f * GenDate.TicksPerDay, "the idea is taken, and never for sooner than three days");
        Set.callLimit = Set.CallsUsed + 1;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Status.StartsWith("waiting: half") && Directory.GetFiles(Fake, "prompt-*.txt").Length == 3, "half of the requests are left for planning: " + Workshop.Status);
        for (int i = 0; i < 3; i++)
        {
            Workshop.Stop(); // As when a save is loaded.
            foreach (int _ in Frames(2)) yield return 0;
        }
        Check(Workshop.Drafts.Count == 1 && Workshop.Drafts[0].tries == 0, "waiting does not count as a try, however often the game is loaded");
        Set.callLimit = 1000;
        Set.askFirst = true;
        Workshop.Stop();
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.AwaitsClick && Master.AwaitsClick && Workshop.Drafts[0].tries == 0 && Directory.GetFiles(Fake, "prompt-*.txt").Length == 3, "a custom event waits for the player's click too: " + Workshop.Status);
        string now = Set.service;
        Set.service = "mistral"; // Without a key.
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Drafts.Count == 1 && !Master.AwaitsClick, "while the player sets up another service, it is kept and can't be sent");
        Set.service = now;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.AwaitsClick, "and then it waits again");
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "none"); // It is refused, so the answers below are still there.
        Master.Click();
        foreach (int _ in Frames(5)) yield return 0;
        Check(!Workshop.AwaitsClick, "and goes on after it: " + Workshop.Status);
        while (!Workshop.Status.StartsWith("waiting:")) yield return 0;
        Set.askFirst = false;
        var clock = Stopwatch.StartNew();
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "none");
        for (int i = 0; i < 3; i++)
        {
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 6 * GenDate.TicksPerHour);
            foreach (int _ in Frames(5)) yield return 0;
            while (Workshop.Drafts.Count > 0 && !Workshop.Status.StartsWith("waiting:") && clock.Elapsed.TotalSeconds < 30) yield return 0;
        }
        Check(Workshop.Drafts.Count == 1 && Workshop.Status.Contains("not signed in"), "signed out, an idea waits and is not given up: " + Workshop.Status);
        Environment.SetEnvironmentVariable("RIMSLOP_LOGIN", "api_key");
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 6 * GenDate.TicksPerHour);
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Drafts.Count == 1 && Workshop.Drafts[0].tries == 1, "a request that is sent does");
        clock.Restart();
        bool shown = false;
        while (Workshop.Drafts.Count > 0 && clock.Elapsed.TotalMinutes < 12 && !Workshop.Status.StartsWith("waiting:"))
        {
            if (!shown && Workshop.Status == "in rehearsal" && !LongEventHandler.AnyEventNowOrWaiting)
            {
                shown = true;
                Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
                AccessTools.Field(typeof(MainTabWindow_Story), "page").SetValue(null, Enum.ToObject(AccessTools.Field(typeof(MainTabWindow_Story), "page").FieldType, 2));
                AccessTools.Field(typeof(MainTabWindow_Story), "spoilers").SetValue(null, true);
                foreach (int _ in Frames(40)) yield return 0;
                ScreenshotTaker.TakeNonSteamShot("custom-rehearsal");
                foreach (int _ in Frames(20)) yield return 0;
                Find.MainTabsRoot.EscapeCurrentTab(false);
                string own = GenFilePaths.ConfigFolderPath, copy = Path.Combine(Path.GetTempPath(), "RimSlop-rehearsal-" + Environment.ProcessId, "Config");
                bool Has(string folder) => Directory.GetFiles(folder, "Mod_*RimSlop*.xml").Any(file => File.ReadAllText(file).Contains(Set.Key));
                Check(Has(own) && Directory.GetFiles(copy, "Mod_*RimSlop*.xml").Length == 1 && !Has(copy), "API keys are not copied for the rehearsal");
                Check(System.Xml.Linq.XDocument.Load(Directory.GetFiles(copy, "Mod_*RimSlop*.xml")[0]).Descendants("customEvents").SingleOrDefault()?.Value == "True" && Set.UsageDetails != null, "but the other settings are, also once something was paid");
            }
            yield return 0;
        }
        var prompts = Directory.GetFiles(Fake, "prompt-*.txt").Order().Skip(1).Select(File.ReadAllText).ToList();
        Check(prompts.Count > 6 && Set.UsageDetails.Contains($": {(prompts.Count + 1) * 12_000:N0} tokens sent"), $"every request for a custom event is in the cost: {prompts.Count + 1} requests. {Set.Usage} {Set.UsageDetails}");
        Check(prompts[1].Contains("CUSTOM EVENTS") || prompts.Count > 1, "the report has its part");
        Check(prompts.Count > 3 && prompts[3].Contains("static Pawn GeneratePawn(") && prompts[3].Contains("Steel (steel)") && prompts[3].Contains("not an allowed type"), "lookups show what the game offers, and nothing else");
        Check(prompts.Count > 4 && prompts[4].Contains("System.IO.File.Delete is not allowed"), "forbidden code is sent back");
        Check(UsedModels().Skip(3).Take(3).SequenceEqual(["claude-haiku-5-5 medium", "claude-haiku-5-5 medium", "claude-sonnet-5-6 high"]), "writing and fixing each use their own model and reasoning level: " + string.Join(", ", UsedModels()));
        Check(prompts.Count > 5 && prompts[5].Contains("no ThingDef called") && prompts[5].Contains("Did you mean: Steel"), "a name the game doesn't have is sent back");
        Check(prompts.Count > 6 && prompts[6].Contains("PROBLEMS IN THE REHEARSAL") && prompts[6].Contains("NullReferenceException"), "a mistake that only shows after hours is found in the rehearsal: " + (prompts.Count > 6 ? prompts[6].Split("PROBLEMS IN THE REHEARSAL").Last().Split('\n').ElementAtOrDefault(1) : ""));
        var item = Master.Plans.FirstOrDefault(Steps.IsCustom);
        Check(item != null, $"the good one passes and is planned, after {clock.Elapsed.TotalSeconds:0} s: {item?.steps} {Workshop.Status} {string.Join(" / ", Master.Decisions.TakeLast(2).Select(line => line.text))}");
        if (item == null) yield break;
        Check(!Workshop.WantsIdea, "the next idea is a while off");
        GameDataSaveLoader.SaveGame("rimslop-custom");
        GameDataSaveLoader.LoadGame("rimslop-custom");
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
        item = Master.Plans.FirstOrDefault(Steps.IsCustom);
        Check(item != null && item.mapId == Map.uniqueID, "it is still planned after saving and loading, for the colony it was thought of for");
        if (item == null) yield break;

        item.tick = Find.TickManager.TicksGame;
        foreach (int _ in Ticks(120)) yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Running.Count == 1 && Letter("Someone at the edge") != null, "it begins");
        Check(!Json.Bool((JsonObject)Json.Array(item.steps)[0], "threat") || Master.RareTicks(Map, []).Any(rare => rare.what == Rare.BigThreat && Math.Abs(rare.tick - Find.TickManager.TicksGame) < 1000), "its enemies count as a big threat, so the next one keeps its distance");
        Check(File.Exists(GenFilePaths.FilePathForSavedGame("Before a custom event")), "the game was saved just before");
        GameDataSaveLoader.SaveGame("rimslop-custom");
        Check(!File.ReadAllText(GenFilePaths.FilePathForSavedGame("rimslop-custom")).Contains("override void"), "the save holds no code");
        GameDataSaveLoader.LoadGame("rimslop-custom");
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
        var run = Workshop.Running.FirstOrDefault();
        Check(run?.memory.Count == 1, "it goes on after loading");
        if (run == null) yield break;
        run.startTick -= GenDate.TicksPerHour;
        foreach (int _ in Ticks(GenDate.TicksPerHour + 100)) yield return 0;
        var question = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>().FirstOrDefault();
        Check(question?.Choices.Count() == 3, "its question comes: " + question?.Label.Resolve());
        question?.OpenLetter();
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-choice");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        question?.Choices.ElementAt(1).action();
        Check(Letter("They came") != null && Map.mapPawns.AllPawnsSpawned.Any(pawn => pawn.HostileTo(Faction.OfPlayer)), "the answer has its consequence: enemies are here");
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-attack");
        foreach (int _ in Frames(20)) yield return 0;

        string plain = "public class Event : StoryEvent { public override void Start() { var who = Colonists[0]; string name = who.LabelShort + \" #\" + who.thingIDNumber; Letter(\"Told \" + name, name); Ask(\"Asked \" + name, name, \"Thank \" + name, \"No\"); } public override void Answered(string option) { Memory[\"said\"] = option; } }";
        EventBuilder.Approve(plain);
        var talked = Workshop.Start(EventBuilder.Fingerprint(plain), "Numbers", Map);
        var thanks = Letter("Asked ") as ChoiceLetter_Custom;
        string words = string.Join(" / ", new[] { Letter("Told "), thanks }.OfType<ChoiceLetter>().Select(letter => $"{letter.Label.Resolve()} / {letter.title} / {letter.Text.Resolve()}")) + " / " + AccessTools.Field(typeof(DiaOption), "text").GetValue(thanks?.Choices.First());
        thanks?.Choices.First().action();
        Check(words.Contains("Told ") && words.Contains("Thank ") && !words.Contains('#') && talked.memory["said"].Contains('#'), "people's numbers are not shown, but the event still gets the option as it wrote it: " + words);

        // What can still go wrong at the real moment.
        Steps.RunList([new JsonObject { ["do"] = "custom", ["name"] = new string('A', 64) }], new Scene(Master, Map, new Planned { title = "Not from here" }));
        Check(Workshop.Running.All(one => one.title != "Not from here") && Master.Decisions.Last().text.Contains("has not tested it"), "code this computer never tested is not started");
        foreach (string bad in (string[])["while (true) { }", "Again();", "Letter(Kept<Pawn>(\"x\").LabelShort, \"\");", "Ask(\"x\", \"y\", \" \", null);"])
        {
            string source = "public class Event : StoryEvent { public override void Start() { " + bad + " } void Again() { Again(); } }";
            EventBuilder.Approve(source);
            clock.Restart();
            Workshop.Start(EventBuilder.Fingerprint(source), "Broken", Map);
            Check(Workshop.Running.All(one => one.title != "Broken") && clock.Elapsed.TotalSeconds < 8 && Master.Decisions.Last().text.Contains("was stopped"), $"stopped without harm in {clock.Elapsed.TotalSeconds:0.0} s: {bad}");
        }
        const string Endless = "public class Event : StoryEvent { public override void Start() => Ask(\"Still there?\", \"y\", \"Yes\"); }";
        EventBuilder.Approve(Endless);
        var endless = Workshop.Start(EventBuilder.Fingerprint(Endless), "Endless", Map);
        foreach (int _ in Ticks(120)) yield return 0;
        bool asked = Letter("Still there?") != null;
        endless.startTick -= RunningEvent.MaxDays * GenDate.TicksPerDay;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(asked && !Workshop.Running.Contains(endless) && Letter("Still there?") == null && Master.Decisions.Any(line => line.text.Contains("\"Still there?\" was withdrawn")), "an event that ends at its time limit takes its question with it");
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        AccessTools.Field(typeof(MainTabWindow_Story), "page").SetValue(null, Enum.ToObject(AccessTools.Field(typeof(MainTabWindow_Story), "page").FieldType, 0));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-decisions");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        RimSlopMod.Instance.page = RimSlopMod.Page.Story;
        Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-settings");
        Check(RimSlopMod.Instance.height <= 528, $"with custom events on, the Story settings still fit: {RimSlopMod.Instance.height:0}");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        Set.customEvents = false;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(Workshop.Running.Count == 0, "switching it off ends what is going on");
    }

    // The real Claude writes one event from the idea in RIMSLOP_LIVE_IDEA. Everything it was told and wrote ends up in live\.
    private static IEnumerable<int> LiveIdea()
    {
        Set.callLimit = 2 * int.Parse(Environment.GetEnvironmentVariable("RIMSLOP_LIVE_CALLS") ?? "12"); // Custom events get half.
        Set.customModel = Environment.GetEnvironmentVariable("RIMSLOP_LIVE_MODEL") ?? "opus";
        Set.customEvents = true;
        AccessTools.Field(typeof(GameMaster), "nextPlanTick").SetValue(Master, int.MaxValue);
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 12 * GenDate.TicksPerDay);
        Workshop.Add(new Draft { id = Master.NextId(), title = "Live idea", idea = Idea, due = Find.TickManager.TicksGame + 3 * GenDate.TicksPerDay });
        var folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "live");
        Directory.CreateDirectory(folder);
        var clock = Stopwatch.StartNew();
        object writer = null;
        while (Workshop.Drafts.Count > 0 && clock.Elapsed.TotalMinutes < 40)
        {
            writer = AccessTools.Field(typeof(Workshop), "writer").GetValue(Workshop) ?? writer;
            yield return 0;
        }
        File.WriteAllText(Path.Combine(folder, "custom.txt"), AccessTools.Field(typeof(EventWriter), "message").GetValue(writer).ToString());
        File.WriteAllText(Path.Combine(folder, "custom.cs"), ((EventWriter)writer).Source);
        Check(Master.Plans.Any(Steps.IsCustom), $"{Set.customModel}: {Set.CallsUsed} requests, {clock.Elapsed.TotalMinutes:0.0} minutes. {Master.Decisions.Last().text}");
    }

    private static IEnumerable<int> LiveScript()
    {
        Set.callLimit = int.Parse(Environment.GetEnvironmentVariable("RIMSLOP_LIVE_CALLS") ?? "6");
        Set.model = Environment.GetEnvironmentVariable("RIMSLOP_LIVE_MODEL") ?? "sonnet";
        Set.effort = Environment.GetEnvironmentVariable("RIMSLOP_LIVE_EFFORT") ?? "low";
        Set.timeoutSeconds = Settings.Efforts.First(each => each.id == Set.effort).seconds;
        int plans = int.Parse(Environment.GetEnvironmentVariable("RIMSLOP_LIVE_PLANS") ?? "3");
        var folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "live");
        Directory.CreateDirectory(folder);
        int before = 0;
        for (int i = 1; i <= plans; i++)
        {
            if (i == 2)
            {
                var sad = Map.mapPawns.FreeColonistsSpawned.First();
                WakeAll();
                Mood(sad, 0.01f);
                RollBreak(sad);
            }
            var clock = Stopwatch.StartNew();
            foreach (int _ in PlanRound()) yield return 0;
            Check(Master.AiInCharge && Master.Problem == "", $"plan {i}: {Set.CallsUsed - before} calls, {clock.Elapsed.TotalSeconds:0} s. {Master.Problem} {Master.Decisions.LastOrDefault()?.text}");
            before = Set.CallsUsed;
            File.WriteAllText(Path.Combine(folder, $"plan-{i}.txt"), string.Join("\n", Master.Plans.Select(item => $"{item.tick - Find.TickManager.TicksGame} {item.title} {item.steps}")) + "\nSKY " + string.Join(", ", Master.Sky.Select(entry => entry.weather + entry.ticks)) + "\nNOTES " + Master.Notes);
            for (int part = 0; part < 6; part++)
            {
                foreach (int _ in Ticks(4 * GenDate.TicksPerHour)) yield return 0;
                foreach (var question in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().ToList())
                {
                    question.OpenLetter();
                    foreach (int _ in Frames(40)) yield return 0;
                    ScreenshotTaker.TakeNonSteamShot($"live-choice-{i}");
                    foreach (int _ in Frames(20)) yield return 0;
                    Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
                    question.Choices.First(option => !option.disabled).action();
                }
            }
        }
        File.WriteAllLines(Path.Combine(folder, "log.txt"), Master.Log.Select(line => $"{line.tick} {line.text}"));
        File.WriteAllLines(Path.Combine(folder, "decisions.txt"), Master.Decisions.Select(line => $"{line.tick} {line.text}"));
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("live-story");
        foreach (int _ in Frames(20)) yield return 0;
    }
}

[StaticConstructorOnStartup]
public static class TestEvents
{
    static TestEvents()
    {
        if (!GenCommandLine.CommandLineArgPassed("rimsloptest")) return;
        foreach (string name in (string[])["RimSlopTest_Throws", "RimSlopTest_BadCheck", "RimSlopTest_Picky"])
            DefDatabase<IncidentDef>.Add(new IncidentDef
            {
                defName = name, label = name, category = IncidentCategoryDefOf.Misc, workerClass = name == "RimSlopTest_Picky" ? typeof(IncidentWorker_Picky) : typeof(IncidentWorker_Broken), baseChance = 0.0001f,
                targetTags = [IncidentTargetTagDefOf.Map_PlayerHome],
            });
    }
}

public class IncidentWorker_Broken : IncidentWorker
{
    public static bool CheckBreaks = true;
    protected override bool CanFireNowSub(IncidentParms parms) => def.defName != "RimSlopTest_BadCheck" || !CheckBreaks ? true : throw new InvalidOperationException("broken check");
    protected override bool TryExecuteWorker(IncidentParms parms) => throw new InvalidOperationException("broken event");
}

public class IncidentWorker_Picky : IncidentWorker
{
    public static float Needs;
    public static readonly List<float> Dice = [], Fired = [];
    public static IIncidentTarget At;
    public static Action Then;

    protected override bool CanFireNowSub(IncidentParms parms)
    {
        Dice.Add(Rand.Value);
        return parms.points >= Needs;
    }

    protected override bool TryExecuteWorker(IncidentParms parms)
    {
        Fired.Add(parms.points);
        At = parms.target;
        Then?.Invoke();
        return true;
    }
}
#endif
