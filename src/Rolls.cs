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

// The game's own dice. When one comes up, the result is written down as a step and held until the AI decides.
// Every hook falls back to the original game code when the AI is not in charge or anything goes wrong.
public static class Rolls
{
    public static readonly (string kind, string label)[] Kinds =
    [
        ("mental_break", "Mental breaks"),
        ("weather", "Weather"),
        ("inspiration", "Inspirations"),
        ("party", "Parties"),
        ("prison_break", "Prison breaks"),
        ("slave_rebellion", "Slave rebellions"),
        ("social_fight", "Social fights"),
        ("illness", "Random illness"),
        ("breakdown", "Machine breakdowns"),
    ];

    // True while a decided step runs, so our own hooks let it through.
    public static bool Releasing;

    private static bool Taking(string kind) =>
        !Releasing && GameMaster.Current is { AiInCharge: true } && !Settings.Current.leftToGame.Contains(kind);

    // True when the roll is now held and the game must skip it.
    public static bool Hold(string kind, string key, Func<(JsonObject step, string what)?> describe)
    {
        try
        {
            if (!Taking(kind) || describe() is not { } roll) return false;
            roll.step["do"] = kind;
            return GameMaster.Current.Hold(kind, key, roll.step, roll.what);
        }
        catch (Exception e)
        {
            Broke(e);
            return false;
        }
    }

    private static bool HoldPerson(string kind, Pawn pawn, Func<(JsonObject, string)?> describe) =>
        Colony.IsOurs(pawn) && Hold(kind, pawn.thingIDNumber.ToString(), describe);

    private static JsonObject Who(Pawn pawn) => new() { ["who"] = "#" + pawn.thingIDNumber };

    private static void Broke(Exception e) => Log.WarningOnce("[Unwritten] A dice hook failed, the game rolls as usual. " + e, 0x51A1);

    // Each patch on its own: if a game update or another mod breaks one, only that kind goes back to the game.
    public static void PatchAll(string id, Assembly from)
    {
        var harmony = new Harmony(id);
        foreach (var type in from.GetTypes().Where(type => type.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0))
        {
            try { harmony.CreateClassProcessor(type).Patch(); }
            catch (Exception e) { Log.Warning($"[Unwritten] {type.Name} could not be set up, the game keeps control of that. {e}"); }
        }
    }

    // ---- Weather ----

    private static readonly MethodInfo Commonality = AccessTools.Method(typeof(WeatherDecider), "CurrentWeatherCommonality");

    // While an event forces the weather, nothing else is possible.
    public static List<WeatherDef> PossibleWeather(Map map) => map.weatherDecider.ForcedWeather is { } forced ? [forced]
        : DefDatabase<WeatherDef>.AllDefs.Where(def => def == map.weatherManager.curWeather || (float)Commonality.Invoke(map.weatherDecider, [def]) > 0).ToList();

    private static readonly FieldInfo Duration = AccessTools.Field(typeof(WeatherDecider), "curWeatherDuration");

    public static int WeatherHoursLeft(Map map) => Math.Max(0, (int)Duration.GetValue(map.weatherDecider) - map.weatherManager.curWeatherAge) / GenDate.TicksPerHour;

    // Turns the sky now. A flashstorm or similar still wins.
    public static bool StartWeather(Map map, WeatherDef def, int ticks)
    {
        if (map.weatherDecider.ForcedWeather != null || !PossibleWeather(map).Contains(def)) return false;
        var sky = map.weatherManager;
        // What is already there goes on. A transition would end what came with it, such as the flood of a torrential rain, and draw it twice.
        if (sky.curWeather != def)
        {
            sky.TransitionTo(def);
            GameMaster.Current?.Record($"The weather turned to {def.defName} as you planned, for {Conversation.Hours(ticks)} hours");
        }
        Duration.SetValue(map.weatherDecider, sky.curWeatherAge + ticks);
        return true;
    }

