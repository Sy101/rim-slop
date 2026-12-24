using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimSlop;

public class Scheduled : IExposable
{
    public int id, dueTick;
    public string steps, why, summary;
    public bool followUp;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref dueTick, "dueTick");
        Scribe_Values.Look(ref steps, "steps");
        Scribe_Values.Look(ref why, "why");
        Scribe_Values.Look(ref summary, "summary");
        Scribe_Values.Look(ref followUp, "followUp");
    }
}

// One of the game's own random rolls, kept back until the AI decides or the deadline passes.
public class Held : IExposable
{
    public int id, heldTick, deadline, pawnId = -1;
    public int releaseTick = -1; // the AI delayed or released it
    public string kind, about, steps;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref heldTick, "heldTick");
        Scribe_Values.Look(ref deadline, "deadline");
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref releaseTick, "releaseTick", -1);
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref about, "about");
        Scribe_Values.Look(ref steps, "steps");
    }
}

public class LogEntry : IExposable
{
    public int tick;
    public string text;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref text, "text");
    }
}

// Saved with the colony: the story so far, what is planned, and the conversation with the AI.
// The game thread only ever looks whether an answer has arrived.
public class Director(Game game) : GameComponent
{
    public const int Hour = GenDate.TicksPerHour, Day = GenDate.TicksPerDay;
    public const int BreakHoldTicks = 2 * Day;
    private const int MaxRounds = 4, RecentDays = 7, FallbackAfterFailures = 2, MinHoursBetweenPlans = 6;

    private readonly Game game = game;
    public List<Scheduled> scheduled = [];
    public List<Held> held = [];
    public List<LogEntry> log = [];
    public List<string> milestones = [];
    public string chronicle = "", notes = "", comment = "";
    private Dictionary<int, int> breakHolds = []; // pawn id => when their first break was held back
    private int nextId = 1, nextPlanTick = 2 * Hour, lastPlanTick = -Day, condensedTo;
    public int totalCalls;

    // The current conversation. Not saved: after loading, a new one starts.
    private Catalog scan, catalog;
    private Task<Claude.Reply> call;
    private string transcript, planReason = "";
    private int round, briefingTick;
    private bool repaired;
    private int failures;
    private float retryAt;
    public string lastError;
    private bool wasInCharge = true;

    public static Director Current => Verse.Current.Game?.GetComponent<Director>() is { Active: true } director ? director : null;
    public bool Active => game.storyteller?.def == StorytellerComp_RimSlop.Def;
    public bool Thinking => call != null || scan != null;
    public int NextPlanTick => nextPlanTick;
    public int LastPlanTick => lastPlanTick;
    public Catalog Catalog => catalog;
    private static Settings Settings => RimSlopMod.Settings;
    private static int Now => Find.TickManager.TicksGame;

    public bool InCharge => Active && !Settings.paused && failures < FallbackAfterFailures && !OutOfCalls;
    // Also true after failures, so it keeps trying to come back.
    private static bool MayAsk => !Settings.paused && !Settings.LimitReached;
    // Used up is only a problem once a new plan is due: until then the current plan simply goes on.
    private bool OutOfCalls => call == null && Now >= nextPlanTick && Settings.LimitReached;

    public string Status =>
        Settings.paused ? "Paused by you. " + FallbackLine
        : OutOfCalls ? "The hourly limit of AI calls is used up. " + FallbackLine
        : failures >= FallbackAfterFailures ? $"Claude is unavailable: {lastError} {FallbackLine}"
        : Thinking ? "Thinking about what happens next…"
        : "In charge of the story.";

    private static string FallbackLine => $"{StorytellerComp_RimSlop.FallbackDef.label.CapitalizeFirst()} is running the story for now.";

    public override void StartedNewGame() => Claude.Stop();
    public override void LoadedGame() => Claude.Stop();

    // ---- Every tick: run what is due ----

    public override void GameComponentTick()
    {
        if (!Active) return;
        try
        {
            if (scan != null) ContinueScan();
            if (Now % 10 != 0) return;
            RunDue();
            if (Now % 250 == 0)
            {
                CheckHeld();
                CheckCharge();
                if (MayAsk && !Thinking && Now >= nextPlanTick && Time.realtimeSinceStartup >= retryAt && Names.Home != null) scan = new Catalog();
            }
        }
        catch (Exception e) { Log.ErrorOnce($"[Rim Slop] The storyteller had a problem, the game goes on: {e}", 733201); }
    }

