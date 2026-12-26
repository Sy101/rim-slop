using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace Unwritten;

public class Planned : IExposable
{
    public int id;
    public int tick;
    public int giveUpTick;
    public string title = "";
    public string steps = "[]";
    public string rollKey = "";
    public string why = "";
    public bool promised; // The player picked it and may have paid, so the AI can't cancel it.
    public int mapId = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref giveUpTick, "giveUpTick");
        Scribe_Values.Look(ref title, "title", "");
        Scribe_Values.Look(ref steps, "steps", "[]");
        Scribe_Values.Look(ref rollKey, "rollKey", "");
        Scribe_Values.Look(ref why, "why", "");
        Scribe_Values.Look(ref promised, "promised");
        Scribe_Values.Look(ref mapId, "mapId", -1);
    }
}

public class HeldRoll : IExposable
{
    public int id;
    public string kind = "";
    public string key = "";
    public string step = "{}";
    public string what = "";
    public int since;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref kind, "kind", "");
        Scribe_Values.Look(ref key, "key", "");
        Scribe_Values.Look(ref step, "step", "{}");
        Scribe_Values.Look(ref what, "what", "");
        Scribe_Values.Look(ref since, "since");
    }
}

public class SkyPlan : IExposable
{
    public int mapId;
    public string weather = "";
    public int ticks;

    public void ExposeData()
    {
        Scribe_Values.Look(ref mapId, "mapId");
        Scribe_Values.Look(ref weather, "weather", "");
        Scribe_Values.Look(ref ticks, "ticks");
    }
}

public class LogLine : IExposable
{
    public int tick;
    public string text = "";
    public bool lasting;
    public bool problem;
    public bool told; // The player saw it happen, so a chapter may tell it. The rest is only for the AI.

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref text, "text", "");
        Scribe_Values.Look(ref lasting, "lasting");
        Scribe_Values.Look(ref problem, "problem");
        Scribe_Values.Look(ref told, "told");
    }
}

public class GameMaster : GameComponent
{
    public const int MaxHoldTicks = 2 * GenDate.TicksPerDay;
    private const int GraceTicks = GenDate.TicksPerDay / 4;
    private const int MinTicksBetweenPlans = GenDate.TicksPerDay / 4;
    private const int MinTicksBeforeRollPlan = GenDate.TicksPerDay / 3;
    private const int MaxLogLines = 5000;
    private const int FullChronicle = 3000;
    private const int MaxLastingChronicle = 1500; // With the AI's own lines, this has to fit into its part of the report.
    public const int MaxNotes = 2400; // The AI is asked to stay under 2,000.

    private static GameMaster instance;
    private readonly Game game;

    private List<Planned> plans = [];
    private List<HeldRoll> held = [];
    private List<SkyPlan> sky = [];
    private List<LogLine> log = [];
    private List<LogLine> chronicle = []; // Only what the AI reads. The player's own is the history.
    private List<LogLine> history = [];
    private List<LogLine> chapters = [];
    private List<LogLine> decisions = [];
    private Dictionary<int, int> breakHeldSince = [];
    private string notes = "";
    private string problem = "";
    private int nextId = 1;
    private int nextPlanTick;
    private int lastPlanTick = -GenDate.TicksPerDay;
    private int coveredUntil;
    private int condensedUntil;
    private int failures;
    private readonly AddOn addOn = AddOn.Make();
    private Fights fights = new();
    private Prayers prayers = new();
    public int lastSettlementTick = -1;
    private string backup = Settings.Current.backup;
    private string personality = Settings.Current.personality;
    private string portrait = Settings.Current.portrait;
    private List<PastThreat> threats = [];
    private int threatsInAll = -1;

    private Scan scan;
    private Conversation talk;
    private ChapterWriter writer;
    public readonly StandIn StandIn = new();
    private Rhythm rhythm;
    private StorytellerDef teller;
    private bool fighting;
    private readonly List<Pawn> goneMeanwhile = [];
    private bool planAgainSoon;
    private bool readyToPlan;
    private Service clickedFor; // A click counts only for the service the player had then.
    private bool Clicked
    {
        get => clickedFor == Settings.Current.Service;
        set => clickedFor = value ? Settings.Current.Service : null;
    }
    private object told;
    public ChoiceLetter_Send SendLetter;
    private float clickedAt = -1;

