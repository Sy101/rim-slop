using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;

namespace Unwritten;

// A custom event that is still only an idea.
public class Draft : IExposable
{
    public int id;
    public string title = "";
    public string idea = "";
    public string why = "";
    public int due;
    public int tries;
    public int mapId = -1; // The colony it was thought of for.

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref title, "title", "");
        Scribe_Values.Look(ref idea, "idea", "");
        Scribe_Values.Look(ref why, "why", "");
        Scribe_Values.Look(ref due, "due");
        Scribe_Values.Look(ref tries, "tries");
        Scribe_Values.Look(ref mapId, "mapId", -1);
    }
}

// Where custom events are made and run. An idea is written as code, checked and rehearsed days before it is needed, and only then put on the calendar.
public class Workshop : AddOn
{
    public const float MinDays = 3, MaxDays = 15;
    private const int MaxUpcoming = 2, DaysBetweenIdeas = 7;
    private const int MaxLateTicks = 5 * GenDate.TicksPerDay;
    private const int MaxTries = 2; // How often to begin again, for example because the player loaded a save in the middle of it.

    private List<Draft> drafts = [];
    private List<RunningEvent> running = [];
    private EventWriter writer;
    private Action afterTick;
    private int nextIdeaTick;
    private bool offered; // In the planning talk that is going on.

    public static Workshop Current => GameMaster.Current?.AddOn as Workshop;

    public IReadOnlyList<Draft> Drafts => drafts;
    public IReadOnlyList<RunningEvent> Running => running;
    public override bool Alone => Rehearsal.On; // In the hidden copy that rehearses a custom event, nothing else is told.
    public string Status => writer?.Status ?? "waiting";
    public override bool AwaitsClick => writer is { AwaitsClick: true, Outdated: false };
    public override void Click() => writer?.Click();

    private static GameMaster Master => GameMaster.Current;
    private static bool On => Rehearsal.On || CustomEventsSettings.Current.customEvents; // The hidden copy is only started when it is on, but may not find that on the disk yet.
    private static int Now => Find.TickManager.TicksGame;

    public bool WantsIdea => On && drafts.Count == 0 && Now >= nextIdeaTick && Master.Plans.Count(IsCustom) < MaxUpcoming;

    public static bool IsCustom(Planned item) => Json.Array(item.steps) is [JsonObject step, ..] && Json.Str(step, "do") == "custom";

    // ---- What the AI that plans and the player hear of it ----

    public override void Offer(ref string rules, ref string schema)
    {
        offered = WantsIdea;
        if (offered) (rules, schema) = (rules + EventProtocol.CustomRules, EventProtocol.WithCustom(schema));
    }

    // The last resort: without a reason why events and steps can't do it, there is none.
    public override Action Read(JsonObject answer, int mapId)
    {
        if (!offered || answer["custom"] is not JsonObject idea) return null;
        string what = Text.Clean(Json.Str(idea, "idea"), 1000, lines: true), missing = Text.Clean(Json.Str(idea, "missing"), 400), title = Text.Clean(Json.Str(idea, "title"), 60), why = Text.Clean(Json.Str(idea, "why"), 200);
        if (what == "" || missing == "") return null;
        Log.Message("[Unwritten] A custom event is needed: " + missing);
        float days = Math.Clamp(Json.Num(idea, "in_days") ?? 5, MinDays, MaxDays);
        return () =>
        {
            if (WantsIdea) Add(new Draft { id = Master.NextId(), title = title == "" ? "Something new" : title, idea = what, why = why, due = Now + (int)(days * GenDate.TicksPerDay), mapId = mapId });
        };
    }

    public override void Report(StringBuilder text)
    {
        if (On) Briefing.Part(text, "CUSTOM EVENTS", drafts.Select(draft => $"{draft.id}: {Math.Max(0, Conversation.Hours(draft.due - Now))}h, {draft.title} (being prepared)")
            .Concat(running.Select(run => $"{run.title} (going on now)")), 600);
    }

    public override IEnumerable<string> OpenLetters => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>()
        .Select(letter => $"{Text.Clean(letter.title, 80)}{Briefing.TimeLeft(letter)}, from a custom event: {string.Join(" / ", letter.options.Select(option => Text.Clean(option, 80)))}");

    public override string Progress => drafts.Count > 0 ? $" A custom event is {Status}." : "";
    public override IEnumerable<(string when, string text)> Upcoming => drafts.Select(draft => ("custom event", $"{Text.ForPlayer(draft.title)} ({Status}): {Text.ForPlayer(draft.idea)}"));

    // ---- Ideas ----

