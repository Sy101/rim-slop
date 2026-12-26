using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

// The building blocks for the world map: how factions stand with each other, their settlements and their camps.
// Hours may pass between the check and the run, so both ask the same Find... method, which looks everything up again and says what is in the way.
public static partial class Steps
{
    private const int MaxSettlementsNear = 12;
    private const int MaxCampsNear = 3;
    private const int LeastTiles = 7; // Below 5, the game makes the player pay goodwill for living too close.

    private static Outcome Tell(JsonObject step, LookTargets where, Faction about)
    {
        SendLetter(Json.Str(step, "title"), Json.Str(step, "text"), Tone(step), where, about);
        return Outcome.Done;
    }

    // ---- Relations ----

    // The goodwill that surely brings each relation about, whatever it was before.
    private static readonly Dictionary<string, (FactionRelationKind kind, int goodwill)> Relations = new()
    {
        ["hostile"] = (FactionRelationKind.Hostile, -80), ["neutral"] = (FactionRelationKind.Neutral, 0), ["ally"] = (FactionRelationKind.Ally, 80),
    };

    private static string FindRelation(JsonObject step, bool asItIs, out Faction one, out Faction other)
    {
        other = null;
        one = Colony.Faction(Json.Str(step, "name"), out string problem);
        if (one != null) other = Colony.Faction(Json.Str(step, "faction"), out problem);
        if (other == null) return problem;
        if (one == other) return "needs two different factions";
        if (!Relations.TryGetValue(Json.Str(step, "to"), out var wanted)) return "\"to\" must be hostile, neutral or ally";
        string both = $"{Text.Clean(one.Name, 40)} and {Text.Clean(other.Name, 40)}";
        if (!one.CanChangeGoodwillFor(other, wanted.goodwill)) return $"nothing can change how {both} stand with each other";
        return asItIs && one.RelationKindWith(other) == wanted.kind ? $"{both} already are {(wanted.kind == FactionRelationKind.Ally ? "allies" : Json.Str(step, "to"))}" : null;
    }

    private static void CheckRelations(JsonObject step, Check check)
    {
        Words(step, true, check);
        if (FindRelation(step, !check.WorldMoves, out var one, out var other) is { } problem) check.Fail(problem);
        else (step["name"], step["faction"]) = (one.Name, other.Name);
        check.WorldMoves = true;
    }

    private static Outcome RunRelations(JsonObject step, Scene scene)
    {
        if (FindRelation(step, true, out var one, out var other) is { } problem) return scene.Fail(problem);
        var (kind, goodwill) = Relations[Json.Str(step, "to")];
        one.TryAffectGoodwillWith(other, goodwill - one.GoodwillWith(other), canSendMessage: false, canSendHostilityLetter: false);
        // It can say yes without changing anything.
        return one.RelationKindWith(other) == kind ? Tell(step, null, one) : scene.Fail($"{Text.Clean(one.Name, 40)} and {Text.Clean(other.Name, 40)} did not change how they stand with each other");
    }

    // ---- Settlements ----

    // Whether these steps, as text, change what later ones may build on.
    public static bool MovesWorld(string steps) => steps.Contains("\"do\":\"relations\"") || steps.Contains("\"do\":\"settlement\"");

    private static string FindSettlement(JsonObject step, bool asItIs, Map map, out Settlement place, out Faction owner, out PlanetTile tile)
    {
        (place, owner, tile) = (null, null, PlanetTile.Invalid);
        string action = Json.Str(step, "action"), problem;
        if (action is not ("destroy" or "take" or "found")) return "action must be destroy, take or found";
        if (action != "found")
        {
            place = Colony.Settlement(Json.Str(step, "name"), map, out problem);
            if (place == null) return problem;
            if (WhyKeep(place) is { } why) return $"{Text.Clean(place.Name, 40)} has to stay as it is: {why}";
            tile = place.Tile;
        }
        if (action == "destroy") return null;
        owner = Colony.Faction(Json.Str(step, "faction"), out problem);
        if (owner == null) return problem;
        if (asItIs && owner == place?.Faction) return $"{Text.Clean(place.Name, 40)} already belongs to {Text.Clean(owner.Name, 40)}";
        if (owner.defeated || owner.temporary || !Settles(owner.def)) return $"{Text.Clean(owner.Name, 40)} has no settlements on the ground";
        if (action == "take") return null;
        string name = Text.Plain(Json.Str(step, "name"));
        if (name != "" && Find.WorldObjects.Settlements.Any(other => Text.Plain(other.Name) == name)) return $"there already is a settlement called \"{Text.Clean(Json.Str(step, "name"), 40)}\"";
        if (Colony.Nearest(map, Colony.Settlements).Count(near => near.tiles <= Colony.NearTiles) >= MaxSettlementsNear) return "there are enough settlements near the colony already";
        return FreeTile(map, out tile) ? null : "there is no free place near the colony";
    }