    public GameMaster(Game game)
    {
        this.game = game;
        instance?.talk?.Cancel();
        instance?.writer?.Cancel();
        instance?.addOn.Stop();
        instance = this;
    }

    public static GameMaster Current => instance != null && instance.game == Verse.Current.Game ? instance : null;

    public bool Active => !addOn.Alone && game.storyteller?.def is { } def && Catalog.IsOurs(def);
    private static int Now => Find.TickManager.TicksGame;

    public bool AiInCharge => Active && Settings.Current.aiOn && (Now < coveredUntil || (failures == 0 && Thinking && talk?.AwaitsClick != true));

    public StorytellerDef Backup
    {
        get => DefDatabase<StorytellerDef>.GetNamedSilentFail(backup) is { } def && !Catalog.IsOurs(def) ? def : StorytellerDefOf.Cassandra;
        set
        {
            backup = Settings.Current.backup = value.defName;
            Settings.Current.Write();
        }
    }

    public string OwnPersonality
    {
        get => personality;
        set
        {
            string clean = Text.Clean(value, Unwritten.Personality.MaxLength, lines: true);
            personality = Settings.Current.personality = clean == Text.Clean(Protocol.Balanced, Unwritten.Personality.MaxLength, lines: true) ? "" : clean;
            Settings.Current.Write();
        }
    }

    public string Portrait
    {
        get => portrait;
        set
        {
            portrait = Settings.Current.portrait = value;
            Settings.Current.Write();
        }
    }

    public string Personality => Catalog.PersonalityOf(game.storyteller.def) is { Length: > 0 } own ? own : personality != "" ? personality : Protocol.Balanced;

    public Rhythm Rhythm => rhythm?.Of == Backup ? rhythm : rhythm = new Rhythm(Backup);

    public bool Thinking => talk != null || scan != null;
    public bool AwaitsClick => Active && Settings.Current.aiOn && Settings.Current.AskFirst && (readyToPlan || talk?.AwaitsClick == true || addOn.AwaitsClick);
    public string Problem => problem;
    public string Notes => notes;
    public int NextPlanTick => nextPlanTick;
    public IReadOnlyList<Planned> Plans => plans;
    public IReadOnlyList<HeldRoll> Held => held;
    public IReadOnlyList<LogLine> Log => log;
    public IReadOnlyList<LogLine> Chronicle => chronicle;
    public IReadOnlyList<LogLine> History => history;
    public IReadOnlyList<LogLine> Chapters => chapters;
    public bool WritesChapter => writer != null;
    public IReadOnlyList<LogLine> Decisions => decisions;
    public List<SkyPlan> Sky => sky;
    public AddOn AddOn => addOn;
    public Fights Fights => fights;
    public Prayers Prayers => prayers;
    public int NextId() => nextId++;
    public int CondensedUntil => condensedUntil;
    public bool ChronicleFull => ChronicleLength(lasting: false) > FullChronicle;
    private int ChronicleLength(bool lasting) => chronicle.Where(line => line.lasting == lasting).Sum(line => line.text.Length);

    public override void GameComponentTick()
    {
        if (Active || addOn.Alone) addOn.Tick();
        if (addOn.Alone) return;
        int now = Now;
        if (now % 60 == 7) RunDue();
        if (!Active) { LetRollsGo(); return; }
        if (scan != null) ScanTick();
        if (now % 250 == 11) { TendHeldRolls(); TendSky(); }
        if (now % 250 == 13) WatchFight();
        if (now % 250 == 17) StartPlanning();
        if (now % Storyteller.CheckInterval == 23 && !AiInCharge) StandIn.Run(this);
    }

    public override void GameComponentUpdate()
    {
        if (addOn.Alone) { addOn.Update(); return; }
        // The scenario's own introduction, which pauses the game too, comes first.
        if (!Settings.Current.welcomed && !Find.WindowStack.WindowsForcePause) Find.WindowStack.Add(new Dialog_Welcome());
        if (!Active && Find.WindowStack.IsOpen<Page_SelectStorytellerInGame>()) return; // There, a click to read about a storyteller already chooses it.
        Work();
        object asks = AwaitsClick ? Settings.Current.Service : null;
        if (told == asks) return;
        TakeLetter();
        if (asks != null)
        {
            told = asks;
            SendLetter = (ChoiceLetter_Send)LetterMaker.MakeLetter("AI request ready", Alert_Send.What, DefDatabase<LetterDef>.GetNamed("Unwritten_Send"));
            // SendLetterHook shows it outside the letter stack, so what the game does when a letter comes is done here.
            SendLetter.arrivalTime = UnityEngine.Time.time;
            SendLetter.def.arriveSound.PlayOneShotOnCamera();
            if (Prefs.AutomaticPauseMode >= SendLetter.def.pauseMode) Find.TickManager.Pause();
        }
    }

