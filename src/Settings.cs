using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public enum Harshness { Gentle, Fair, Harsh }
public enum Period { Hour, Day, Week }

public class Settings : ModSettings
{
    public static Settings Current = new();

    // What Claude Code calls them. The short names always mean the newest one.
    public static readonly (string id, string label)[] Models =
    [
        ("haiku", "Newest Haiku"), ("sonnet", "Newest Sonnet"), ("opus", "Newest Opus"), ("fable", "Newest Fable"),
        ("claude-haiku-5-5", "Haiku 5.5"), ("claude-sonnet-5-6", "Sonnet 5.6"), ("claude-sonnet-5-5", "Sonnet 5.5"),
        ("claude-opus-5-6", "Opus 5.6"), ("claude-opus-5-5", "Opus 5.5"), ("claude-fable-5-2", "Fable 5.2"),
    ];

    // More reasoning takes longer, so each level also has its own time limit for one answer.
    public static readonly (string id, string label, int seconds)[] Efforts =
        [("low", "Low", 90), ("medium", "Medium", 150), ("high", "High", 240), ("xhigh", "Extra high", 420), ("max", "Max", 600)];

    public const int MaxCallLimit = 1000;
    public static readonly Regex ModelName = new(@"^[A-Za-z0-9][\w.:/@\[\]-]{0,99}$"); // Never starts with a dash, so it can't be read as an option.

    public bool aiOn = true;
    public string model = "sonnet";
    public string effort = "low";
    public int callLimit = 20;
    public Period callPeriod = Period.Hour;
    public int timeoutSeconds = 90;
    public float planDays = 1;
    public Harshness harshness = Harshness.Fair;
    public string standIn = "Cassandra";
    public string program = "";
    public bool customEvents;
    public string customModel = "opus";
    // The most the report to Claude lists.
    public int peopleListed = 24, factionsListed = 20, activeQuestsListed = 12, recentDays = 7, eventsListed = 150, questsListed = 60, settlementsListed = 10;
    public List<string> leftToGame = [];
    private List<string> callTimes = []; // UTC ticks. Kept in the settings, so restarting the game does not reset the limit.

    public float MaxStrength => harshness switch { Harshness.Gentle => 0.9f, Harshness.Fair => 1.3f, _ => 1.8f };
    public float DaysBetweenBigThreats => harshness switch { Harshness.Gentle => 5, Harshness.Fair => 2.5f, _ => 1 };
    public float FirstBigThreatDay => harshness switch { Harshness.Gentle => 9, Harshness.Fair => 5, _ => 3 };

    public StorytellerDef StandIn => DefDatabase<StorytellerDef>.GetNamedSilentFail(standIn) ?? StorytellerDefOf.Cassandra;

    public string Model => ModelName.IsMatch(model) ? model : "sonnet"; // The player may still be typing it.
    public string CustomModel => ModelName.IsMatch(customModel) ? customModel : "opus";
    public bool AtLimit => CallsUsed >= callLimit;

    // Calls in the last hour, day or week, counted back from now.
    public int CallsUsed
    {
        get
        {
            var now = DateTime.UtcNow;
            long from = (callPeriod switch { Period.Hour => now.AddHours(-1), Period.Day => now.AddDays(-1), _ => now.AddDays(-7) }).Ticks, soon = now.AddMinutes(5).Ticks;
            return callTimes.Count(time => long.TryParse(time, out long ticks) && ticks >= from && ticks <= soon);
        }
    }

    // Counts a call, or says no because the limit is reached.
    public bool TryUseCall()
    {
        if (AtLimit) return false;
        callTimes.Add(DateTime.UtcNow.Ticks.ToString());
        if (callTimes.Count > MaxCallLimit) callTimes.RemoveAt(0); // Older ones can't matter: the limit is never higher.
        Write();
        return true;
    }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref aiOn, "aiOn", true);
        Scribe_Values.Look(ref model, "model", "sonnet");
        Scribe_Values.Look(ref effort, "effort", "low");
        Scribe_Values.Look(ref callLimit, "callLimit", 20);
        Scribe_Values.Look(ref callPeriod, "callPeriod", Period.Hour);
        Scribe_Values.Look(ref timeoutSeconds, "timeoutSeconds", 90);
        Scribe_Values.Look(ref planDays, "planDays", 1);
        Scribe_Values.Look(ref harshness, "harshness", Harshness.Fair);
        Scribe_Values.Look(ref standIn, "standIn", "Cassandra");
        Scribe_Values.Look(ref program, "program", "");
        Scribe_Values.Look(ref customEvents, "customEvents");
        Scribe_Values.Look(ref customModel, "customModel", "opus");
        Scribe_Values.Look(ref peopleListed, "peopleListed", 24);
        Scribe_Values.Look(ref factionsListed, "factionsListed", 20);
        Scribe_Values.Look(ref activeQuestsListed, "activeQuestsListed", 12);
        Scribe_Values.Look(ref recentDays, "recentDays", 7);
        Scribe_Values.Look(ref eventsListed, "eventsListed", 150);
        Scribe_Values.Look(ref questsListed, "questsListed", 60);
        Scribe_Values.Look(ref settlementsListed, "settlementsListed", 10);
        Scribe_Collections.Look(ref leftToGame, "leftToGame", LookMode.Value);
        Scribe_Collections.Look(ref callTimes, "callTimes", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        leftToGame ??= [];
        callTimes ??= [];
        // The file can be edited by hand, so don't trust the numbers.
        callLimit = Mathf.Clamp(callLimit, 1, MaxCallLimit);
        timeoutSeconds = Mathf.Clamp(timeoutSeconds, 5, 600);
        planDays = Mathf.Clamp(planDays, 0.5f, 3);
        peopleListed = Mathf.Clamp(peopleListed, 5, 100);
        factionsListed = Mathf.Clamp(factionsListed, 5, 60);
        activeQuestsListed = Mathf.Clamp(activeQuestsListed, 3, 40);
        recentDays = Mathf.Clamp(recentDays, 3, 20);
        eventsListed = Mathf.Clamp(eventsListed, 50, 400);
        questsListed = Mathf.Clamp(questsListed, 10, 200);
        settlementsListed = Mathf.Clamp(settlementsListed, 3, 40);
        model = Model;
        customModel = CustomModel;
        if (!Efforts.Any(each => each.id == effort)) effort = "low";
    }
}