    private void RunDue()
    {
        for (int i = scheduled.Count - 1; i >= 0; i--)
        {
            var item = scheduled[i];
            if (item.dueTick > Now) continue;
            scheduled.RemoveAt(i); // first, so nothing can make it run twice
            RunSaved(item.steps, item.why);
        }
    }

    private bool RunSaved(string json, string why)
    {
        List<Step> steps;
        try { steps = Plan.ReadSteps(json); }
        catch (Exception e)
        {
            Log.Warning($"[Rim Slop] A saved plan could not be read and was dropped: {e.Message}");
            return false;
        }
        return Runner.Run(this, steps, why);
    }

    public void Schedule(float hours, List<Step> steps, string why, bool followUp = false) => scheduled.Add(new Scheduled
    {
        id = nextId++, dueTick = Now + Mathf.RoundToInt(hours * Hour), steps = Plan.Write(steps), why = why, summary = Runner.Describe(steps), followUp = followUp,
    });

    public void Chosen(string letter, Choice choice, string why)
    {
        Note($"The player answered \"{Words.Clean(letter, 60)}\" with: {choice.label}");
        Runner.Run(this, choice.steps, why, 1);
        PlanSoon("the player made a choice in one of your letters");
    }

    // ---- The game's own random rolls ----

    // Returns false if the roll should simply go ahead.
    public bool Hold(string kind, string about, Step step, int hours, Pawn pawn = null)
    {
        if (held.Any(other => other.kind == kind && other.pawnId == (pawn?.thingIDNumber ?? -1))) return true;
        held.Add(new Held
        {
            id = nextId++, kind = kind, about = about, steps = Plan.Write([step]), heldTick = Now, deadline = Now + hours * Hour, pawnId = pawn?.thingIDNumber ?? -1,
        });
        if (kind is "mental_break" or "prison_break" or "slave_rebellion") PlanSoon(about);
        return true;
    }

    // Two days from the first held break, the game's normal roll takes over, whatever the AI said.
    public bool MayHoldBreak(Pawn pawn)
    {
        if (!breakHolds.TryGetValue(pawn.thingIDNumber, out int since)) breakHolds[pawn.thingIDNumber] = since = Now;
        return Now - since < BreakHoldTicks;
    }

    public void BreakHappened(Pawn pawn)
    {
        breakHolds.Remove(pawn.thingIDNumber);
        held.RemoveAll(item => item.kind == "mental_break" && item.pawnId == pawn.thingIDNumber);
    }

    private void CheckHeld()
    {
        foreach (int id in breakHolds.Keys.ToList())
        {
            var pawn = Names.Colonists.FirstOrDefault(one => one.thingIDNumber == id);
            var breaker = pawn?.mindState?.mentalBreaker;
            if (breaker == null || breaker.CurMood > breaker.BreakThresholdMinor)
            {
                breakHolds.Remove(id);
                if (held.RemoveAll(item => item.kind == "mental_break" && item.pawnId == id) > 0 && pawn != null)
                    Note($"{Names.Of(pawn)} calmed down, so the mental break that was held back is gone.");
            }
        }
        foreach (var item in held.ToList())
        {
            bool late = Now >= item.deadline;
            if (!late && (item.releaseTick < 0 || Now < item.releaseTick)) continue;
            held.Remove(item);
            if (late && item.kind == "mental_break") continue; // the game rolls for these itself again
            RunSaved(item.steps, "the game's own roll: " + item.about);
        }
    }

    // ---- Who is in charge ----

    private void CheckCharge()
    {
        bool inCharge = InCharge;
        if (inCharge == wasInCharge) return;
        wasInCharge = inCharge;
        Messages.Message(inCharge ? "Rim Slop is running the story again." : "Rim Slop: " + Status, MessageTypeDefOf.NeutralEvent, false);
        if (inCharge) return;
        Note("The storyteller was unavailable, so a normal one took over for a while.");
        foreach (var item in held) item.releaseTick = Now;
        breakHolds.Clear();
        held.RemoveAll(item => item.kind == "mental_break");
    }