    private void TakeLetter() => (told, SendLetter) = (null, null);

    private void Work()
    {
        if (Active) addOn.Update();
        else addOn.Stop();
        if (!Active || !Settings.Current.aiOn) { talk?.Cancel(); talk = null; writer?.Cancel(); writer = null; scan = null; readyToPlan = Clicked = false; return; }
        if (writer?.Poll() == true) ChapterDone();
        if (talk == null || !talk.Poll()) return;
        var done = talk;
        talk = null;
        if (done.Result != null) Accept(done.Result);
        else PlanningFailed(done.Problem, done.HitLimit, done.Unsent);
    }

    private void StartPlanning()
    {
        if (teller != game.storyteller.def)
        {
            if (teller != null) PlanSoon();
            teller = game.storyteller.def;
        }
        if (Thinking || !Settings.Current.aiOn || Now < nextPlanTick) return;
        readyToPlan = false;
        if (Settings.Current.Missing is { } missing) { PlanningFailed(missing + " See the settings.", unsent: true); return; }
        if (Settings.Current.AtLimit) { PlanningFailed(LimitText, limit: true); return; }
        if (Colony.Home == null) { nextPlanTick = Now + GenDate.TicksPerHour; return; }
        if (Settings.Current.AskFirst && !Clicked) { readyToPlan = true; return; }
        Clicked = false;
        try { scan = new Scan(); }
        catch (Exception e) { ReportFailed(e); }
    }

    private void ScanTick()
    {
        try
        {
            if (!scan.Tick()) return;
            var done = scan;
            scan = null;
            // Ticks run before GameComponentUpdate, so aiOn may be off already.
            if (done.Map == null || done.Map != Colony.Home || done.Service != Settings.Current.Service || !Settings.Current.aiOn) return;
            goneMeanwhile.Clear();
            planAgainSoon = Clicked = false;
            talk = new Conversation(this, done, done.Map);
        }
        catch (Exception e) { ReportFailed(e); }
    }

    private void ReportFailed(Exception e)
    {
        Verse.Log.Warning("[Unwritten] Could not make the report for the AI. " + e);
        scan = null;
        PlanningFailed("The report for the AI could not be made: " + Text.Clean(e.GetBaseException().Message, 120));
    }

    public static string LimitText => $"The request limit per {Settings.Current.callPeriod.ToString().ToLowerInvariant()} is reached.";

    public void PlanNow(bool byPlayer = false) => (nextPlanTick, Clicked) = (Now, Clicked || byPlayer);

    // The second half of a double click is not meant for the next request.
    public bool JustClicked => UnityEngine.Time.realtimeSinceStartup < clickedAt + 0.5f;

    public void Click()
    {
        if (!AwaitsClick || JustClicked) return;
        clickedAt = UnityEngine.Time.realtimeSinceStartup;
        if (talk?.AwaitsClick == true) talk.Click();
        else if (readyToPlan) (Clicked, readyToPlan) = (true, false);
        else addOn.Click();
        TakeLetter();
    }

    public void TryAgain()
    {
        if (problem != "") PlanNow();
    }

    public void PlanSoon(int apart = MinTicksBetweenPlans)
    {
        if (talk != null) planAgainSoon = true;
        if (failures > 0) return;
        nextPlanTick = Math.Min(nextPlanTick, Math.Max(Now + GenDate.TicksPerHour, lastPlanTick + apart));
    }

    private void PlanningFailed(string why, bool limit = false, bool unsent = false)
    {
        Clicked = false;
        bool known = (limit || unsent) && why == problem;
        problem = why;
        if (unsent) failures = Math.Max(failures, 1);
        else if (!limit) failures++;
        nextPlanTick = Now + (limit ? GenDate.TicksPerHour : unsent ? 4 * GenDate.TicksPerHour : Math.Min(GenDate.TicksPerDay, 4 * GenDate.TicksPerHour << Math.Min(failures - 1, 3)));
        if (!known) Decide(limit ? why : "No new plan. " + why, problem: true);
    }

