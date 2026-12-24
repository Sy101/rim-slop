using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public class WeatherSlot : IExposable
{
    public string name;
    public int untilTick;

    public void ExposeData()
    {
        Scribe_Values.Look(ref name, "name", "");
        Scribe_Values.Look(ref untilTick, "untilTick", 0);
    }
}

// Runs the show: asks the AI for a plan, schedules it, and hands over to a normal storyteller when the AI is unavailable.
// Everything here is on the game thread. Only the call to Claude Code runs elsewhere, and we look once per frame whether it is done.
public class Director : GameComponent
{
    private const int MaxRounds = 4, MaxLookupRounds = 2, MaxHappenings = 4;
    private const int RollWaitTicks = 2500, MinTicksBetweenPlans = 20000;

    // Saved with the colony
    public Memory memory = new();
    public List<Happening> happenings = [];
    public List<Roll> rolls = [];
    public List<WeatherSlot> weather = [];
    private int nextId = 1;
    private int nextPlanTick;
    private int lastPlanTick = -1;
    private int planUntilTick;

    // The current conversation. Not saved: after loading, the plan is simply asked for again.
    private Catalog catalog;
    private Task<AiReply> call;
    private string prompt;
    private int round, lookupRounds;
    private bool repaired;
    private double seconds;
    private int failures;
    private float retryAt;
    private bool stoodIn;

    public string LastError { get; private set; }
    public bool Thinking => catalog != null || call != null;

    public Director(Game game) => ClaudeCli.Cancel(); // a call that belongs to another colony is of no use any more

    public static Director Instance => Current.Game?.GetComponent<Director>();
    // Null unless our storyteller runs this colony.
    public static Director Active => Current.ProgramState == ProgramState.Playing && Find.Storyteller?.def == Takeover.Def ? Instance : null;

    private static RimSlopSettings Settings => RimSlopMod.Settings;
    private static int Now => Find.TickManager.TicksGame;

    // The last good plan carries on until it ends. Only then does a missing AI count as unavailable.
    public bool FallbackActive => !Settings.aiOn || (Now > planUntilTick && (failures > 0 || (Settings.LimitReached && !Thinking)));
    public bool ControlsRolls => Settings.controlRolls && !FallbackActive;
    public int NextPlanTick => nextPlanTick;

    public int NextId() => nextId++;

    public string Status =>
        !Settings.aiOn ? "Claude is switched off. Cassandra is telling the story."
        : catalog != null && call == null ? "Reading the colony..."
        : Thinking ? "Claude is thinking..."
        : Settings.LimitReached ? $"Today's limit of {Settings.callsPerDay} calls is used up." + (FallbackActive ? " Cassandra is standing in." : "")
        : failures > 0 ? $"Claude is not answering{(FallbackActive ? ", so Cassandra is standing in" : "")}. Next try in {Math.Max(0f, retryAt - Time.realtimeSinceStartup):0} s."
        : lastPlanTick < 0 ? "Waiting to make the first plan."
        : $"Next plan in {Math.Max(0, nextPlanTick - Now).ToStringTicksToPeriod()}.";

    // ---- Game events ----

    public void Notify_PawnEvent(Pawn pawn, AdaptationEvent ev)
    {
        if (!pawn.IsColonist && !(ev == AdaptationEvent.Died && pawn.Faction == Faction.OfPlayer && pawn.RaceProps.Humanlike)) return;
        if (ev == AdaptationEvent.Downed)
        {
            memory.Happened($"{Colony.Name(pawn)} was downed");
            return;
        }
        memory.Milestone($"{Colony.Name(pawn)} {(ev == AdaptationEvent.Died ? "died" : ev == AdaptationEvent.Kidnapped ? "was kidnapped" : "was lost")}");
        try { Recipe.Forget(Colony.Name(pawn), this); }
        catch (Exception e) { Log.Warning($"[Rim Slop B] Could not clean up the plans about {pawn}: {e}"); }
        PlanSoon();
    }

    // Something big happened. Plan again in two hours, but not all the time.
    public void PlanSoon() => nextPlanTick = Math.Min(nextPlanTick, Math.Max(Now + 5000, lastPlanTick + MinTicksBetweenPlans));

