using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimSlop;

public enum Harshness { Gentle, Fair, Cruel }

public class RimSlopSettings : ModSettings
{
    public bool aiOn = true;
    public string model = "sonnet";
    public Harshness harshness = Harshness.Fair;
    public bool controlRolls = true;
    public float planEveryDays = 1f;
    public int callsPerDay = 60;
    public string claudePath = "";
    private string callsDate = "";
    private int calls;

    // How far the AI may scale an event beyond the game's own strength for this colony, and how close big threats may be.
    public float MaxStrength => harshness switch { Harshness.Gentle => 1f, Harshness.Cruel => 2f, _ => 1.4f };
    public float BigThreatGapDays => harshness switch { Harshness.Gentle => 4f, Harshness.Cruel => 1f, _ => 2f };

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd");
    public int CallsToday => callsDate == Today ? calls : 0;
    public bool LimitReached => CallsToday >= callsPerDay;

    public void CountCall()
    {
        calls = CallsToday + 1;
        callsDate = Today;
        Write();
    }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref aiOn, "aiOn", true);
        Scribe_Values.Look(ref model, "model", "sonnet");
        Scribe_Values.Look(ref harshness, "harshness", Harshness.Fair);
        Scribe_Values.Look(ref controlRolls, "controlRolls", true);
        Scribe_Values.Look(ref planEveryDays, "planEveryDays", 1f);
        Scribe_Values.Look(ref callsPerDay, "callsPerDay", 60);
        Scribe_Values.Look(ref claudePath, "claudePath", "");
        Scribe_Values.Look(ref callsDate, "callsDate", "");
        Scribe_Values.Look(ref calls, "calls", 0);
        if (model is not ("haiku" or "sonnet")) model = "sonnet";
        claudePath ??= "";
    }

    public void Draw(Rect rect)
    {
        var list = new Listing_Standard();
        list.Begin(rect);
        list.CheckboxLabeled("Let Claude tell the story", ref aiOn,
            "When off, a normal storyteller (Cassandra) and the game's own random rolls take over.");
        list.Gap(4f);
        if (list.ButtonTextLabeled("Claude model", model.CapitalizeFirst(),
                tooltip: "Sonnet writes better stories. Haiku is faster and uses less of your plan."))
            Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption>
            {
                new("Sonnet", () => model = "sonnet"),
                new("Haiku", () => model = "haiku"),
            }));
        if (list.ButtonTextLabeled("Harshness", harshness.ToString(),
                tooltip: "Sits on top of the difficulty.\n\nGentle: normal strength at most, big threats 4 days apart."
                    + "\nFair: up to 1.4x strength, 2 days apart.\nCruel: up to 2x strength, 1 day apart."))
            Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption>
            {
                new("Gentle", () => harshness = Harshness.Gentle),
                new("Fair", () => harshness = Harshness.Fair),
                new("Cruel", () => harshness = Harshness.Cruel),
            }));
        list.Gap(4f);
        list.CheckboxLabeled("Control the game's dice too", ref controlRolls,
            "Mental breaks, weather, inspirations, parties, prison breaks, slave rebellions, social fights, heart attacks and breakdowns wait for Claude's decision. Mental breaks wait two days at most.");
        list.Gap(8f);
        planEveryDays = Mathf.Round(list.SliderLabeled($"Plan every {planEveryDays:0.#} days", planEveryDays, 0.5f, 5f, 0.5f,
            "In-game days between plans. Big moments can bring the next plan forward.") * 2f) / 2f;
        callsPerDay = Mathf.RoundToInt(list.SliderLabeled($"At most {callsPerDay} calls a day", callsPerDay, 5f, 200f, 0.5f,
            "Real days. Each call uses some of your Claude plan. At the limit, a normal storyteller takes over until tomorrow.") / 5f) * 5;
        list.Gap(8f);
        list.Label("Path to Claude Code (empty: find it automatically)");
        claudePath = list.TextEntry(claudePath);
        list.End();
    }
}

public class RimSlopMod : Mod
{
    public static RimSlopSettings Settings;
    public static RimSlopMod Instance;

    public RimSlopMod(ModContentPack content) : base(content)
    {
        Instance = this;
        Settings = GetSettings<RimSlopSettings>();
        var harmony = new Harmony("Sy101.RimSlopB");
        // One by one, so a hook that no longer fits a game update only switches off its own feature.
        foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(RimSlopMod).Assembly))
        {
            try { harmony.CreateClassProcessor(type).Patch(); }
            catch (Exception e) { Log.Warning($"[Rim Slop B] Hook {type.Name} is off: {e}"); }
        }
    }

    public override string SettingsCategory() => "Rim Slop B";

    public override void DoSettingsWindowContents(Rect inRect) =>
        Settings.Draw(inRect.LeftPartPixels(Mathf.Min(inRect.width, 520f)));
}