public class RimSlopMod : Mod
{
    public static RimSlopMod Instance { get; private set; }
    private Vector2 scroll;
    private float height = 760;
    private bool advanced;
    private string limitText;

    public RimSlopMod(ModContentPack content) : base(content)
    {
        Instance = this;
        Settings.Current = GetSettings<Settings>();
        Rolls.PatchAll("Sy101.RimSlop");
        if (Rehearsal.On) Rehearsal.Watchdog();
        else System.Threading.Tasks.Task.Run(RehearsalRun.DeleteOld);
    }

    public override string SettingsCategory() => "Rim Slop";

    public override void DoSettingsWindowContents(Rect inRect)
    {
        var settings = Settings.Current;
        var view = new Rect(0, 0, inRect.width - 20, height);
        Widgets.BeginScrollView(inRect, ref scroll, view);
        var list = new Listing_Standard { ColumnWidth = view.width, maxOneColumn = true }; // Otherwise it starts a second column, out of sight, whenever the content grows.
        list.Begin(view);

        list.CheckboxLabeled("Let the AI tell the story", ref settings.aiOn, "When off, the stand-in storyteller runs the game and Claude is never started. What is already planned still happens.");
        string program = Claude.FindProgram(settings.program);
        list.Label(program != null ? "Claude Code found: " + program : "Claude Code was not found on this computer. Install it and sign in, or enter where it is under \"Show advanced settings\".");
        list.GapLine();

        Choose(list, "Claude model", ModelLabel(settings.model), Settings.Models.Select(each => each.id), ModelLabel, value => settings.model = value,
            "Haiku is fastest and uses the least of your plan, then Sonnet, then Opus. Fable is the most capable and uses the most. \"Newest\" moves on by itself when a new version comes out.");
        CallLimit(list.GetRect(30), settings);
        list.Gap(list.verticalSpacing);
        settings.planDays = Mathf.Round(list.SliderLabeled($"In-game days between plans: {settings.planDays:0.#}", settings.planDays, 0.5f, 3, 0.6f, "Shorter means a story that reacts faster, and more calls.") * 2) / 2;
        list.GapLine();

        Choose(list, "How harsh the story may be", settings.harshness.ToString(), Enum.GetValues<Harshness>(), value => value.ToString(), value => settings.harshness = value,
            "Limits how strong events may be and how often big threats may come. Your difficulty setting still counts too.");
        list.Label($"Now: events up to {settings.MaxStrength:P0} of normal strength, big threats from day {settings.FirstBigThreatDay:0} and at least {settings.DaysBetweenBigThreats:0.#} days apart.");
        Choose(list, "Stand-in storyteller", settings.StandIn.LabelCap, DefDatabase<StorytellerDef>.AllDefs.Where(def => def.listVisible && def != Catalog.Ours).OrderBy(def => def.listOrder),
            def => def.LabelCap, def => settings.standIn = def.defName, "Takes over whenever Claude is not available.");
        list.GapLine();

        list.CheckboxLabeled("Custom events (experimental)", ref settings.customEvents, "The last resort: when neither the game's events nor the AI's own mix of them can do what the story needs, it invents a new event, days ahead. It is written as program code, may only use an approved part of the game, and is rehearsed in a hidden copy of your colony first. Only what passes ever happens.");
        if (settings.customEvents)
        {
            Choose(list, "Claude model that writes them", ModelLabel(settings.customModel), Settings.Models.Select(each => each.id), ModelLabel, value => settings.customModel = value,
                "Writing code is harder than planning, so a stronger model gets there with fewer tries.");
            list.Label("Each one takes several requests. During a rehearsal a second copy of the game runs in the background without a window: it needs memory, and your game may be a bit slower for a few minutes. Your game stops for a moment before each one, as when it saves. They are only written while less than half of the request limit is used.\n"
                + "Just before such an event starts, the game is saved as \"Before a custom event\", except in commitment mode. Load that if you don't like what happened: the event won't come again. Switching this off also ends one that is going on.");
        }
        list.GapLine();

        list.Label("The AI also decides these. Unticked ones are left to the game's own dice.");
        foreach (var (kind, label) in Rolls.Kinds)
        {
            bool on = !settings.leftToGame.Contains(kind);
            bool before = on;
            list.CheckboxLabeled(label, ref on, 12);
            if (on == before) continue;
            if (on) settings.leftToGame.Remove(kind);
            else settings.leftToGame.Add(kind);
        }
        list.GapLine();

        list.CheckboxLabeled("Show advanced settings", ref advanced);
        if (advanced)
        {
            Choose(list, "Reasoning level", Settings.Efforts.First(each => each.id == settings.effort).label, Settings.Efforts, each => each.label,
                each => (settings.effort, settings.timeoutSeconds) = (each.id, each.seconds),
                "How long Claude thinks before it answers. Higher can give better thought-out stories, but every plan takes longer and uses more of your plan. The colony lives on without new events meanwhile.");
            list.Label($"Now: an answer may take up to {settings.timeoutSeconds} seconds.");
            settings.model = list.TextEntryLabeled("Exact model name, for one that is not in the list above", settings.model).Trim();
            if (!Settings.ModelName.IsMatch(settings.model)) list.Label("That can't be a model name, so Newest Sonnet is used.");
            settings.program = list.TextEntryLabeled("Claude Code location (empty = find it for me)", settings.program);
            list.Gap();
            list.Label("The most Claude is told about your colony. More detail gives it a better picture, but every plan uses more of your Claude plan.");
            settings.peopleListed = Slide(list, "People", settings.peopleListed, 5, 100, tooltip: "Colonists come first, then prisoners. Claude can still look up someone who is left out.");
            settings.factionsListed = Slide(list, "Factions", settings.factionsListed, 5, 60);
            settings.settlementsListed = Slide(list, "Settlements nearby", settings.settlementsListed, 3, 40, tooltip: "The nearest ones of other factions come first.");
            settings.activeQuestsListed = Slide(list, "Active quests", settings.activeQuestsListed, 3, 40);
            settings.recentDays = Slide(list, "Days of recent events", settings.recentDays, 3, 20, tooltip: "Claude keeps only a short summary of what is older.");
            settings.eventsListed = Slide(list, "Events to choose from", settings.eventsListed, 50, 400, 10, "Mostly matters with many event mods. When not all fit, every plan gets a different mix.");
            settings.questsListed = Slide(list, "New quests to choose from", settings.questsListed, 10, 200, 10);
        }
        height = list.CurHeight + 10;
        list.End();
        Widgets.EndScrollView();
    }