    // For the button: plan right away.
    public void PlanNow()
    {
        nextPlanTick = Now;
        retryAt = 0f;
    }

    public override void GameComponentTick()
    {
        if (Now % 60 != 0 || Active != this) return;
        try
        {
            bool fallback = FallbackActive;
            if (fallback != stoodIn)
            {
                stoodIn = fallback;
                memory.Decided(fallback ? $"Cassandra stands in. {(Settings.aiOn ? LastError ?? "Today's call limit is used up." : "Claude is switched off.")}" : "Claude is back in charge.");
                if (Settings.aiOn)
                    Messages.Message(fallback ? "Rim Slop: Claude is unavailable, so Cassandra is standing in." : "Rim Slop: Claude is back in charge.", MessageTypeDefOf.SilentInput, false);
                if (fallback) Rolls.ReleaseAll(this);
            }
            if (!Settings.controlRolls && rolls.Count > 0) Rolls.ReleaseAll(this);
            Rolls.Tick(this);
            TickWeather();
            if (Settings.aiOn) RunDue();
        }
        catch (Exception e) { Log.WarningOnce($"[Rim Slop B] Tick failed: {e}", 71920442); }
    }

    private void RunDue()
    {
        foreach (var happening in happenings.Where(h => h.dueTick <= Now).ToList())
        {
            happenings.Remove(happening); // first, so nothing that fails can ever run twice
            Recipe.Run(happening, this);
        }
    }

    // ---- Weather ----

    public WeatherDef WeatherNow => weather.Count > 0 ? DefDatabase<WeatherDef>.GetNamedSilentFail(weather[0].name) : null;

    public void PlanWeather(string name, float hours, bool atOnce)
    {
        if (atOnce) weather.Clear();
        int start = weather.Count > 0 ? weather[^1].untilTick : Now;
        weather.Add(new WeatherSlot { name = name, untilTick = start + (int)(Math.Clamp(hours, 1f, 72f) * 2500f) });
    }

    private void TickWeather()
    {
        weather.RemoveAll(slot => slot.untilTick <= Now);
        if (!ControlsRolls || WeatherNow is not { } def || Colony.Map is not { } map) return;
        // Once the change starts, the sky needs a while; the game's own timer handles the rest through our hook.
        if (map.weatherManager.curWeather != def && Now % 2500 < 60 && Rolls.WeatherPossible(map, def)) map.weatherDecider.StartNextWeather();
    }

    // ---- Talking to the AI ----

    public override void GameComponentUpdate()
    {
        if (Active != this) return;
        try
        {
            if (call != null)
            {
                if (!call.IsCompleted) return;
                var reply = call.Result; // finished, and Ask never throws
                call = null;
                seconds += reply.Seconds;
                if (reply.Answer == null) Fail(reply.Error);
                else Handle(reply.Answer);
            }
            else if (catalog != null)
            {
                if (!catalog.CheckSome(2f)) return;
                prompt = Briefing.Request(this, catalog);
                Send();
            }
            else if (ShouldPlan()) Begin();
        }
        catch (Exception e)
        {
            Log.Warning($"[Rim Slop B] Planning failed: {e}");
            Fail("The answer could not be used.");
        }
    }

    private bool ShouldPlan()
    {
        if (!Settings.aiOn || Settings.LimitReached || Time.realtimeSinceStartup < retryAt || Colony.Target == null) return false;
        if (rolls.Any(roll => roll.Undecided && Now - roll.firstTick >= RollWaitTicks && Now < roll.LastTick)) PlanSoon();
        return Now >= nextPlanTick;
    }

    private void Begin()
    {
        catalog = new Catalog();
        round = lookupRounds = 0;
        repaired = false;
        seconds = 0;
    }

    private void Send()
    {
        round++;
        Settings.CountCall();
        call = ClaudeCli.Ask(Settings.claudePath, Settings.model, Briefing.System, Briefing.Schema, prompt);
    }

    private void Fail(string error)
    {
        catalog = null;
        call = null;
        LastError = Clean.Safe(error, 300);
        failures++;
        retryAt = Time.realtimeSinceStartup + Math.Min(60f * Mathf.Pow(2f, failures - 1), 900f);
        memory.Decided($"No plan: {LastError}");
    }

    private void Handle(JsonObject answer)
    {
        var plan = answer["plan"] as JsonObject;
        var lookups = Js.List(answer, "lookups");
        bool more = round < MaxRounds && !Settings.LimitReached;
        if (lookups.Count > 0 && (plan == null || Js.List(plan, "happenings").Count == 0) && lookupRounds < MaxLookupRounds && more)
        {
            lookupRounds++;
            var text = new StringBuilder();
            foreach (var lookup in lookups.Take(5))
            {
                string kind = Js.Str(lookup, "kind"), query = Clean.Plain(Js.Str(lookup, "query"), 60);
                string found;
                try { found = Colony.Lookup(kind, query, catalog, memory); }
                catch (Exception e)
                {
                    found = "This lookup failed.";
                    Log.Warning($"[Rim Slop B] Lookup {kind} failed: {e}");
                }
                text.AppendLine($"## {kind}: {query}").AppendLine(found.Length > 3500 ? found[..3500] + "..." : found);
            }
            prompt += $"\n\nYou asked for lookups. The answers:\n<colony>\n{text}</colony>\n{(lookupRounds < MaxLookupRounds ? "" : "No more lookups. ")}Now give the plan.";
            Send();
            return;
        }
        if (plan == null)
        {
            if (!repaired && more)
            {
                repaired = true;
                prompt += "\n\nYour last answer had no plan. Answer with \"plan\".";
                Send();
            }
            else Fail("Claude answered without a plan.");
            return;
        }

        var errors = Problems(plan, out var usable);
        if (errors.Count > 0 && !repaired && more)
        {
            repaired = true;
            prompt += $"\n\nYour plan:\n{plan.ToJsonString()}\n\nThe game rejected parts of it:\n{errors.Take(12).ToLineList("- ")}\n\nSend the whole plan again with these fixed.";
            Send();
            return;
        }
        Accept(plan, usable, errors);
    }

    // Everything wrong with the plan, and the happenings that can be used anyway.
    private List<string> Problems(JsonObject plan, out List<JsonNode> usable)
    {
        var errors = new List<string>();
        usable = [];
        var bigTimes = new List<float>();
        if (Colony.Map?.storyState.LastThreatBigTick is > 0 and var last) bigTimes.Add((last - Now) / 2500f);
        foreach (var planned in happenings)
            if (JsonNode.Parse(planned.steps) is JsonArray steps && Recipe.BigThreats(steps) > 0) bigTimes.Add((planned.dueTick - Now) / 2500f);

        var list = Js.List(plan, "happenings");
        if (list.Count > MaxHappenings) errors.Add($"at most {MaxHappenings} happenings");
        for (int i = 0; i < Math.Min(list.Count, MaxHappenings); i++)
        {
            var steps = Js.List(list[i], "steps");
            var found = Recipe.Check(steps, catalog);
            float hours = Js.Num(list[i], "in_hours", -1f);
            if (hours is < 0f or > 72f) found.Add("in_hours must be 0 to 72");
            if (steps.Count == 0) found.Add("there are no steps");
            if (Recipe.BigThreats(steps) > 0)
            {
                if (bigTimes.Any(time => Math.Abs(time - hours) < Settings.BigThreatGapDays * 24f))
                    found.Add($"big threats (ThreatBig) must be at least {Settings.BigThreatGapDays} days apart, and another one is too close");
                else bigTimes.Add(hours);
            }
            if (found.Count == 0) usable.Add(list[i]);
            else errors.AddRange(found.Select(error => $"happening {i + 1} \"{Clean.Plain(Js.Str(list[i], "title"), 40)}\": {error}"));
        }
        if (ControlsRolls)
        {
            foreach (var roll in Js.List(plan, "rolls"))
                if (Decide(roll, dryRun: true) is { } problem) errors.Add(problem);
            foreach (var slot in Js.List(plan, "weather"))
                if (!GoodWeather(slot)) errors.Add($"weather '{Clean.Plain(Js.Str(slot, "name"), 40)}' is not possible here now");
        }
        return errors;
    }

    private static bool GoodWeather(JsonNode slot) =>
        DefDatabase<WeatherDef>.GetNamedSilentFail(Js.Str(slot, "name")) is { } def && Rolls.WeatherPossible(Colony.Map, def);

    private string Decide(JsonNode roll, bool dryRun) => Rolls.Decide(this, (int)Js.Num(roll, "id", -1f), Js.Str(roll, "decision"),
        Js.Num(roll, "hours", 0f), Js.Str(roll, "to"), Clean.Safe(Js.Str(roll, "why"), 200), dryRun);

    private void Accept(JsonObject plan, List<JsonNode> usable, List<string> errors)
    {
        memory.notes = Clean.Safe(Js.Str(plan, "notes"), Memory.MaxNotes);
        memory.Chronicle(Clean.Safe(Js.Str(plan, "chronicle"), Memory.MaxChronicle));
        var cancelled = Js.List(plan, "cancel").OfType<JsonValue>().Select(value => value.TryGetValue(out int id) ? id : -1).ToHashSet();
        happenings.RemoveAll(happening => cancelled.Contains(happening.id));
        if (ControlsRolls)
        {
            foreach (var roll in Js.List(plan, "rolls")) Decide(roll, dryRun: false);
            var slots = Js.List(plan, "weather").Where(GoodWeather).Take(6).ToList();
            if (slots.Count > 0) weather.Clear();
            foreach (var slot in slots) PlanWeather(Js.Str(slot, "name"), Js.Num(slot, "hours", 12f), atOnce: false);
        }
        foreach (var item in usable) Schedule(Clean.Safe(Js.Str(item, "title"), 80), Clean.Safe(Js.Str(item, "why"), 300), Js.Num(item, "in_hours", 0f), Js.List(item, "steps").ToJsonString());

        // The AI wanted something to happen, but none of it was usable even after a second try.
        int wanted = Js.List(plan, "happenings").Count;
        if (wanted > 0 && usable.Count == 0) ScheduleNormalEvent();

        foreach (string error in errors) Log.Message($"[Rim Slop B] Left out: {error}");
        memory.Decided($"New plan: {(usable.Count == 1 ? "1 thing" : $"{usable.Count} things")} to come{(errors.Count > 0 ? $", {errors.Count} left out" : "")} ({(round == 1 ? "1 call" : $"{round} calls")}, {seconds:0} s).");
        lastPlanTick = Now;
        nextPlanTick = Now + (int)(Settings.planEveryDays * 60000f);
        planUntilTick = nextPlanTick + 30000;
        failures = 0;
        LastError = null;
        catalog = null;
    }

    private void Schedule(string title, string why, float hours, string steps) =>
        happenings.Add(new Happening { id = NextId(), title = title, why = why, dueTick = Now + (int)(hours * 2500f), steps = steps });

    private void ScheduleNormalEvent()
    {
        var choices = catalog.Events.Values.Where(def => def.category != IncidentCategoryDefOf.ThreatBig && def.Worker.BaseChanceThisGame > 0f);
        if (!choices.TryRandomElementByWeight(def => def.Worker.BaseChanceThisGame, out var chosen)) return;
        Schedule(chosen.LabelCap.RawText, "Claude's idea did not fit the rules, so the game picked something.", 6f,
            new JsonArray(new JsonObject { ["do"] = "event", ["name"] = chosen.defName }).ToJsonString());
    }

    // ---- Saving ----

    public override void ExposeData()
    {
        Scribe_Deep.Look(ref memory, "memory");
        Scribe_Collections.Look(ref happenings, "happenings", LookMode.Deep);
        Scribe_Collections.Look(ref rolls, "rolls", LookMode.Deep);
        Scribe_Collections.Look(ref weather, "weather", LookMode.Deep);
        Scribe_Values.Look(ref nextId, "nextId", 1);
        Scribe_Values.Look(ref nextPlanTick, "nextPlanTick", 0);
        Scribe_Values.Look(ref lastPlanTick, "lastPlanTick", -1);
        Scribe_Values.Look(ref planUntilTick, "planUntilTick", 0);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        memory ??= new Memory();
        (happenings ??= []).RemoveAll(item => item?.steps == null);
        (rolls ??= []).RemoveAll(item => item == null);
        (weather ??= []).RemoveAll(item => item?.name == null);
    }
}
