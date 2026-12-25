using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

namespace Unwritten;

// Writes down what happens in the colony, whoever caused it.
public static class Recorder
{
    private static string source;
    private static string title, text;

    // For the running event of ours: the first error in it, the quests that broke while they were made, and what the player could see before.
    private static string error, seen;
    private static readonly HashSet<Quest> halfBuilt = [];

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
        (seen, error, NothingCame) = (Seen(), null, false); // First, because it can fail.
        (source, Recorder.title, Recorder.text) = (who, title == "" && text == "" ? null : title, text);
        halfBuilt.Clear();
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => (source, title, text, error) = (null, null, null, null);
    }

    // Starts an event inside Watch. False if it did not happen. If that is because it is broken, broken says so, to be put behind what did not happen.
    public static bool Fire(FiringIncident incident, out string broken)
    {
        var (def, parms) = (incident.def, incident.parms);
        bool happened, threw = false;
        try { happened = Find.Storyteller.TryFire(incident); }
        catch (Exception e)
        {
            Log.Warning($"[Unwritten] The event {def.defName} broke. {e}");
            error ??= FirstLine(e.GetBaseException().Message);
            threw = true;
            happened = !Broke();
            if (happened)
            {
                parms.target.StoryState.Notify_IncidentFired(incident); // The game didn't get to it, and the event would come again too soon.
                Happened(def, parms);
            }
        }
        broken = "";
        if (!Broke()) return happened;
        broken = $", because of an error in it: {error}";
        // One that only wrote an error down dealt with it, for example because nobody could get in this time. And what is from the game works, so there it was something that passes.
        if (!threw && halfBuilt.Count == 0) return false;
        foreach (var each in (Def[])[def, parms.questScriptDef]) if (each != null && !Catalog.FromTheGame(each)) Catalog.Broken.Add(each);
        return false;
    }

    // Many mods log errors in events that work, so an error only counts if nothing came of the event.
    private static bool Broke()
    {
        if (error == null) return false;
        foreach (var letter in Find.LetterStack.LettersListForReading.Where(IsOfHalfBuilt).ToList()) // Sent before its quest broke.
        {
            Find.LetterStack.RemoveLetter(letter);
            Find.Archive.Remove(letter);
        }
        return Seen() == seen;
    }

    private static bool IsOfHalfBuilt(Letter let) => let is ChoiceLetter { quest: { } quest } && halfBuilt.Contains(quest);

    private static string FirstLine(string text) => Text.Clean(text?.Split('\n')[0], 150);

    // Some events of other mods first ask the player in a window. The words then wait for the answer.
    private static (Window window, GameMaster master, string title, string text, string traces)? question;

    public static bool Asking => question is { } asked && Find.WindowStack.IsOpen(asked.window);

    public static void AwaitAnswer(Window window, GameMaster master)
    {
        question = (window, master, title, text, Traces()); // Also without words, because the rest of the steps waits too.
        master.Record("[The player is asked about it first]");
    }

    // Before time goes on after the answer, because every new job in the colony would look like something that came of it.
    [HarmonyPatch(typeof(TickManager), nameof(TickManager.TickManagerUpdate))]
    private static class AnswerHook
    {
        private static void Prefix() => Update();
    }

    // The answer closes the window and brings its letter in the same moment, and that has taken the words by now.
    private static void Update()
    {
        if (question is not { } asked) return;
        if (asked.master == GameMaster.Current && Asking)
        {
            question = asked with { traces = Traces() }; // What came while it was open is not the answer.
            return;
        }
        question = null;
        if (asked.master != GameMaster.Current) return;
        if (Traces() == asked.traces) asked.master.Record($"The player was asked, and nothing came of {(asked.title.NullOrEmpty() ? "it" : $"\"{asked.title}\"")} so far");
        else if (!asked.title.NullOrEmpty() && !asked.text.NullOrEmpty()) Find.LetterStack.ReceiveLetter(Colony.ForPlayer(asked.title), Colony.ForPlayer(asked.text), LetterDefOf.NeutralEvent);
    }

    // True if the last event said it happened, but did nothing at all, or only opened a window. Some of other mods do, for example if the player switched them off, or because they come later.
    public static bool NothingCame { get; private set; }

    private static readonly List<FieldInfo> Counters = typeof(UniqueIDsManager).GetFields(AccessTools.allDeclared).Where(field => field.FieldType == typeof(int) && field.Name is not ("nextTaleID" or "nextArchivedDialogID")).ToList();

    // The game numbers everything new: things, people, letters, messages, conditions, quests. So if these stay the same, there is nothing new. A tale is written for every event, and a window is not a result.
    private static string Traces() => string.Join(",", Counters.Select(field => field.GetValue(Find.UniqueIDsManager)).Concat(Find.Maps.Select(map => map.weatherManager.curWeather?.defName)));

    private static readonly FieldInfo LastMessage = Counters.First(field => field.Name == "nextMessageID");

    // What the player could notice. The numbers above don't tell: people get theirs when they are made, even if they never come.
    private static string Seen() => string.Join(",", Find.Maps.SelectMany(map => (object[])
        [
            map.listerThings.AllThings.Sum(thing => thing.stackCount), map.mapPawns.AllPawnsSpawned.Sum(pawn => (pawn.health?.hediffSet?.hediffs.Count ?? 0) + (pawn.mindState?.mentalStateHandler?.InMentalState == true ? 1 : 0)),
            map.gameConditionManager.ActiveConditions.Count, map.weatherManager.curWeather?.defName, map.passingShipManager.passingShips.Count,
        ]).Concat(
        [
            Find.World.gameConditionManager.ActiveConditions.Count, Find.WorldObjects.AllWorldObjects.Count, Find.QuestManager.QuestsListForReading.Count,
            Find.LetterStack.LettersListForReading.Count, LastMessage.GetValue(Find.UniqueIDsManager), Find.WindowStack.Windows.Count(window => window.forcePause), Find.Storyteller.incidentQueue.Count,
        ]));

    // Not read from the log, because the game stops writing it after 10,000 messages, and writes some errors only once.
    [HarmonyPatch]
    private static class ErrorHook
    {
        private static IEnumerable<MethodBase> TargetMethods() => [AccessTools.Method(typeof(Log), nameof(Log.Error), [typeof(string)]), AccessTools.Method(typeof(Log), nameof(Log.ErrorOnce))];

        private static void Prefix(string text)
        {
            if (source == null || !UnityData.IsInMainThread) return;
            error ??= FirstLine(text);
            // From QuestNode.Run. The game goes on with the rest and offers what there is.
            if (QuestGen.Working && text?.StartsWith("Exception running ") == true) halfBuilt.Add(QuestGen.quest);
        }
    }

    // The game asks every quest whether it brings people before it makes another. One of a mod that breaks over that, whoever started it, would keep all others from being made.
    [HarmonyPatch(typeof(Quest), nameof(Quest.IncreasesPopulation), MethodType.Getter)]
    private static class PopulationHook
    {
        public static Quest Failed;

        private static Exception Finalizer(Quest __instance, Exception __exception)
        {
            if (__exception == null) return null;
            Failed = __instance;
            Log.WarningOnce($"[Unwritten] The quest {__instance.root?.defName} is broken, so it is not counted. {__exception.Message}", __instance.id ^ 0x51A3);
            return null; // The answer is then no.
        }
    }

    // A quest of ours that broke while it was made never enters the game. There it would start: its people come, and may never leave because that part is missing.
    [HarmonyPatch(typeof(QuestManager), nameof(QuestManager.Add))]
    private static class QuestHook
    {
        private static bool Prefix(Quest quest)
        {
            if (source == null || quest == null) return true;
            PopulationHook.Failed = null;
            if (!quest.IncreasesPopulation && PopulationHook.Failed == quest)
            {
                error ??= "it brings somebody who doesn't exist";
                halfBuilt.Add(quest);
            }
            return !halfBuilt.Contains(quest);
        }
    }

    private static void Safely(Action<GameMaster> record)
    {
        try
        {
            if (GameMaster.Current is { Active: true } master) record(master);
        }
        catch (Exception e)
        {
            Log.WarningOnce("[Unwritten] Could not write down an event. " + e, 0x51A2);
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
            if ((NothingCame && __state.windows == Find.WindowStack.Count) || Broke()) return;
            Happened(__instance.def, parms);
        }
    }

    private static void Happened(IncidentDef def, IncidentParms parms) => Safely(master =>
    {
        string by = source switch { "AI" => "started by you", null => "started by the game, a quest or a mod", _ => $"started by {source}" };
        string what = parms.questScriptDef != null ? "quest " + parms.questScriptDef.defName : def.defName;
        if (parms.faction is { HasName: true, IsPlayer: false }) what += " by " + Text.Clean(parms.faction.Name, 40); // Also when the game picked them.
        master.Record($"[{what}, {by}]");
        master.Fights.Arrived(def, parms);
        if (!Catalog.IsBigThreat(def)) return;
        if (source == null) master.PlanSoon();
        var map = parms.target as Map;
        master.RecordThreat(what, source == "AI" ? PastThreat.ByAi : source ?? (map != null && parms.forced && Catalog.ShipSiege(map) ? "the ship that is starting up" : "the game, a quest or a mod"), parms.target);
    });

    [HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
    private static class LetterHook
    {
        // Puts the AI's words on the event's own letter, above the facts the game gives. Done here and not with customLetterText,
        // because many events ignore that or show its {BASETEXT} mark to the player.
        private static bool Prefix(Letter let)
        {
            if (IsOfHalfBuilt(let)) return false;
            if (let is not ChoiceLetter letter || let is ChoiceLetter_Send) return true;
            if (!WordsLeft && !Asking && question is { } asked) (title, text, question) = (asked.title, asked.text, null);
            if (!WordsLeft) return true;
            if (title != "") letter.Label = Colony.ForPlayer(title);
            if (text != "") letter.Text = Colony.ForPlayer(text) + "\n\n" + letter.Text;
            title = null;
            return true;
        }

        private static void Postfix(Letter let, int delayTicks)
        {
            if (delayTicks > 0 || let is ChoiceLetter_Send || IsOfHalfBuilt(let)) return; // Not here yet, not about the colony, or held back.
            Safely(master =>
            {
                string label = let.Label.Resolve();
                string text = let is ChoiceLetter choice ? choice.Text.Resolve() : "";
                master.Record($"{Text.Clean(label, 80)}: {Text.Clean(text, 170)}", told: let.CanShowInLetterStack && let is not ChoiceLetter_Answer); // The game drops the others. An answer to a prayer is written down on its own, and one to a chat is not part of the story.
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
                if (def == TaleDefOf.GaveBirth && (pawns.FirstOrDefault() is not { RaceProps.Humanlike: true, Faction.IsPlayer: true } mother || Unheard(mother))) return; // Animals and guests give birth too.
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

        // A colonist who is let out of prison, or a slave who was one before, stays. Whoever is banished from a caravan may already be dead here, which the player isn't told.
        private static void Postfix(Thing __0) => Safely(master =>
        {
            if (__0 is Pawn { RaceProps.Humanlike: true, IsFreeNonSlaveColonist: false } gone) Gone(master, gone, "let go or sent away");
        });
    }

    // One of ours who is far away, such as the kidnapped. The game doesn't tell the player what happens to them, so neither do we.
    private static bool Unheard(Pawn pawn) => pawn.Faction == Faction.OfPlayer && pawn.IsWorldPawn() && !PawnUtility.ShouldSendNotificationAbout(pawn);

    private static void Gone(GameMaster master, Pawn pawn, string how)
    {
        master.Record($"{Colony.Tag(pawn)} was {how}", told: true); // The game sends no letter about it.
        master.Forget(pawn);
    }

    public static void PawnEvent(Pawn pawn, AdaptationEvent what) => Safely(master =>
    {
        if (what is AdaptationEvent.Died or AdaptationEvent.Downed && Unheard(pawn)) return;
        Safely(_ => master.Fights.PawnEvent(pawn, what)); // On its own, so an error in it can't keep a death out of the chronicle.
        if (!pawn.RaceProps.Humanlike) return;
        if (!pawn.IsColonist && pawn.Faction != Faction.OfPlayer)
        {
            if (pawn.HostFaction == Faction.OfPlayer && what != AdaptationEvent.Downed) master.Forget(pawn);
            return;
        }
        if (what == AdaptationEvent.Downed) { master.Record(Colony.Tag(pawn) + " went down", told: true); return; }
        master.Milestone(Colony.Tag(pawn) + (what == AdaptationEvent.Died ? " died" : what == AdaptationEvent.Kidnapped ? " was kidnapped" : " was left behind"));
        master.Forget(pawn);
        master.PlanSoon();
    });
}

public class StorytellerCompProperties_Unwritten : StorytellerCompProperties
{
    public StorytellerCompProperties_Unwritten() => compClass = typeof(StorytellerComp_Unwritten);
}

public class StorytellerComp_Unwritten : StorytellerComp
{
    public override void Notify_PawnEvent(Pawn p, AdaptationEvent ev, DamageInfo? dinfo = null) => Recorder.PawnEvent(p, ev);
}
