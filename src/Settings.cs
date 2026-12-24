using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlopA;

public enum Harshness { Gentle, Fair, Harsh }

public class Settings : ModSettings
{
    public static Settings Current = new();

    public bool aiOn = true;
    public string model = "sonnet";
    public int callsPerHour = 20;
    public int timeoutSeconds = 90;
    public float planDays = 1;
    public Harshness harshness = Harshness.Fair;
    public string standIn = "Cassandra";
    public string program = "";
    public List<string> leftToGame = [];
    private List<string> callTimes = []; // UTC ticks. Kept in the settings, so restarting the game does not reset the limit.

    public float MaxStrength => harshness switch { Harshness.Gentle => 0.9f, Harshness.Fair => 1.3f, _ => 1.8f };
    public float DaysBetweenBigThreats => harshness switch { Harshness.Gentle => 5, Harshness.Fair => 2.5f, _ => 1 };
    public float FirstBigThreatDay => harshness switch { Harshness.Gentle => 9, Harshness.Fair => 5, _ => 3 };

    public StorytellerDef StandIn => DefDatabase<StorytellerDef>.GetNamedSilentFail(standIn) ?? StorytellerDefOf.Cassandra;

    public int CallsUsed
    {
        get
        {
            long hourAgo = DateTime.UtcNow.AddHours(-1).Ticks, soon = DateTime.UtcNow.AddMinutes(5).Ticks;
            callTimes.RemoveAll(time => !long.TryParse(time, out long ticks) || ticks < hourAgo || ticks > soon);
            return callTimes.Count;
        }
    }

    // Counts a call, or says no because the limit is reached.
    public bool TryUseCall()
    {
        if (CallsUsed >= callsPerHour) return false;
        callTimes.Add(DateTime.UtcNow.Ticks.ToString());
        Write();
        return true;
    }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref aiOn, "aiOn", true);
        Scribe_Values.Look(ref model, "model", "sonnet");
        Scribe_Values.Look(ref callsPerHour, "callsPerHour", 20);
        Scribe_Values.Look(ref timeoutSeconds, "timeoutSeconds", 90);
        Scribe_Values.Look(ref planDays, "planDays", 1);
        Scribe_Values.Look(ref harshness, "harshness", Harshness.Fair);
        Scribe_Values.Look(ref standIn, "standIn", "Cassandra");
        Scribe_Values.Look(ref program, "program", "");
        Scribe_Collections.Look(ref leftToGame, "leftToGame", LookMode.Value);
        Scribe_Collections.Look(ref callTimes, "callTimes", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        leftToGame ??= [];
        callTimes ??= [];
        // The file can be edited by hand, so don't trust the numbers.
        callsPerHour = Mathf.Clamp(callsPerHour, 1, 60);
        timeoutSeconds = Mathf.Clamp(timeoutSeconds, 5, 300);
        planDays = Mathf.Clamp(planDays, 0.5f, 3);
        if (model is not ("haiku" or "sonnet" or "opus")) model = "sonnet";
    }
}

public class RimSlopMod : Mod
{
    public static RimSlopMod Instance { get; private set; }
    private Vector2 scroll;

    public RimSlopMod(ModContentPack content) : base(content)
    {
        Instance = this;
        Settings.Current = GetSettings<Settings>();
        Rolls.PatchAll("Sy101.RimSlopA");
    }

    public override string SettingsCategory() => "Rim Slop A";

    public override void DoSettingsWindowContents(Rect inRect)
    {
        var settings = Settings.Current;
        var view = new Rect(0, 0, inRect.width - 20, 760);
        Widgets.BeginScrollView(inRect, ref scroll, view);
        var list = new Listing_Standard { ColumnWidth = view.width };
        list.Begin(view);

        list.CheckboxLabeled("Let the AI tell the story", ref settings.aiOn, "When off, the stand-in storyteller runs the game and Claude is never started.");
        string program = Claude.FindProgram(settings.program);
        list.Label(program != null ? "Claude Code found: " + program : "Claude Code was not found on this computer. Install it and sign in, or enter where it is below.");
        settings.program = list.TextEntryLabeled("Claude Code location (empty = find it for me)", settings.program);
        list.GapLine();

        Choose(list, "Claude model", Capital(settings.model), ["haiku", "sonnet", "opus"], Capital, value => settings.model = value,
            "Haiku is fastest and uses the least of your plan. Sonnet tells better stories. Opus uses the most.");
        settings.callsPerHour = (int)list.SliderLabeled($"At most {settings.callsPerHour} calls to Claude per real hour (used now: {settings.CallsUsed})", settings.callsPerHour, 1, 60, 0.6f,
            "A plan usually takes one or two calls. When the limit is reached, the stand-in storyteller takes over until calls are free again.");
        settings.planDays = Mathf.Round(list.SliderLabeled($"In-game days between plans: {settings.planDays:0.#}", settings.planDays, 0.5f, 3, 0.6f, "Shorter means a story that reacts faster, and more calls.") * 2) / 2;
        list.GapLine();

        Choose(list, "How harsh the story may be", settings.harshness.ToString(), Enum.GetValues<Harshness>(), value => value.ToString(), value => settings.harshness = value,
            "Limits how strong events may be and how often big threats may come. Your difficulty setting still counts too.");
        list.Label($"Now: events up to {settings.MaxStrength:P0} of normal strength, big threats from day {settings.FirstBigThreatDay:0} and at least {settings.DaysBetweenBigThreats:0.#} days apart.");
        Choose(list, "Stand-in storyteller", settings.StandIn.LabelCap, DefDatabase<StorytellerDef>.AllDefs.Where(def => def.listVisible && def != Catalog.Ours).OrderBy(def => def.listOrder),
            def => def.LabelCap, def => settings.standIn = def.defName, "Takes over whenever Claude is not available.");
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
        list.End();
        Widgets.EndScrollView();
    }

    private static string Capital(string text) => text.CapitalizeFirst();

    private static void Choose<T>(Listing_Standard list, string label, string now, IEnumerable<T> options, Func<T, string> name, Action<T> pick, string tooltip)
    {
        if (list.ButtonTextLabeledPct(label, now, 0.6f, TextAnchor.MiddleLeft, null, tooltip))
            Find.WindowStack.Add(new FloatMenu(options.Select(option => new FloatMenuOption(name(option), () => pick(option))).ToList()));
    }
}
