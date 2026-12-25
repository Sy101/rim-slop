using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Unwritten;

public enum Outcome { Done, Later, Failed }

// What has to keep its distance in time from others of its kind.
public enum Rare { BigThreat, Settlement }

// What a step needs to know while it is being checked. Problems go back to the AI, so they say how to fix it.
public sealed class Check(Scan scan, Map map)
{
    public readonly Scan Scan = scan;
    public readonly Map Map = map;
    public readonly List<string> Errors = [];
    public string At = "";
    public int Steps;
    public bool InChoice, InChance;
    public string WhyNot = ""; // What the player hears if what they chose can't happen.
    public float GiftValue;
    public readonly int StartTick = Find.TickManager.TicksGame;
    public int Tick = Find.TickManager.TicksGame, Latest = Find.TickManager.TicksGame; // When the step being checked would run at the earliest and at the latest. A chance before it can make them differ.
    public List<(Rare what, int tick)> Rares = []; // When others come: the last one of each kind, the planned ones, and those of earlier events in this plan.
    public (int threat, int settlement) Since = (LongAgo, LongAgo); // The least time since the last one of each kind in this event.
    public const int LongAgo = int.MaxValue / 2; // Half, so that delays can be added.
    public bool WorldMoves; // An earlier or a waiting step changes the world map, so who owns what and who is at war may differ by then.
    public HashSet<string> Swayed = []; // Factions whose goodwill an earlier or a waiting step changes, so they may have changed sides by then.

    // Later steps and consequences of a choice meet a changed colony, so only what comes soon has to be possible now.
    public bool Soon => !InChoice && Tick < StartTick + GenDate.TicksPerDay;

    public void Fail(string problem) => Errors.Add($"{At}: {problem}");
}

// What a step needs while it runs.
public sealed class Scene(GameMaster master, Map map, Planned item)
{
    public readonly GameMaster Master = master;
    public readonly Map Map = map;
    public readonly Planned Item = item;
    public string WaitsFor = ""; // Why the current step has to wait, if it knows.

    // Asked again when it is due, because another storyteller, a quest or a mod may have sent one since. What the player chose themselves may come close to others.
    public bool NoBigThreatNow(IIncidentTarget target)
    {
        if (!Catalog.NoBigThreatNow(target) && (Item.promised || !Master.TooSoon(Map))) return false;
        WaitsFor = "it was too close to another big threat, or there was still danger";
        return true;
    }

    public Outcome Fail(string why)
    {
        Master.Note($"\"{Item.title}\": {why}");
        return Outcome.Failed;
    }
}

// The tested building blocks. Each has a check, which may also tidy the step, and a run. Nothing the AI writes is ever run as code.
public static partial class Steps
{
    private const int MaxSteps = 20;
    private const int MaxDepth = 6;

    // Label: for one of an add-on, what it is called instead of its name. Such a step says itself with "threat" whether it is a big one.
    internal sealed record Block(Action<JsonObject, Check> Check, Func<JsonObject, Scene, Outcome> Run, string Label = null);

    internal static readonly Dictionary<string, Block> Blocks = new()
    {
        ["event"] = new(CheckEvent, RunEvent),
        ["quest"] = new(CheckQuest, RunQuest),
        ["letter"] = new(CheckLetter, RunLetter),
        ["items"] = new(CheckItems, RunItems),
        ["take_items"] = new(CheckTakeItems, RunTakeItems),
        ["illness"] = new(CheckIllness, RunIllness),
        ["goodwill"] = new(CheckGoodwill, RunGoodwill),
        ["relations"] = new(CheckRelations, RunRelations),
        ["settlement"] = new(CheckSettlement, RunSettlement),
        ["camp"] = new(CheckCamp, RunCamp),
        ["mood"] = new(CheckMood, RunMood),
        ["weather"] = new(CheckWeather, RunWeather),
        ["mental_break"] = new(CheckBreak, RunBreak),
        ["inspiration"] = new(CheckInspiration, RunInspiration),
        ["party"] = new((_, _) => { }, RunParty),
        ["prison_break"] = new((step, check) => CheckPerson(step, check, pawn => pawn.IsPrisonerOfColony, "a prisoner"), RunPrisonBreak),
        ["slave_rebellion"] = new((step, check) => CheckPerson(step, check, pawn => pawn.IsSlaveOfColony, "a slave"), RunSlaveRebellion),
        ["social_fight"] = new(CheckFight, RunFight),
        ["breakdown"] = new((step, _) => step.Remove("name"), RunBreakdown),
        ["delay"] = new((step, check) => Range(step, check, "hours", 0.5f, 240, 6), (_, _) => Outcome.Done), // Handled by RunList.
        ["chance"] = new(CheckChance, (_, _) => Outcome.Done), // Handled by RunList.
    };

    // ---- Lists ----

