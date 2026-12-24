using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimSlop;

// Reads the live colony. Every part has a fixed size limit, so the briefing does not grow with the colony.
public static class Colony
{
    private const int MaxColonists = 14;

    public static Map Map =>
        Find.Maps.Where(map => map.IsPlayerHome).MaxByWithFallback(map => map.mapPawns.FreeColonistsSpawnedCount)
        ?? Find.Maps.Where(map => map.mapPawns.FreeColonistsSpawnedCount > 0).MaxByWithFallback(map => map.mapPawns.FreeColonistsSpawnedCount);

    public static IIncidentTarget Target => (IIncidentTarget)Map ?? Find.WorldObjects.Caravans.FirstOrDefault(caravan => caravan.IsPlayerControlled);

    public static IEnumerable<Pawn> Colonists => PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists_NoSuspended;

    public static Pawn FindColonist(string name) => string.IsNullOrWhiteSpace(name) ? null
        : Colonists.FirstOrDefault(pawn => Same(Name(pawn), name)) ?? Colonists.FirstOrDefault(pawn => Same(pawn.Name?.ToStringFull, name));

    public static Faction FindFaction(string name) => string.IsNullOrWhiteSpace(name) ? null
        : Factions.FirstOrDefault(faction => Same(Clean.Plain(faction.Name, 60), name));

    private static IEnumerable<Faction> Factions => Find.FactionManager.AllFactionsVisibleInViewOrder.Where(faction => !faction.IsPlayer);

