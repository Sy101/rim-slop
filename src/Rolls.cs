using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimSlop;

public enum RollKind { MentalBreak, Inspiration, Party, PrisonBreak, SlaveRebellion, SocialFight, HeartAttack, Breakdown }

// Something the game's own dice wanted to happen. It waits here until the AI releases, delays, changes or drops it.
public class Roll : IExposable
{
    public int id;
    public RollKind kind;
    public Pawn pawn, other;
    public Thing thing;
    public Map map;
    public string def; // the mental break, inspiration or party; empty lets the game choose
    public int firstTick;
    public int dueTick = -1; // set once the AI has decided when it happens
    public bool dropped;     // mental breaks only: held back until the two days are over

    // Decided: a mental break waits two days at most. Unanswered rolls of other kinds go ahead after one day.
    public int LastTick => firstTick + (kind == RollKind.MentalBreak ? 120000 : 60000);
    public bool Undecided => dueTick < 0 && !dropped;

    public bool Same(RollKind otherKind, object subject) =>
        kind == otherKind && subject != null && (subject == pawn || subject == thing || (subject == map && pawn == null && thing == null));

    public override string ToString()
    {
        string who = pawn != null ? Colony.Name(pawn) : "";
        return kind switch
        {
            RollKind.MentalBreak => $"mental break: {who}",
            RollKind.Inspiration => $"inspiration: {who}{(def != null ? $", {def}" : "")}",
            RollKind.Party => "party",
            RollKind.PrisonBreak => $"prison break led by {who}",
            RollKind.SlaveRebellion => $"slave rebellion led by {who}",
            RollKind.SocialFight => $"social fight: {who} against {(other != null ? Colony.Name(other) : "?")}",
            RollKind.HeartAttack => $"heart attack: {who}",
            _ => $"breakdown: {Clean.Plain(thing?.Label, 40)}",
        };
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id", 0);
        Scribe_Values.Look(ref kind, "kind", RollKind.MentalBreak);
        Scribe_References.Look(ref pawn, "pawn");
        Scribe_References.Look(ref other, "other");
        Scribe_References.Look(ref thing, "thing");
        Scribe_References.Look(ref map, "map");
        Scribe_Values.Look(ref def, "def");
        Scribe_Values.Look(ref firstTick, "firstTick", 0);
        Scribe_Values.Look(ref dueTick, "dueTick", -1);
        Scribe_Values.Look(ref dropped, "dropped", false);
    }
}

public static class Rolls
{
    // Set while we start something ourselves, so our own hooks let it through.
    public static bool Releasing;

    // Private game code we need to read. Kept apart so that a game update that renames it only breaks the parts that use it.
    private static class Hidden
    {
        public static readonly Func<MentalBreaker, MentalBreakIntensity> DesiredIntensity =
            AccessTools.MethodDelegate<Func<MentalBreaker, MentalBreakIntensity>>(AccessTools.PropertyGetter(typeof(MentalBreaker), "CurrentDesiredMoodBreakIntensity"));
        public static readonly Func<WeatherDecider, WeatherDef, float> WeatherChance =
            AccessTools.MethodDelegate<Func<WeatherDecider, WeatherDef, float>>(AccessTools.Method(typeof(WeatherDecider), "CurrentWeatherCommonality"));
    }

    // True when the game may go ahead by itself.
    public static bool Allow(RollKind kind, object subject, Action<Roll> fill)
    {
        if (Releasing || Director.Active is not { ControlsRolls: true } director) return true;
        int now = Find.TickManager.TicksGame;
        var roll = director.rolls.Find(r => r.Same(kind, subject));
        if (roll != null) return kind == RollKind.MentalBreak && now >= roll.LastTick;
        roll = new Roll { id = director.NextId(), kind = kind, firstTick = now };
        fill(roll);
        director.rolls.Add(roll);
        return false;
    }

    public static void Tick(Director director)
    {
        int now = Find.TickManager.TicksGame;
        foreach (var roll in director.rolls.ToList())
        {
            try
            {
                if (IsOver(roll)) director.rolls.Remove(roll);
                else if (roll.kind == RollKind.MentalBreak && now >= roll.LastTick)
                {
                    // The game's own dice are free again. Forget the roll a day later, so a new one can't restart the wait at once.
                    if (now > roll.LastTick + 60000) director.rolls.Remove(roll);
                }
                else if (roll.dueTick >= 0 && now >= roll.dueTick || roll.dueTick < 0 && now >= roll.LastTick)
                {
                    if (Start(roll)) director.rolls.Remove(roll);
                    else if (roll.kind == RollKind.MentalBreak) roll.dueTick = now + 2500; // asleep or downed: try again in an hour
                    else director.rolls.Remove(roll);
                }
            }
            catch (Exception e)
            {
                director.rolls.Remove(roll);
                Log.Warning($"[Rim Slop B] {roll} failed: {e}");
            }
        }
    }