    public static void CheckList(JsonArray steps, Check check, int depth = 0)
    {
        if (depth > MaxDepth) { check.Fail("steps are nested too deeply"); return; }
        string at = check.At;
        for (int i = 0; i < steps.Count; i++)
        {
            check.At = $"{at} step {i + 1}";
            if (steps[i] is not JsonObject step) { check.Fail("not a step"); continue; }
            string kind = Json.Str(step, "do");
            if (++check.Steps > MaxSteps) { check.Fail($"more than {MaxSteps} steps in one event"); break; }
            if (!Blocks.TryGetValue(kind, out var block)) { check.Fail($"unknown step \"{Text.Clean(kind, 30)}\""); continue; }
            check.At += $" ({kind})";
            block.Check(step, check);
            step.Remove("if_not");
            if (check.WhyNot != "" && kind is "event" or "quest" or "relations" or "settlement" or "camp") step["if_not"] = check.WhyNot; // Kept on the step, because the rest of the choice may be long gone by then.
            if (kind == "letter" && step["choices"] is JsonArray && i < steps.Count - 1)
                check.Fail("a letter with choices must be the last step in its list. Move the later steps into the choices");
            if (kind == "delay")
            {
                int wait = Hours(Json.Num(step, "hours") ?? 6);
                (check.Tick, check.Latest, check.Since) = (check.Tick + wait, check.Latest + wait, (check.Since.threat + wait, check.Since.settlement + wait));
            }
            // Only one of the two branches happens, so they don't count against each other. The steps after them have to be fine after either.
            var (tick, latest, since, inChance) = (check.Tick, check.Latest, check.Since, check.InChance);
            var (first, last, least) = (int.MaxValue, latest, (threat: int.MaxValue, settlement: int.MaxValue));
            var (gifts, mostGifts) = (check.GiftValue, check.GiftValue); // The same goes for gifts, here and in the choices.
            check.InChance = true;
            foreach (string inner in (string[])["steps", "otherwise"])
            {
                (check.At, check.Tick, check.Latest, check.Since, check.GiftValue) = ($"{at} step {i + 1} {inner}", tick, latest, since, gifts);
                if (kind == "chance" && step[inner] is JsonArray list) CheckList(list, check, depth + 1);
                else step.Remove(inner); // And no time passes.
                (first, last, least) = (Math.Min(first, check.Tick), Math.Max(last, check.Latest), (Math.Min(least.threat, check.Since.threat), Math.Min(least.settlement, check.Since.settlement)));
                mostGifts = Math.Max(mostGifts, check.GiftValue);
            }
            (check.Tick, check.Latest, check.Since, check.InChance) = (first, last, least, inChance);
            if (kind == "letter")
                foreach (var choice in Json.List(step, "choices"))
                {
                    check.At = $"{at} step {i + 1} choice \"{Json.Str(choice, "label")}\"";
                    // What the player brings on themselves may come on top of others, but not several at once.
                    var before = (check.InChoice, check.InChance, check.Tick, check.Latest, check.Since, check.Rares, check.WhyNot);
                    string whyNot = Text.Clean(Json.Str(choice, "if_not"), 400, lines: true);
                    check.WhyNot = whyNot != "" ? whyNot : Costs(choice).Any() ? WhyNot : "";
                    (check.InChoice, check.InChance, check.Since, check.Rares, check.GiftValue) = (true, false, (Unwritten.Check.LongAgo, Unwritten.Check.LongAgo), [], gifts);
                    if (choice["steps"] is JsonArray list) CheckList(list, check, depth + 1);
                    (check.InChoice, check.InChance, check.Tick, check.Latest, check.Since, check.Rares, check.WhyNot) = before;
                    mostGifts = Math.Max(mostGifts, check.GiftValue);
                }
            check.GiftValue = mostGifts;
        }
        check.At = at;
    }

    // Runs steps until the end, a delay, or a step that has to wait. One bad step never stops the others, nor does one that waited in vain.
    public static void RunList(JsonArray steps, Scene scene)
    {
        var left = new List<JsonObject>(steps.OfType<JsonObject>());
        while (left.Count > 0)
        {
            var step = left[0];
            left.RemoveAt(0);
            string kind = Json.Str(step, "do");
            if (kind == "delay")
            {
                if (left.Count > 0) scene.Master.PlanRest(scene.Item, left, Hours(Json.Num(step, "hours") ?? 6), retry: false);
                return;
            }
            if (kind == "chance")
            {
                var branch = step[Rand.Chance((Json.Num(step, "percent") ?? 50) / 100f) ? "steps" : "otherwise"] as JsonArray;
                if (branch != null) left.InsertRange(0, branch.OfType<JsonObject>().Select(inner => (JsonObject)inner.DeepClone()));
                Excuse(scene.Item.title, Json.Str(step, "if_not"), left);
                continue;
            }
            Outcome outcome;
            scene.WaitsFor = "";
            try
            {
                outcome = Blocks.TryGetValue(kind, out var block) ? block.Run(step, scene) : Outcome.Failed;
            }
            catch (Exception e)
            {
                Log.Warning($"[Unwritten] The step \"{kind} {Json.Str(step, "name")}\" failed and was skipped. {e}");
                outcome = scene.Fail($"{kind} {Json.Str(step, "name")} broke and was skipped ({Text.Clean(e.GetBaseException().Message, 100)})");
            }
            if (outcome == Outcome.Later)
            {
                if (Find.TickManager.TicksGame + Hours(1) <= scene.Item.giveUpTick)
                {
                    left.Insert(0, step);
                    scene.Master.PlanRest(scene.Item, left, Hours(1), retry: true);
                    return;
                }
                string what = Label(kind) ?? $"{kind.Replace('_', ' ')} {Json.Str(step, "name")}".Trim();
                outcome = scene.Fail($"the right moment for {what} never came, so it was skipped{(scene.WaitsFor == "" ? "" : ": " + scene.WaitsFor)}");
                scene.Item.giveUpTick = Find.TickManager.TicksGame + GenDate.TicksPerDay / 2; // The steps after it may wait for their own moment.
                if (left.Count == 0) scene.Item.why = ""; // It never happened.
            }
            string whyNot = Json.Str(step, "if_not");
            if (Recorder.Asking && left.Count > 0)
            {
                if (whyNot != "") ForgetWhyNot(left);
                scene.Master.PlanRest(scene.Item, left, 1, retry: false); // The game stands still until the player has answered.
                return;
            }
            if (outcome == Outcome.Failed) Excuse(scene.Item.title, whyNot, left);
            else if (whyNot != "") ForgetWhyNot(left);
        }
    }

    // The reason is for all events of the choice together, so it would be wrong if one of them still came, and a repeat if told for each.
    // As long as another one may come, that one keeps it ready. Otherwise the player hears it now.
    private static void Excuse(string title, string whyNot, List<JsonObject> left)
    {
        if (whyNot == "") return;
        if (left.Find(step => WhyNotOf([step]) != null) is { } next) next["if_not"] = whyNot;
        else SendLetter(title, whyNot, LetterDefOf.NegativeEvent);
    }

    private const string WhyNot = "Not everything that was agreed came. Something must have happened on the way, and nobody out there can say what.";

    // What was promised can't happen. The player hears the reason the AI thought of for this case, as part of the story.
    public static void TellWhyNot(string title, IEnumerable<JsonObject> steps)
    {
        if (WhyNotOf(steps) is { } text) SendLetter(title, text, LetterDefOf.NegativeEvent);
    }

    private static string Label(string kind) => Blocks.TryGetValue(kind, out var block) ? block.Label : null;

    // False if it begins with a step of an add-on that is gone. Those are never inside others.
    public static bool Known(Planned item) => Json.Array(item.steps) is not [JsonObject step, ..] || Blocks.ContainsKey(Json.Str(step, "do"));

    // The reason these steps hold ready, or null.
    private static string WhyNotOf(IEnumerable<JsonObject> steps) =>
        steps.Select(step => Json.Str(step, "if_not") is var text && text != "" ? text : WhyNotOf(Branches(step))).FirstOrDefault(text => text != null);

    private static void ForgetWhyNot(IEnumerable<JsonObject> steps)
    {
        foreach (var step in steps)
        {
            step.Remove("if_not");
            ForgetWhyNot(Branches(step));
        }
    }