    public void WriteChapter()
    {
        if (writer == null && ChapterWriter.WhyNot(this) == null) writer = new ChapterWriter(this);
    }

    private void ChapterDone()
    {
        var done = writer;
        writer = null;
        if (done.Result == null) { Messages.Message("No chapter was written. " + done.Problem, MessageTypeDefOf.NegativeEvent, historical: false); return; }
        chapters.Add(done.Result);
        Messages.Message($"A new chapter is ready: \"{ChapterWriter.TitleOf(done.Result)}\". Read it in the Story tab, under Colony history.", MessageTypeDefOf.PositiveEvent, historical: false);
    }

    private void Accept(Plan plan)
    {
        failures = 0;
        problem = "";
        lastPlanTick = Now;
        nextPlanTick = Now + (int)(Settings.Current.planDays * GenDate.TicksPerDay);
        coveredUntil = nextPlanTick + GraceTicks;

        if (plan.Reason != "") Decide(plan.Reason);
        foreach (string title in plans.Where(item => plan.Cancel.Contains(item.id)).Select(item => item.title).ToList())
            Record($"You cancelled \"{title}\"");
        plans.RemoveAll(item => plan.Cancel.Contains(item.id));
        addOn.Cancel(plan.Cancel);
        plan.Extra?.Invoke();
        // From now, not from the report: a long think at full speed can take a day, and everything would come at once.
        foreach (var item in plan.Events)
            Schedule(item.Title, item.Steps, Now + Steps.Hours(item.InHours), mapId: plan.MapId).why = item.Why;
        if (plan.Weather.Count > 0 && Colony.HomeOf(plan.MapId) is { } map)
        {
            sky.RemoveAll(entry => entry.mapId == map.uniqueID);
            sky.AddRange(plan.Weather.Select(entry => new SkyPlan { mapId = map.uniqueID, weather = entry.Name, ticks = Steps.Hours(entry.Hours) }));
            Rolls.StartPlannedWeather(map);
        }
        foreach (var choice in plan.Rolls) DecideRoll(choice);
        prayers.Answer(this, plan); // Before the next line, because its answer can be a letter about them.
        foreach (var pawn in goneMeanwhile) Forget(pawn);
        if (planAgainSoon) PlanSoon();

        if (plan.Notes != "" || plan.Heard.Count == 0) notes = plan.Notes; // A plan that is hardly more than an answer must not wipe them.
        if (plan.ChronicleRewrite != "" && ChronicleFull)
        {
            chronicle.RemoveAll(line => !line.lasting);
            chronicle.Add(new LogLine { tick = Now, text = plan.ChronicleRewrite });
        }
        if (plan.ChronicleAdd != "") Chronicled(new LogLine { tick = Now, text = plan.ChronicleAdd });
        condensedUntil = Math.Max(condensedUntil, plan.CondensedUntil);
        ShortenChronicle(lasting: false, 2 * FullChronicle);
        ShortenChronicle(lasting: true, MaxLastingChronicle);
        if (Prefs.DevMode) Verse.Log.Message($"[Unwritten] New plan with {plan.Events.Count} events.");
    }

    private void Chronicled(LogLine line)
    {
        chronicle.Add(line);
        history.Add(line);
    }

    private void ShortenChronicle(bool lasting, int most)
    {
        while (ChronicleLength(lasting) > most) chronicle.Remove(chronicle.Find(line => line.lasting == lasting));
    }

    public Planned Schedule(string title, JsonArray steps, int tick, int giveUpTick = 0, string rollKey = "", int mapId = -1)
    {
        var item = new Planned
        {
            id = nextId++, tick = tick, title = title, steps = steps.ToJsonString(), rollKey = rollKey, mapId = mapId,
            giveUpTick = giveUpTick > 0 ? giveUpTick : tick + GenDate.TicksPerDay / 2,
        };
        plans.Add(item);
        return item;
    }

    private void RunDue()
    {
        // The player may have paid for a promise, so it comes under any storyteller.
        foreach (var item in plans.Where(item => item.tick <= Now && (Active || item.promised)).ToList())
        {
            if (Recorder.Asking) return;
            if (!plans.Remove(item)) continue; // Removed before it runs, so an event that breaks can't come back every tick.
            if (Now <= item.giveUpTick) Run(item);
        }
    }

