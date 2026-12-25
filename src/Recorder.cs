using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimSlop;

// Writes down what happens in the colony, whoever caused it.
public static class Recorder
{
    private static string source;
    private static string title, text;

    // The AI's words for the running event, until a letter has taken them.
    private static bool WordsLeft => title != null;

    // True if no letter has taken them. From then on none will, so the caller can send them itself.
    public static bool TakeWords()
    {
        bool left = WordsLeft;
        title = null;
        return left;
    }

    public static IDisposable Watch(string who, string title = "", string text = "")
    {
        (source, Recorder.title, Recorder.text) = (who, title == "" && text == "" ? null : title, text);
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => (source, title, text) = (null, null, null);
    }

    // Some events of other mods first ask the player in a window. The words then wait for the answer.
    private static (Window window, GameMaster master, string title, string text, string traces)? question;

    public static bool Asking => question is { } asked && Find.WindowStack.IsOpen(asked.window);

    public static void AwaitAnswer(Window window, GameMaster master)
    {
        if (WordsLeft) question = (window, master, title, text, Traces());
        master.Record("[The player is asked about it first]");
    }

    // The answer closes the window and brings its letter in the same moment, and that has taken the words by now.
    public static void Update()
    {
        if (question is not { } asked) return;
        if (asked.master == GameMaster.Current && Asking)
        {
            question = asked with { traces = Traces() }; // What came while it was open is not the answer.
            return;
        }
        question = null;
        if (asked.master != GameMaster.Current) return;
        if (Traces() == asked.traces) asked.master.Record($"The player was asked, and nothing came of \"{asked.title}\" so far");
        else if (asked.title != "" && asked.text != "") Find.LetterStack.ReceiveLetter(Colony.ForPlayer(asked.title), Colony.ForPlayer(asked.text), LetterDefOf.NeutralEvent);
    }

    // True if the last event said it happened, but did nothing at all, or only opened a window. Some of other mods do, for example if the player switched them off, or because they come later.
    public static bool NothingCame { get; private set; }

    private static readonly List<FieldInfo> Counters = typeof(UniqueIDsManager).GetFields(AccessTools.allDeclared).Where(field => field.FieldType == typeof(int) && field.Name is not ("nextTaleID" or "nextArchivedDialogID")).ToList();

    // The game numbers everything new: things, people, letters, messages, conditions, quests. So if these stay the same, there is nothing new. A tale is written for every event, and a window is not a result.
    private static string Traces() => string.Join(",", Counters.Select(field => field.GetValue(Find.UniqueIDsManager)).Concat(Find.Maps.Select(map => map.weatherManager.curWeather?.defName)));

    private static void Safely(Action<GameMaster> record)
    {
        try
        {
            if (GameMaster.Current is { Active: true } master) record(master);
        }
        catch (Exception e)
        {
            Log.WarningOnce("[Rim Slop] Could not write down an event. " + e, 0x51A2);
        }
    }