    private static bool Same(string a, string b) => string.Equals(a, b?.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string Name(Pawn pawn) => Clean.Plain(pawn.LabelShort, 40);

    public static string Now()
    {
        var text = new StringBuilder();
        var map = Map;
        var difficulty = Find.Storyteller.difficulty;
        text.AppendLine($"Day {GenDate.DaysPassedSinceSettle}, difficulty {Find.Storyteller.difficultyDef.label} (threat scale {difficulty.threatScale:0.##}, big threats {(difficulty.allowBigThreats ? "allowed" : "off")})");
        if (map != null)
        {
            var place = Find.WorldGrid.LongLatOf(map.Tile);
            float food = map.resourceCounter.TotalHumanEdibleNutrition / Math.Max(1f, map.mapPawns.FreeColonistsAndPrisonersSpawnedCount * 1.6f);
            text.AppendLine($"{GenDate.HourOfDay(Find.TickManager.TicksAbs, place.x)}h, {GenLocalDate.Season(map).LabelCap()}, {map.Biome.label}, {map.mapTemperature.OutdoorTemp:0}C, weather {map.weatherManager.curWeather.label}");
            text.AppendLine($"Wealth {map.wealthWatcher.WealthTotal:0}. In storage: silver {map.resourceCounter.Silver}, food for about {food:0.#} days, medicine {map.resourceCounter.GetCountIn(ThingRequestGroup.Medicine)} (things lying elsewhere are not counted, so a new colony has more than this)");
            text.AppendLine($"Danger now: {map.dangerWatcher.DangerRating}, hostiles on the map: {map.mapPawns.AllPawnsSpawned.Count(p => p.HostileTo(Faction.OfPlayer) && !p.Downed && !p.IsPrisoner)}, normal event strength {StorytellerUtility.DefaultThreatPointsNow(map):0} points");
            int lastBig = map.storyState.LastThreatBigTick;
            text.AppendLine(lastBig > 0 ? $"Last big threat {(Find.TickManager.TicksGame - lastBig) / 60000f:0.#} days ago" : "No big threat so far");
            var conditions = map.gameConditionManager.ActiveConditions.Select(c => c.def.label).ToList();
            if (conditions.Count > 0) text.AppendLine($"Active conditions: {conditions.Take(8).ToCommaList()}");
            int animals = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Count(p => p.IsAnimal);
            text.AppendLine($"Prisoners {map.mapPawns.PrisonersOfColonySpawnedCount}, slaves {map.mapPawns.SlavesOfColonySpawned.Count}, tame animals {animals}");
        }
        else text.AppendLine("No home map right now: the colonists are travelling.");

        var colonists = Colonists.ToList();
        text.AppendLine($"Colonists ({colonists.Count}):");
        foreach (var pawn in colonists.Take(MaxColonists)) text.AppendLine("- " + Short(pawn));
        if (colonists.Count > MaxColonists) text.AppendLine($"- and {colonists.Count - MaxColonists} more: {colonists.Skip(MaxColonists).Take(30).Select(Name).ToCommaList()}");
        text.AppendLine("Factions: " + Factions.Take(14).Select(f => $"{Clean.Plain(f.Name, 60)} ({f.PlayerRelationKind}{(f.HasGoodwill ? $" {f.PlayerGoodwill}" : "")})").ToCommaList());
        var quests = Find.QuestManager.QuestsListForReading.Where(q => !q.hidden && !q.Historical).Take(8).Select(q => $"{Clean.Plain(q.name, 50)} ({q.State})").ToList();
        if (quests.Count > 0) text.AppendLine("Quests: " + quests.ToCommaList());
        return text.ToString();
    }

    private static string Short(Pawn pawn)
    {
        string mood = pawn.needs?.mood is { } need ? $"mood {need.CurLevelPercentage:P0}" : "no mood";
        string state = pawn.MentalStateDef != null ? $", {pawn.MentalStateDef.label}" : pawn.Inspiration != null ? $", {pawn.Inspiration.def.label}" : "";
        string health = pawn.Downed ? ", downed" : "";
        var ills = pawn.health.hediffSet.hediffs.Where(h => h.Visible && h.def.isBad).Select(h => h.def.label).Distinct().Take(3).ToList();
        var skills = pawn.skills?.skills.Where(s => !s.TotallyDisabled).OrderByDescending(s => s.Level).Take(2).Select(s => $"{s.def.label} {s.Level}") ?? [];
        var traits = pawn.story?.traits.allTraits.Take(3).Select(t => Clean.Plain(t.Label, 25)) ?? [];
        return $"{Name(pawn)}, {pawn.ageTracker.AgeBiologicalYears}, {pawn.gender}: {mood}{state}{health}, health {pawn.health.summaryHealth.SummaryHealthPercent:P0}"
            + (ills.Count > 0 ? $" ({ills.ToCommaList()})" : "") + $"; {skills.ToCommaList()}; {traits.ToCommaList()}";
    }

    // Answers one lookup from the live game.
    public static string Lookup(string kind, string query, Catalog catalog, Memory memory)
    {
        switch (kind)
        {
            case "colonist":
                return FindColonist(query) is { } pawn ? Details(pawn) : "No colonist with that name.";
            case "faction":
                return FindFaction(query) is { } faction
                    ? $"{Clean.Plain(faction.Name, 60)}: {faction.def.label}, {faction.PlayerRelationKind}, goodwill {(faction.HasGoodwill ? faction.PlayerGoodwill : 0)}, leader {(faction.leader != null ? Name(faction.leader) : "none")}. {Clean.Plain(faction.def.description, 400)}"
                    : "No faction with that name.";
            case "events":
                return catalog.Describe(query, 40);
            case "items":
                var items = DefDatabase<ThingDef>.AllDefs.Where(def => Recipe.CanGive(def) && (def.label ?? "").Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Take(25).Select(def => $"{def.defName} ({def.label}, worth {def.BaseMarketValue:0.#} each)").ToList();
                return items.Count > 0 ? items.ToCommaList() : "No item with that name.";
            case "history":
                return memory.Search(query);
            default:
                return "Unknown lookup.";
        }
    }

    private static string Details(Pawn pawn)
    {
        var text = new StringBuilder(Short(pawn));
        text.AppendLine();
        if (pawn.story != null)
            text.AppendLine($"Childhood: {Clean.Plain(pawn.story.Childhood?.title, 60)}. Adulthood: {Clean.Plain(pawn.story.Adulthood?.title, 60)}.");
        if (pawn.skills != null)
            text.AppendLine("Skills: " + pawn.skills.skills.Select(s => $"{s.def.label} {(s.TotallyDisabled ? "-" : s.Level.ToString())}").ToCommaList());
        if (pawn.relations != null)
        {
            text.AppendLine("Relations: " + pawn.relations.DirectRelations.Take(8).Select(r => $"{r.def.label} {Name(r.otherPawn)}{(r.otherPawn.Dead ? " (dead)" : "")}").ToCommaList());
            text.AppendLine("Opinions: " + Colonists.Where(other => other != pawn).Take(12).Select(other => $"{Name(other)} {pawn.relations.OpinionOf(other)}").ToCommaList());
        }
        if (pawn.needs?.mood != null)
        {
            var thoughts = new List<Thought>();
            pawn.needs.mood.thoughts.GetAllMoodThoughts(thoughts);
            text.AppendLine("On their mind: " + thoughts.OrderByDescending(t => Math.Abs(t.MoodOffset())).Take(8).Select(t => $"{Clean.Plain(t.LabelCap, 50)} ({t.MoodOffset():+0;-0})").ToCommaList());
        }
        return text.ToString();
    }
}
