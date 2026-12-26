#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

// test.ps1 -Long: a developed colony is played for many days without a person (Autopilot.cs), and everything that says how the story went is written down.
// The folder it writes to is the game's own data folder of that run, so nothing overwrites it later.
public partial class SelfTest
{
    private static readonly bool Long = Environment.GetCommandLineArgs().Contains("-unwrittenlong");
    private static readonly JsonObject LongOptions = JsonNode.Parse(Environment.GetEnvironmentVariable("UNWRITTEN_LONG") is { Length: > 0 } text ? text : "{}").AsObject();
    private static readonly JsonSerializerOptions Whole = new() { IncludeFields = true, WriteIndented = true };
    private const string LongSave = "unwritten-long";
    private const int SaveEveryDays = 3;

    // Everything that has to survive -Continue. Written next to every save.
    private sealed class RunState
    {
        public int seed, startTick, picks, requests, plans, failedPlans, fights, won, wentDown;
        public int baseX, baseZ;
        public long sent;
        public double waited, playing; // Real seconds.
        public string setup = "";
        public int writtenUntil = -1;
        public HashSet<int> employed = [], quests = []; // People and quests the autopilot has dealt with.
        public List<DayRow> days = [];
        public List<EventRow> events = [];
        public List<string> fightLog = [], joined = [], lost = [], help = [], answers = [], errors = [], trouble = [];
    }

    private sealed class DayRow
    {
        public int day, colonists, downedNow, wentDown, wealth, points, deaths, fightsWon, requests;
        public float mood, food;
        public long sent;
        public double waited;
        public string big = "", small = "", inCharge = "";
    }

    private sealed record EventRow(float Day, string Kind, string Name, string Faction, int Points, float Strength, string By)
    {
        public string Short => Name + (Faction == "" ? "" : $" ({Faction})") + (Points > 0 ? $" {Points} pts x{Strength:0.0#}" : "") + (By == "AI" ? "" : By.StartsWith("the backup storyteller") ? " [backup]" : " [quest, game or mod]");
    }

    private static RunState run = new();
    private static readonly Queue<(string name, IntVec3 at, float size)> Shots = new();
    private static readonly Dictionary<string, int> InCharge = [];
    private static readonly AccessTools.FieldRef<GameMaster, Conversation> Talk = AccessTools.FieldRefAccess<GameMaster, Conversation>("talk");
    private static (int went, int deaths, int won, int requests, long sent, double waited) dayStart;

    private static string LongFolder => GenFilePaths.SaveDataFolderPath;
    private static float DayNow => (Find.TickManager.TicksGame - run.startTick) / (float)GenDate.TicksPerDay;
    private static string When => $"day {Find.TickManager.TicksGame / (float)GenDate.TicksPerDay:0.0}";
    private static int Option(string name, int usual) => (int)(Json.Num(LongOptions, name) ?? usual);

    // The same choices for the same seed, also after -Continue. The game's own dice are not fixed.
    private static int Pick(int count) => new Random(Gen.HashCombineInt(run.seed, run.picks++)).Next(count);

    // The one place that knows how the backup storyteller is set.
    private static void SetBackup(string name) => Master.Backup = DefDatabase<StorytellerDef>.GetNamed(name);

