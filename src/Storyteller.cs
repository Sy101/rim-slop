using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace RimSlop;

public class StorytellerCompProperties_RimSlop : StorytellerCompProperties
{
    public StorytellerCompProperties_RimSlop() => compClass = typeof(StorytellerComp_RimSlop);
}

// Normally silent: the Director runs the AI's events. This only speaks up while the AI is unavailable.
public class StorytellerComp_RimSlop : StorytellerComp
{
    private List<StorytellerComp> normal;

    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        if (Director.Instance is not { FallbackActive: true }) return [];
        normal ??= StorytellerDefOf.Cassandra.comps.Where(props => props.Enabled && !Takeover.Kept(props)).Select(Make).ToList();
        var found = new List<FiringIncident>();
        foreach (var comp in normal)
        {
            try { found.AddRange(Find.Storyteller.MakeIncidentsForInterval(comp, [target])); }
            catch (Exception e) { Log.WarningOnce($"[Rim Slop B] Stand-in storyteller part {comp.GetType().Name} failed: {e}", comp.GetType().GetHashCode()); }
        }
        return found;
    }

    private static StorytellerComp Make(StorytellerCompProperties props)
    {
        var comp = (StorytellerComp)Activator.CreateInstance(props.compClass);
        comp.props = props;
        comp.Initialize();
        return comp;
    }

    public override void Notify_PawnEvent(Pawn p, AdaptationEvent ev, DamageInfo? dinfo = null) =>
        Director.Instance?.Notify_PawnEvent(p, ev);
}

// Takes the randomly timed parts out of our storyteller, and works out which events that leaves for the AI.
[StaticConstructorOnStartup]
public static class Takeover
{
    public static readonly StorytellerDef Def = DefDatabase<StorytellerDef>.GetNamed("RimSlopB");

    // Events a normal storyteller starts by itself, even though their base chance is 0.
    public static readonly HashSet<IncidentDef> TimedByStorytellers = [];
    // Endings, story quests and direct consequences: our storyteller still starts these itself.
    public static readonly HashSet<IncidentDef> KeptIncidents = [];

    static Takeover()
    {
        Def.comps.RemoveAll(props => !Kept(props));
        foreach (var props in DefDatabase<StorytellerDef>.AllDefs.SelectMany(def => def.comps))
            (Kept(props) ? KeptIncidents : TimedByStorytellers).UnionWith(IncidentsOf(props));
        TimedByStorytellers.ExceptWith(KeptIncidents);
    }

    // Parts that mods add with their own code count as forced by that mod.
    public static bool Kept(StorytellerCompProperties props) =>
        props is StorytellerCompProperties_SingleOnceFixed or StorytellerCompProperties_RefiringUniqueQuest
            or StorytellerCompProperties_ImportantQuest or StorytellerCompProperties_DeepDrillInfestation
            or StorytellerCompProperties_DissolutionTriggered
        || props.GetType().Assembly != typeof(StorytellerDef).Assembly;

    private static IEnumerable<IncidentDef> IncidentsOf(StorytellerCompProperties props)
    {
        foreach (var field in props.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (field.GetValue(props) is IncidentDef def) yield return def;
        // A few parts have no field and name their event in code, such as NoxiousHaze.
        string name = props.GetType().Name.Replace("StorytellerCompProperties_", "");
        if (DefDatabase<IncidentDef>.GetNamedSilentFail(name) is { } named) yield return named;
    }
}