    private static IEnumerable<JsonObject> Branches(JsonObject step) => Json.List(step, "steps").Concat(Json.List(step, "otherwise"));

    public static int Hours(float hours) => (int)(hours * GenDate.TicksPerHour);

    // When these steps would bring big threats and settlement changes, at the earliest and at the latest, not counting what depends on a choice of the player.
    public static List<(Rare what, int tick)> RareTicks(JsonArray steps, ref int tick, ref int latest)
    {
        var found = new List<(Rare, int)>();
        foreach (var step in steps.OfType<JsonObject>())
        {
            string kind = Json.Str(step, "do");
            int wait = kind == "delay" ? Hours(Json.Num(step, "hours") ?? 6) : 0;
            (tick, latest) = (tick + wait, latest + wait);
            if (kind == "event" && DefDatabase<IncidentDef>.GetNamedSilentFail(Json.Str(step, "name")) is { } def && Catalog.IsBigThreat(def)) found.AddRange([(Rare.BigThreat, tick), (Rare.BigThreat, latest)]);
            if (kind == "settlement") found.AddRange([(Rare.Settlement, tick), (Rare.Settlement, latest)]);
            if (Label(kind) != null && Json.Bool(step, "threat")) found.AddRange([(Rare.BigThreat, tick), (Rare.BigThreat, latest)]);
            if (kind != "chance") continue;
            var (first, last) = (int.MaxValue, latest);
            foreach (string inner in (string[])["steps", "otherwise"])
            {
                var (from, to) = (tick, latest);
                found.AddRange(RareTicks(step[inner] as JsonArray ?? [], ref from, ref to));
                (first, last) = (Math.Min(first, from), Math.Max(last, to));
            }
            (tick, latest) = (first, last);
        }
        return found;
    }

    // Takes out every step about a person who is gone, so that nothing speaks of them as if they were still here. The rest stays,
    // for example a gift the player paid for. A choice goes if it names them, or if nothing else came of it. True if something was taken out.
    public static bool Strip(JsonArray steps, Pawn gone)
    {
        bool changed = false;
        foreach (var step in steps.OfType<JsonObject>().ToList())
        {
            if (((string[])["title", "text", "who", "with"]).Any(key => Names(Json.Str(step, key), gone))) { steps.Remove(step); changed = true; continue; }
            if (Names(Json.Str(step, "if_not"), gone)) (step["if_not"], changed) = (WhyNot, true);
            foreach (string inner in (string[])["steps", "otherwise"]) if (step[inner] is JsonArray list) changed |= Strip(list, gone);
            if (step["choices"] is not JsonArray choices) continue;
            foreach (var choice in choices.OfType<JsonObject>().ToList())
            {
                bool stripped = choice["steps"] is JsonArray list && Strip(list, gone);
                changed |= stripped;
                if (!Names(Json.Str(choice, "label"), gone) && !(stripped && DoNothing(Json.List(choice, "steps")))) continue;
                choices.Remove(choice);
                changed = true;
            }
            // What CheckLetter asks for has to hold for the rest too, or the player could be stuck with it.
            if (choices.Count < 2 || Costs((JsonObject)choices[^1]).Any()) steps.Remove(step);
        }
        return changed;
    }

    // What is still to come, for the report. The deepest branches are left out if it gets too long.
    public static string Summary(JsonArray steps)
    {
        for (int depth = 4; ; depth--)
            if (Summary(steps.OfType<JsonObject>(), depth) is var text && (text.Length <= 450 || depth == 0)) return Text.Clean(text, 450);
    }

    private static string Summary(IEnumerable<JsonObject> steps, int depth) => string.Join(", ", steps.Select(step =>
    {
        string In(JsonObject from, string key) => depth == 0 ? "[...]" : $"[{(Json.List(from, key).Any() ? Summary(Json.List(from, key), depth - 1) : "nothing")}]";
        string title = Json.Str(step, "title"), kind = Json.Str(step, "do"), about = kind + (title == "" ? "" : $" \"{title}\"");
        if (Label(kind) is { } label) return label;
        switch (kind)
        {
            case "delay": return $"{Json.Num(step, "hours"):0.#}h later";
            case "chance": return $"{Json.Num(step, "percent"):0}% chance {In(step, "steps")}{(Json.List(step, "otherwise").Any() ? " otherwise " + In(step, "otherwise") : "")}";
            case "letter": return about + (Json.List(step, "choices").Any() ? " with choices: " + string.Join("; ", Json.List(step, "choices").Select(choice => $"\"{Text.Clean(Json.Str(choice, "label"), 60)}\" {In(choice, "steps")}")) : "");
        }
        foreach (string key in (string[])["action", "kind", "name", "faction", "who", "with", "to"])
            if (Json.Str(step, key) is { Length: > 0 } value) about += " " + value;
        if (kind is "goodwill" or "mood") about += $" {Json.Num(step, "amount"):+0;-0;0}";
        else if (Json.Num(step, "amount") is { } amount) about += $" x{amount:0}";
        if (kind is "weather") about += $" for {Json.Num(step, "hours"):0}h";
        if (Json.Num(step, "strength") is { } strength && strength != 1) about += $" strength {strength:0.#}";
        return about + (Json.Str(step, "target") is { Length: > 0 } target && target != "home" ? " at " + target : "");
    }));

    // Only a price, waiting, or chances of nothing.
    public static bool DoNothing(IEnumerable<JsonObject> steps) =>
        steps.All(step => Json.Str(step, "do") is var kind && (kind is "take_items" or "delay" || (kind == "chance" && DoNothing(Branches(step)))));

    // With the same capitals, so that "the sun rose" is not about Rose.
    public static bool Names(string text, Pawn pawn) => Text.Mentions(text, "#" + pawn.thingIDNumber) || Text.Mentions(text, Text.Clean(pawn.LabelShort, 30));

    // ---- Shared checks ----

    private static void Range(JsonObject step, Check check, string key, float min, float max, float usual)
    {
        float value = Json.Num(step, key) ?? usual;
        if (value < min || value > max) check.Fail($"{key} must be from {min} to {max}");
        step[key] = value;
    }

    private static void Words(JsonObject step, bool needed, Check check)
    {
        step["title"] = Text.Clean(Json.Str(step, "title"), 60);
        step["text"] = Text.Clean(Json.Str(step, "text"), 900, lines: true);
        if (needed && (Json.Str(step, "title") == "" || Json.Str(step, "text") == "")) check.Fail("needs a title and a text");
    }

