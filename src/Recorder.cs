using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimSlopA;

// Writes down what happens in the colony, whoever caused it.
public static class Recorder
{
    private static string source;
    private static string expected;

    // Whether the letter with the AI's title arrived while its event ran.
    public static bool SawLetter { get; private set; }

    public static IDisposable Watch(string who, string title)
    {
        (source, expected, SawLetter) = (who, title, false);
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => (source, expected) = (null, null);
    }

    private static void Safely(Action<GameMaster> record)
    {
        try
        {
            if (GameMaster.Current is { Active: true } master) record(master);
        }
        catch (Exception e)
        {
            Log.WarningOnce("[Rim Slop A] Could not write down an event. " + e, 0x51A2);
        }
    }

    [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
    private static class EventHook
    {
        private static void Postfix(IncidentWorker __instance, IncidentParms parms, bool __result)
        {
            if (!__result || Current.ProgramState != ProgramState.Playing) return;
            Safely(master =>
            {
                string by = source switch { "AI" => "started by you", null => "started by the game, a quest or a mod", _ => $"started by {source}" };
                string what = parms.questScriptDef != null ? "quest " + parms.questScriptDef.defName : __instance.def.defName;
                master.Record($"[{what}, {by}]");
                if (source == null && Catalog.IsBigThreat(__instance.def)) master.PlanSoon();
            });
        }
    }

    [HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
    private static class LetterHook
    {
        private static void Postfix(Letter let, int delayTicks)
        {
            if (delayTicks > 0) return;
            Safely(master =>
            {
                string label = let.Label.Resolve();
                if (!expected.NullOrEmpty() && Text.Plain(label).Contains(Text.Plain(expected))) SawLetter = true;
                string text = let is ChoiceLetter choice ? choice.Text.Resolve() : "";
                master.Record($"{Text.Clean(label, 80)}: {Text.Clean(text, 170)}");
            });
        }
    }

    [HarmonyPatch(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale))]
    private static class TaleHook
    {
        private static void Postfix(TaleDef def, object[] args)
        {
            if (def != TaleDefOf.Marriage && def != TaleDefOf.GaveBirth) return;
            Safely(master =>
            {
                var people = (args ?? []).OfType<Pawn>().Select(Colony.Tag).ToList();
                if (people.Count > 0) master.Milestone(def == TaleDefOf.Marriage ? string.Join(" and ", people) + " got married" : people[0] + " had a child");
            });
        }
    }

    public static void PawnEvent(Pawn pawn, AdaptationEvent what) => Safely(master =>
    {
        if (!pawn.RaceProps.Humanlike || !(pawn.IsColonist || pawn.Faction == Faction.OfPlayer)) return;
        if (what == AdaptationEvent.Downed) { master.Record(Colony.Tag(pawn) + " went down"); return; }
        master.Milestone(Colony.Tag(pawn) + (what == AdaptationEvent.Died ? " died" : what == AdaptationEvent.Kidnapped ? " was kidnapped" : " was left behind"));
        master.PlanSoon();
    });
}

public class StorytellerCompProperties_RimSlop : StorytellerCompProperties
{
    public StorytellerCompProperties_RimSlop() => compClass = typeof(StorytellerComp_RimSlop);
}

public class StorytellerComp_RimSlop : StorytellerComp
{
    public override void Notify_PawnEvent(Pawn p, AdaptationEvent ev, DamageInfo? dinfo = null) => Recorder.PawnEvent(p, ev);
}
