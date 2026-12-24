using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimSlop;

// The game's own random rolls. Each hook turns a roll that just came up into a held proposal for the AI,
// or lets it go ahead when the AI is not in charge. A hook that throws also lets the game go ahead.
public static class Rolls
{
    public static Director Taking => !Runner.Running && RimSlopMod.Settings.controlRolls && Director.Current is { InCharge: true } director ? director : null;

    public static bool GoAhead(Func<Director, bool> hold)
    {
        try { return Taking is not { } director || !hold(director); }
        catch (Exception e)
        {
            Log.WarningOnce($"[Rim Slop] A random roll could not be held back: {e}", e.GetType().Name.GetHashCode());
            return true;
        }
    }

    public static bool OurColonist(Pawn pawn) => pawn is { IsFreeColonist: true, Spawned: true };
}

[HarmonyPatch(typeof(MentalBreaker), nameof(MentalBreaker.TryDoRandomMoodCausedMentalBreak))]
public static class HoldMentalBreak
{
    private static readonly Func<MentalBreaker, bool> CanBreak = AccessTools.MethodDelegate<Func<MentalBreaker, bool>>(AccessTools.Method(typeof(MentalBreaker), "CanHaveMentalBreak"));
    private static readonly Func<MentalBreaker, MentalBreakIntensity> Wanted =
        AccessTools.MethodDelegate<Func<MentalBreaker, MentalBreakIntensity>>(AccessTools.PropertyGetter(typeof(MentalBreaker), "CurrentDesiredMoodBreakIntensity"));

    public static bool Prefix(MentalBreaker __instance, Pawn ___pawn) => Rolls.GoAhead(director =>
    {
        if (!Rolls.OurColonist(___pawn) || !CanBreak(__instance) || !director.MayHoldBreak(___pawn)) return false;
        if (!__instance.TryGetRandomMentalBreak(Wanted(__instance), out var rolled)) return false;
        return director.Hold("mental_break", $"{Names.Of(___pawn)} is about to break: {rolled.defName} (mood {__instance.CurMood:P0})",
            new Step { @do = "mental_break", name = rolled.defName, target = Names.Of(___pawn), title = "", text = "" }, Director.BreakHoldTicks / Director.Hour, ___pawn);
    });

    public static void Postfix(Pawn ___pawn, bool __result)
    {
        if (__result) Director.Current?.BreakHappened(___pawn);
    }
}

// Weather is only held when the game would pick the next weather on its own. Conditions that force weather,
// rain on a large fire, and weather that no longer fits the temperature go ahead.
[HarmonyPatch(typeof(WeatherDecider), nameof(WeatherDecider.WeatherDeciderTick))]
public static class HoldWeather
{
    public static bool InTick;
    public static void Prefix() => InTick = true;
    public static void Finalizer() => InTick = false;
}

[HarmonyPatch(typeof(WeatherDecider), nameof(WeatherDecider.StartNextWeather))]
public static class HoldNextWeather
{
    private static readonly Func<WeatherDecider, WeatherDef> Choose = AccessTools.MethodDelegate<Func<WeatherDecider, WeatherDef>>(AccessTools.Method(typeof(WeatherDecider), "ChooseNextWeather"));

    public static bool Prefix(WeatherDecider __instance, Map ___map) => !HoldWeather.InTick || Rolls.GoAhead(director =>
    {
        if (___map != Names.Home || ___map.fireWatcher.LargeFireDangerPresent) return false;
        if (director.held.Any(item => item.kind == "weather")) return true;
        if (__instance.ForcedWeather != null || !___map.weatherManager.curWeather.temperatureRange.Includes(___map.mapTemperature.OutdoorTemp)) return false;
        var next = Choose(__instance);
        return director.Hold("weather", next == ___map.weatherManager.curWeather ? $"the weather would stay {next.defName}" : $"the weather would change from {___map.weatherManager.curWeather.defName} to {next.defName}",
            new Step { @do = "weather", name = next.defName, hours = next.durationRange.RandomInRange / (float)Director.Hour, title = "", text = "" }, 12);
    });
}

[HarmonyPatch(typeof(InspirationHandler), "CheckStartRandomInspiration")]
public static class HoldInspiration
{
    public static bool Rolling;
    public static void Prefix() => Rolling = true;
    public static void Finalizer() => Rolling = false;
}

[HarmonyPatch(typeof(InspirationHandler), nameof(InspirationHandler.TryStartInspiration))]
public static class HoldInspirationStart
{
    public static bool Prefix(InspirationHandler __instance, InspirationDef def) => !HoldInspiration.Rolling || Rolls.GoAhead(director =>
        Rolls.OurColonist(__instance.pawn) && director.Hold("inspiration", $"{Names.Of(__instance.pawn)} would get {def.defName}",
            new Step { @do = "inspiration", name = def.defName, target = Names.Of(__instance.pawn), title = "", text = "" }, 24, __instance.pawn));
}