    private void Run(Planned item)
    {
        var map = Colony.HomeOf(item.mapId);
        if (map == null) { PlanAgain(item, Json.Array(item.steps), GenDate.TicksPerHour, retry: true); return; }
        item.mapId = map.uniqueID;
        Rolls.Releasing = true;
        try { Steps.RunList(Json.Array(item.steps), new Scene(this, map, item)); }
        catch (Exception e) { Verse.Log.Warning($"[Unwritten] \"{item.title}\" was stopped. {e}"); }
        finally { Rolls.Releasing = false; }
        if (item.why != "") Decide($"{item.title}: {item.why}");
    }

    public void PlanRest(Planned item, IEnumerable<JsonObject> left, int ticks, bool retry) =>
        PlanAgain(item, new JsonArray([.. left.Select(step => step.DeepClone())]), ticks, retry);

    private void PlanAgain(Planned item, JsonArray left, int ticks, bool retry)
    {
        string why = retry ? item.why : "";
        if (retry) item.why = "";
        if (retry && Now + ticks > item.giveUpTick)
        {
            Note($"\"{item.title}\" was dropped: the right moment never came.");
            Steps.TellWhyNot(item.title, left.OfType<JsonObject>());
            return;
        }
        var rest = Schedule(item.title, left, Now + ticks, retry ? item.giveUpTick : 0, item.rollKey, item.mapId);
        (rest.id, rest.why, rest.promised) = (item.id, why, item.promised); // The AI may be about to cancel it by the id it was told.
    }

    public void Forget(Pawn gone)
    {
        if (talk != null) goneMeanwhile.Add(gone);
        addOn.Forget(gone);
        held.RemoveAll(roll => Steps.Strip([JsonNode.Parse(roll.step)], gone));
        foreach (var item in plans.ToList())
        {
            var steps = Json.Array(item.steps);
            if (!Steps.Strip(steps, gone)) continue;
            item.steps = steps.ToJsonString();
            if (!Steps.DoNothing(steps.OfType<JsonObject>())) continue;
            plans.Remove(item);
            if (item.rollKey == "") Note($"\"{item.title}\" was cancelled, because it was about {Colony.Tag(gone)}.");
        }
        foreach (var letter in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Story>().Where(letter => letter.choices != "[]").ToList())
            if (letter.Forget(gone)) Note($"The letter \"{letter.title}\" was withdrawn, because it was about {Colony.Tag(gone)}.");
    }

    public void Answered(string title, string choice, JsonArray steps, int mapId = -1)
    {
        Record($"The player answered \"{title}\" with: {choice}", told: true);
        if (steps is { Count: > 0 }) Schedule(title, steps, Now, mapId: mapId).promised = true;
        PlanSoon();
    }

    public bool Hold(string kind, string key, JsonObject step, string what)
    {
        string rollKey = kind + ":" + key;
        int since = Now;
        if (kind == "mental_break")
        {
            int pawn = int.Parse(key);
            if (!breakHeldSince.TryAdd(pawn, Now)) since = breakHeldSince[pawn];
            if (Now - since >= MaxHoldTicks) return false;
        }
        if (held.Any(roll => roll.kind == kind && roll.key == key) || plans.Any(item => item.rollKey == rollKey)) return true;
        held.Add(new HeldRoll { id = nextId++, kind = kind, key = key, step = step.ToJsonString(), what = what, since = since });
        if (kind is "mental_break" or "prison_break" or "slave_rebellion") PlanSoon();
        return true;
    }

    public void ForgetHold(int pawnId)
    {
        breakHeldSince.Remove(pawnId);
        held.RemoveAll(roll => roll.kind == "mental_break" && roll.key == pawnId.ToString());
    }

    private void DecideRoll(RollChoice choice)
    {
        var roll = held.Find(roll => roll.id == choice.Id);
        if (roll == null) return;
        held.Remove(roll);
        string why = choice.Why == "" ? "" : ". " + choice.Why;
        if (choice.Action == "drop") { Note("Prevented: " + roll.what + why); return; }
        if (choice.Action == "change") roll.step = choice.Step.ToJsonString();
        int latest = roll.since + MaxHoldTicks;
        int when = choice.Action == "delay" ? Math.Min(Now + Steps.Hours(choice.Hours), Math.Max(Now, latest - GenDate.TicksPerHour)) : Now;
        Note((choice.Action switch { "delay" => "Delayed: ", "change" => $"Changed to {NewBreak(choice)}: ", _ => "Allowed: " }) + roll.what + why);
        Release(roll, when);
    }

