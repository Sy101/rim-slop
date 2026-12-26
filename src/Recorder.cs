using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;
using Verse.AI;

namespace Unwritten;

public static class Recorder
{
    private static string source;
    private static string title, text;

    private static string error, seen;
    private static readonly HashSet<Quest> halfBuilt = [];

    private static bool WordsLeft => title != null;

    public static bool TakeWords()
    {
        bool left = WordsLeft;
        title = null;
        return left;
    }

    public static IDisposable Watch(string who, string title = "", string text = "")
    {
        // First, because Seen can throw, and then nothing would clear the words set below.
        (seen, error, NothingCame) = (Seen(), null, false);
        (source, Recorder.title, Recorder.text) = (who, title == "" && text == "" ? null : title, text);
        halfBuilt.Clear();
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => (source, title, text, error) = (null, null, null, null);
    }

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
        // An event that only logged an error dealt with it, and may work the next time.
        if (!threw && halfBuilt.Count == 0) return false;
        foreach (var each in (Def[])[def, parms.questScriptDef]) if (each != null && !Catalog.FromTheGame(each)) Catalog.Broken.Add(each);
        return false;
    }

    // Many mods log errors in events that work, so an error only counts if nothing came of the event.
    private static bool Broke()
    {
        if (error == null) return false;
        foreach (var letter in Find.LetterStack.LettersListForReading.Where(IsOfHalfBuilt).ToList())
        {
            Find.LetterStack.RemoveLetter(letter);
            Find.Archive.Remove(letter);
        }
        return Seen() == seen;
    }

    private static bool IsOfHalfBuilt(Letter let) => let is ChoiceLetter { quest: { } quest } && halfBuilt.Contains(quest);

    private static string FirstLine(string text) => Text.Clean(text?.Split('\n')[0], 150);

    private static (Window window, GameMaster master, string title, string text, string traces)? question;

    public static bool Asking => question is { } asked && Find.WindowStack.IsOpen(asked.window);

    public static void AwaitAnswer(Window window, GameMaster master)
    {
        question = (window, master, title, text, Traces());
        master.Record("[The player is asked about it first]");
    }

    // Before time goes on, because every new job in the colony would look like something that came of the answer.
    [HarmonyPatch(typeof(TickManager), nameof(TickManager.TickManagerUpdate))]
    private static class AnswerHook
    {
        private static void Prefix() => Update();
    }

    private static void Update()
    {
        if (question is not { } asked) return;
        if (asked.master == GameMaster.Current && Asking)
        {
            question = asked with { traces = Traces() };
            return;
        }
        question = null;
        if (asked.master != GameMaster.Current) return;
        if (Traces() == asked.traces) asked.master.Record($"The player was asked, and nothing came of {(asked.title.NullOrEmpty() ? "it" : $"\"{asked.title}\"")} so far");
        else TellAlone(asked.title, asked.text);
    }

    private static void TellAlone(string title, string text)
    {
        if (!title.NullOrEmpty() && !text.NullOrEmpty()) Find.LetterStack.ReceiveLetter(Colony.ForPlayer(title), Colony.ForPlayer(text), LetterDefOf.NeutralEvent);
    }

    // An ambush on a caravan makes its map and sends its letter in such a later step, so the words go along with it.
    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
    private static class LaterHook
    {
        private static void Prefix(ref Action action, bool doAsynchronously)
        {
            if (!WordsLeft || doAsynchronously) return;
            var (later, laterTitle, laterText) = (action, title, text);
            title = null;
            action = () =>
            {
                (title, text) = (laterTitle, laterText);
                bool untold;
                try { later(); }
                finally { untold = TakeWords(); }
                if (untold) TellAlone(laterTitle, laterText);
            };
        }
    }

    // Some modded events say they happened but did nothing, for example if the player switched them off.
    public static bool NothingCame { get; private set; }

    private static readonly List<FieldInfo> Counters = typeof(UniqueIDsManager).GetFields(AccessTools.allDeclared).Where(field => field.FieldType == typeof(int) && field.Name is not ("nextTaleID" or "nextArchivedDialogID")).ToList();

    // The game numbers everything new, so equal counters mean nothing came. Tales are left out because every event writes one.
    private static string Traces() => string.Join(",", Counters.Select(field => field.GetValue(Find.UniqueIDsManager)).Concat(Find.Maps.Select(map => map.weatherManager.curWeather?.defName)));

    private static readonly FieldInfo LastMessage = Counters.First(field => field.Name == "nextMessageID");

    // The counters can't tell this: people get a number when they are made, even if they never come.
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
            // From QuestNode.Run, after which the game goes on and offers the rest of the quest.
            if (QuestGen.Working && text?.StartsWith("Exception running ") == true) halfBuilt.Add(QuestGen.quest);
        }
    }

    // The game reads this for every quest before it makes another, so one broken modded quest would block all others.
    [HarmonyPatch(typeof(Quest), nameof(Quest.IncreasesPopulation), MethodType.Getter)]
    private static class PopulationHook
    {
        public static Quest Failed;

        private static Exception Finalizer(Quest __instance, Exception __exception)
        {
            if (__exception == null) return null;
            Failed = __instance;
            Log.WarningOnce($"[Unwritten] The quest {__instance.root?.defName} is broken, so it is not counted. {__exception.Message}", __instance.id ^ 0x51A3);
            return null;
        }
    }

    // In the game a half-built quest would start: its people come, and may never leave.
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
        if (parms.faction is { HasName: true, IsPlayer: false }) what += " by " + Text.Clean(parms.faction.Name, 40);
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
        // Not done with customLetterText, because many events ignore it or show its {BASETEXT} mark to the player.
        private static bool Prefix(Letter let)
        {
            if (IsOfHalfBuilt(let)) return false;
            if (let is not ChoiceLetter letter) return true;
            if (!WordsLeft && !Asking && question is { } asked) (title, text, question) = (asked.title, asked.text, null);
            if (!WordsLeft) return true;
            if (title != "") letter.Label = Colony.ForPlayer(title);
            if (text != "") letter.Text = Colony.ForPlayer(text) + "\n\n" + letter.Text;
            title = null;
            return true;
        }

        private static void Postfix(Letter let, int delayTicks)
        {
            if (delayTicks > 0 || IsOfHalfBuilt(let)) return;
            Safely(master =>
            {
                string label = let.Label.Resolve();
                string text = let is ChoiceLetter choice ? choice.Text.Resolve() : "";
                master.Record($"{Text.Clean(label, 80)}: {Text.Clean(text, 170)}", told: let.CanShowInLetterStack && let is not ChoiceLetter_Answer);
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
                    if (args is [_, Pawn sold, ..]) Gone(master, sold, "was sold");
                    return;
                }
                var pawns = (args ?? []).OfType<Pawn>().ToList();
                if (def == TaleDefOf.GaveBirth && (pawns.FirstOrDefault() is not { RaceProps.Humanlike: true, Faction.IsPlayer: true } mother || Unheard(mother))) return;
                var people = pawns.Select(Colony.Tag).ToList();
                if (people.Count > 0) master.Milestone(def == TaleDefOf.Marriage ? string.Join(" and ", people) + " got married" : people[0] + " had a child");
            });
        }
    }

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
            if (__0 is Pawn { RaceProps.Humanlike: true, IsFreeNonSlaveColonist: false } gone) Gone(master, gone, "was let go or sent away");
        });
    }

    [HarmonyPatch]
    private static class ChangingSidesHook
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            [AccessTools.Method(typeof(MentalBreakWorker_RunWild), nameof(MentalBreakWorker_RunWild.TryStart)), AccessTools.Method(typeof(LeaveQuestPartUtility), nameof(LeaveQuestPartUtility.MakePawnLeave))];

        private static void Prefix(Pawn __0, out bool __state) => __state = IsWithUs(__0);

        private static void Postfix(Pawn __0, bool __state, MethodBase __originalMethod) => Safely(master =>
        {
            if (__state && __0.Faction != Faction.OfPlayer) Gone(master, __0, __originalMethod.DeclaringType == typeof(MentalBreakWorker_RunWild) ? "ran wild" : "left");
        });
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap))]
    private static class ExitHook
    {
        private static void Prefix(Pawn __instance, out bool __state) => __state = IsWithUs(__instance);

        private static void Postfix(Pawn __instance, bool __state) => Safely(master =>
        {
            if (__state && !__instance.teleporting && IsAway(__instance)) Gone(master, __instance, (__instance.IsPrisoner || __instance.IsSlave) && !ThingOwnerUtility.AnyParentIs<ActiveTransporterInfo>(__instance) ? "escaped" : "left");
        });
    }

    // A quest makes everybody it brought leave, also the dead and those who left before.
    private static bool IsWithUs(Pawn pawn) => pawn is { Dead: false, RaceProps.Humanlike: true } && !IsAway(pawn)
        && (pawn.IsFreeNonSlaveColonist || ((pawn.Faction == Faction.OfPlayer || pawn.HostFaction == Faction.OfPlayer) && pawn.guest?.Released != true)); // Not IsColonist, which is false for a slave on the way out.

    // Not PawnUtility.IsTravelingInTransportPodWorldObject, which is also true in a shuttle that takes guests home for good.
    private static bool IsAway(Pawn pawn) => pawn.IsWorldPawn() && !pawn.IsCaravanMember() && !ThingOwnerUtility.AnyParentIs<TravellingTransporters>(pawn) && !pawn.IsBorrowedByAnyFaction();

    // The game has a tale only for births by a person.
    [HarmonyPatch(typeof(PregnancyUtility), nameof(PregnancyUtility.ApplyBirthOutcome))]
    private static class VatBirthHook
    {
        private static void Postfix(Thing birtherThing, Thing __result) => Safely(master =>
        {
            if (birtherThing is Building_GrowthVat { Faction.IsPlayer: true } && __result is Pawn child) master.Milestone(Colony.Tag(child) + " was born in a growth vat");
        });
    }

    // The game doesn't tell the player what happens to those far away, such as the kidnapped, so neither do we.
    private static bool Unheard(Pawn pawn) => pawn.Faction == Faction.OfPlayer && pawn.IsWorldPawn() && !PawnUtility.ShouldSendNotificationAbout(pawn);

    private static void Gone(GameMaster master, Pawn pawn, string what)
    {
        master.Record($"{Colony.Tag(pawn)} {what}", told: true);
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