    // The AI is unavailable: let everything that waits happen as the game rolled it.
    public static void ReleaseAll(Director director)
    {
        director.rolls.RemoveAll(roll => roll.kind == RollKind.MentalBreak); // the game rolls these again by itself
        foreach (var roll in director.rolls) roll.dueTick = Find.TickManager.TicksGame;
        Tick(director);
    }

    private static bool IsOver(Roll roll) => roll.kind switch
    {
        RollKind.Party => roll.map == null || !Find.Maps.Contains(roll.map),
        RollKind.Breakdown => roll.thing is not { Spawned: true },
        RollKind.SocialFight => Gone(roll.pawn) || Gone(roll.other),
        // A break is off once the colonist feels better, unless the wait has to stay on record.
        RollKind.MentalBreak => Gone(roll.pawn) || roll.pawn.InMentalState,
        _ => Gone(roll.pawn),
    };

    private static bool Gone(Pawn pawn) => pawn == null || pawn.Dead || pawn.Destroyed;

    private static bool Start(Roll roll) => roll.kind switch
    {
        RollKind.MentalBreak => Break(roll.pawn, roll.def, needsBadMood: true),
        RollKind.Inspiration => Inspire(roll.pawn, roll.def),
        RollKind.Party => Party(roll.map, roll.def),
        RollKind.PrisonBreak => Released(() =>
        {
            if (!roll.pawn.Spawned || !PrisonBreakUtility.CanParticipateInPrisonBreak(roll.pawn)) return false;
            PrisonBreakUtility.StartPrisonBreak(roll.pawn);
            return true;
        }),
        RollKind.SlaveRebellion => Released(() => roll.pawn.Spawned && SlaveRebellionUtility.CanParticipateInSlaveRebellion(roll.pawn) && SlaveRebellionUtility.StartSlaveRebellion(roll.pawn)),
        RollKind.SocialFight => Fight(roll.pawn, roll.other),
        RollKind.HeartAttack => Released(() => AgeIllness(roll.pawn, roll.def)),
        RollKind.Breakdown => Released(() =>
        {
            if (roll.thing.TryGetComp<CompBreakdownable>() is not { BrokenDown: false } comp) return false;
            comp.DoBreakdown();
            return true;
        }),
        _ => false,
    };

    private static bool Released(Func<bool> action)
    {
        bool before = Releasing;
        Releasing = true;
        try { return action(); }
        finally { Releasing = before; }
    }

    public static bool Break(Pawn pawn, string name, bool needsBadMood) => Released(() =>
    {
        var breaker = pawn.mindState.mentalBreaker;
        if (needsBadMood && Hidden.DesiredIntensity(breaker) == MentalBreakIntensity.None) return false;
        return Options(pawn).FirstOrDefault(def => def.defName == name) is { } chosen
            ? breaker.TryDoMentalBreak("MentalStateReason_Mood".Translate(), chosen)
            : breaker.TryDoRandomMoodCausedMentalBreak();
    });

    // The breaks this colonist could have now, never worse than their mood calls for.
    public static List<MentalBreakDef> Options(Pawn pawn)
    {
        var worst = Hidden.DesiredIntensity(pawn.mindState.mentalBreaker);
        return DefDatabase<MentalBreakDef>.AllDefs.Where(def => def.intensity != MentalBreakIntensity.None && def.intensity <= worst
            && !def.anomalousBreak && def.Worker.BreakCanOccur(pawn) && def.Worker.CommonalityFor(pawn, true) > 0f).ToList();
    }

    public static bool Inspire(Pawn pawn, string name) => Released(() =>
    {
        var handler = pawn.mindState.inspirationHandler;
        var def = name.NullOrEmpty() ? null : DefDatabase<InspirationDef>.GetNamedSilentFail(name);
        def ??= handler.GetRandomAvailableInspirationDef();
        return def != null && handler.TryStartInspiration(def, "LetterInspirationBeginThanksToHighMoodPart".Translate());
    });

    public static bool Party(Map map, string name) => Released(() =>
        !name.NullOrEmpty() && DefDatabase<GatheringDef>.GetNamedSilentFail(name) is { } def && def.CanExecute(map)
            ? map.lordsStarter.TryStartGathering(def)
            : map.lordsStarter.TryStartRandomGathering());

    public static bool Fight(Pawn a, Pawn b) => Released(() =>
    {
        if (!a.Spawned || a.Map != b.Map || a.InMentalState || b.InMentalState || !a.Awake() || !b.Awake() || !a.interactions.SocialFightPossible(b)) return false;
        a.interactions.StartSocialFight(b);
        return true;
    });