    public void PlanSoon(string reason)
    {
        if (!planReason.Contains(reason)) planReason = planReason == "" ? reason : planReason + "; " + reason;
        nextPlanTick = Math.Min(nextPlanTick, Math.Max(Now + Hour / 2, lastPlanTick + MinHoursBetweenPlans * Hour));
    }

    // The player's button.
    public void PlanNow()
    {
        failures = 0;
        retryAt = 0;
        nextPlanTick = Now;
    }

    // ---- The conversation ----

    private void ContinueScan()
    {
        scan.ScanSome();
        if (!scan.Done) return;
        catalog = scan;
        scan = null;
        if (!MayAsk) return;
        round = 0;
        repaired = false;
        briefingTick = Now;
        transcript = Briefing.Write(this, planReason);
        AskClaude();
    }

    private void AskClaude()
    {
        if (Settings.LimitReached) { Failed("the hourly limit of AI calls was reached halfway through a plan."); return; }
        round++;
        totalCalls++;
        Settings.callTimes.Add(DateTime.UtcNow.Ticks);
        RimSlopMod.Save();
        bool last = round >= MaxRounds;
        string prompt = transcript + (last ? "\n\nThis is the last round: answer with your finished plan now." : "");
        call = Claude.Ask(Settings.claudePath, Settings.model, Briefing.Rules(Settings), prompt, Plan.Schema(!last));
    }

    // Runs every frame, also while paused.
    public override void GameComponentUpdate()
    {
        if (call is not { IsCompleted: true } done || Scribe.mode != LoadSaveMode.Inactive) return;
        call = null;
        if (!Active) return;
        try
        {
            if (done.Result.Answer == null) Failed(done.Result.Error);
            else Answered(Plan.Read(done.Result.Answer));
        }
        catch (Exception e) { Failed("its answer could not be used: " + Words.Clean(e.Message, 150)); }
    }

    private void Failed(string error)
    {
        call = null;
        failures++;
        lastError = Words.Clean(error, 200);
        if (!lastError.EndsWith('.')) lastError += ".";
        // Real time, because game speed must not turn into more calls: 30 s, 1 min, 2 min … up to 32 min.
        retryAt = Time.realtimeSinceStartup + 30f * (1 << Math.Min(failures - 1, 6));
        Log.Message($"[Rim Slop] No plan: {lastError}");
        CheckCharge();
    }

    private void Answered(Plan plan)
    {
        if (plan.lookups.Count > 0 && round < MaxRounds)
        {
            transcript += "\n\n# Your lookups\n" + string.Join("\n", plan.lookups.Take(5).Select(lookup => Briefing.Answer(this, lookup)));
            AskClaude();
            return;
        }

        var stillPlanned = scheduled.Where(item => !plan.cancel.Contains(item.id) && !item.followUp && HasBigThreat(item.steps)).Select(item => (item.dueTick - Now) / (float)Hour);
        var past = Find.Maps.Where(map => map.IsPlayerHome && map.StoryState.LastThreatBigTick > 0).Select(map => (map.StoryState.LastThreatBigTick - Now) / (float)Hour);
        var checker = new Checker(catalog, Settings.maxStrength, Settings.bigThreatGapDays * 24, stillPlanned.Concat(past));
        var good = new List<PlanEntry>();
        var bad = new List<PlanEntry>();
        for (int i = 0; i < plan.schedule.Count && i < Checker.MaxEntries; i++)
            (checker.Entry(plan.schedule[i], $"schedule[{i}]") ? good : bad).Add(plan.schedule[i]);
        var answers = plan.held.Where(answer => Usable(answer, checker)).ToList();

        // One chance to repair, then whatever is still wrong is replaced.
        if (checker.errors.Count > 0 && !repaired && round < MaxRounds)
        {
            repaired = true;
            transcript += "\n\n# Your last plan\n" + System.Text.Json.JsonSerializer.Serialize(plan, Plan.Json)
                + "\n\n# Problems found by the checker\n- " + string.Join("\n- ", checker.errors.Take(12))
                + "\n\nSend the whole plan again with these problems fixed. Nothing of it has been used yet.";
            AskClaude();
            return;
        }
        Accept(plan, good, bad, answers);
    }

    private bool Usable(HeldAnswer answer, Checker checker)
    {
        var item = held.FirstOrDefault(one => one.id == answer.id);
        if (item == null) return false; // already gone, nothing to repair
        return answer.decision != "change" || checker.Steps(answer.steps, $"held {answer.id}.steps", 1, 0);
    }