    public void Add(Draft draft)
    {
        drafts.Add(draft);
        Master.Decide("Started to prepare a custom event for later.");
    }

    public override void Cancel(HashSet<int> ids)
    {
        foreach (var draft in drafts.Where(draft => ids.Contains(draft.id))) Master.Record($"You cancelled \"{draft.title}\"");
        Drop(draft => ids.Contains(draft.id));
    }

    public override void Forget(Pawn gone)
    {
        Drop(draft => Steps.Names(draft.title + "\n" + draft.idea, gone));
    }

    private void Drop(Predicate<Draft> which)
    {
        if (drafts.RemoveAll(which) == 0) return;
        Stop();
        PauseIdeas();
    }

    // Whether it worked or not: each one costs many requests, so the next idea is a while off.
    private void PauseIdeas() => nextIdeaTick = Now + DaysBetweenIdeas * GenDate.TicksPerDay;

    public override void Stop()
    {
        writer?.Cancel();
        writer = null;
    }

    // ---- Making ----

    // Every frame, also while the game is paused.
    public override void Update()
    {
        if (Rehearsal.On) { Rehearsal.Update(); return; }
        if (Settings.Current.welcomed && !CustomEventsSettings.Current.welcomed && !Find.WindowStack.WindowsForcePause) Find.WindowStack.Add(new Dialog_CustomEvents());
        var now = afterTick;
        afterTick = null;
        now?.Invoke();
        if (!On || !Settings.Current.aiOn) { Stop(); return; }
        if (drafts.Count == 0) return;
        var draft = drafts[0];
        if (Now > draft.due + MaxLateTicks) { Stop(); GiveUp(draft, "there was not enough time"); return; }
        if (writer?.Outdated == true)
        {
            if (Settings.Current.Missing != null) return; // The player is still setting up the new service. Starting now would only give up.
            if (writer.Counted) draft.tries--; // The idea can't help it.
            Stop();
        }
        if (writer == null)
        {
            if (Colony.Home == null) return;
            if (draft.tries >= MaxTries) { GiveUp(draft, "it was interrupted too often"); return; }
            // An error here would come back every frame, and the AI's plans would never be read again.
            try { writer = new EventWriter(draft, Colony.HomeOf(draft.mapId)); }
            catch (Exception e)
            {
                Log.Warning("[Unwritten] Could not start on a custom event. " + e);
                GiveUp(draft, "something went wrong while preparing it");
                return;
            }
        }
        if (!writer.Poll()) return;
        var done = writer;
        writer = null;
        if (done.Problem != null) GiveUp(draft, done.Problem);
        else Schedule(draft, done);
    }

    private void Finish(Draft draft)
    {
        drafts.Remove(draft);
        PauseIdeas();
    }

    private void GiveUp(Draft draft, string why)
    {
        Finish(draft);
        Master.Note($"The custom event \"{draft.title}\" was given up: {why}.");
    }

    private void Schedule(Draft draft, EventWriter done)
    {
        Finish(draft);
        int tick = Math.Max(draft.due, Now + GenDate.TicksPerHour);
        if (done.Threat && Colony.HomeOf(draft.mapId) is { } map)
        {
            int gap = GameMaster.Gap(Rare.BigThreat);
            tick = Math.Max(tick, GameMaster.FirstBigThreatTick);
            foreach (int other in Master.RareTicks(map, []).Where(rare => rare.what == Rare.BigThreat).Select(rare => rare.tick).Order()) if (Math.Abs(other - tick) < gap) tick = other + gap;
        }
        EventBuilder.Approve(done.Source);
        // The idea goes along as text, so that the event is withdrawn if someone it is about dies. On one line: the game spoils line breaks in saved JSON.
        var step = new JsonObject { ["do"] = "custom", ["name"] = EventBuilder.Fingerprint(done.Source), ["text"] = Text.Clean(draft.idea, 1000), ["threat"] = done.Threat };
        Master.Schedule(draft.title, [step], tick, tick + 2 * GenDate.TicksPerDay, mapId: draft.mapId).why = draft.why;
        Master.Decide("A custom event passed its rehearsal and is ready for later.");
    }

    // ---- Running ----