    private static bool AgeIllness(Pawn pawn, string name)
    {
        var giver = pawn.def.race.hediffGiverSets?.SelectMany(set => set.hediffGivers)
            .FirstOrDefault(g => g is HediffGiver_RandomAgeCurved && g.hediff.defName == name);
        if (giver == null || !giver.TryApply(pawn)) return false;
        // The same letter the game sends for these.
        Find.LetterStack.ReceiveLetter(
            "LetterHediffFromRandomHediffGiverLabel".Translate(pawn.LabelShortCap, giver.hediff.LabelCap, pawn.Named("PAWN")).CapitalizeFirst(),
            "LetterHediffFromRandomHediffGiver".Translate(pawn.LabelShortCap, giver.hediff.LabelCap, pawn.Named("PAWN")).CapitalizeFirst(),
            LetterDefOf.NegativeEvent, pawn);
        return true;
    }

    public static bool WeatherPossible(Map map, WeatherDef def) => map != null && map.weatherDecider.ForcedWeather == null
        && (map.weatherManager.curWeather == def || Hidden.WeatherChance(map.weatherDecider, def) > 0f);

    public static string Describe(Director director)
    {
        var lines = new List<string>();
        foreach (var roll in director.rolls.Where(roll => roll.Undecided && !IsOver(roll)))
        {
            float left = (roll.LastTick - Find.TickManager.TicksGame) / 2500f;
            if (left <= 0f) continue;
            string options = "";
            if (roll.kind == RollKind.MentalBreak) options = $"; can change to: {Options(roll.pawn).Take(14).Select(def => $"{def.defName} ({def.intensity})").ToCommaList()}";
            if (roll.kind == RollKind.Inspiration) options = $"; can change to: {DefDatabase<InspirationDef>.AllDefs.Where(def => def.Worker.InspirationCanOccur(roll.pawn)).Take(12).Select(def => def.defName).ToCommaList()}";
            lines.Add($"id {roll.id} | {roll} | can wait {left:0} more hours{options}");
        }
        return lines.Count > 0 ? lines.ToLineList() : "(none)";
    }

    // Applies one decision. Returns what is wrong with it, or null.
    public static string Decide(Director director, int id, string decision, float hours, string to, string why, bool dryRun)
    {
        var roll = director.rolls.Find(r => r.id == id);
        if (roll == null) return $"roll {id} does not exist";
        int now = Find.TickManager.TicksGame;
        switch (decision)
        {
            case "release":
            case "delay":
            case "change":
                if (decision == "change" && !CanChangeTo(roll, to)) return $"roll {id} can not change to '{to}'";
                if (dryRun) return null;
                if (decision == "change") roll.def = to;
                roll.dueTick = Math.Min(now + (int)(Math.Clamp(hours, 0f, 48f) * 2500f), roll.LastTick - 1);
                break;
            case "drop":
                if (dryRun) return null;
                if (roll.kind == RollKind.MentalBreak) roll.dropped = true;
                else director.rolls.Remove(roll);
                break;
            default:
                return $"roll {id}: decision must be release, delay, change or drop";
        }
        string done = decision switch { "release" => "Allowed", "delay" => "Delayed", "change" => "Changed", _ => "Held back" };
        director.memory.Decided($"{done} {roll}{(decision == "change" ? $" to {to}" : "")}. {why}");
        return null;
    }

    private static bool CanChangeTo(Roll roll, string to) => roll.kind switch
    {
        RollKind.MentalBreak => Options(roll.pawn).Any(def => def.defName == to),
        RollKind.Inspiration => DefDatabase<InspirationDef>.GetNamedSilentFail(to ?? "") is { } def && def.Worker.InspirationCanOccur(roll.pawn),
        RollKind.Party => DefDatabase<GatheringDef>.GetNamedSilentFail(to ?? "") is { IsRandomSelectable: true },
        _ => false,
    };
}

[HarmonyPatch(typeof(MentalBreaker), nameof(MentalBreaker.TryDoRandomMoodCausedMentalBreak))]
public static class HoldMentalBreaks
{
    public static bool Prefix(Pawn ___pawn, ref bool __result)
    {
        // The game itself refuses breaks in these cases, so there is nothing to hold.
        if (!___pawn.IsColonist || ___pawn.Downed || !___pawn.Awake() || ___pawn.InMentalState) return true;
        if (Rolls.Allow(RollKind.MentalBreak, ___pawn, roll => roll.pawn = ___pawn)) return true;
        return __result = false;
    }
}