    private static bool HasBigThreat(string json)
    {
        try { return Plan.ReadSteps(json).Any(step => step.@do == "event" && DefDatabase<IncidentDef>.GetNamedSilentFail(step.name)?.category == IncidentCategoryDefOf.ThreatBig); }
        catch { return false; }
    }

    private void Accept(Plan plan, List<PlanEntry> good, List<PlanEntry> bad, List<HeldAnswer> answers)
    {
        foreach (var item in scheduled.Where(item => plan.cancel.Contains(item.id) && !item.followUp).ToList()) scheduled.Remove(item);
        foreach (var entry in good) Schedule(entry.hours, entry.steps, entry.why);
        foreach (var entry in bad)
        {
            if (catalog.NaturalPick() is not { } pick) continue;
            Schedule(entry.hours, [new Step { @do = "event", name = pick.Name, title = "", text = "", amount = 1 }], "replaces a plan that did not pass the checks");
        }
        foreach (var answer in answers)
        {
            var item = held.First(one => one.id == answer.id);
            if (answer.decision == "drop") held.Remove(item);
            else
            {
                if (answer.decision == "change") item.steps = Plan.Write(answer.steps);
                float hours = float.IsNaN(answer.hours) ? 0 : Mathf.Clamp(answer.hours, 0, 48);
                item.releaseTick = Math.Min(Now + Mathf.RoundToInt(hours * Hour), item.deadline - 1);
            }
        }
        if (!string.IsNullOrWhiteSpace(plan.chronicle))
        {
            chronicle = Words.Clean(plan.chronicle, Briefing.ChronicleSize, keepLines: true);
            condensedTo = Math.Max(condensedTo, briefingTick - RecentDays * Day);
            log.RemoveAll(entry => entry.tick < condensedTo - 30 * Day); // the chronicle covers these
        }
        if (!string.IsNullOrWhiteSpace(plan.notes)) notes = Words.Clean(plan.notes, Briefing.NotesSize, keepLines: true);
        comment = Words.Clean(plan.comment, 200);
        failures = 0;
        lastError = null;
        planReason = "";
        lastPlanTick = Now;
        nextPlanTick = Now + Day;
        CheckCharge();
    }

    // ---- Memory ----

    public void Note(string text) => log.Add(new LogEntry { tick = Now, text = Words.Clean(text, 260) });

    // The colony's hard facts. They never depend on the AI remembering them.
    public void Milestone(string text)
    {
        text = Words.Clean(text, 120);
        milestones.Add($"Day {GenDate.DaysPassed}: {text}");
        Note(text);
    }

    public IEnumerable<LogEntry> Recent => log.Where(entry => entry.tick >= Now - RecentDays * Day);
    public IEnumerable<LogEntry> ToCondense => log.Where(entry => entry.tick >= condensedTo && entry.tick < Now - RecentDays * Day);

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref scheduled, "scheduled", LookMode.Deep);
        Scribe_Collections.Look(ref held, "held", LookMode.Deep);
        Scribe_Collections.Look(ref log, "log", LookMode.Deep);
        Scribe_Collections.Look(ref milestones, "milestones", LookMode.Value);
        Scribe_Collections.Look(ref breakHolds, "breakHolds", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref chronicle, "chronicle", "");
        Scribe_Values.Look(ref notes, "notes", "");
        Scribe_Values.Look(ref comment, "comment", "");
        Scribe_Values.Look(ref nextId, "nextId", 1);
        Scribe_Values.Look(ref nextPlanTick, "nextPlanTick", 2 * Hour);
        Scribe_Values.Look(ref lastPlanTick, "lastPlanTick", -Day);
        Scribe_Values.Look(ref condensedTo, "condensedTo");
        Scribe_Values.Look(ref planReason, "planReason", "");
        Scribe_Values.Look(ref totalCalls, "totalCalls");
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        // A damaged or missing part must never stop a colony from loading.
        (scheduled ??= []).RemoveAll(item => item?.steps == null);
        (held ??= []).RemoveAll(item => item?.steps == null);
        (log ??= []).RemoveAll(entry => entry == null);
        milestones ??= [];
        breakHolds ??= [];
        chronicle ??= "";
        notes ??= "";
        comment ??= "";
        planReason ??= "";
    }
}