    [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
    private static class EventHook
    {
        // Asked before it runs, because the event itself may take the last one away.
        private static void Prefix(IncidentWorker __instance, IncidentParms parms, out (bool nobody, string traces, int windows) __state) =>
            __state = (Catalog.NobodyThere(__instance.def, parms.target), Traces(), Find.WindowStack?.Count ?? 0);

        private static void Postfix(IncidentWorker __instance, IncidentParms parms, bool __result, (bool nobody, string traces, int windows) __state)
        {
            if (!__result || __state.nobody || Current.ProgramState != ProgramState.Playing) return;
            NothingCame = __state.traces == Traces();
            if (NothingCame && __state.windows == Find.WindowStack.Count) return;
            Safely(master =>
            {
                string by = source switch { "AI" => "started by you", null => "started by the game, a quest or a mod", _ => $"started by {source}" };
                string what = parms.questScriptDef != null ? "quest " + parms.questScriptDef.defName : __instance.def.defName;
                if (parms.faction is { HasName: true, IsPlayer: false }) what += " by " + Text.Clean(parms.faction.Name, 40); // Also when the game picked them.
                master.Record($"[{what}, {by}]");
                master.Fights.Arrived(__instance.def, parms);
                if (!Catalog.IsBigThreat(__instance.def)) return;
                if (source == null) master.PlanSoon();
                var map = parms.target as Map;
                master.RecordThreat(what, source == "AI" ? PastThreat.ByAi : source ?? (map != null && parms.forced && Catalog.ShipSiege(map) ? "the ship that is starting up" : "the game, a quest or a mod"), parms.target);
            });
        }
    }

    [HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
    private static class LetterHook
    {
        // Puts the AI's words on the event's own letter, above the facts the game gives. Done here and not with customLetterText,
        // because many events ignore that or show its {BASETEXT} mark to the player.
        private static void Prefix(Letter let)
        {
            if (let is not ChoiceLetter letter || let is ChoiceLetter_Send) return;
            if (!WordsLeft && !Asking && question is { } asked) (title, text, question) = (asked.title, asked.text, null);
            if (!WordsLeft) return;
            if (title != "") letter.Label = Colony.ForPlayer(title);
            if (text != "") letter.Text = Colony.ForPlayer(text) + "\n\n" + letter.Text;
            title = null;
        }

        private static void Postfix(Letter let, int delayTicks)
        {
            if (delayTicks > 0 || let is ChoiceLetter_Send) return; // That one is not about the colony.
            Safely(master =>
            {
                string label = let.Label.Resolve();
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
            if (def != TaleDefOf.Marriage && def != TaleDefOf.GaveBirth && def != TaleDefOf.SoldPrisoner) return;
            Safely(master =>
            {
                if (def == TaleDefOf.SoldPrisoner)
                {
                    if (args is [_, Pawn sold, ..]) Gone(master, sold, "sold"); // After the one who sold them.
                    return;
                }
                var pawns = (args ?? []).OfType<Pawn>().ToList();
                if (def == TaleDefOf.GaveBirth && pawns.FirstOrDefault() is not { RaceProps.Humanlike: true, Faction.IsPlayer: true }) return; // Animals and guests give birth too.
                var people = pawns.Select(Colony.Tag).ToList();
                if (people.Count > 0) master.Milestone(def == TaleDefOf.Marriage ? string.Join(" and ", people) + " got married" : people[0] + " had a child");
            });
        }
    }

    // Banished, released, or sent to another faction in a pod. Those who are sold leave a tale.
    [HarmonyPatch]
    private static class LeavingHook
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
        [
            AccessTools.Method(typeof(PawnBanishUtility), nameof(PawnBanishUtility.Banish), [typeof(Pawn), typeof(PlanetTile), typeof(bool)]),
            AccessTools.Method(typeof(GenGuest), "GuestRelease"),
            AccessTools.Method(typeof(FactionGiftUtility), "GiveGiftInternal"),
        ];

        // A colonist who is let out of prison, or a slave who was one before, stays.
        private static void Postfix(Thing __0) => Safely(master =>
        {
            if (__0 is Pawn { RaceProps.Humanlike: true, Dead: false, IsFreeNonSlaveColonist: false } gone) Gone(master, gone, "let go or sent away");
        });
    }

    private static void Gone(GameMaster master, Pawn pawn, string how)
    {
        master.Record($"{Colony.Tag(pawn)} was {how}"); // The game sends no letter about it.
        master.Forget(pawn);
    }

    public static void PawnEvent(Pawn pawn, AdaptationEvent what) => Safely(master =>
    {
        Safely(_ => master.Fights.PawnEvent(pawn, what)); // On its own, so an error in it can't keep a death out of the chronicle.
        if (!pawn.RaceProps.Humanlike) return;
        if (!pawn.IsColonist && pawn.Faction != Faction.OfPlayer)
        {
            if (pawn.HostFaction == Faction.OfPlayer && what != AdaptationEvent.Downed) master.Forget(pawn);
            return;
        }
        if (what == AdaptationEvent.Downed) { master.Record(Colony.Tag(pawn) + " went down"); return; }
        master.Milestone(Colony.Tag(pawn) + (what == AdaptationEvent.Died ? " died" : what == AdaptationEvent.Kidnapped ? " was kidnapped" : " was left behind"));
        master.Forget(pawn);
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
