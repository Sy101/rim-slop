using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RimWorld;
using Verse;

namespace RimSlop;

public sealed record PlannedEvent(string Title, float InHours, JsonArray Steps, string Why);
public sealed record WeatherChoice(string Name, float Hours);
public sealed record RollChoice(int Id, string Action, float Hours, JsonObject Step, string Why);

public sealed record CustomIdea(string Title, float InDays, string Idea, string Why);

public sealed class Plan
{
    public int MapId = -1; // The colony it was made and checked for.
    public CustomIdea Custom;
    public readonly List<PlannedEvent> Events = [];
    public readonly List<WeatherChoice> Weather = [];
    public readonly List<RollChoice> Rolls = [];
    public HashSet<int> Cancel = [];
    public string Reason = "", Notes = "", ChronicleAdd = "", ChronicleRewrite = "";
    public int CondensedUntil;
    public IReadOnlyList<Plea> Heard = []; // What was said to the storyteller before this plan, and its answer as a letter step. Without a text it ignored them. Null: it gave no answer that could be used.
    public JsonObject Answer;

    // A quiet day is fine, but the AI says so in the reason. Taken as a plan, this would only wipe its notes.
    public bool Empty => Custom == null && Answer == null && Events.Count + Weather.Count + Rolls.Count + Cancel.Count == 0 && Reason + Notes + ChronicleAdd + ChronicleRewrite == "";
}

// One planning talk: report -> lookups -> plan -> corrections. The AI runs in the background, the rest runs here on the game thread.
public sealed class Conversation
{
    private const int MaxLookupRounds = 2;
    private const int MaxWaiting = 6;
    private const int MaxTicksForClick = GenDate.TicksPerDay / 2; // After that the report is too old.

    private readonly GameMaster master;
    private readonly Scan scan;
    private readonly Map map;
    private readonly StringBuilder message = new();
    private readonly CancellationTokenSource cancel = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly int condensedUntil;
    private Task<AiReply> waiting;
    private Exchange asked;
    private int lookupRounds;
    private bool corrected;
    private bool clicked;
    private int giveUpTick;
    private JsonObject firstAnswer; // What is fine in it counts if the correction never comes. Read only then, because time goes on meanwhile.

    // Fixed for the whole talk, because the player may be changing the settings meanwhile.
    private readonly Service service = Settings.Current.Service;
    private readonly string missing = Settings.Current.Missing, program = Settings.Current.ProgramPath, address = Settings.Current.Address, key = Settings.Current.Key;
    private readonly (string model, string effort, TimeSpan timeout) planning = Settings.Current.Planning, correcting = Settings.Current.Correcting;
    private readonly bool custom = GameMaster.Current.Workshop.WantsIdea;
    private readonly List<Plea> heard = GameMaster.Current.Prayers.Next;
    private readonly string rules, schema;

    public Plan Result { get; private set; }
    public string Problem { get; private set; }
    public bool HitLimit { get; private set; }
    public bool Unsent { get; private set; } // The try that failed cost no request.
    public bool AwaitsClick { get; private set; } // The next request is ready, but the player wants to send each one.

    public Conversation(GameMaster master, Scan scan, Map map)
    {
        (this.master, this.scan, this.map) = (master, scan, map);
        rules = Protocol.RulesFor(master.Personality, custom, heard.Any(plea => !plea.Direct), heard.Any(plea => plea.Direct));
        schema = Protocol.SchemaFor(custom, heard.Count > 0);
        message.Append(Briefing.Write(master, scan, map, out condensedUntil)).Append(master.Prayers.Report(heard));
        Send();
    }

    public void Cancel() => cancel.Cancel();
    public void Click() => clicked = true;

