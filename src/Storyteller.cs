using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RimSlop;

public class StorytellerCompProperties_RimSlop : StorytellerCompProperties
{
    public StorytellerCompProperties_RimSlop() => compClass = typeof(StorytellerComp_RimSlop);
}

// The AI's events come from the Director. This part only runs a normal storyteller while the AI is unavailable.
public class StorytellerComp_RimSlop : StorytellerComp
{
    private static StorytellerDef def;
    public static StorytellerDef Def => def ??= DefDatabase<StorytellerDef>.GetNamed("RimSlopC");

    private StorytellerDef fallbackFor;
    private List<StorytellerComp> fallback;

    public static StorytellerDef FallbackDef => DefDatabase<StorytellerDef>.GetNamedSilentFail(RimSlopMod.Settings.fallback) is { } chosen && chosen != Def
        ? chosen : FallbackChoices.First();

    public static IEnumerable<StorytellerDef> FallbackChoices => DefDatabase<StorytellerDef>.AllDefs
        .Where(teller => teller != Def && teller.listVisible && !teller.tutorialMode).OrderBy(teller => teller.listOrder);

    // Endings and story quests are already in our own storyteller. Skipped here, or they would run twice.
    private List<StorytellerComp> Fallback
    {
        get
        {
            var teller = FallbackDef;
            if (fallback != null && fallbackFor == teller) return fallback;
            var ours = Def.comps.Select(Key).ToHashSet();
            fallbackFor = teller;
            return fallback = teller.comps.Where(comp => comp.Enabled && !ours.Contains(Key(comp))).Select(props =>
            {
                var comp = (StorytellerComp)Activator.CreateInstance(props.compClass);
                comp.props = props;
                comp.Initialize();
                return comp;
            }).ToList();
        }
    }

    private static string Key(StorytellerCompProperties comp) => comp.compClass.Name + string.Concat(comp.GetType().GetFields()
        .Where(field => field.FieldType == typeof(IncidentDef)).Select(field => " " + (field.GetValue(comp) as Def)?.defName));

    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        var found = new List<FiringIncident>();
        if (Director.Current is not { InCharge: false }) return found;
        foreach (var comp in Fallback)
        {
            try { found.AddRange(Find.Storyteller.MakeIncidentsForInterval(comp, [target])); }
            catch (Exception e) { Log.WarningOnce($"[Rim Slop] {comp} failed and is skipped: {e}", comp.GetType().Name.GetHashCode()); }
        }
        return found;
    }

    public override void Notify_PawnEvent(Pawn pawn, AdaptationEvent ev, DamageInfo? dinfo = null)
    {
        if (Director.Current is not { } director) return;
        if (pawn.IsColonist && ev != AdaptationEvent.Downed)
        {
            string what = ev switch { AdaptationEvent.Died => "died", AdaptationEvent.Kidnapped => "was kidnapped", _ => "was lost" };
            director.Milestone($"{Names.Of(pawn)} {what}");
            director.PlanSoon($"{Names.Of(pawn)} {what}");
        }
        if (!director.InCharge) foreach (var comp in Fallback) comp.Notify_PawnEvent(pawn, ev, dinfo);
    }
}