    // Turns the sky to the next weather the AI planned. False if there is none, or if it is not the AI's turn.
    public static bool StartPlannedWeather(Map map)
    {
        try
        {
            return Taking("weather") && map.weatherDecider.ForcedWeather == null && GameMaster.Current.NextWeather(map) is { def: not null } next && StartWeather(map, next.def, next.ticks);
        }
        catch (Exception e)
        {
            Broke(e);
            return false;
        }
    }

    [HarmonyPatch(typeof(WeatherDecider), nameof(WeatherDecider.StartNextWeather))]
    private static class WeatherHook
    {
        private static bool Prefix(Map ___map) => !StartPlannedWeather(___map);
    }

    // ---- Mental breaks ----

    private static readonly MethodInfo CanHaveBreak = AccessTools.Method(typeof(MentalBreaker), "CanHaveMentalBreak");

    // The game's own test. It looks at everything but the mood of a colonist.
    public static bool CanBreak(Pawn pawn) => (bool)CanHaveBreak.Invoke(pawn.mindState.mentalBreaker, null);

    [HarmonyPatch(typeof(MentalBreaker), nameof(MentalBreaker.TryDoRandomMoodCausedMentalBreak))]
    private static class MentalBreakHook
    {
        private static readonly MethodInfo Intensity = AccessTools.PropertyGetter(typeof(MentalBreaker), "CurrentDesiredMoodBreakIntensity");

        private static bool Prefix(MentalBreaker __instance, Pawn ___pawn, ref bool __result)
        {
            bool held = HoldPerson("mental_break", ___pawn, () =>
            {
                if (!CanBreak(___pawn)) return null;
                if (!__instance.TryGetRandomMentalBreak((MentalBreakIntensity)Intensity.Invoke(__instance, null), out var def)) return null;
                var step = Who(___pawn);
                step["name"] = def.defName;
                return (step, $"{Colony.Tag(___pawn)} is about to have a mental break: {Colony.NameOf(def, def.mentalState)} ({def.intensity.ToString().ToLowerInvariant()})");
            });
            if (!held) return true;
            __result = false;
            return false;
        }

        // After two days the game's own dice decide again, until the break happens or the mood recovers.
        private static void Postfix(Pawn ___pawn, bool __result)
        {
            if (__result) GameMaster.Current?.ForgetHold(___pawn);
        }
    }

    // ---- Inspirations ----

    [HarmonyPatch(typeof(InspirationHandler), "CheckStartRandomInspiration")]
    private static class InspirationRoll
    {
        public static bool Rolling;
        private static void Prefix() => Rolling = true;
        private static void Finalizer() => Rolling = false;
    }

    [HarmonyPatch(typeof(InspirationHandler), nameof(InspirationHandler.TryStartInspiration))]
    private static class InspirationHook
    {
        private static bool Prefix(InspirationHandler __instance, InspirationDef def, ref bool __result)
        {
            if (!InspirationRoll.Rolling || !HoldPerson("inspiration", __instance.pawn, () =>
            {
                var step = Who(__instance.pawn);
                step["name"] = def.defName;
                return (step, $"{Colony.Tag(__instance.pawn)} is about to get an inspiration: {Colony.NameOf(def)}");
            })) return true;
            __result = false;
            return false;
        }
    }

    // ---- Parties ----

    [HarmonyPatch(typeof(VoluntarilyJoinableLordsStarter), nameof(VoluntarilyJoinableLordsStarter.TryStartRandomGathering))]
    private static class PartyHook
    {
        private static bool Prefix(Map ___map, bool forceStart, ref bool ___startRandomGatheringASAP, ref bool __result)
        {
            if (forceStart || !Hold("party", "map" + ___map.uniqueID, () => ([], "The colonists feel like having a party or another gathering"))) return true;
            ___startRandomGatheringASAP = false; // Otherwise the game would ask again every two hours.
            __result = false;
            return false;
        }
    }

    // ---- Prisoners and slaves ----

    [HarmonyPatch(typeof(PrisonBreakUtility), nameof(PrisonBreakUtility.StartPrisonBreak), typeof(Pawn))]
    private static class PrisonBreakHook
    {
        private static bool Prefix(Pawn initiator) =>
            !HoldPerson("prison_break", initiator, () => (Who(initiator), $"The prisoner {Colony.Tag(initiator)} is about to start a prison break"));
    }

