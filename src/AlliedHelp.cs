using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Unwritten;

// Allies who come to help in a fight. The game's own component picks its moments in advance, all over the year, so they almost never meet a fight.
// This one throws its dice while the fight is going on, and counts the days since they last came.
public class StorytellerComp_AlliedHelp : StorytellerComp
{
    private StorytellerCompProperties_FactionInteraction Props => (StorytellerCompProperties_FactionInteraction)props;

    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        if (target is not Map map || map.dangerWatcher.DangerRating < Props.minDanger) yield break;
        if (map.StoryState.lastFireTicks.TryGetValue(Props.incident, out int last) && Find.TickManager.TicksGame - last < Props.minSpacingDays * GenDate.TicksPerDay) yield break;
        float allies = StorytellerUtility.AllyIncidentFraction(Props.fullAlliesOnly);
        if (allies <= 0 || !Rand.MTBEventOccurs(GenDate.DaysPerYear / (Props.baseIncidentsPerYear * allies), GenDate.TicksPerDay, Storyteller.CheckInterval)) yield break;
        var parms = GenerateParms(Props.incident.category, target);
        if (Props.incident.Worker.CanFireNow(parms)) yield return new FiringIncident(Props.incident, this, parms);
    }
}