    public Outcome Begin(JsonObject step, Scene scene)
    {
        string code = Json.Str(step, "name");
        if (!On) return scene.Fail("custom events are switched off");
        if (Json.Bool(step, "threat") && scene.NoBigThreatNow(scene.Map)) return Outcome.Later;
        if (GameDataSaveLoader.SavingIsTemporarilyDisabled) return Outcome.Later;
        var built = EventBuilder.Approved(code);
        if (built == null) return scene.Fail("this computer has not tested it, so it is not started");
        built.Wait(); // Already done, unless the game was loaded a moment ago.
        // The player may have changed their mods since the rehearsal.
        if (built.Result.Type == null || EventBuilder.Missing(built.Result).Count > 0) return scene.Fail("it no longer fits this game");
        string title = scene.Item.title;
        int mapId = scene.Map.uniqueID;
        if (Json.Bool(step, "threat")) Master.RecordThreat($"custom event \"{title}\"", PastThreat.ByAi, scene.Map);
        // After this tick, because the game is saved first. Not with one save only, there the player may not go back.
        // Not with the game's own queue for long work: that waits until the window is drawn, so never while the screen is locked.
        afterTick += () =>
        {
            if (!Find.GameInfo.permadeathMode) GameDataSaveLoader.SaveGame("Before a custom event");
            Start(code, title, Colony.HomeOf(mapId));
        };
        return Outcome.Done;
    }

    public RunningEvent Start(string code, string title, Map map)
    {
        if (map == null) return null;
        var run = new RunningEvent { id = Master.NextId(), code = code, title = title, startTick = Now, nextHour = Now + GenDate.TicksPerHour, mapId = map.uniqueID };
        running.Add(run);
        Master.Record($"[custom event \"{title}\" began]");
        Call(run, story => story.Start());
        return run;
    }

    public override void Tick()
    {
        if (Now % 60 != 29) return;
        if (!On)
        {
            // The player's way to stop an event they don't want.
            foreach (var run in running) Master.Note($"\"{run.title}\" ended early: custom events were switched off.");
            running.Clear();
        }
        foreach (var run in running.ToList())
        {
            if (run.Map == null || Now - run.startTick > RunningEvent.MaxDays * GenDate.TicksPerDay) running.Remove(run);
            else if (Now >= run.nextHour)
            {
                while (run.nextHour <= Now) run.nextHour += GenDate.TicksPerHour; // Many have passed if another storyteller was in charge for a while.
                Call(run, story => story.EveryHour());
            }
        }
        if (Rehearsal.On) return; // There, a question that outlives its event is a mistake to report.
        foreach (var letter in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>().Where(letter => running.All(run => run.id != letter.run)).ToList())
        {
            letter.Withdraw();
            Master.Note($"The letter \"{letter.title}\" was withdrawn, because its event is over.");
        }
    }

    public void Answer(int id, string title, string option)
    {
        Master.Record($"The player answered \"{title}\" with: {(option == "" ? "no answer" : option)}", told: true);
        if (running.Find(run => run.id == id) is { Map: not null } run) Call(run, story => story.Answered(option));
        Master.PlanSoon();
    }

    private void Call(RunningEvent run, Action<StoryEvent> part)
    {
        if (run.story == null)
        {
            var built = EventBuilder.Approved(run.code);
            built?.Wait();
            if (built?.Result.Type == null)
            {
                running.Remove(run);
                Master.Note($"\"{run.title}\" ended early: this computer has not tested it, or it no longer fits this game.");
                return;
            }
            run.story = (StoryEvent)Activator.CreateInstance(built.Result.Type);
            run.story.run = run;
        }
        string problem = Rehearsal.On ? Rehearsal.Watch(run, part) : run.Call(part);
        if (problem != null)
        {
            Log.Warning($"[Unwritten] The custom event \"{run.title}\" was stopped. {problem}");
            Master.Note($"\"{run.title}\" was stopped, because something in it went wrong.");
        }
        if (run.ended) running.Remove(run);
    }

    // Compiles what will be needed, so that nothing has to wait later.
    public override void Loaded()
    {
        if (!Master.Active) return;
        foreach (string code in running.Select(run => run.code).Concat(Master.Plans.Where(IsCustom).Select(item => Json.Str((JsonObject)Json.Array(item.steps)[0], "name")))) EventBuilder.Approved(code);
    }

    public void Clear()
    {
        drafts.Clear();
        running.Clear();
    }

    // In a node of its own, which is where Unwritten itself kept this when custom events were still a part of it.
    public override void ExposeData()
    {
        if (!Scribe.EnterNode("workshop")) return;
        try { ExposeOwn(); }
        finally { Scribe.ExitNode(); }
    }

    private void ExposeOwn()
    {
        Scribe_Collections.Look(ref drafts, "drafts", LookMode.Deep);
        Scribe_Collections.Look(ref running, "running", LookMode.Deep);
        Scribe_Values.Look(ref nextIdeaTick, "nextIdeaTick");
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        drafts = drafts?.Where(entry => entry != null).ToList() ?? [];
        running = running?.Where(entry => entry != null).ToList() ?? [];
    }
}