    private static T Name<T>(JsonObject step, Check check, IEnumerable<T> pool, string what) where T : Def
    {
        var found = Colony.Match(Json.Str(step, "name"), pool, out string hint);
        if (found == null) check.Fail($"\"{Text.Clean(Json.Str(step, "name"), 40)}\" is not {what}.{hint}");
        else step["name"] = found.defName;
        return found;
    }

    private static Pawn CheckPerson(JsonObject step, Check check, Predicate<Pawn> fits, string what, string key = "who")
    {
        string who = Json.Str(step, key);
        if (Text.Plain(who) is "random" or "")
        {
            step[key] = "random";
            if (!Colony.People().Any(pawn => pawn.Spawned && fits(pawn))) check.Fail($"nobody here is {what}");
            return null;
        }
        var person = Colony.Person(who);
        if (person == null && Colony.Anyone(who) is [var other] && !Colony.People().Contains(other)) check.Fail($"{Colony.Tag(other)} is not one of the player's people, so a step can't be about them, only a letter");
        else if (person == null) check.Fail($"nobody is called \"{Text.Clean(who, 40)}\", or several are. Use #number");
        else if (!fits(person)) check.Fail($"{Colony.Tag(person)} is not {what}");
        else step[key] = "#" + person.thingIDNumber;
        return person;
    }

    private static Pawn Someone(JsonObject step, Predicate<Pawn> fits, string key = "who")
    {
        string who = Json.Str(step, key);
        if (who == "random") return Colony.People().Where(pawn => pawn.Spawned && fits(pawn)).RandomElementWithFallback();
        var person = Colony.Person(who);
        return person != null && fits(person) ? person : null;
    }

    private static T Def<T>(JsonObject step) where T : Def => DefDatabase<T>.GetNamed(Json.Str(step, "name"));

    // ---- Events and quests ----

    private static void CheckEvent(JsonObject step, Check check)
    {
        Words(step, false, check);
        Strength(step);
        bool soon = check.Soon;
        var found = Name(step, check, soon ? check.Scan.Events.Select(option => option.def).Distinct() : Catalog.Events, soon ? "an event that can happen now" : "an event of this game");
        if (found == null) return;
        if (Catalog.IsBigThreat(found)) CheckBigThreat(check);
        var places = soon ? check.Scan.Events.Where(option => option.def == found).Select(option => option.place).ToList()
            : Colony.Places(check.Map).Where(place => found.TargetAllowed(place.target)).Select(place => place.key).ToList();
        if (places.Count == 0) { check.Fail($"{found.defName} has no place to happen"); return; }
        string wanted = Json.Str(step, "target");
        if (wanted != "" && !places.Contains(wanted)) check.Fail($"{found.defName} can't happen at \"{Text.Clean(wanted, 30)}\". Possible: {string.Join(", ", places)}");
        step["target"] = wanted != "" ? wanted : places[0];
        CheckWho(step, found, check);
    }

    private static void CheckBigThreat(Check check)
    {
        if (!Find.Storyteller.difficulty.allowBigThreats) check.Fail("big threats are switched off");
        else if (check.Tick < GameMaster.FirstBigThreatTick)
            check.Fail($"a big threat, and the first one may come {Conversation.Hours(GameMaster.FirstBigThreatTick - check.StartTick)} hours from now at the earliest");
        else CheckRare(check, Rare.BigThreat);
    }

    private static void CheckRare(Check check, Rare what)
    {
        int gap = GameMaster.Gap(what);
        bool threat = what == Rare.BigThreat;
        if ((threat ? check.Since.threat : check.Since.settlement) < gap || check.Rares.Any(other => other.what == what && (Math.Abs(other.tick - check.Tick) < gap || Math.Abs(other.tick - check.Latest) < gap)))
            check.Fail($"too close to another {(threat ? "big threat" : "settlement change")}. They must be {Conversation.Hours(gap)} hours apart, so choose another time or something smaller");
        else check.Since = threat ? (0, check.Since.settlement) : (check.Since.threat, 0);
    }

    // Never below what the game itself uses at the least: with fewer points a raid can't pay for a single raider and silently fails.
    // The same goes for the least an event itself needs, if the colony is big enough for it.
    public static float Points(float normal, JsonObject step, float least = 0) =>
        Math.Max(Math.Min(normal, least), Math.Clamp(normal * Math.Min(Json.Num(step, "strength") ?? 1, GameMaster.Current.Rhythm.MaxStrength), StorytellerUtility.GlobalPointsMin(), StorytellerUtility.GlobalPointsMax));

    public const float LeastStrength = 0.3f;

    private static void Strength(JsonObject step) =>
        step["strength"] = Math.Clamp(Json.Num(step, "strength") ?? 1, LeastStrength, GameMaster.Current.Rhythm.MaxStrength);

    private static readonly FieldInfo LastCheck = AccessTools.Field(typeof(IncidentWorker), "lastCheckCanRunTick");

    // Asks afresh, because the game repeats its last answer for the rest of the tick, whatever the points. Always with the same dice,
    // because some events look for a random spot: two answers in one tick then differ only because of the points.
    private static bool CanFire(IncidentWorker worker, IncidentParms parms)
    {
        LastCheck.SetValue(worker, -1);
        using (new RandBlock(Find.TickManager.TicksGame)) return worker.CanFireNow(parms);
    }

    private static IncidentParms ParmsFor(IncidentDef incident, IIncidentTarget target, JsonObject step, out float normal)
    {
        var parms = StorytellerUtility.DefaultParmsNow(incident.category, target);
        normal = parms.points;
        if (normal > 0) parms.points = Points(normal, step, incident.minThreatPoints);
        return parms;
    }