[HarmonyPatch(typeof(InspirationHandler), "CheckStartRandomInspiration")]
public static class HoldInspirations
{
    [ThreadStatic] private static bool rolling;
    public static void Prefix() => rolling = true;
    public static void Finalizer() => rolling = false;

    [HarmonyPatch(typeof(InspirationHandler), nameof(InspirationHandler.TryStartInspiration))]
    public static class Start
    {
        public static bool Prefix(InspirationHandler __instance, InspirationDef def, ref bool __result)
        {
            if (!rolling || !__instance.pawn.IsColonist) return true;
            if (Rolls.Allow(RollKind.Inspiration, __instance.pawn, roll => { roll.pawn = __instance.pawn; roll.def = def.defName; })) return true;
            return __result = false;
        }
    }
}

[HarmonyPatch(typeof(VoluntarilyJoinableLordsStarter), "Tick_TryStartRandomGathering")]
public static class HoldParties
{
    [ThreadStatic] private static bool rolling;
    public static void Prefix() => rolling = true;
    public static void Finalizer() => rolling = false;

    [HarmonyPatch(typeof(VoluntarilyJoinableLordsStarter), nameof(VoluntarilyJoinableLordsStarter.TryStartRandomGathering))]
    public static class Start
    {
        public static bool Prefix(Map ___map, ref bool ___startRandomGatheringASAP, ref bool __result)
        {
            if (!rolling || Rolls.Allow(RollKind.Party, ___map, roll => roll.map = ___map)) return true;
            ___startRandomGatheringASAP = false; // the roll now waits in our list instead
            return __result = false;
        }
    }
}

// Only the guest tracker's own dice call this version. Jailbreaks that a colonist sparks use another one and stay with the game.
[HarmonyPatch(typeof(PrisonBreakUtility), nameof(PrisonBreakUtility.StartPrisonBreak), typeof(Pawn))]
public static class HoldPrisonBreaks
{
    public static bool Prefix(Pawn initiator) => Rolls.Allow(RollKind.PrisonBreak, initiator, roll => roll.pawn = initiator);
}

[HarmonyPatch(typeof(SlaveRebellionUtility), nameof(SlaveRebellionUtility.StartSlaveRebellion), typeof(Pawn), typeof(bool))]
public static class HoldSlaveRebellions
{
    public static bool Prefix(Pawn initiator, ref bool __result)
    {
        if (Rolls.Allow(RollKind.SlaveRebellion, initiator, roll => roll.pawn = initiator)) return true;
        return __result = false;
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.CheckSocialFightStart))]
public static class HoldSocialFights
{
    [ThreadStatic] private static bool rolling, held;
    public static void Prefix() { rolling = true; held = false; }
    public static void Postfix(ref bool __result) { if (held) __result = false; }
    public static void Finalizer() => rolling = held = false;

    [HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.StartSocialFight))]
    public static class Start
    {
        public static bool Prefix(Pawn ___pawn, Pawn otherPawn)
        {
            if (!rolling || !___pawn.IsColonist || Rolls.Allow(RollKind.SocialFight, ___pawn, roll => { roll.pawn = ___pawn; roll.other = otherPawn; })) return true;
            held = true;
            return false;
        }
    }
}

// Heart attacks and anything else mods tie to old age. Complications of an existing illness stay with the game.
[HarmonyPatch(typeof(HediffGiver), nameof(HediffGiver.TryApply))]
public static class HoldAgeIllness
{
    public static bool Prefix(HediffGiver __instance, Pawn pawn, ref bool __result)
    {
        if (__instance is not HediffGiver_RandomAgeCurved || !pawn.IsColonist) return true;
        if (Rolls.Allow(RollKind.HeartAttack, pawn, roll => { roll.pawn = pawn; roll.def = __instance.hediff.defName; })) return true;
        return __result = false;
    }
}

[HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.CheckForBreakdown))]
public static class HoldBreakdowns
{
    [ThreadStatic] private static bool rolling;
    public static void Prefix() => rolling = true;
    public static void Finalizer() => rolling = false;

    [HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.DoBreakdown))]
    public static class Start
    {
        public static bool Prefix(CompBreakdownable __instance) =>
            !rolling || Rolls.Allow(RollKind.Breakdown, __instance.parent, roll => roll.thing = __instance.parent);
    }
}

[HarmonyPatch(typeof(WeatherDecider), "ChooseNextWeather")]
public static class ChooseWeather
{
    public static void Postfix(Map ___map, ref WeatherDef __result)
    {
        try
        {
            if (Director.Active is { ControlsRolls: true } director && ___map == Colony.Map && director.WeatherNow is { } def && Rolls.WeatherPossible(___map, def))
                __result = def;
        }
        catch (Exception e) { Log.WarningOnce($"[Rim Slop B] Weather control is off: {e}", 71920441); }
    }
}
