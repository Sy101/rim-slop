using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimSlop;

public class StorytellerCompProperties_RimSlop : StorytellerCompProperties
{
    public StorytellerCompProperties_RimSlop() => compClass = typeof(StorytellerComp_RimSlop);
}

public class StorytellerComp_RimSlop : StorytellerComp
{
    public const string HelloLabel = "Rim Slop says hello";

    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        var incident = DefDatabase<IncidentDef>.GetNamed("ResourcePodCrash");
        // The game saves lastFireTicks with the colony, so this also holds after loading.
        if (target.StoryState.lastFireTicks.ContainsKey(incident)) yield break;

        var parms = GenerateParms(incident.category, target);
        parms.customLetterLabel = HelloLabel;
        parms.customLetterText = "Someone up there is watching your colony. As a first gift, they dropped you some supplies.";
        if (incident.Worker.CanFireNow(parms)) yield return new FiringIncident(incident, this, parms);
    }
}