    private static Outcome RunEvent(JsonObject step, Scene scene)
    {
        var incident = Def<IncidentDef>(step);
        var target = Colony.Place(Json.Str(step, "target"), scene.Map);
        if (target == null) return scene.Fail($"{incident.LabelCap} no longer has a place to happen");
        if (Catalog.NobodyThere(incident, target) || (Catalog.IsBigThreat(incident) && scene.NoBigThreatNow(target))) return Outcome.Later;

        var parms = ParmsFor(incident, target, step, out float normal);
        // The AI's letter names them, so if they can't come, nobody comes in their place.
        if (Json.Str(step, "faction") is { Length: > 0 } who && Catalog.TakesFaction(incident))
        {
            parms.faction = Comer(incident, who, out string gone);
            if (parms.faction == null) return scene.Fail(gone);
            if (WrongFaction(incident.Worker, parms.faction) is { } wrong) return scene.Fail(wrong);
            scene.WaitsFor = Hindrance(incident.Worker, parms, step, MostPoints(normal)) ?? "";
            // Planned long before, so nobody could say then whether they can attack in this way. Coming in another way is better than not at all.
            if (scene.WaitsFor != "") scene.WaitsFor = Hindrance(incident.Worker, parms, new JsonObject(), MostPoints(normal)) ?? "";
            if (scene.WaitsFor != "") return Outcome.Later;
        }
        string title = Json.Str(step, "title"), text = Json.Str(step, "text");
        if (!CanFire(incident.Worker, parms))
        {
            // Some events work out for themselves how many points they need. If only that is in the way, normal strength is better than nothing.
            float full = Points(normal, new JsonObject(), incident.minThreatPoints);
            if (normal <= 0 || full <= parms.points) return Outcome.Later;
            parms.points = full;
            if (!CanFire(incident.Worker, parms)) return Outcome.Later;
        }

        float share = normal > 0 ? parms.points / normal : Math.Min(Json.Num(step, "strength") ?? 1, GameMaster.Current.Rhythm.MaxStrength);
        var windows = Find.WindowStack.Windows.ToHashSet();
        using (Recorder.Watch("AI", title, text))
        using (OtherMods.Strength(parms, share))
        {
            if (!Recorder.Fire(new FiringIncident(incident, null, parms), out string broken))
                // Some say no although their letter is out, for example because they come later.
                return broken == "" && title + text != "" && !Recorder.TakeWords() ? Outcome.Done : scene.Fail($"{incident.LabelCap} could not happen{broken}");
            if (Recorder.NothingCame)
            {
                if (Find.WindowStack.Windows.FirstOrDefault(window => window.forcePause && !windows.Contains(window)) is not { } question) return scene.Fail($"{incident.LabelCap} was started, but nothing came of it so far");
                Recorder.AwaitAnswer(question, scene.Master);
                return Outcome.Done;
            }
            // An event without a letter still gets its story told.
            if (title != "" && text != "" && Recorder.TakeWords()) SendLetter(title, text, LetterDefOf.NeutralEvent);
        }
        return Outcome.Done;
    }

    private static void CheckQuest(JsonObject step, Check check)
    {
        Strength(step);
        Name(step, check, check.Soon ? check.Scan.Quests : Catalog.Quests, check.Soon ? "a quest that can be offered now" : "a quest of this game");
    }

