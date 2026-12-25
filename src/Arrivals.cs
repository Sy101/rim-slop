using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using UnityEngine;
using Verse;

namespace Unwritten;

// Choosing who comes with an event: raiders, allies, visitors and traders.
// The game never asks whether a faction it is given can come at all. A friend sent to raid is silently replaced by somebody else, and nobody minds the heat.
// So we ask its own rules, when the plan is checked and again when the event runs.
public static partial class Steps
{
    private static bool OnRightSide(IncidentWorker worker, Faction faction) => worker switch
    {
        IncidentWorker_RaidEnemy => faction.HostileTo(Faction.OfPlayer),
        IncidentWorker_RaidFriendly => faction.PlayerRelationKind == FactionRelationKind.Ally,
        _ => !faction.HostileTo(Faction.OfPlayer),
    };

    // What waiting won't change, or null.
    private static string WrongFaction(IncidentWorker worker, Faction faction)
    {
        string name = Text.Clean(faction.Name, 40);
        return faction.defeated ? $"{name} is defeated"
            : OnRightSide(worker, faction) ? null
            : worker is IncidentWorker_RaidEnemy ? $"{name} is not hostile to the player, so it does not raid (it turns hostile at goodwill -75)"
            : worker is IncidentWorker_RaidFriendly ? $"{name} is not an ally of the player, so it does not come to help"
            : $"{name} is hostile to the player, so it does not come in peace";
    }

    // Why the faction in parms can't come at this moment, or null. Then parms has enough points for it, and the way it attacks if the step asks for one.
    private static string Hindrance(IncidentWorker worker, IncidentParms parms, JsonObject step, float mostPoints)
    {
        // This asks the code of other mods, and one of them must not cost the AI its whole plan.
        try { return FindHindrance(worker, parms, step, mostPoints); }
        catch (Exception e)
        {
            Log.WarningOnce($"[Unwritten] {worker.def.defName} failed while checking who can come. {e}", worker.def.shortHash ^ 0x51A4);
            return $"{Text.Clean(parms.faction.Name, 40)} can't come here now";
        }
    }

    private static string FindHindrance(IncidentWorker worker, IncidentParms parms, JsonObject step, float mostPoints)
    {
        var faction = parms.faction;
        string name = Text.Clean(faction.Name, 40);
        if (parms.target is not Map map) return $"{name} can only come to a place with a map";
        if (!((IncidentWorker_PawnsArrive)worker).FactionCanBeGroupSource(faction, parms))
        {
            var bearable = faction.def.allowedArrivalTemperatureRange;
            return !bearable.Includes(map.mapTemperature.OutdoorTemp) || !bearable.Includes(map.mapTemperature.SeasonalTemp) ? $"it is too hot or too cold here for {name}"
                : worker is IncidentWorker_RaidEnemy && GenDate.DaysPassedSinceSettle < faction.def.earliestRaidDays ? $"{name} does not raid before day {faction.def.earliestRaidDays:0}"
                : $"{name} can't come here now";
        }
        if (worker is not IncidentWorker_RaidEnemy || parms.points <= 0) return null; // The others work out for themselves how many people come.
        float least = faction.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat);
        if (least > mostPoints) return $"{name} sends nobody for less than {least:0} points, and this colony gets {mostPoints:0} at most";
        parms.points = Math.Max(parms.points, least);