    // The player would lose something, or the faction its last home.
    private static string WhyKeep(Settlement place) =>
        place.HasMap ? "something is going on there right now"
        : place.GetComponent<TradeRequestComp>() is { ActiveRequest: true } ? "it is waiting for goods it asked for"
        : Find.QuestManager.QuestsListForReading.Any(quest => !quest.Historical && quest.QuestLookTargets.Any(target => target.Tile == place.Tile)) ? "a quest needs it"
        : Find.WorldObjects.TravellingTransporters.Any(pods => pods.destinationTile == place.Tile) ? "transport pods are on their way there"
        : Find.WorldObjects.Caravans.Any(caravan => caravan.IsPlayerControlled && caravan.pather.Moving && caravan.pather.Destination == place.Tile) ? "the player's caravan is on its way there"
        : !Find.WorldObjects.Settlements.Any(other => other != place && other.Faction == place.Faction) ? "it is the last one its faction has" : null;

    // The game's own rule for who gets settlements on the ground when it makes a world. Some factions live only in orbit.
    private static bool Settles(FactionDef def) => def.settlementGenerationWeight > 0
        && !def.layerBlacklist.NotNullAndContains(Find.WorldGrid.Surface.Def) && (def.layerWhitelist.NullOrEmpty() || def.layerWhitelist.Contains(Find.WorldGrid.Surface.Def));

    private static bool FreeTile(Map map, out PlanetTile tile)
    {
        tile = PlanetTile.Invalid;
        var ground = Colony.Ground(map);
        if (!ground.Valid) return false;
        var homes = Find.WorldObjects.Settlements.Where(place => place.Faction == Faction.OfPlayer && place.Tile.Layer == ground.Layer).Select(place => place.Tile).Append(ground).ToList();
        return TileFinder.TryFindNewSiteTile(out tile, ground, LeastTiles, Colony.NearTiles, selectLandmarkChance: 0, validator: free => !Find.WorldObjects.AnyWorldObjectAt(free)
            && TileFinder.IsValidTileForNewSettlement(free) && homes.All(home => Find.WorldGrid.ApproxDistanceInTiles(home, free) >= LeastTiles));
    }

    private static void CheckSettlement(JsonObject step, Check check)
    {
        Words(step, true, check);
        bool asItIs = !check.WorldMoves;
        check.WorldMoves = true;
        if (FindSettlement(step, asItIs, check.Map, out var place, out var owner, out _) is { } problem) { check.Fail(problem); return; }
        step["name"] = place?.Name ?? Text.Clean(Json.Str(step, "name"), 40);
        if (owner != null) step["faction"] = owner.Name;
        CheckRare(check, Rare.Settlement);
    }

    private static Outcome RunSettlement(JsonObject step, Scene scene)
    {
        if (FindSettlement(step, true, scene.Map, out var place, out var owner, out var tile) is { } problem) return scene.Fail(problem);
        // The check has put its exact name in the step. If it is gone by now, one with a similar name must not take its place.
        if (place != null && place.Name != Json.Str(step, "name")) return scene.Fail($"{Text.Clean(Json.Str(step, "name"), 40)} is no longer there");
        scene.Master.lastSettlementTick = Find.TickManager.TicksGame;
        place?.Destroy();
        if (owner == null)
        {
            var ruins = WorldObjectMaker.MakeWorldObject(tile.LayerDef.DestroyedSettlementWorldObjectDef);
            ruins.Tile = tile;
            ruins.SetFaction(place.Faction);
            Find.WorldObjects.Add(ruins);
            return Tell(step, ruins, place.Faction);
        }
        // A new one also when it is taken: with only the owner changed, the old icon and the old trader's goods would stay.
        var home = SettleUtility.AddNewHome(tile, owner);
        string name = Json.Str(step, "name");
        if (name != "") home.Name = name; // Otherwise the game's own idea of one.
        return Tell(step, home, owner);
    }