    private static IEnumerable<int> LongRun()
    {
        var total = Stopwatch.StartNew();
        bool fake = Json.Bool(LongOptions, "fake");
        int days = Option("days", 30);
        run.seed = Option("seed", 1);
        Prefs.AutosaveIntervalDays = 1000; // It saves by itself, together with its own records.
        Directory.CreateDirectory(Path.Combine(LongFolder, "plans"));

        Set.service = "claude";
        if (fake) Set.program = Environment.GetEnvironmentVariable("UNWRITTEN_PROGRAM");
        Set.model = Json.Str(LongOptions, "model");
        Set.effort = Json.Str(LongOptions, "effort");
        Set.timeoutSeconds = Settings.Efforts.First(each => each.id == Set.effort).seconds;
        // Per week, so that it is a limit for the whole run. The usual one per hour would stop a run in which a day takes a minute.
        (Set.callLimit, Set.callPeriod) = (Option("maxCalls", 60), Period.Week);
        SetBackup(Json.Str(LongOptions, "backup"));

        if (Json.Bool(LongOptions, "continue"))
        {
            GameDataSaveLoader.LoadGame(LongSave);
            yield return 0;
            while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
            run = JsonSerializer.Deserialize<RunState>(File.ReadAllText(Path.Combine(LongFolder, "state.json")), Whole);
            run.setup += $"\nContinued on {When} for {days} more days.";
        }
        else
        {
            var difficulty = DefDatabase<DifficultyDef>.GetNamed(Json.Str(LongOptions, "difficulty"));
            (Find.Storyteller.difficultyDef, Find.Storyteller.difficulty) = (difficulty, new Difficulty(difficulty));
            BuildColony(Map);
            run.startTick = Find.TickManager.TicksGame;
            run.setup = $"{(fake ? "Fake AI" : $"Claude, {Set.model}, {Set.effort}")}. Difficulty {difficulty.defName}, backup {Json.Str(LongOptions, "backup")}, seed {run.seed}. Starts on {When}, {Map.Biome.label}.";
        }
        float until = DayNow + days;
        int nextDay = (int)Math.Floor(DayNow + 0.001f) + 1;
        foreach (var pawn in Ours) Known.TryAdd(pawn, pawn.Downed);
        dayStart = (run.wentDown, run.lost.Count, run.won, run.requests, run.sent, run.waited);

        Shots.Enqueue(($"day-{(int)DayNow:000}-start", BaseCenter, 27));
        string end = "the days were over";
        while (true)
        {
            if (Find.CurrentMap != LongMap) Current.Game.CurrentMap = LongMap;
            while (Shots.TryDequeue(out var shot)) foreach (int _ in Shoot(shot)) yield return 0;
            if (DayNow >= until) break;
            if (Ours.Count == 0) { end = "nobody is left"; break; }
            if (Set.AtLimit && !Master.Thinking && !Master.AiInCharge) { end = $"the {Set.callLimit} requests of -MaxCalls are used and the last plan has run out"; break; }

            // The game waits for the AI. Otherwise most of a day would pass during one request.
            if (Talk(Master) != null)
            {
                var wait = Stopwatch.StartNew();
                while (Talk(Master) != null) yield return 0;
                run.waited += wait.Elapsed.TotalSeconds;
                continue;
            }

            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 150 && Talk(Master) == null && Shots.Count == 0 && !LongEventHandler.AnyEventNowOrWaiting && DayNow < until && Ours.Count > 0)
            {
                Find.TickManager.DoSingleTick();
                int now = Find.TickManager.TicksGame;
                if (now % 30 == 0) Safely(Defend);
                if (now % 250 == 0) Safely(Watch);
                if (now % 250 == 0 && fightStart < 0) Safely(Nurse);
                if (now % GenDate.TicksPerHour == 0) Safely(Chores);
                if (DayNow < nextDay) continue;
                EndDay(nextDay++);
                if ((nextDay - 1) % SaveEveryDays == 0) SaveRun();
            }
            run.playing += clock.Elapsed.TotalSeconds;
            Messages.Clear();
            yield return 0;
        }