    private static Outcome RunQuest(JsonObject step, Scene scene)
    {
        var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.GiveQuest, Find.World);
        if (parms.points <= 0) parms.points = StorytellerUtility.DefaultThreatPointsNow(Find.World);
        parms.points = Points(parms.points, step);
        parms.questScriptDef = Def<QuestScriptDef>(step);
        var giver = IncidentDefOf.GiveQuest_Random;
        if (!CanFire(giver.Worker, parms)) return Outcome.Later;
        using (Recorder.Watch("AI"))
            return Recorder.Fire(new FiringIncident(giver, null, parms), out string broken) ? Outcome.Done : scene.Fail($"the quest {parms.questScriptDef.defName} could not be offered{broken}");
    }

    // ---- Letters ----

    private static void CheckLetter(JsonObject step, Check check)
    {
        Words(step, true, check);
        if (step["choices"] is not JsonArray { Count: > 0 } choices) { step.Remove("choices"); return; }
        Range(step, check, "hours", 1, 72, 24);
        if (choices.Count is < 2 or > 4 || choices.Any(choice => choice is not JsonObject)) { check.Fail("needs 2 to 4 choices"); return; }
        foreach (var choice in Json.List(step, "choices"))
        {
            choice["label"] = Text.Clean(Json.Str(choice, "label"), 120);
            if (Json.Str(choice, "label") == "") check.Fail("every choice needs a label");
        }
        // The letter can't be put off forever, so there has to be a way out for a colony that has nothing.
        if (Costs((JsonObject)choices[^1]).Any()) check.Fail("the last choice must be free, without take_items");
    }

    private static Outcome RunLetter(JsonObject step, Scene scene)
    {
        string title = Json.Str(step, "title"), text = Json.Str(step, "text");
        if (step["choices"] is JsonArray choices)
        {
            var letter = (ChoiceLetter_Story)LetterMaker.MakeLetter(Colony.ForPlayer(title), Colony.ForPlayer(text), DefDatabase<LetterDef>.GetNamed("Unwritten_Choice"));
            letter.title = Colony.ForPlayer(title);
            letter.about = title + "\n" + text;
            letter.choices = choices.ToJsonString();
            letter.mapId = scene.Map.uniqueID;
            letter.StartTimeout(Hours(Json.Num(step, "hours") ?? 24));
            Find.LetterStack.ReceiveLetter(letter);
        }
        else SendLetter(title, text, Tone(step));
        return Outcome.Done;
    }

    private static LetterDef Tone(JsonObject step) => Json.Str(step, "tone") switch
    {
        "good" => LetterDefOf.PositiveEvent, "bad" => LetterDefOf.NegativeEvent, "threat" => LetterDefOf.ThreatSmall, _ => LetterDefOf.NeutralEvent,
    };

    private static void SendLetter(string title, string text, LetterDef def, LookTargets where = null, Faction about = null) =>
        Find.LetterStack.ReceiveLetter(Colony.ForPlayer(title), Colony.ForPlayer(text), def, where, about);

    private static void CheckChance(JsonObject step, Check check)
    {
        Range(step, check, "percent", 1, 99, 50);
        if (step["steps"] is not JsonArray { Count: > 0 }) check.Fail("needs steps");
    }

    // ---- Items ----

    private static IEnumerable<ThingDef> Items => DefDatabase<ThingDef>.AllDefs.Where(IsItem);

    public static bool IsItem(ThingDef def) =>
        def.category == ThingCategory.Item && def.EverHaulable && !def.IsCorpse && !def.destroyOnDrop && !def.Minifiable
        && def.tradeability != Tradeability.None && def.BaseMarketValue > 0 && !typeof(MinifiedThing).IsAssignableFrom(def.thingClass);

    public static float GiftLimit(Map map) => 300 + 0.02f * map.wealthWatcher.WealthTotal;

    private static void CheckItems(JsonObject step, Check check)
    {
        var item = Name(step, check, Items, "an item");
        Range(step, check, "amount", 1, 5000, 1);
        if (item == null) return;
        check.GiftValue += item.BaseMarketValue * (Json.Num(step, "amount") ?? 1);
        if (check.GiftValue > GiftLimit(check.Map))
            check.Fail($"gifts in this event are worth {check.GiftValue:0} silver, the limit is {GiftLimit(check.Map):0}. One {item.label} is worth {item.BaseMarketValue:0.#}");
    }

    private static Outcome RunItems(JsonObject step, Scene scene)
    {
        var def = Def<ThingDef>(step);
        int left = Math.Clamp((int)(Json.Num(step, "amount") ?? 1), 1, 5000);
        var things = new List<Thing>();
        while (left > 0 && things.Count < 50)
        {
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            thing.stackCount = Math.Min(left, def.stackLimit);
            left -= thing.stackCount;
            things.Add(thing);
        }
        var spot = DropCellFinder.TradeDropSpot(scene.Map);
        DropPodUtility.DropThingsNear(spot, scene.Map, things, forbid: false);
        scene.Master.Record($"{things.Sum(thing => thing.stackCount)} {def.label} fell from the sky for the colony", told: true);
        Messages.Message($"{def.LabelCap} x{Json.Num(step, "amount"):0} arrived in drop pods.", new TargetInfo(spot, scene.Map), MessageTypeDefOf.PositiveEvent);
        return Outcome.Done;
    }

    private static void CheckTakeItems(JsonObject step, Check check)
    {
        if (!check.InChoice) check.Fail("only allowed inside a choice, so the player agrees to it");
        else if (check.InChance) check.Fail("not allowed inside chance, because the player has to see the price. Put it before the chance step");
        Name(step, check, Items, "an item");
        Range(step, check, "amount", 1, 5000, 1);
    }

    private static Outcome RunTakeItems(JsonObject step, Scene scene)
    {
        var def = Def<ThingDef>(step);
        int left = (int)(Json.Num(step, "amount") ?? 1);
        foreach (var thing in Colony.Stock(scene.Map, def).ToList())
        {
            if (left <= 0) break;
            int take = Math.Min(left, thing.stackCount);
            left -= take;
            thing.SplitOff(take).Destroy();
        }
        scene.Master.Record($"The colony paid {(int)(Json.Num(step, "amount") ?? 1) - Math.Max(0, left)} {def.label}", told: true);
        return Outcome.Done;
    }

    private static IEnumerable<JsonObject> Costs(JsonObject choice) => Json.List(choice, "steps").Where(step => Json.Str(step, "do") == "take_items");

    // What a choice costs, and whether the colony can pay it.
    public static (string cost, bool canPay) Price(JsonObject choice, Map map)
    {
        var costs = Costs(choice)
            .Select(step => (def: DefDatabase<ThingDef>.GetNamedSilentFail(Json.Str(step, "name")), amount: (int)(Json.Num(step, "amount") ?? 1)))
            .Where(cost => cost.def != null).GroupBy(cost => cost.def).Select(group => (def: group.Key, amount: group.Sum(cost => cost.amount))).ToList();
        return (string.Join(", ", costs.Select(cost => $"{cost.amount} {cost.def.label}")),
            costs.All(cost => map != null && Colony.Stock(map, cost.def).Sum(thing => thing.stackCount) >= cost.amount));
    }

    // Takes the whole price at once, or two letters could be paid with the same silver. The steps left in the choice are free.
    // False, and nothing is taken, if the colony can't pay any more.
    public static bool Pay(JsonObject choice, Scene scene)
    {
        if (!Price(choice, scene.Map).canPay) return false;
        var costs = Costs(choice).ToList();
        foreach (var cost in costs) ((JsonArray)choice["steps"]).Remove(cost);
        RunList(new JsonArray([.. costs]), scene);
        return true;
    }

    // ---- People ----

    private static bool CanFallIll(Pawn pawn) => pawn.IsColonist || pawn.IsPrisonerOfColony;

    // Medicine, genes, an illness they already have and the setting for healthy babies can protect them, as from the game's own diseases.
    private static bool CanCatch(Pawn pawn, HediffDef illness) => pawn.health.immunity.DiseaseContractChanceFactor(illness) > 0
        && !(pawn.ageTracker.CurLifeStage == LifeStageDefOf.HumanlikeBaby && Find.Storyteller.difficulty.babiesAreHealthy)
        && (!Catalog.IllnessGivers.TryGetValue(illness, out var giver) || ((giver.allowOnLodgers || !pawn.IsQuestLodger()) && pawn.genes?.HediffGiversCanGive(illness) != false));

    private static void CheckIllness(JsonObject step, Check check)
    {
        var illness = Name(step, check, Catalog.Illnesses.Keys, "an illness");
        CheckPerson(step, check, pawn => CanFallIll(pawn) && (illness == null || !check.Soon || CanCatch(pawn, illness)), "someone in the colony who can get that illness");
    }

    private static bool MakeIll(Pawn pawn, HediffDef illness) => CanCatch(pawn, illness)
        && (Catalog.IllnessGivers.TryGetValue(illness, out var giver) ? giver.TryApply(pawn) : HediffGiverUtility.TryApply(pawn, illness, Catalog.Illnesses.TryGetValue(illness)));

    private static Outcome RunIllness(JsonObject step, Scene scene)
    {
        var illness = Def<HediffDef>(step);
        bool random = Json.Str(step, "who") == "random";
        var pawn = random ? Colony.People().Where(pawn => pawn.Spawned && CanFallIll(pawn)).InRandomOrder().FirstOrDefault(pawn => MakeIll(pawn, illness)) : Someone(step, CanFallIll);
        if (pawn == null) return scene.Fail($"nobody could get {illness.label}");
        if (!random && !MakeIll(pawn, illness)) return scene.Fail($"{pawn.LabelShort} could not get {illness.label}");
        // The game's own words for this, as when it rolls an illness itself.
        Find.LetterStack.ReceiveLetter("LetterHediffFromRandomHediffGiverLabel".Translate(pawn.LabelShortCap, illness.LabelCap, pawn.Named("PAWN")).CapitalizeFirst(),
            "LetterHediffFromRandomHediffGiver".Translate(pawn.LabelShortCap, illness.LabelCap, pawn.Named("PAWN")).CapitalizeFirst(), LetterDefOf.NegativeEvent, pawn);
        return Outcome.Done;
    }

    private static void CheckGoodwill(JsonObject step, Check check)
    {
        var faction = Colony.Faction(Json.Str(step, "name"), out string problem);
        if (faction == null) check.Fail(problem);
        else if (!faction.CanEverGiveGoodwillRewards) check.Fail($"{Text.Clean(faction.Name, 40)} never changes its mind about anyone");
        else
        {
            step["name"] = faction.Name;
            check.Swayed.Add(faction.Name);
        }
        Range(step, check, "amount", -25, 25, 5);
    }

    private static Outcome RunGoodwill(JsonObject step, Scene scene)
    {
        var faction = Colony.Faction(Json.Str(step, "name"));
        int before = faction?.PlayerGoodwill ?? 0;
        if (faction?.TryAffectGoodwillWith(Faction.OfPlayer, (int)(Json.Num(step, "amount") ?? 0)) != true) return scene.Fail("the goodwill change was not possible");
        scene.Master.Record($"Goodwill of {Text.Clean(faction.Name, 40)} went from {before} to {faction.PlayerGoodwill}", told: true);
        return Outcome.Done;
    }

    private static void CheckMood(JsonObject step, Check check)
    {
        if (Text.Plain(Json.Str(step, "who")) == "all") step["who"] = "all";
        else CheckPerson(step, check, pawn => pawn.IsColonist, "a colonist");
        Range(step, check, "amount", -12, 12, 3);
        Range(step, check, "hours", 1, 120, 24);
        step["text"] = Text.Clean(Json.Str(step, "text"), 60);
        if (Json.Str(step, "text") == "") check.Fail("needs a text: the reason, in a few words");
    }

    private static Outcome RunMood(JsonObject step, Scene scene)
    {
        var pawns = Json.Str(step, "who") == "all"
            ? PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.ToList() : [Someone(step, pawn => pawn.IsColonist)];
        pawns.RemoveAll(pawn => pawn?.needs?.mood == null);
        string whose = Json.Str(step, "who") == "all" ? $"all {pawns.Count} colonists" : pawns.Count > 0 ? Colony.Tag(pawns[0]) : "nobody, because they are gone";
        scene.Master.Record($"Mood {Json.Num(step, "amount") ?? 0:+0.#;-0.#} for {Json.Num(step, "hours") ?? 24:0} hours for {whose}: {Json.Str(step, "text")}", told: pawns.Count > 0);
        foreach (var pawn in pawns)
        {
            var thought = (Thought_Story)ThoughtMaker.MakeThought(DefDatabase<ThoughtDef>.GetNamed("Unwritten_StoryMood"));
            thought.reason = Colony.ForPlayer(Json.Str(step, "text"));
            thought.offset = Json.Num(step, "amount") ?? 0;
            thought.durationTicksOverride = Hours(Json.Num(step, "hours") ?? 24);
            pawn.needs.mood.thoughts.memories.TryGainMemory(thought);
        }
        return Outcome.Done;
    }

    // ---- What the game normally rolls dice for ----

    private static void CheckWeather(JsonObject step, Check check)
    {
        Name(step, check, Rolls.PossibleWeather(check.Map), "a weather that fits this place and season");
        Range(step, check, "hours", 1, 72, 12);
    }

    private static Outcome RunWeather(JsonObject step, Scene scene) =>
        Rolls.StartWeather(scene.Map, Def<WeatherDef>(step), Hours(Json.Num(step, "hours") ?? 12)) ? Outcome.Done : scene.Fail("the weather did not turn");

    private static void CheckBreak(JsonObject step, Check check)
    {
        var pawn = CheckPerson(step, check, pawn => Colony.MoodAllows(pawn) != MentalBreakIntensity.None, "below their break limit");
        var found = Name(step, check, DefDatabase<MentalBreakDef>.AllDefs, "a mental break");
        if (pawn != null && found != null && !BreakFits(pawn, found))
            check.Fail($"{Colony.Tag(pawn)} can't have that break now. Possible: {string.Join(", ", BreaksFor(pawn).Take(12))}");
    }

    public static bool BreakFits(Pawn pawn, MentalBreakDef def) => def.intensity <= Colony.MoodAllows(pawn) && def.Worker.BreakCanOccur(pawn);

    public static IEnumerable<string> BreaksFor(Pawn pawn) =>
        DefDatabase<MentalBreakDef>.AllDefs.Where(def => BreakFits(pawn, def)).Select(def => def.defName);

    private static Outcome RunBreak(JsonObject step, Scene scene)
    {
        var def = Def<MentalBreakDef>(step);
        bool random = Json.Str(step, "who") == "random";
        bool Unhappy(Pawn pawn) => Colony.MoodAllows(pawn) != MentalBreakIntensity.None;
        bool Busy(Pawn pawn) => !pawn.Awake() || pawn.InMentalState || pawn.Downed;
        var pawn = Someone(step, pawn => !random || (Unhappy(pawn) && Rolls.CanBreak(pawn)));
        if (pawn == null && random) return Someone(step, pawn => Unhappy(pawn) && Busy(pawn)) != null ? Outcome.Later : scene.Fail("nobody could have a breakdown");
        if (pawn == null) return Outcome.Failed;
        if (!Unhappy(pawn))
        {
            scene.Master.Note($"{pawn.LabelShort} feels better, so there is no breakdown.");
            scene.Master.ForgetHold(pawn);
            return Outcome.Done;
        }
        if (Busy(pawn)) return Outcome.Later;
        // Hours may have passed since this was chosen, for example nobody is near to insult any more. Then a similar one takes its place.
        if (!BreakFits(pawn, def))
            def = DefDatabase<MentalBreakDef>.AllDefs.Where(other => BreakFits(pawn, other)).OrderBy(other => Math.Abs(other.intensity - def.intensity))
                .ThenByDescending(other => Rand.Value * other.Worker.CommonalityFor(pawn, moodCaused: true)).FirstOrDefault();
        if (def == null || !pawn.mindState.mentalBreaker.TryDoMentalBreak("MentalStateReason_Mood".Translate(), def))
            return scene.Fail($"{pawn.LabelShort} did not have a breakdown after all");
        scene.Master.ForgetHold(pawn);
        return Outcome.Done;
    }

    private static void CheckInspiration(JsonObject step, Check check)
    {
        CheckPerson(step, check, pawn => pawn.IsFreeColonist, "a colonist");
        Name(step, check, DefDatabase<InspirationDef>.AllDefs, "an inspiration");
    }

    private static Outcome RunInspiration(JsonObject step, Scene scene)
    {
        var def = Def<InspirationDef>(step);
        var pawn = Someone(step, pawn => pawn.IsFreeColonist && !pawn.Inspired && def.Worker.InspirationCanOccur(pawn));
        return pawn != null && pawn.mindState.inspirationHandler.TryStartInspiration(def, "LetterInspirationBeginThanksToHighMoodPart".Translate())
            ? Outcome.Done : scene.Fail($"nobody could get the inspiration \"{def.label}\"");
    }

    private static Outcome RunParty(JsonObject step, Scene scene)
    {
        // A held roll belongs to the colony where it came up.
        var map = scene.Item.rollKey == "" ? scene.Map : Find.Maps.Find(map => scene.Item.rollKey == "party:map" + map.uniqueID);
        if (map == null) return scene.Fail("the place for it is gone");
        return map.lordsStarter.TryStartRandomGathering() ? Outcome.Done : Outcome.Later;
    }

    private static Outcome RunPrisonBreak(JsonObject step, Scene scene)
    {
        var pawn = Someone(step, pawn => pawn.Spawned && PrisonBreakUtility.CanParticipateInPrisonBreak(pawn));
        if (pawn == null) return scene.Fail("no prisoner was able to break out");
        if (!pawn.Awake()) return Outcome.Later;
        PrisonBreakUtility.StartPrisonBreak(pawn);
        return PrisonBreakUtility.IsPrisonBreaking(pawn) ? Outcome.Done : scene.Fail($"{pawn.LabelShort} found no way to break out");
    }

    private static Outcome RunSlaveRebellion(JsonObject step, Scene scene)
    {
        var pawn = Someone(step, pawn => pawn.Spawned && SlaveRebellionUtility.CanParticipateInSlaveRebellion(pawn));
        return pawn != null && SlaveRebellionUtility.StartSlaveRebellion(pawn) ? Outcome.Done : scene.Fail("no slave was able to rebel");
    }

    private static void CheckFight(JsonObject step, Check check)
    {
        var first = CheckPerson(step, check, pawn => pawn.IsColonist, "a colonist");
        var second = CheckPerson(step, check, pawn => pawn.IsColonist, "a colonist", "with");
        if (first == null || second == null || first == second) check.Fail("needs two different colonists");
    }

    private static Outcome RunFight(JsonObject step, Scene scene)
    {
        var first = Someone(step, _ => true);
        var second = Someone(step, _ => true, "with");
        if (first == null || second == null || !first.Spawned || !second.Spawned || first.Map != second.Map) return scene.Fail("the two could not fight");
        if (!first.Awake() || !second.Awake() || first.InMentalState || second.InMentalState) return Outcome.Later;
        if (!first.interactions.SocialFightPossible(second)) return scene.Fail("the two could not fight");
        first.interactions.StartSocialFight(second);
        scene.Master.Record($"{Colony.Tag(first)} and {Colony.Tag(second)} came to blows", told: true);
        return Outcome.Done;
    }

    private static Outcome RunBreakdown(JsonObject step, Scene scene)
    {
        // "name" is only filled in by a held roll, which is about one machine, in whichever colony.
        string wanted = Json.Str(step, "name");
        var machine = (wanted == "" ? [scene.Map] : Find.Maps).SelectMany(map => map.listerBuildings.allBuildingsColonist).Select(building => building.GetComp<CompBreakdownable>())
            .Where(comp => comp is { BrokenDown: false } && (wanted == "" || comp.parent.ThingID == wanted)).RandomElementWithFallback();
        if (machine == null) return scene.Fail("no machine was able to break down");
        machine.DoBreakdown();
        scene.Master.Record($"The {Text.Clean(machine.parent.def.label, 40)} broke down", told: true);
        return Outcome.Done;
    }
}