    // ---- Camps ----

    // What we call it, or null if it is another kind of place.
    private static string CampKind(SitePartDef def) =>
        def.defName == "BanditCamp" ? "bandit camp" : def.defName == "Outpost" ? "outpost" : typeof(SitePartWorker_WorkSite).IsAssignableFrom(def.workerClass) ? "work site" : null;

    private static string FindCamp(JsonObject step, Map map, out Faction owner, out SitePartDef part, out PlanetTile tile)
    {
        (part, tile) = (null, PlanetTile.Invalid);
        string kind = Json.Str(step, "kind");
        // The rules ask for "faction". CheckCamp moves it to "name", where saved plans have it.
        owner = Colony.Faction(Json.Str(step, "faction") is { Length: > 0 } named ? named : Json.Str(step, "name"), out string problem);
        if (owner == null) return problem;
        if (kind is not ("bandit camp" or "outpost" or "work site")) return "kind must be bandit camp, outpost or work site";
        var faction = owner;
        // Without people for a settlement, the camp would be empty.
        bool sendsPeople = faction.def.canGenerateQuestSites && !faction.temporary && faction.def.pawnGroupMakers?.Any(maker => maker.kindDef == PawnGroupKindDefOf.Settlement) == true;
        var possible = DefDatabase<SitePartDef>.AllDefs.Where(def => sendsPeople && CampKind(def) != null && def.FactionCanOwn(faction)).ToList();
        var parts = possible.Where(def => CampKind(def) == kind).ToList();
        if (parts.Count == 0)
            return $"{Text.Clean(owner.Name, 40)} can't have a {kind}" + (possible.Count > 0 ? ", only: " + string.Join(", ", possible.Select(CampKind).Distinct()) : " or any other camp")
                + (DefDatabase<SitePartDef>.AllDefs.Any(def => CampKind(def) == kind) ? "" : $". This game has no {kind}s at all");
        if (Colony.Nearest(map, Find.WorldObjects.Sites).Count(near => near.tiles <= Colony.NearTiles && near.place.parts.Any(each => CampKind(each.def) != null)) >= MaxCampsNear)
            return $"there are {MaxCampsNear} camps near the colony already";
        // Work sites need the right land: hills to mine, trees to fell.
        for (int i = 0; i < 20 && part == null; i++)
        {
            if (!FreeTile(map, out var free)) return "there is no free place near the colony";
            tile = free;
            part = parts.Where(def => def.Worker is not SitePartWorker_WorkSite work || work.CanSpawnOn(free)).RandomElementWithFallback();
        }
        return part == null ? $"the land near the colony does not suit a {kind}" : null;
    }

    private static void CheckCamp(JsonObject step, Check check)
    {
        Words(step, true, check);
        Strength(step);
        Range(step, check, "hours", 72, 720, 360);
        if (FindCamp(step, check.Map, out var owner, out _, out _) is { } problem) { check.Fail(problem); return; }
        step["name"] = owner.Name;
        step.Remove("faction"); // Or the report would name the owner twice.
    }

    private static Outcome RunCamp(JsonObject step, Scene scene)
    {
        if (FindCamp(step, scene.Map, out var owner, out var part, out var tile) is { } problem) return scene.Fail(problem);
        var site = SiteMaker.MakeSite(part, tile, owner, threatPoints: Points(StorytellerUtility.DefaultSiteThreatPointsNow(), step, part.minThreatPoints));
        site.GetComponent<TimeoutComp>().StartTimeout(Hours(Json.Num(step, "hours") ?? 360));
        Find.WorldObjects.Add(site);
        return Tell(step, site, owner);
    }
}
