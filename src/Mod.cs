using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public class Settings : ModSettings
{
    public string model = "sonnet";
    public int callsPerHour = 30;
    public float maxStrength = 1.3f;
    public float bigThreatGapDays = 2f;
    public bool controlRolls = true;
    public bool paused;
    public bool showPlans;
    public string fallback = "Cassandra";
    public string claudePath = "";
    // Kept here and not in the save, so loading an old save doesn't hide calls already made.
    public List<long> callTimes = [];

    public int CallsLastHour
    {
        get
        {
            long hourAgo = DateTime.UtcNow.AddHours(-1).Ticks;
            callTimes.RemoveAll(time => time < hourAgo);
            return callTimes.Count;
        }
    }

    public bool LimitReached => CallsLastHour >= callsPerHour;

    public override void ExposeData()
    {
        Scribe_Values.Look(ref model, "model", "sonnet");
        Scribe_Values.Look(ref callsPerHour, "callsPerHour", 30);
        Scribe_Values.Look(ref maxStrength, "maxStrength", 1.3f);
        Scribe_Values.Look(ref bigThreatGapDays, "bigThreatGapDays", 2f);
        Scribe_Values.Look(ref controlRolls, "controlRolls", true);
        Scribe_Values.Look(ref paused, "paused");
        Scribe_Values.Look(ref showPlans, "showPlans");
        Scribe_Values.Look(ref fallback, "fallback", "Cassandra");
        Scribe_Values.Look(ref claudePath, "claudePath", "");
        Scribe_Collections.Look(ref callTimes, "callTimes", LookMode.Value);
        callTimes ??= [];
    }
}

public class RimSlopMod : Mod
{
    public static Settings Settings;
    private static RimSlopMod instance;

    public RimSlopMod(ModContentPack content) : base(content)
    {
        instance = this;
        Settings = GetSettings<Settings>();
        var harmony = new Harmony("Sy101.RimSlopC");
        // One by one, so a hook that no longer fits a new game version only disables itself.
        foreach (var type in typeof(RimSlopMod).Assembly.GetTypes().Where(type => type.IsDefined(typeof(HarmonyPatch), false)))
        {
            try { harmony.CreateClassProcessor(type).Patch(); }
            catch (Exception e) { Log.Warning($"[Rim Slop] Could not install {type.Name}: {e.Message}"); }
        }
    }

    public static void Save() => instance.WriteSettings();

    public override string SettingsCategory() => Content.Name;
    public override void DoSettingsWindowContents(Rect rect) => SettingsPage.Draw(rect);
}