public class ChoiceLetter_Story : ChoiceLetter
{
    public string choices = "[]"; // Kept as text, so a save never depends on our classes for the steps.
    public string about = ""; // Title and text as the AI wrote them, with the #numbers of the people they are about.
    public int mapId = -1; // The colony that is asked: it pays, and gets what comes of it.
    protected bool answered;

    public override bool CanDismissWithRightClick => false;

    public override IEnumerable<DiaOption> Choices
    {
        get
        {
            if (ArchivedOnly) return [Option_Close];
            var options = new List<DiaOption>();
            foreach (var choice in Json.Array(choices).OfType<JsonObject>())
            {
                string label = Json.Str(choice, "label");
                var (cost, canPay) = Steps.Price(choice, Colony.HomeOf(mapId));
                string shown = Colony.ForPlayer(label);
                var option = new DiaOption(cost == "" ? shown : $"{shown} (costs {cost})") { resolveTree = true, action = () => Pick(label, choice) };
                if (!canPay) option.Disable("not enough");
                options.Add(option);
            }
            options.Add(Option_Postpone);
            // When its time runs out, the game opens it and can't postpone it any more. Without this the player would be stuck.
            if (options.SkipLast(1).All(option => option.disabled)) options.Add(Option_Close);
            return options;
        }
    }