        // The question the game asks itself before it picks one.
        var ways = DefDatabase<RaidStrategyDef>.AllDefs.Where(tactic => tactic.Worker.CanUseWith(parms, PawnGroupKindDefOf.Combat))
            .SelectMany(tactic => (tactic.arriveModes ?? []).Where(arrival => arrival.Worker.CanUseWith(parms)).Select(arrival => (tactic, arrival))).ToList();
        if (ways.Count == 0) return $"{name} has no way to attack here now";
        string wantedTactic = Json.Str(step, "tactic"), wantedArrival = Json.Str(step, "arrival");
        if (wantedTactic == "" && wantedArrival == "") return null;
        var fitting = ways.Where(way => (wantedTactic == "" || way.tactic.defName == wantedTactic) && (wantedArrival == "" || way.arrival.defName == wantedArrival)).ToList();
        if (fitting.Count == 0)
            return $"{name} can't attack like that now. Possible: {string.Join("; ", ways.GroupBy(way => way.tactic).Select(group => $"{group.Key.defName} with {string.Join(", ", group.Select(way => way.arrival.defName))}"))}";
        // Some never come by themselves with this few points, but the AI asked for it.
        (parms.raidStrategy, parms.raidArrivalMode) = fitting.RandomElementByWeight(way =>
            Mathf.Max(way.tactic.Worker.SelectionWeightForFaction(map, faction, parms.points) * way.arrival.Worker.GetSelectionWeight(parms), 0.001f));
        return null;
    }

    // The game hides the mechanoids from the player's list of factions, but they raid like the others.
    public static Faction Mechanoids => Faction.OfMechanoids is { HasName: true } mechs ? mechs : null;

    private static Faction Comer(IncidentDef incident, string name, out string problem)
    {
        problem = null;
        return incident.Worker is IncidentWorker_RaidEnemy && Mechanoids is { } mechs && ((string[])[mechs.Name, mechs.def.label, mechs.def.pawnsPlural]).Any(each => Text.Likeness(each, name) >= 0.8f)
            ? mechs : Colony.Faction(name, out problem);
    }

    private static float MostPoints(float normal) => Points(normal, new JsonObject { ["strength"] = 100 }, normal);

    // Whether this faction could come with this event now, if the AI wanted it.
    public static bool CanCome(IncidentDef incident, Faction faction, IIncidentTarget target)
    {
        var parms = StorytellerUtility.DefaultParmsNow(incident.category, target);
        parms.faction = faction;
        return WrongFaction(incident.Worker, faction) == null && Hindrance(incident.Worker, parms, new JsonObject(), MostPoints(parms.points)) == null;
    }

    private static void CheckWho(JsonObject step, IncidentDef incident, Check check)
    {
        string wanted = Json.Str(step, "faction");
        foreach (string field in (string[])["faction", "tactic", "arrival"]) if (Json.Str(step, field) == "") step.Remove(field);
        bool way = step["tactic"] != null || step["arrival"] != null;
        if (way && (wanted == "" || incident.Worker is not IncidentWorker_RaidEnemy)) { check.Fail("tactic and arrival are only for enemy raids with a faction"); return; }
        if (wanted == "") return;
        if (!Catalog.TakesFaction(incident))
        {
            check.Fail($"{incident.defName} never lets anyone choose who comes, so leave faction out. Events with a faction: {string.Join(", ", Catalog.Events.Where(Catalog.TakesFaction).Take(12).Select(def => def.defName))}");
            return;
        }
        var faction = Comer(incident, wanted, out string problem);
        if (faction == null) { check.Fail(problem); return; }
        step["faction"] = faction.Name;
        WayTo<RaidStrategyDef>(step, "tactic", check);
        WayTo<PawnsArrivalModeDef>(step, "arrival", check);

        problem = WrongFaction(incident.Worker, faction);
        if (problem != null && !faction.defeated && !(faction.def.permanentEnemy && incident.Worker is not IncidentWorker_RaidEnemy) && (!check.Soon || check.Swayed.Contains(faction.Name))) return; // It may have changed sides by then.
        var target = Colony.Place(Json.Str(step, "target"), check.Map);
        if (problem == null && check.Soon && target != null)
        {
            var parms = ParmsFor(incident, target, step, out float normal);
            parms.faction = faction;
            problem = Hindrance(incident.Worker, parms, step, MostPoints(normal));
        }
        if (problem == null) return;
        var others = Find.FactionManager.AllFactionsVisible.Where(other => other != faction && !other.IsPlayer && other.HasName && CanCome(incident, other, target ?? check.Map)).Take(6).Select(other => Text.Clean(other.Name, 40)).ToList();
        check.Fail($"{problem}. {(others.Count > 0 ? "Who could come now: " + string.Join(", ", others) : "No faction you can name could come now")}");
    }

    private static void WayTo<T>(JsonObject step, string field, Check check) where T : Def
    {
        string wanted = Json.Str(step, field);
        if (wanted == "") return;
        if (Colony.Match(wanted, DefDatabase<T>.AllDefs, out string hint) is { } found) step[field] = found.defName;
        else check.Fail($"\"{Text.Clean(wanted, 40)}\" is no {field} of a raid.{hint}");
    }

    // The factions whose opinion of the player these steps change, also those in choices.
    public static IEnumerable<string> Swayed(IEnumerable<JsonObject> steps) => steps.SelectMany(step => Json.Str(step, "do") == "goodwill" ? [Json.Str(step, "name")]
        : Swayed(Branches(step).Concat(Json.List(step, "choices").SelectMany(choice => Json.List(choice, "steps")))));
}