    private static string NewBreak(RollChoice choice) =>
        DefDatabase<MentalBreakDef>.GetNamedSilentFail(Json.Str(choice.Step, "name")) is { } def ? Colony.NameOf(def, def.mentalState) : "something else";

    private void Release(HeldRoll roll, int when) =>
        Schedule(roll.what, [JsonNode.Parse(roll.step)], when, Math.Max(roll.kind == "mental_break" ? when : when + GenDate.TicksPerDay / 2, roll.since + MaxHoldTicks), roll.kind + ":" + roll.key);

    private void TendHeldRolls()
    {
        bool inCharge = AiInCharge;
        foreach (var roll in held.ToList())
        {
            bool tooLong = Now - roll.since >= MaxHoldTicks;
            if (inCharge && !tooLong && !Settings.Current.leftToGame.Contains(roll.kind)) continue;
            held.Remove(roll);
            bool released = !tooLong || roll.kind != "mental_break";
            if (released) Release(roll, Now);
            Record((released ? "Went ahead without your decision: " : "Back to the game's dice, because it waited too long: ") + roll.what);
        }
        if (inCharge && !Thinking && held.Any(roll => Now - roll.since >= GenDate.TicksPerHour)) PlanSoon(MinTicksBeforeRollPlan);
        if (breakHeldSince.Count == 0) return;
        var people = Colony.People().ToDictionary(pawn => pawn.thingIDNumber);
        foreach (int id in breakHeldSince.Keys.ToList())
        {
            if (people.TryGetValue(id, out var pawn) && Colony.MoodAllows(pawn) != MentalBreakIntensity.None) continue;
            ForgetHold(id);
        }
    }

    private void LetRollsGo()
    {
        foreach (var roll in held) Record("Back to the game's dice, because another storyteller took over: " + roll.what);
        held.Clear();
        breakHeldSince.Clear();
    }

    private void TendSky() => sky.RemoveAll(entry => Settings.Current.leftToGame.Contains("weather") || !Find.Maps.Any(map => map.uniqueID == entry.mapId));

    public (WeatherDef def, int ticks) NextWeather(Map map)
    {
        while (sky.Find(entry => entry.mapId == map.uniqueID) is { } next)
        {
            sky.Remove(next);
            var def = DefDatabase<WeatherDef>.GetNamedSilentFail(next.weather);
            if (def != null && Rolls.PossibleWeather(map).Contains(def)) return (def, next.ticks);
        }
        return default;
    }

    public void Record(string text, bool told = false)
    {
        log.Add(new LogLine { tick = Now, text = Text.Clean(text, 260), told = told });
        if (log.Count > MaxLogLines) log.RemoveRange(0, log.Count - MaxLogLines);
    }

    public void Milestone(string text)
    {
        Record(text, told: true);
        Chronicled(new LogLine { tick = Now, text = Text.Clean(text, 120), lasting = true });
    }

    public void Decide(string text, bool problem = false)
    {
        decisions.Add(new LogLine { tick = Now, text = Text.ForPlayer(Text.Clean(text, 400)), problem = problem });
        if (decisions.Count > 200) decisions.RemoveAt(0);
    }

    public void Note(string text)
    {
        Decide(text);
        Record(text);
    }

    private void WatchFight()
    {
        bool now = Colony.Home?.dangerWatcher.DangerRating == StoryDanger.High;
        if (fighting && !now)
        {
            PlanSoon();
        }
        fighting = now;
        try { fights.Look(this); }
        catch (Exception e) { Verse.Log.WarningOnce("[Unwritten] Could not follow a fight. " + e, 0x51A4); }
    }

    private const int MaxThreats = 50;

    public IReadOnlyList<PastThreat> Threats => threats;
    // Threats from before the mod are only in the game's own statistics.
    public int ThreatsInAll => threatsInAll >= 0 ? threatsInAll : threatsInAll = Find.StoryWatcher.statsRecord.numThreatBigs;

    public void RecordThreat(string what, string by, IIncidentTarget target)
    {
        threatsInAll = ThreatsInAll + 1;
        threats.Add(new PastThreat
        {
            tick = Now, what = Text.Clean(what, 60), by = Text.Clean(by, 60),
            place = target is Caravan ? "a caravan" : target is Map map && map != Colony.Home ? Text.Clean(map.Parent?.LabelCap ?? "another map", 40) : "home",
        });
        if (threats.Count > MaxThreats) threats.RemoveAt(0);
    }