    // Called every frame. True when the talk is over: then either Result or Problem is set.
    public bool Poll()
    {
        if (Problem != null) return true;
        if (AwaitsClick)
        {
            string over = service != Settings.Current.Service ? "Another AI service was chosen." : !clicked && Find.TickManager.TicksGame > giveUpTick ? "The request was not sent in time." : null;
            if (over == null && Settings.Current.askFirst && !clicked) return false;
            AwaitsClick = clicked = false;
            clock.Start();
            if (over != null) (Problem, Unsent) = (over, true);
            else Send();
        }
        else if (!waiting.IsCompleted) return false;
        else try
        {
            var reply = waiting.Result; // Ask never throws, and it is finished, so this does not wait.
            Settings.Current.Answered(service, reply);
            if (reply.Answer == null) (Problem, Unsent) = (reply.Error, reply.Unsent);
            else Handle(reply.Answer);
        }
        catch (Exception e)
        {
            Log.Warning("[Rim Slop] Could not use the AI's answer. " + e);
            Problem = "The AI's answer could not be used: " + Text.Clean(e.GetBaseException().Message, 120);
        }
        if (Problem != null && asked != null) asked.Problem = Problem;
        if (Problem != null && firstAnswer != null && Read(firstAnswer, [], replaceBroken: true) is { Empty: false } rest)
        {
            Log.Message("[Rim Slop] No correction, so only the good parts of the plan are used: " + Problem);
            (Problem, HitLimit, Result) = (null, false, rest);
        }
        return Problem != null || Result != null;
    }

    // The first request has had its click before the report was written, so that the report is fresh.
    private void SendNext()
    {
        AwaitsClick = Settings.Current.askFirst;
        if (!AwaitsClick) { Send(); return; }
        clock.Stop();
        giveUpTick = Find.TickManager.TicksGame + MaxTicksForClick;
    }

    private void Send()
    {
        if (clock.Elapsed > 2.5 * planning.timeout) { Problem = "Planning took too long."; return; }
        if (missing != null) { (Problem, Unsent) = (missing + " See the settings.", true); return; }
        if (!Settings.Current.TryUseCall()) { (Problem, HitLimit) = (GameMaster.LimitText, true); return; }
        string text = message.ToString();
        var (model, effort, timeout) = corrected ? correcting : planning;
        var asking = asked = ProblemReport.Sent(corrected ? "Correcting a plan" : lookupRounds > 0 ? "Planning, after a lookup" : "Planning", service, program, model, effort, text);
        waiting = asking.Reply = Task.Run(() => service.Program != null
            ? Programs.Ask(service, program, model, effort, rules, schema, text, timeout, cancel.Token, asking.Hear)
            : WebAi.Ask(service.Name, address, key, model, effort, rules, schema, text, timeout, cancel.Token, asking.Hear));
    }

    private void Handle(JsonObject answer)
    {
        var lookups = Json.List(answer, "lookups").Take(4).ToList();
        if (lookups.Count > 0 && !Json.List(answer, "events").Any())
        {
            // Never a plan, whatever else is in it: it would leave the day without events, and maybe wipe the notes.
            if (lookupRounds++ == MaxLookupRounds) { Problem = "The AI kept asking for details instead of making a plan."; return; }
            message.Append("\n\n=== YOU ASKED, HERE ARE THE RESULTS ===");
            foreach (var lookup in lookups) message.Append('\n').Append(Briefing.Lookup(lookup, master, scan));
            message.Append(lookupRounds == MaxLookupRounds ? "\n\nNo more lookups now. Answer with a plan." : "\n\nAnswer with a plan, or look up more.");
            SendNext();
            return;
        }

        var errors = new List<string>();
        var plan = Read(answer, errors, corrected);
        if (errors.Count > 0 && !corrected)
        {
            corrected = true;
            firstAnswer = answer;
            message.Append("\n\n=== YOUR PLAN ===\n").Append(answer.ToJsonString()).Append("\n\n=== MISTAKES ===\n- ").Append(string.Join("\n- ", errors.Take(15)))
                .Append("\n\nSend the whole plan again with these fixed. This is the last chance: events that are still wrong are replaced by an ordinary one.");
            SendNext();
            return;
        }
        foreach (string error in errors) Log.Message("[Rim Slop] Left out of the plan: " + error);
        if (plan.Empty) Problem = "The AI's plan was empty.";
        else Result = plan;
    }

