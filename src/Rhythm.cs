using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Unwritten;

// How a normal storyteller sends threats to a colony. Read from its def, so storytellers of other mods work too.
// The backup storyteller's is the reference for the AI: a few hard limits, and the usual pace, which it may leave for the story.
public sealed class Rhythm
{
    // One of the storyteller's timers for threats of one size. A gap of 0 means that nothing keeps them apart.
    private sealed record Timer(float First, float Gap, float Cycle, FloatRange Strength, Func<Map, string> Pace);

    private const float LeastGap = 1, LeastTop = 1.3f, Never = 1000;

    public readonly StorytellerDef Of;
    public readonly bool Borrowed; // Its def doesn't say when big threats come, so these are Cassandra's.
    public readonly float FirstDay, GapDays, CycleDays, MaxStrength;
    public readonly FloatRange Strength; // What the storyteller itself uses.
    private readonly List<Timer> big, small;

    public Rhythm(StorytellerDef of)
    {
        Of = of;
        big = Timers(of, IncidentCategoryDefOf.ThreatBig);
        Borrowed = big.Count == 0;
        if (Borrowed) (of, big) = (StorytellerDefOf.Cassandra, Timers(StorytellerDefOf.Cassandra, IncidentCategoryDefOf.ThreatBig));
        if (big.Count == 0) big.Add(Cycle(11, 4.6f, 6, 1.9f, new FloatRange(1, 2))); // Another mod changed even hers. These are the game's own numbers.
        small = Timers(of, IncidentCategoryDefOf.ThreatSmall);
        FirstDay = big.Min(timer => timer.First);
        GapDays = Math.Max(LeastGap, big.Min(timer => timer.Gap));
        CycleDays = big[0].Cycle;
        Strength = new FloatRange(big.Min(timer => timer.Strength.TrueMin), big.Max(timer => timer.Strength.TrueMax));
        MaxStrength = Math.Max(LeastTop, Strength.TrueMax);
    }

    // The words can change with the colony: small threats end when it is strong.
    public string Big(Map map) => string.Join("; and ", big.Select(timer => timer.Pace(map)));
    public string Small(Map map) => small.Count == 0 ? "none" : string.Join("; and ", small.Select(timer => timer.Pace(map)));

    private static List<Timer> Timers(StorytellerDef of, IncidentCategoryDef size)
    {
        var comps = of.comps.Where(comp => comp.Enabled && AtHome(comp)).ToList();
        var known = comps.Select(comp => Read(comp, size)).Where(timer => timer != null).ToList();
        // Next to one of the game's, a mod's own is an extra, and must not change the limits.
        return known.Count > 0 ? known : comps.Select(Copy).Select(copy => Read(copy, size)).Where(timer => timer is { First: < Never, Gap: < Never, Cycle: > 0 and < Never }).ToList();
    }

    private static Timer Read(StorytellerCompProperties comp, IncidentCategoryDef size) => comp switch
    {
        StorytellerCompProperties_OnOffCycle cycle when cycle.IncidentCategory == size && cycle.onDays > 0 =>
            Cycle(cycle.minDaysPassed, cycle.onDays, cycle.offDays, cycle.minSpacingDays, cycle.numIncidentsRange, map => Share(cycle, map)),
        StorytellerCompProperties_RandomMain random => Dice(random, size),
        StorytellerCompProperties_CategoryMTB { mtbDays: > 0 } chance when chance.category == size => Chance(chance.minDaysPassed, chance.mtbDays),
        StorytellerCompProperties_SingleMTB { mtbDays: > 0 } chance when chance.incident?.category == size => Chance(chance.minDaysPassed, chance.mtbDays),
        _ => null,
    };