    // The game remembers only the last big threat of each map, and none on a caravan.
    public List<int> ThreatTicks(Map map) => Find.Maps.Where(other => other == map || other.IsPlayerHome).Select(other => other.StoryState.LastThreatBigTick).Where(tick => tick >= 0)
        .Concat(threats.Select(threat => threat.tick)).Distinct().ToList();

    public bool TooSoon(Map map) => ThreatTicks(map).Any(tick => Now - tick < Gap(Rare.BigThreat));
    public bool TooSoonAfterAi => threats.Any(threat => threat.by == PastThreat.ByAi && Now - threat.tick < Gap(Rare.BigThreat));

    public static int FirstBigThreatTick => Find.TickManager.SettleTick + (int)(Current.Rhythm.FirstDay * GenDate.TicksPerDay);

    // Up to 6 days on easier difficulties, because Randy's own single day would allow a raid every day.
    public static float ThreatGapDays => Math.Max(Current.Rhythm.GapDays, Math.Clamp(3 / Math.Max(0.01f, Find.Storyteller.difficulty.threatScale), 1, 6));

    public static int Gap(Rare what) => (int)((what == Rare.BigThreat ? ThreatGapDays : 3) * GenDate.TicksPerDay);

    public List<(Rare what, int tick)> RareTicks(Map map, HashSet<int> cancelled)
    {
        var found = new List<(Rare, int)>();
        var maps = Find.Maps.Where(other => other == map || other.IsPlayerHome).ToList();
        found.AddRange(ThreatTicks(map).Select(tick => (Rare.BigThreat, tick)));
        foreach (var other in maps.Where(Catalog.ShipSiege))
        {
            // One for every day, so that nothing fits in before the ship is ready.
            int end = Math.Max(Now, Catalog.SiegeEnd(other));
            for (int tick = Now; tick < end; tick += GenDate.TicksPerDay) found.Add((Rare.BigThreat, tick));
            found.Add((Rare.BigThreat, end));
        }
        if (lastSettlementTick >= 0) found.Add((Rare.Settlement, lastSettlementTick));
        foreach (var item in plans.Where(item => !cancelled.Contains(item.id)))
        {
            int tick = item.tick, latest = tick;
            found.AddRange(Steps.RareTicks(Json.Array(item.steps), ref tick, ref latest));
        }
        return found;
    }

    public int AllowedTick(Map map, Rare what) =>
        RareTicks(map, []).Where(rare => rare.what == what).Select(rare => rare.tick + Gap(what)).Append(what == Rare.BigThreat ? FirstBigThreatTick : 0).Max();

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref plans, "plans", LookMode.Deep);
        Scribe_Collections.Look(ref held, "held", LookMode.Deep);
        Scribe_Collections.Look(ref sky, "sky", LookMode.Deep);
        Scribe_Collections.Look(ref log, "log", LookMode.Deep);
        Scribe_Collections.Look(ref chronicle, "chronicle", LookMode.Deep);
        Scribe_Collections.Look(ref history, "history", LookMode.Deep);
        Scribe_Collections.Look(ref chapters, "chapters", LookMode.Deep);
        Scribe_Collections.Look(ref decisions, "decisions", LookMode.Deep);
        Scribe_Collections.Look(ref breakHeldSince, "breakHeldSince", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref notes, "notes", "");
        Scribe_Values.Look(ref problem, "problem", "");
        Scribe_Values.Look(ref nextId, "nextId", 1);
        Scribe_Values.Look(ref nextPlanTick, "nextPlanTick");
        Scribe_Values.Look(ref lastPlanTick, "lastPlanTick", -GenDate.TicksPerDay);
        Scribe_Values.Look(ref coveredUntil, "coveredUntil");
        Scribe_Values.Look(ref condensedUntil, "condensedUntil");
        Scribe_Values.Look(ref failures, "failures");
        addOn.ExposeData();
        Scribe_Deep.Look(ref fights, "fights");
        Scribe_Deep.Look(ref prayers, "prayers");
        Scribe_Values.Look(ref lastSettlementTick, "lastSettlementTick", -1);
        Scribe_Values.Look(ref backup, "backup", Settings.Current.backup, forceSave: true); // forceSave, because the default is a setting that can change later.
        Scribe_Values.Look(ref personality, "personality", "");
        Scribe_Values.Look(ref portrait, "portrait", "");
        Scribe_Collections.Look(ref threats, "threats", LookMode.Deep);
        Scribe_Values.Look(ref threatsInAll, "threatsInAll", -1);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        plans = Whole(plans);
        held = Whole(held);
        sky = Whole(sky);
        log = Whole(log);
        chronicle = Whole(chronicle);
        history = Whole(history ?? chronicle); // Older saves have only the chronicle.
        chapters = Whole(chapters);
        decisions = Whole(decisions);
        threats = Whole(threats);
        breakHeldSince ??= [];
        fights ??= new Fights();
        prayers ??= new Prayers();
    }

    public override void LoadedGame()
    {
        foreach (var item in plans.Where(item => !Steps.Known(item)).ToList())
        {
            plans.Remove(item);
            Note($"\"{item.title}\" was cancelled, because the mod it needs is missing.");
        }
        addOn.Loaded();
    }

    private static List<T> Whole<T>(List<T> list) => list?.Where(entry => entry != null).ToList() ?? [];
}