    // Takes over what is right and lists what is wrong. Never trusts a type, a name or a number. Checks for now, so the plan has to be accepted at once.
    private Plan Read(JsonObject answer, List<string> errors, bool replaceBroken)
    {
        var plan = new Plan
        {
            MapId = map.uniqueID,
            Reason = Text.Clean(Json.Str(answer, "reason"), 400),
            Notes = Text.Clean(Json.Str(answer, "notes"), GameMaster.MaxNotes, lines: true),
            ChronicleAdd = Text.Clean(Json.Str(answer, "chronicle_add"), 400),
            ChronicleRewrite = Text.Clean(Json.Str(answer, "chronicle_rewrite"), 2000, lines: true),
            CondensedUntil = condensedUntil,
            Cancel = (answer["cancel"] as JsonArray ?? []).Select(node => node is JsonValue v && v.TryGetValue(out int id) ? id : -1)
                .Where(id => !master.Plans.Any(item => item.id == id && item.promised)).ToHashSet(),
        };

        float horizon = Horizon;
        var rares = master.RareTicks(map, plan.Cancel);
        int waiting = master.Plans.Count(item => item.rollKey == "" && !plan.Cancel.Contains(item.id));
        bool worldMoves = master.Plans.Any(item => !plan.Cancel.Contains(item.id) && Steps.MovesWorld(item.steps));
        var swayed = Steps.Swayed(master.Plans.Where(item => !plan.Cancel.Contains(item.id)).SelectMany(item => Json.Array(item.steps).OfType<JsonObject>())).ToHashSet();
        int number = 0;
        foreach (var item in Json.List(answer, "events").Take(4))
        {
            string title = Text.Clean(Json.Str(item, "title"), 60);
            if (title == "") title = "Event";
            var check = new Check(scan, map) { At = $"event {++number} \"{title}\"" };
            float hours = Json.Num(item, "in_hours") ?? 0;
            int tick = check.StartTick + Steps.Hours(hours), latest = tick;
            (check.Tick, check.Latest, check.Rares, check.WorldMoves, check.Swayed) = (tick, latest, rares, worldMoves, swayed);
            if (waiting + plan.Events.Count >= MaxWaiting) check.Fail($"too many events are already waiting, at most {MaxWaiting}. Cancel some or leave this out");
            if (hours < 0 || hours > horizon) check.Fail($"in_hours must be from 0 to {horizon:0}");
            var steps = (item["steps"] as JsonArray)?.DeepClone() as JsonArray;
            if (steps is not { Count: > 0 }) check.Fail("has no steps");
            else Steps.CheckList(steps, check);
            worldMoves = check.WorldMoves;
            if (check.Errors.Count == 0)
            {
                plan.Events.Add(new PlannedEvent(title, hours, steps, Text.Clean(Json.Str(item, "why"), 200)));
                rares.AddRange(Steps.RareTicks(steps, ref tick, ref latest));
                continue;
            }
            errors.AddRange(check.Errors);
            // Still wrong after the correction: something ordinary happens at that time instead.
            if (replaceBroken && waiting + plan.Events.Count < MaxWaiting && scan.NormalEvent() is { } normal)
                plan.Events.Add(new PlannedEvent(normal.LabelCap, Math.Clamp(hours, 0, horizon), [new JsonObject { ["do"] = "event", ["name"] = normal.defName, ["target"] = "home", ["strength"] = 1 }], ""));
        }

        foreach (var entry in Json.List(answer, "weather").Take(5))
        {
            var found = Colony.Match(Json.Str(entry, "name"), RimSlop.Rolls.PossibleWeather(map), out string hint);
            if (found != null) plan.Weather.Add(new WeatherChoice(found.defName, Math.Clamp(Json.Num(entry, "hours") ?? 12, 1, 72)));
            else errors.Add($"weather: \"{Text.Clean(Json.Str(entry, "name"), 40)}\" does not fit this place and season.{hint}");
        }

        // The last resort: without a reason why events and steps can't do it, there is none.
        if (custom && answer["custom"] is JsonObject idea && Text.Clean(Json.Str(idea, "idea"), 1000, lines: true) is { Length: > 0 } what && Text.Clean(Json.Str(idea, "missing"), 400) is { Length: > 0 } missing)
        {
            Log.Message("[Rim Slop] A custom event is needed: " + missing);
            string title = Text.Clean(Json.Str(idea, "title"), 60);
            plan.Custom = new CustomIdea(title == "" ? "Something new" : title, Math.Clamp(Json.Num(idea, "in_days") ?? 5, Workshop.MinDays, Workshop.MaxDays), what, Text.Clean(Json.Str(idea, "why"), 200));
        }

        foreach (var entry in Json.List(answer, "rolls").Take(30)) ReadRoll(entry, plan, errors);
        if (heard.Count > 0) ReadAnswer(answer["answer"] as JsonObject ?? [], plan, errors);
        return plan;
    }