    private void CallLimit(Rect row, Settings settings)
    {
        TooltipHandler.TipRegion(row, "A plan usually takes one or two requests. When the limit is reached, the stand-in storyteller takes over until requests are free again.");
        Verse.Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(row.LeftPart(0.6f), $"Most requests to Claude (used in the last {settings.callPeriod.ToString().ToLowerInvariant()}: {settings.CallsUsed})");
        Verse.Text.Anchor = TextAnchor.UpperLeft;
        var right = row.RightPart(0.4f);
        Widgets.TextFieldNumeric(right.LeftPart(0.35f), ref settings.callLimit, ref limitText, 1, Settings.MaxCallLimit);
        if (Widgets.ButtonText(right.RightPart(0.6f), PeriodLabel(settings.callPeriod)))
            Find.WindowStack.Add(new FloatMenu(Enum.GetValues<Period>().Select(each => new FloatMenuOption(PeriodLabel(each), () => settings.callPeriod = each)).ToList()));
    }

    private static string PeriodLabel(Period period) => $"per real {period.ToString().ToLowerInvariant()}";

    private static string ModelLabel(string id) => Settings.Models.FirstOrDefault(each => each.id == id).label ?? id;

    private static int Slide(Listing_Standard list, string label, int now, int min, int max, int step = 1, string tooltip = null) =>
        Mathf.RoundToInt(list.SliderLabeled($"{label}: {now}", now, min, max, 0.6f, tooltip) / step) * step;

    private static void Choose<T>(Listing_Standard list, string label, string now, IEnumerable<T> options, Func<T, string> name, Action<T> pick, string tooltip)
    {
        if (list.ButtonTextLabeledPct(label, now, 0.6f, TextAnchor.MiddleLeft, null, tooltip))
            Find.WindowStack.Add(new FloatMenu(options.Select(option => new FloatMenuOption(name(option), () => pick(option))).ToList()));
    }
}