    // Mods often copy one of the game's timers instead of building on it. This gives the game's own with the same values.
    // Not for CategoryMTB and SingleMTB: a part with little more than mtbDays often sends something only once, or under conditions.
    private static StorytellerCompProperties Copy(StorytellerCompProperties comp)
    {
        if (comp is StorytellerCompProperties_OnOffCycle or StorytellerCompProperties_RandomMain or StorytellerCompProperties_CategoryMTB or StorytellerCompProperties_SingleMTB) return null;
        StorytellerCompProperties timer =
            Has(typeof(StorytellerCompProperties_OnOffCycle), "onDays", "offDays", "minSpacingDays", "numIncidentsRange") ? new StorytellerCompProperties_OnOffCycle()
            : Has(typeof(StorytellerCompProperties_RandomMain), "mtbDays", "categoryWeights", "randomPointsFactorRange") ? new StorytellerCompProperties_RandomMain() : null;
        if (timer == null) return null;
        foreach (var field in timer.GetType().GetFields(AccessTools.all))
            if (Same(field)?.GetValue(comp) is { } value) field.SetValue(timer, value);
        return timer is StorytellerCompProperties_OnOffCycle { numIncidentsRange.TrueMax: <= 0 } ? null : timer;

        bool Has(Type of, params string[] names) => names.All(name => Same(AccessTools.Field(of, name)) != null);
        System.Reflection.FieldInfo Same(System.Reflection.FieldInfo field) => AccessTools.Field(comp.GetType(), field.Name) is { } own && own.FieldType == field.FieldType ? own : null;
    }

    // Not those for caravans or for the time a ship starts up.
    private static bool AtHome(StorytellerCompProperties comp) =>
        (comp.allowedTargetTags.NullOrEmpty() || comp.allowedTargetTags.Contains(IncidentTargetTagDefOf.Map_PlayerHome)) && comp.disallowedTargetTags?.Contains(IncidentTargetTagDefOf.Map_PlayerHome) != true;

    private static Timer Cycle(float first, float on, float off, float apart, FloatRange count, Func<Map, float> share = null) =>
        new(first, apart > 0 ? apart : count.TrueMax <= 1 ? off : 0, on + off, FloatRange.One, map =>
        {
            float part = share?.Invoke(map) ?? 1, low = count.TrueMin * part, high = count.TrueMax * part;
            if (high < 0.05f) return "none at the moment";
            string many = low % 1 != 0 || high % 1 != 0 ? $"about {(low + high) / 2:0.#}" : low == high ? $"{low:0}" : $"{low:0} to {high:0}";
            return $"{many} per {on + off:0.#} days" + (off > 0 ? $" (within {on:0.#} days, then {off:0.#} quiet ones)" : "");
        });

    // Everything comes from one pair of dice, and this is one of the things they can show.
    private static Timer Dice(StorytellerCompProperties_RandomMain random, IncidentCategoryDef size)
    {
        float share = random.categoryWeights.Where(entry => entry.category == size).Sum(entry => entry.weight) / Math.Max(0.001f, random.categoryWeights.Sum(entry => entry.weight));
        if (share <= 0 || random.mtbDays <= 0) return null;
        float days = random.mtbDays / share, longest = random.maxThreatBigIntervalDays;
        if (size != IncidentCategoryDefOf.ThreatBig || longest >= Never) return Chance(random.minDaysPassed, days, random.randomPointsFactorRange);
        // After that long without a big threat, whatever the dice bring next is one. This makes them more frequent than the weights alone.
        float waited = (float)Math.Exp(-longest / days);
        return Chance(random.minDaysPassed, days * (1 - waited) + random.mtbDays * waited, random.randomPointsFactorRange, $", and after {longest:0.#} quiet days the next one is due");
    }

    private static Timer Chance(float first, float days, FloatRange? strength = null, string more = "") =>
        new(first, 0, days, strength ?? FloatRange.One, _ => $"one about every {days:0.#} days, at random{more}");

    // How many of its events such a timer really sends now.
    private static float Share(StorytellerCompProperties_OnOffCycle cycle, Map map) =>
        (cycle.acceptFractionByDaysPassedCurve?.Evaluate(GenDate.DaysPassedSinceSettleFloat) ?? 1)
        * (cycle.acceptPercentFactorPerThreatPointsCurve?.Evaluate(StorytellerUtility.DefaultThreatPointsNow(map)) ?? 1)
        * (cycle.acceptPercentFactorPerProgressScoreCurve?.Evaluate(StorytellerUtility.GetProgressScore(map)) ?? 1);
}

// A big threat that really happened.
public class PastThreat : IExposable
{
    public const string ByAi = "you"; // As the report puts it.

    public int tick;
    public string what = "", by = "", place = "";

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref what, "what", "");
        Scribe_Values.Look(ref by, "by", "");
        Scribe_Values.Look(ref place, "place", "");
    }
}