    public void Pick(string label, JsonObject choice)
    {
        // The prices were checked when the window opened. If that no longer holds, the player chooses again from what is still possible.
        var map = Colony.HomeOf(mapId);
        if (!Steps.Pay(choice, new Scene(GameMaster.Current, map, new Planned { title = title }))) { OpenLetter(); return; }
        answered = true;
        Find.LetterStack.RemoveLetter(this);
        GameMaster.Current?.Answered(title, label, choice["steps"] as JsonArray, map?.uniqueID ?? mapId);
    }

    // True if the letter was about this person and is now gone.
    public bool Forget(Pawn gone)
    {
        // As the step it came from, so an open letter follows the same rules as a planned one.
        var step = new JsonObject { ["do"] = "letter", ["title"] = title, ["text"] = about + "\n" + Text.Resolve(), ["choices"] = Json.Array(choices) };
        JsonArray left = [step];
        Steps.Strip(left, gone);
        if (left.Count == 0)
        {
            answered = true;
            Find.LetterStack.RemoveLetter(this);
            return true;
        }
        choices = step["choices"].ToJsonString();
        return false;
    }

    public override void Removed()
    {
        base.Removed();
        if (!answered) GameMaster.Current?.Answered(title, "no answer", null);
        answered = true;
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref choices, "choices", "[]");
        Scribe_Values.Look(ref about, "about", "");
        Scribe_Values.Look(ref mapId, "mapId", -1);
        Scribe_Values.Look(ref answered, "answered");
    }
}

public class Thought_Story : Thought_Memory
{
    public string reason = "";
    public float offset;

    public override string LabelCap => reason.CapitalizeFirst();
    public override float MoodOffset() => offset;
    public override bool GroupsWith(Thought other) => base.GroupsWith(other) && LabelCap == other.LabelCap;

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref reason, "reason", "");
        Scribe_Values.Look(ref offset, "offset");
    }
}