[HarmonyPatch(typeof(VoluntarilyJoinableLordsStarter), nameof(VoluntarilyJoinableLordsStarter.TryStartRandomGathering))]
public static class HoldGathering
{
    public static bool Prefix(Map ___map, bool forceStart) => forceStart || Rolls.GoAhead(director =>
    {
        if (___map != Names.Home) return false;
        if (!Names.Gatherings.Where(def => def.CanExecute(___map)).TryRandomElementByWeight(def => def.randomSelectionWeight, out var gathering)) return false;
        return director.Hold("gathering", $"the colonists would hold a {gathering.defName}", new Step { @do = "gathering", name = gathering.defName, title = "", text = "" }, 24);
    });
}

[HarmonyPatch(typeof(PrisonBreakUtility), nameof(PrisonBreakUtility.StartPrisonBreak), typeof(Pawn))]
public static class HoldPrisonBreak
{
    public static bool Prefix(Pawn initiator) => Rolls.GoAhead(director => director.Hold("prison_break", $"the prisoner {Names.Of(initiator)} wants to break out",
        new Step { @do = "prison_break", target = Names.Of(initiator), title = "", text = "" }, 24, initiator));
}

[HarmonyPatch(typeof(SlaveRebellionUtility), nameof(SlaveRebellionUtility.StartSlaveRebellion), typeof(Pawn), typeof(bool))]
public static class HoldSlaveRebellion
{
    public static bool Prefix(Pawn initiator) => Rolls.GoAhead(director => director.Hold("slave_rebellion", $"the slave {Names.Of(initiator)} wants to start a rebellion",
        new Step { @do = "slave_rebellion", target = Names.Of(initiator), title = "", text = "" }, 24, initiator));
}

// Fights started by the storyteller, a failed conversion and so on don't come through here, only the random chance during a chat.
[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.CheckSocialFightStart))]
public static class HoldSocialFight
{
    public static bool Prefix(Pawn_InteractionsTracker __instance, Pawn ___pawn, InteractionDef interaction, Pawn initiator, ref bool __result)
    {
        if (!DebugSettings.enableRandomMentalStates || ___pawn.needs?.mood == null || TutorSystem.TutorialMode) return true;
        if (!Rolls.OurColonist(___pawn) || !Rolls.OurColonist(initiator)) return true;
        __result = false;
        return Rolls.GoAhead(director =>
        {
            if (Rand.Value < __instance.SocialFightChance(interaction, initiator))
                director.Hold("social_fight", $"{Names.Of(___pawn)} nearly hit {Names.Of(initiator)} after a remark ({interaction.defName})",
                    new Step { @do = "social_fight", target = Names.Of(___pawn), other = Names.Of(initiator), title = "", text = "" }, 12, ___pawn);
            return true; // the roll is done either way
        });
    }
}

[HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.CheckForBreakdown))]
public static class HoldBreakdown
{
    public static bool Rolling;
    public static void Prefix() => Rolling = true;
    public static void Finalizer() => Rolling = false;
}

[HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.DoBreakdown))]
public static class HoldBreakdownStart
{
    public static bool Prefix(CompBreakdownable __instance) => !HoldBreakdown.Rolling || Rolls.GoAhead(director =>
        __instance.parent.Map == Names.Home && __instance.parent.Faction == Faction.OfPlayer
        && director.Hold("breakdown", $"a machine would break down: {Words.Clean(__instance.parent.def.label, 40)}",
            new Step { @do = "breakdown", target = __instance.parent.def.label, other = __instance.parent.ThingID, title = "", text = "" }, 24));
}

// ---- What the colony lives through, for the AI's memory ----

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
public static class RecordLetter
{
    public static void Prefix(Letter let)
    {
        if (Runner.StoryWords is not { } step || let is not ChoiceLetter letter) return;
        Runner.StoryWords = null;
        // Our text first, then the game's own, which has the facts the player needs.
        if (step.title != "") letter.Label = step.title;
        if (step.text != "") letter.Text = step.text + "\n\n" + letter.Text;
    }

    public static void Postfix(Letter let, int delayTicks)
    {
        if (delayTicks > 0) return;
        string label = Words.Clean(let.Label, 60);
        Director.Current?.Note($"Letter \"{label}\": {Words.Clean((let as ChoiceLetter)?.Text ?? "", 170)}");
    }
}

[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
public static class RecordIncident
{
    public static void Postfix(IncidentWorker __instance, bool __result)
    {
        if (__result && !Runner.Running) Director.Current?.Note($"Started by the game, a mod or a quest, not by the storyteller: {__instance.def.defName}");
    }
}

[HarmonyPatch(typeof(TaleManager), nameof(TaleManager.Add))]
public static class RecordTale
{
    public static void Postfix(Tale tale)
    {
        if (Current.ProgramState != ProgramState.Playing || Director.Current is not { } director || tale?.def == null) return;
        // Big threats are already in the log; births have no "permanent" mark in the game but matter just as much.
        if (tale.def.type == TaleType.PermanentHistorical && tale.def.defName != "MajorThreat" || tale.def == TaleDefOf.GaveBirth || tale.def == TaleDefOf.Recruited)
            try { director.Milestone(tale.ShortSummary); }
            catch (Exception e) { Log.WarningOnce($"[Rim Slop] A tale could not be recorded: {e.Message}", 733202); }
    }
}
