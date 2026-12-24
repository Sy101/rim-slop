using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimSlop;

// Writes down what happens. Letters already cover nearly everything the player gets to know, from any mod.
[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
public static class RecordLetters
{
    public static void Postfix(Letter let, int delayTicks)
    {
        if (delayTicks > 0 || Director.Active is not { } director) return;
        string text = let is ChoiceLetter choice ? ": " + Clean.Plain(choice.Text.RawText, 170) : "";
        director.memory.Happened(Clean.Plain(let.Label.RawText, 80) + text);
    }
}

// Events that neither the AI nor its stand-in started: a mod, scenario or quest forced them.
[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
public static class RecordForcedEvents
{
    public static void Postfix(IncidentWorker __instance, bool __result)
    {
        if (!__result || Recipe.Firing || Director.Active is not { FallbackActive: false } director) return;
        director.memory.Happened($"Not started by you: {__instance.def.defName}");
        if (__instance.def.category == IncidentCategoryDefOf.ThreatBig) director.PlanSoon();
    }
}

[HarmonyPatch(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale))]
public static class RecordMilestones
{
    public static void Prefix(TaleDef def, object[] args)
    {
        if (def?.defName is not ("Marriage" or "GaveBirth") || Director.Active is not { } director) return;
        var pawns = args.OfType<Pawn>().Where(pawn => pawn.Faction == Faction.OfPlayer && pawn.RaceProps.Humanlike).Select(Colony.Name).ToList();
        if (pawns.Count > 0) director.memory.Milestone(def.defName == "Marriage" ? $"{pawns.ToCommaList(true)} married" : $"{pawns[0]} gave birth");
    }
}