    [HarmonyPatch(typeof(SlaveRebellionUtility), nameof(SlaveRebellionUtility.StartSlaveRebellion), typeof(Pawn), typeof(bool))]
    private static class SlaveRebellionHook
    {
        private static bool Prefix(Pawn initiator, bool forceAggressive, ref bool __result)
        {
            if (forceAggressive || !HoldPerson("slave_rebellion", initiator, () => (Who(initiator), $"The slave {Colony.Tag(initiator)} is about to start a rebellion"))) return true;
            __result = false;
            return false;
        }
    }

    // ---- Social fights ----

    [HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.CheckSocialFightStart))]
    private static class SocialFightRoll
    {
        public static bool Rolling, Held;
        private static void Prefix() => (Rolling, Held) = (true, false);

        private static void Finalizer(ref bool __result)
        {
            if (Held) __result = false; // Otherwise the social log would claim that they fought.
            (Rolling, Held) = (false, false);
        }
    }

    [HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.StartSocialFight))]
    private static class SocialFightHook
    {
        private static bool Prefix(Pawn ___pawn, Pawn otherPawn)
        {
            if (!SocialFightRoll.Rolling || !Colony.IsOurs(otherPawn) || !HoldPerson("social_fight", ___pawn, () =>
            {
                var step = Who(___pawn);
                step["with"] = "#" + otherPawn.thingIDNumber;
                return (step, $"{Colony.Tag(___pawn)} was insulted by {Colony.Tag(otherPawn)} and is about to start a fist fight");
            })) return true;
            SocialFightRoll.Held = true;
            return false;
        }
    }

    // ---- Random illness ----

    [HarmonyPatch(typeof(HediffGiver), nameof(HediffGiver.TryApply))]
    private static class IllnessRoll
    {
        public static HediffGiver Rolling;
        private static void Prefix(HediffGiver __instance) => Rolling = __instance;
        private static void Finalizer() => Rolling = null;
    }

    // One call further in: by then the game has looked at genes, guests and healthy babies, so only what would really happen is held.
    [HarmonyPatch(typeof(HediffGiverUtility), nameof(HediffGiverUtility.TryApply))]
    private static class IllnessHook
    {
        private static bool Prefix(Pawn pawn, HediffDef hediff, IEnumerable<BodyPartDef> partsToAffect, ref bool __result)
        {
            if (IllnessRoll.Rolling is not { } giver || !Colony.IsOurs(pawn) || !Catalog.IllnessGivers.TryGetValue(hediff, out var random) || random != giver) return true;
            // With a bionic heart, for example, nothing would come of it.
            var body = pawn.health.hediffSet;
            if (partsToAffect != null && !body.GetNotMissingParts().Any(part => partsToAffect.Contains(part.def) && !body.HasHediff(hediff, part) && !body.PartOrAnyAncestorHasDirectlyAddedParts(part))) return true;
            if (!HoldPerson("illness", pawn, () =>
            {
                var step = Who(pawn);
                step["name"] = hediff.defName;
                return (step, $"{Colony.Tag(pawn)} is about to get: {Colony.NameOf(hediff)}");
            })) return true;
            __result = false;
            return false;
        }
    }

    // ---- Breakdowns ----

    [HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.CheckForBreakdown))]
    private static class BreakdownRoll
    {
        public static bool Rolling;
        private static void Prefix() => Rolling = true;
        private static void Finalizer() => Rolling = false;
    }

    [HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.DoBreakdown))]
    private static class BreakdownHook
    {
        private static bool Prefix(CompBreakdownable __instance) =>
            !BreakdownRoll.Rolling || __instance.parent.Faction != Faction.OfPlayer || !Hold("breakdown", __instance.parent.ThingID,
                () => (new JsonObject { ["name"] = __instance.parent.ThingID }, $"A machine is about to break down: {Text.Clean(__instance.parent.LabelNoCount, 40)}"));
    }
}