    // Checked like a letter with choices, so a deal keeps to the same rules as any other.
    private void ReadAnswer(JsonObject said, Plan plan, List<string> errors)
    {
        plan.Heard = heard;
        if (said["ignore"] is JsonValue ignore && ignore.TryGetValue(out bool ignored) && ignored) { plan.Answer = []; return; }
        string text = Text.Clean(Json.Str(said, "text"), 900, lines: true);
        if (text == "") { errors.Add("answer: has no text, but somebody spoke to you. Set ignore to true if you mean to ignore them"); return; }
        plan.Answer = new JsonObject { ["do"] = "letter", ["title"] = "Answer", ["text"] = text, ["choices"] = said["choices"]?.DeepClone() };
        var check = new Check(scan, map) { At = "answer" };
        Steps.CheckList([plan.Answer], check);
        if (check.Errors.Count == 0) return;
        errors.AddRange(check.Errors);
        plan.Answer.Remove("choices");
    }

    private void ReadRoll(JsonObject entry, Plan plan, List<string> errors)
    {
        var roll = master.Held.FirstOrDefault(roll => roll.id == (Json.Num(entry, "id") ?? -1));
        if (roll == null) return; // Already settled while the AI was thinking.
        string action = Json.Str(entry, "action");
        var step = JsonNode.Parse(roll.step) as JsonObject;
        if (action == "change")
        {
            var pawn = Colony.Person(Json.Str(step, "who"));
            var to = roll.kind != "mental_break" || pawn == null ? null : Colony.Match(Json.Str(entry, "to"), DefDatabase<MentalBreakDef>.AllDefs, out _);
            if (to == null || !Steps.BreakFits(pawn, to))
            {
                errors.Add($"roll {roll.id}: can't change to \"{Text.Clean(Json.Str(entry, "to"), 40)}\"." + (roll.kind == "mental_break" && pawn != null ? " Possible: " + string.Join(", ", Steps.BreaksFor(pawn).Take(12)) : " Only mental breaks can change."));
                return;
            }
            step["name"] = to.defName;
        }
        else if (action is not ("release" or "delay" or "drop")) { errors.Add($"roll {roll.id}: unknown action"); return; }
        plan.Rolls.Add(new RollChoice(roll.id, action, Math.Clamp(Json.Num(entry, "hours") ?? 12, 1, 48), step, Text.Clean(Json.Str(entry, "why"), 200)));
    }

    // The latest an event may start.
    public static float Horizon => Settings.Current.planDays * 24 + 12;

    public static int Hours(int ticks) => (int)Math.Ceiling(ticks / (float)GenDate.TicksPerHour);
}