        if (DayNow > nextDay - 1 + 0.1f) EndDay(nextDay); // The part of a day at the end.
        foreach (int _ in Shoot(($"day-{(int)DayNow:000}-end", BaseCenter, 27))) yield return 0;
        SaveRun();
        string summary = Summary($"It ended on {When} after {DayNow:0.0} days, because {end}. This took {total.Elapsed.TotalMinutes:0.0} minutes.");
        File.WriteAllText(Path.Combine(LongFolder, "summary.md"), summary);
        Check(run.plans > 0, "the AI made plans");
        Check(run.trouble.Count == 0, "the autopilot had no errors: " + string.Join(" | ", run.trouble.Take(5)));
        Check(run.errors.Count == 0, "no errors that mention the mod: " + string.Join(" | ", run.errors.Take(5)));
        Results.Add("\n" + summary);
    }

    private static void Safely(Action what)
    {
        try { what(); }
        catch (Exception e)
        {
            string text = $"{what.Method.Name}: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message} {e.GetBaseException().StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
            if (!run.trouble.Contains(text)) run.trouble.Add(text);
        }
    }

    private static IEnumerable<int> Shoot((string name, IntVec3 at, float size) shot)
    {
        CloseQuestions();
        Find.CameraDriver.SetRootPosAndSize(shot.at.ToVector3Shifted(), shot.size);
        foreach (var pawn in LongMap.mapPawns.AllPawnsSpawned) pawn.Drawer.tweener.ResetTweenedPosToRoot(); // The game counts as paused, and would draw them where they were.
        foreach (int _ in Frames(25)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot(shot.name);
        foreach (int _ in Frames(10)) yield return 0;
    }

    // ---- Records ----

    private static void Append(string file, IEnumerable<string> lines) => File.AppendAllLines(Path.Combine(LongFolder, file), lines);

    private static void EndDay(int number)
    {
        var people = Ours;
        int from = run.days.Count > 0 ? run.days[^1].day : number - 1;
        var today = run.events.Where(each => each.Day >= from && each.Day < number).ToList();
        int moments = Math.Max(1, InCharge.Values.Sum());
        run.days.Add(new DayRow
        {
            day = number, colonists = people.Count, downedNow = people.Count(pawn => pawn.Downed), wentDown = run.wentDown - dayStart.went,
            mood = people.Where(pawn => pawn.needs?.mood != null).Select(pawn => pawn.needs.mood.CurLevelPercentage).DefaultIfEmpty().Average(), food = FoodDays(LongMap),
            wealth = (int)LongMap.wealthWatcher.WealthTotal, points = (int)StorytellerUtility.DefaultThreatPointsNow(LongMap),
            big = string.Join("; ", today.Where(each => each.Kind == "big").Select(each => each.Short)), small = string.Join("; ", today.Where(each => each.Kind == "small").Select(each => each.Short)),
            deaths = run.lost.Count - dayStart.deaths, fightsWon = run.won - dayStart.won, requests = run.requests - dayStart.requests, sent = run.sent - dayStart.sent, waited = run.waited - dayStart.waited,
            inCharge = string.Join(", ", InCharge.OrderByDescending(each => each.Value).Select(each => $"{each.Key} {100 * each.Value / moments}%")),
        });
        dayStart = (run.wentDown, run.lost.Count, run.won, run.requests, run.sent, run.waited);
        InCharge.Clear();
        File.WriteAllLines(Path.Combine(LongFolder, "days.csv"), DayTable(";", text => text.Replace(';', ',')));

        // Every day, because the mod itself keeps only the newest ones.
        int now = Find.TickManager.TicksGame;
        string Line(LogLine line) => $"{line.tick / (float)GenDate.TicksPerDay:0.00} {line.text}";
        Append("log.txt", Master.Log.Where(line => line.tick > run.writtenUntil && line.tick <= now).Select(Line));
        Append("decisions.txt", Master.Decisions.Where(line => line.tick > run.writtenUntil && line.tick <= now).Select(Line));
        File.WriteAllLines(Path.Combine(LongFolder, "chronicle.txt"), Master.Chronicle.Select(Line));
        run.writtenUntil = now;
        CollectErrors();
        File.WriteAllText(Path.Combine(LongFolder, "progress.txt"), $"{number} days done, {run.requests} requests, {run.waited:0} s waited, {run.playing:0} s played\n");
    }

    private static readonly HashSet<LogMessage> Seen = [];

    // The test itself moves the game, so its own lines in a stack trace don't count.
    private static void CollectErrors()
    {
        foreach (var message in Verse.Log.Messages.Where(message => message.type != LogMessageType.Message && Seen.Add(message)))
        {
            string whole = message.text + "\n" + message.StackTrace;
            if (!whole.Split('\n').Any(line => !line.Contains("SelfTest") && line.Contains("Unwritten"))) continue;
            string first = $"{message.type}: {message.text.Split('\n')[0]}";
            if (!run.errors.Contains(first)) { run.errors.Add(first); Append("errors.txt", [$"{When} {whole}\n"]); }
        }
        Verse.Log.ResetMessageCount(); // The game stops writing its log after a number of lines.
    }

    private static void SaveRun()
    {
        GameDataSaveLoader.SaveGame(LongSave);
        File.WriteAllText(Path.Combine(LongFolder, "state.json"), JsonSerializer.Serialize(run, Whole));
    }

    private static readonly string[] Columns = ["Day", "Colonists", "Down now", "Went down", "Lost", "Mood", "Food days", "Wealth", "Normal pts", "Big threats", "Small threats", "Fights won", "Requests", "Characters sent", "Waited s", "In charge"];

    private static IEnumerable<string> DayTable(string between, Func<string, string> clean) =>
        run.days.Select(day => string.Join(between, ((object[])[day.day, day.colonists, day.downedNow, day.wentDown, day.deaths, $"{day.mood:P0}", $"{day.food:0.0}", day.wealth, day.points, day.big, day.small, day.fightsWon, day.requests, day.sent, $"{day.waited:0}", day.inCharge])
            .Select(cell => clean(cell.ToString())))).Prepend(string.Join(between, Columns));

    private static string Summary(string ending)
    {
        var text = new StringBuilder($"# Long run\n\n{run.setup}\n{ending}\n\n");
        var big = run.events.Where(each => each.Kind == "big").ToList();
        // Quests and mods bring raids of their own, which the mod's rules can't hold back.
        static string Gaps(List<EventRow> threats)
        {
            var gaps = threats.Skip(1).Zip(threats, (later, earlier) => later.Day - earlier.Day).ToList();
            return gaps.Count == 0 ? "fewer than two came" : string.Join(", ", gaps.Select(gap => $"{gap:0.0}")) + $" (shortest {gaps.Min():0.0}, average {gaps.Average():0.0})";
        }
        text.Append($"- Colonists at the end: {Ours.Count}. Lost: {run.lost.Count}. Went down: {run.wentDown} times.\n")
            .Append($"- Big threats: {big.Count}, small ones: {run.events.Count(each => each.Kind == "small")}, other events: {run.events.Count(each => each.Kind == "")}. Fights: {run.fights}, won: {run.won}.\n")
            .Append($"- Days between big threats: {Gaps(big)}. Only those the AI sent: {Gaps(big.Where(each => each.By == "AI").ToList())}.\n")
            .Append($"- Plans: {run.plans}, failed: {run.failedPlans}, requests: {run.requests}, {run.sent / Math.Max(1, run.requests):N0} characters sent for each.\n")
            .Append($"- Time: {run.playing / Math.Max(0.1, DayNow):0} s to play one day, {run.waited / Math.Max(1, run.requests):0.0} s of waiting for each request.\n")
            .Append("- Different from a real game: the game stands still while the AI thinks, where a player's goes on (10 s at the fastest speed are about 1.5 hours in the colony), there is no request limit per hour, and nobody trades, travels or builds more.\n");
        text.Append("\n| ").Append(string.Join(" |\n| ", DayTable(" | ", cell => cell.Replace('|', '/')).SelectMany((line, i) => i == 0 ? new[] { line, string.Join(" | ", Columns.Select(_ => "---")) } : [line]))).Append(" |\n");
        void Part(string title, List<string> lines) => text.Append($"\n## {title}\n{(lines.Count == 0 ? "None.\n" : string.Concat(lines.Select(line => $"- {line}\n")))}");
        Part("Fights", run.fightLog);
        Part("Joined", run.joined);
        Part("Lost", run.lost);
        Part("Answers of the autopilot", run.answers);
        Part("Help the test had to give", run.help);
        Part("Errors and warnings that mention the mod", run.errors);
        Part("Errors of the autopilot", run.trouble);
        return text.ToString();
    }

    // ---- Hooks. Only set up for a long run ----

    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GenerateWorld))]
    private static class SameWorld
    {
        private static bool Prepare() => Long;
        private static void Prefix(ref string seedString) => seedString = "unwritten-" + Option("seed", 1);
    }

    [HarmonyPatch(typeof(TileFinder), nameof(TileFinder.RandomStartingTile))]
    private static class MildPlace
    {
        private static bool Prepare() => Long;

        // Rice grows for most of the year there, and raiders of every faction can come.
        private static void Postfix(ref PlanetTile __result)
        {
            Rand.PushState(Option("seed", 1));
            var found = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, true, tile =>
                Find.WorldGrid[tile] is { hilliness: Hilliness.Flat or Hilliness.SmallHills, PrimaryBiome.defName: "TemperateForest" } place && place.MinTemperature > -12 && place.MaxTemperature < 38 && !place.IsCoastal);
            Rand.PopState();
            if (found.Valid) __result = found;
        }
    }

    [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
    private static class EventRecord
    {
        private static bool Prepare() => Long;

        // Before it runs, because a raid changes its points and the colony's wealth.
        private static void Prefix(IncidentParms parms, out (float points, float normal) __state) =>
            __state = (parms.points, Current.ProgramState == ProgramState.Playing && parms.target != null ? StorytellerUtility.DefaultThreatPointsNow(parms.target) / OtherMods.Share : 0);

        private static void Postfix(IncidentWorker __instance, IncidentParms parms, bool __result, (float points, float normal) __state)
        {
            if (!__result || Current.ProgramState != ProgramState.Playing) return;
            string kind = Catalog.IsBigThreat(__instance.def) ? "big" : __instance.def.category == IncidentCategoryDefOf.ThreatSmall ? "small" : "";
            string by = AccessTools.Field(typeof(Recorder), "source").GetValue(null) as string ?? "the game, a quest or a mod";
            var row = new EventRow(DayNow, kind, parms.questScriptDef?.defName ?? __instance.def.defName, Text.Clean(parms.faction?.Name, 40), kind == "" ? 0 : (int)__state.points, __state.normal > 0 ? __state.points / __state.normal : 0, by);
            run.events.Add(row);
            Append("events.txt", [$"{When} [{(kind == "" ? __instance.def.category?.defName : kind + " threat")}] {row.Short}, by {by}"]);
        }
    }

    [HarmonyPatch(typeof(Programs), nameof(Programs.Ask))]
    private static class RequestRecord
    {
        private static bool Prepare() => Long;

        // Runs in the background.
        private static void Postfix(string rules, string schema, IReadOnlyList<string> talk, ref Task<AiReply> __result)
        {
            int number;
            string message = string.Concat(talk);
            lock (Shots) { number = ++run.requests; run.sent += rules.Length + schema.Length + message.Length; }
            string plans = Path.Combine(LongFolder, "plans");
            File.WriteAllText(Path.Combine(plans, "rules.txt"), rules + "\n\n" + schema);
            File.WriteAllText(Path.Combine(plans, $"{number:000}-request.txt"), message);
            __result = Keep(__result, Path.Combine(plans, $"{number:000}-answer.json"));
        }

        private static async Task<AiReply> Keep(Task<AiReply> asked, string file)
        {
            var clock = Stopwatch.StartNew();
            var reply = await asked;
            File.WriteAllText(file, reply.Answer?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? $"No answer: {reply.Error}");
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(file), "times.txt"), $"{Path.GetFileName(file)} {clock.Elapsed.TotalSeconds:0.0} s\n");
            return reply;
        }
    }

    [HarmonyPatch(typeof(GameMaster), "Accept")]
    private static class PlanRecord
    {
        private static bool Prepare() => Long;

        private static void Postfix(GameMaster __instance, Plan plan)
        {
            run.plans++;
            var lines = new List<string> { $"{When}, after request {run.requests}", "REASON " + plan.Reason };
            lines.AddRange(plan.Events.Select(item => $"IN {item.InHours:0.#} H: {item.Title}. WHY {item.Why} STEPS {item.Steps.ToJsonString()}"));
            lines.AddRange(plan.Weather.Select(sky => $"WEATHER {sky.Name} {sky.Hours:0} h"));
            lines.AddRange(plan.Rolls.Select(roll => $"ROLL {roll.Id} {roll.Action} {roll.Hours:0} h {roll.Step?.ToJsonString()} {roll.Why}"));
            if (plan.Cancel.Count > 0) lines.Add("CANCEL " + string.Join(", ", plan.Cancel));
            if (plan.ChronicleAdd != "") lines.Add("CHRONICLE " + plan.ChronicleAdd);
            if (plan.ChronicleRewrite != "") lines.Add("CHRONICLE REWRITTEN " + plan.ChronicleRewrite);
            lines.Add("STILL PLANNED " + string.Join(" | ", __instance.Plans.Select(item => $"{Conversation.Hours(item.tick - Find.TickManager.TicksGame)} h {item.title}")));
            File.WriteAllLines(Path.Combine(LongFolder, "plans", $"{run.requests:000}-accepted.txt"), lines);
            Append("notes.txt", [$"=== {When} ===", plan.Notes]);
        }
    }

    [HarmonyPatch(typeof(GameMaster), "PlanningFailed")]
    private static class FailureRecord
    {
        private static bool Prepare() => Long;

        private static void Postfix(string why, bool limit)
        {
            if (!limit) run.failedPlans++;
            Append("decisions.txt", [$"{When} NO PLAN: {why}"]);
        }
    }

    // ---- The fake AI ----

    [HarmonyPatch(typeof(Conversation), MethodType.Constructor, typeof(GameMaster), typeof(Scan), typeof(Map))]
    private static class FakeAnswers
    {
        private static bool Prepare() => Long && Json.Bool(LongOptions, "fake");

        private static void Prefix(Scan scan, Map map)
        {
            if (Pick(4) == 0) Say(JsonNode.Parse("""{"lookups":[{"kind":"events","query":"raid"}],"events":[],"rolls":[],"notes":"","reason":""}"""));
            Say(FakePlan(scan, map));
        }
    }

    // A dull but complete storyteller: one ordinary event a day, questions, quests, small threats, and a raid about every four days.
    private static JsonObject FakePlan(Scan scan, Map map)
    {
        var events = new JsonArray();
        void Add(string title, int hours, params JsonObject[] steps) => events.Add(new JsonObject { ["title"] = title, ["in_hours"] = hours, ["why"] = "fake", ["steps"] = new JsonArray([.. steps]) });
        JsonObject Event(IncidentDef def, float strength = 1) => new() { ["do"] = "event", ["name"] = def.defName, ["target"] = "home", ["strength"] = strength };
        var home = scan.Events.Where(found => found.place == "home").Select(found => found.def).ToList();

        int wait = Math.Max(2, Conversation.Hours(Master.AllowedTick(map, Rare.BigThreat) - Find.TickManager.TicksGame) + 1);
        if (wait < 24 && home.Contains(IncidentDefOf.RaidEnemy) && Pick(2) == 0) Add("Raid", wait, Event(IncidentDefOf.RaidEnemy, 0.8f + 0.1f * Pick(5)));
        var small = home.Where(def => def.category == IncidentCategoryDefOf.ThreatSmall).ToList();
        if (small.Count > 0 && Pick(4) == 0) Add("Small threat", 5 + Pick(15), Event(small[Pick(small.Count)]));
        if (scan.NormalEvent() is { } normal) Add("Ordinary", 2 + Pick(18), Event(normal));
        if (scan.Quests.Count > 0 && Pick(4) == 0) Add("Quest", 3 + Pick(12), new JsonObject { ["do"] = "quest", ["name"] = scan.Quests[Pick(scan.Quests.Count)].defName });
        else if (Pick(2) == 0)
            Add("Question", 1 + Pick(20), JsonNode.Parse("""
                {"do":"letter","title":"A hungry stranger","text":"A thin man at the gate asks for silver and promises medicine.","tone":"neutral","hours":20,"choices":[
                    {"label":"Pay him","if_not":"He never came back.","steps":[{"do":"take_items","name":"Silver","amount":60},{"do":"delay","hours":6},{"do":"items","name":"MedicineHerbal","amount":3}]},
                    {"label":"Send him away","if_not":"","steps":[]}]}
                """).AsObject());
        var rolls = new JsonArray([.. Master.Held.Select(roll => new JsonObject { ["id"] = roll.id, ["action"] = ((string[])["release", "drop", "delay"])[Pick(3)], ["hours"] = 6, ["why"] = "fake" })]);
        return new JsonObject { ["lookups"] = new JsonArray(), ["events"] = events, ["rolls"] = rolls, ["notes"] = $"Fake notes of {When}.", ["reason"] = $"Fake plan of {When}.", ["chronicle_add"] = "" };
    }
}
#endif