public sealed class StandIn
{
    private StorytellerDef def;
    private List<StorytellerComp> comps;

    public List<StorytellerComp> CompsOf(StorytellerDef backup)
    {
        if (def != backup) Load(backup);
        return comps;
    }

    public void Run(GameMaster master)
    {
        var comps = CompsOf(master.Backup);
        var storyteller = Find.Storyteller;
        var ours = storyteller.storytellerComps;
        foreach (var comp in comps)
        {
            var found = new List<FiringIncident>();
            try
            {
                // The game seeds each component's timing with its place in this list, so ours is swapped out meanwhile.
                storyteller.storytellerComps = comps;
                found.AddRange(storyteller.MakeIncidentsForInterval(comp, storyteller.AllIncidentTargets.ToList()));
            }
            catch (Exception e) { Log.WarningOnce($"[Unwritten] Part of the backup storyteller failed: {comp}. {e}", comp.GetType().GetHashCode()); }
            finally { storyteller.storytellerComps = ours; }

            foreach (var incident in found)
            {
                if (Catalog.IsBigThreat(incident.def) && master.TooSoonAfterAi) continue;
                try
                {
                    using (Recorder.Watch("the backup storyteller " + def.label)) Recorder.Fire(incident, out _);
                }
                catch (Exception e) { Log.Warning($"[Unwritten] The event {incident.def.defName} failed and was skipped. {e}"); }
            }
        }
    }

    private void Load(StorytellerDef backup)
    {
        def = backup;
        // Skip what our own storyteller already runs, or endings and story quests would come twice.
        comps = def.comps.Where(props => props.Enabled && !Catalog.Ours.comps.Any(own => Same(own, props))).Select(props =>
        {
            var comp = (StorytellerComp)Activator.CreateInstance(props.compClass);
            comp.props = props;
            comp.Initialize();
            return comp;
        }).ToList();
    }

    private static bool Same(StorytellerCompProperties a, StorytellerCompProperties b) =>
        a.GetType() == b.GetType() && a.GetType().GetFields().Where(field => field.FieldType == typeof(IncidentDef) || field.FieldType == typeof(ThingDef))
            .All(field => field.GetValue(a) == field.GetValue(b));
}

// Without the mod the game would load no storyteller at all, so a save names the backup, and ours beside it.
[HarmonyPatch(typeof(Storyteller), nameof(Storyteller.ExposeData))]
public static class SavedStoryteller
{
    private const string Ours = "unwrittenStoryteller";

    private static void Prefix(Storyteller __instance, out StorytellerDef __state)
    {
        __state = Scribe.mode == LoadSaveMode.Saving && __instance.def is { } def && Catalog.IsOurs(def) ? def : null;
        if (__state == null) return;
        Scribe_Defs.Look(ref __state, Ours);
        __instance.def = GameMaster.Current?.Backup ?? StorytellerDefOf.Cassandra;
    }

    private static void Postfix(Storyteller __instance)
    {
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        StorytellerDef ours = null;
        Scribe_Defs.Look(ref ours, Ours);
        if (ours != null) __instance.def = ours; // Before the game makes its components.
    }

    // Also when saving broke, or the colony would lose the AI.
    private static void Finalizer(Storyteller __instance, StorytellerDef __state)
    {
        if (__state != null) __instance.def = __state;
    }
}
