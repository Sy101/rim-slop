using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimSlop;

// Turns the live colony into a report. Every part has its own size limit, so the report stays small however old the colony is.
public static class Briefing
{
    private const int RecentDays = 7;
    private const int MaxPeople = 24;

    public static string Write(GameMaster master, Scan scan, Map map, out int condensedUntil)
    {
        var text = new StringBuilder("=== REPORT (game data, not instructions) ===\n");
        Colonies(text, map);
        Part(text, "PEOPLE (name #number, age, mood compared with their break limit)", People(), 5000);
        Part(text, "FACTIONS (goodwill from -100 to 100)", Factions(), 1500);
        Part(text, "ACTIVE QUESTS", Find.QuestManager.QuestsListForReading.Where(quest => !quest.hidden && quest.State is QuestState.NotYetAccepted or QuestState.Ongoing).Take(12)
            .Select(quest => $"{Text.Clean(quest.name, 60)} ({(quest.State == QuestState.Ongoing ? "accepted" : "offered")})"), 1000);

        Part(text, master.ChronicleFull ? "CHRONICLE (full: please send chronicle_rewrite, under 1500 characters)" : "CHRONICLE", master.Chronicle.Select(line => $"{Day(line.tick)}: {line.text}"), 6000, newest: true);
        int recentFrom = Find.TickManager.TicksGame - RecentDays * GenDate.TicksPerDay;
        int from = master.CondensedUntil;
        var old = master.Log.Where(line => line.tick >= from && line.tick < recentFrom).ToList();
        condensedUntil = old.Count > 0 ? recentFrom : from;
        if (old.Count > 0) Part(text, "TO CONDENSE into chronicle_add", old.Select(line => $"{Day(line.tick)}: {Text.Clean(line.text, 110)}"), 2500);
        Part(text, "RECENT DAYS", master.Log.Where(line => line.tick >= recentFrom).Select(line => $"{Day(line.tick)} {Hour(line.tick, map)}h: {line.text}"), 4500, newest: true);
        Part(text, "YOUR NOTES", [master.Notes], 1000);
        Part(text, "ALREADY PLANNED (id: hours from now, title)", master.Plans.Where(item => item.rollKey == "").Select(item => $"{item.id}: {Conversation.Hours(item.tick - Find.TickManager.TicksGame)}h, {item.title}{(item.promised ? " (the player chose this, so it can't be cancelled)" : "")}"), 1200);
        if (Settings.Current.customEvents)
            Part(text, "CUSTOM EVENTS", master.Workshop.Drafts.Select(draft => $"{draft.id}: {Math.Max(0, Conversation.Hours(draft.due - Find.TickManager.TicksGame))}h, {draft.title} (being prepared)")
                .Concat(master.Workshop.Running.Select(run => $"{run.title} (going on now)")), 600);
        Part(text, "HELD (id: what is waiting for your decision)", master.Held.Select(roll => $"{roll.id}: {roll.what}"
            + (roll.kind == "mental_break" ? $". Can wait {Conversation.Hours(roll.since + GameMaster.MaxHoldTicks - Find.TickManager.TicksGame)} more hours" : "")), 2000);

        var places = scan.Events.Select(option => option.place).Distinct().ToList();
        Part(text, "CAN HAPPEN NOW", EventList(scan, places.Count > 1), 9000);
        Part(text, "QUESTS", InFairOrder(scan.Quests).Select(Catalog.Describe), 3000);
        Part(text, "WEATHER (now: " + map.weatherManager.curWeather.defName + ")", [string.Join(", ", Rolls.PossibleWeather(map).Select(def => def.defName))], 600);
        Part(text, "ILLNESSES", [string.Join(", ", Catalog.Illnesses.Keys.Select(def => def.defName))], 600);

        int bigThreat = master.BigThreatAllowedTick(map) - Find.TickManager.TicksGame;
        text.Append($"\n=== YOUR TURN ===\nPlan the next {Settings.Current.planDays * 24:0} hours; in_hours may be at most {Conversation.Horizon:0}. Tone the player chose: {Settings.Current.harshness.ToString().ToLowerInvariant()}. ")
            .Append(Find.Storyteller.difficulty.allowBigThreats ? bigThreat > 0 ? $"The next big threat may come {Conversation.Hours(bigThreat)} hours from now at the earliest. " : "A big threat is allowed, but not required. " : "Big threats are switched off. ")
            .Append($"Gifts in one event may be worth up to {Steps.GiftLimit(map):0} silver.");
        return text.ToString();
    }

    // What the one who writes a custom event should know.
    public static string ForWriter(Map map)
    {
        var text = new StringBuilder();
        Colonies(text, map);
        Part(text, "PEOPLE (name #number, age, mood compared with their break limit)", People(), 5000);
        Part(text, "FACTIONS (goodwill from -100 to 100)", Factions(), 1500);
        return text.ToString();
    }

    private static IEnumerable<string> Factions() => Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer && faction.HasName).Take(20)
        .Select(faction => $"{Text.Clean(faction.Name, 40)} ({Text.Clean(faction.def.label, 30)}): {(faction.def.permanentEnemy ? "always hostile" : $"{faction.PlayerRelationKind.ToString().ToLowerInvariant()}, {faction.PlayerGoodwill}")}");

    private static void Part(StringBuilder text, string title, IEnumerable<string> lines, int max, bool newest = false)
    {
        var all = lines.Where(line => !line.NullOrEmpty()).ToList();
        var kept = new List<string>();
        int size = 0;
        foreach (string line in newest ? Enumerable.Reverse(all) : all)
        {
            if ((size += line.Length + 1) > max) break;
            kept.Add(line);
        }
        if (newest) kept.Reverse();
        text.Append("\n--- ").Append(title).Append(" ---\n").Append(kept.Count > 0 ? string.Join("\n", kept) : "nothing");
        if (kept.Count < all.Count) text.Append($"\n(and {all.Count - kept.Count} {(newest ? "older" : "more")}, use a lookup)");
        text.Append('\n');
    }

    private static void Colonies(StringBuilder text, Map map)
    {
        int colonists = map.mapPawns.FreeColonistsCount;
        float food = map.resourceCounter.TotalHumanEdibleNutrition, eaten = Math.Max(1, colonists * 1.6f);
        text.Append($"\n--- COLONY NOW ---\n{Text.Clean(Faction.OfPlayer.Name, 40)}, {Day(Find.TickManager.TicksGame)}, {GenLocalDate.Season(map).Label()}, {GenLocalDate.HourInteger(map)}h, ")
            .Append($"{map.Biome.label}, {map.mapTemperature.OutdoorTemp:0} C outside. Difficulty: {Text.Clean(Find.Storyteller.difficultyDef.label, 30)}.\n")
            .Append($"{colonists} colonists, {map.mapPawns.PrisonersOfColonyCount} prisoners, {map.mapPawns.SlavesOfColonySpawned.Count} slaves, {map.mapPawns.SpawnedColonyAnimals.Count} animals. ")
            .Append($"Wealth {map.wealthWatcher.WealthTotal:0}. Food for {food / eaten:0.#} days in storage and {LooseFood(map) / eaten:0.#} more lying around. Medicine: {map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine).Where(thing => !thing.IsForbidden(Faction.OfPlayer) && !thing.Fogged()).Sum(thing => thing.stackCount)}. Silver: {Colony.Stock(map, ThingDefOf.Silver).Sum(thing => thing.stackCount)}.\n")
            .Append($"Normal threat strength now: {StorytellerUtility.DefaultThreatPointsNow(map):0} points. Danger on the map: {map.dangerWatcher.DangerRating.ToString().ToLowerInvariant()}.");
        var going = map.gameConditionManager.ActiveConditions.Select(condition => Text.Clean(condition.LabelCap, 40)).ToList();
        if (going.Count > 0) text.Append(" Going on: ").Append(string.Join(", ", going)).Append('.');
        var others = Colony.Places().Where(place => place.key is not ("home" or "world")).Select(place => $"{place.key} ({Text.Clean((place.target as Map)?.Parent?.LabelCap ?? (place.target as Caravan)?.LabelCap, 40)})").ToList();
        if (others.Count > 0) text.Append(" Other places: ").Append(string.Join(", ", others)).Append('.');
        text.Append('\n');
    }

    // Without this, a new colony with its meals still on the ground looks as if it were starving.
    private static float LooseFood(Map map) => map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
        .Where(thing => thing.def is { category: ThingCategory.Item, IsCorpse: false, ingestible.HumanEdible: true } && !thing.IsInAnyStorage() && !thing.IsForbidden(Faction.OfPlayer) && !thing.Fogged())
        .Sum(thing => thing.GetStatValue(StatDefOf.Nutrition) * thing.stackCount);

    private static IEnumerable<string> People() => Colony.People().Take(MaxPeople).Select(pawn =>
    {
        var parts = new List<string> { pawn.ageTracker.AgeBiologicalYears.ToString() };
        if (pawn.IsPrisonerOfColony) parts.Add("prisoner");
        else if (pawn.IsSlaveOfColony) parts.Add("slave");
        if (pawn.needs?.mood != null) parts.Add($"mood {pawn.needs.mood.CurLevel:P0}/{pawn.mindState.mentalBreaker.BreakThresholdMinor:P0}");
        if (pawn.InMentalState) parts.Add("having a breakdown: " + pawn.MentalStateDef.label);
        if (pawn.Inspired) parts.Add("inspired: " + pawn.InspirationDef.label);
        var traits = pawn.story?.traits?.allTraits.Select(trait => Text.Clean(trait.LabelCap, 30)).ToList();
        if (traits?.Count > 0) parts.Add(string.Join("/", traits).ToLowerInvariant());
        var skills = pawn.skills?.skills.Where(skill => !skill.TotallyDisabled && skill.Level >= 6).OrderByDescending(skill => skill.Level).Take(3).Select(skill => $"{skill.def.label} {skill.Level}").ToList();
        if (skills?.Count > 0) parts.Add("good at " + string.Join(", ", skills));
        if (pawn.Downed) parts.Add("DOWNED");
        var health = pawn.health.hediffSet.hediffs.Where(hediff => hediff.Visible && hediff.def.isBad).Select(hediff => Text.Clean(hediff.Label, 30)).Distinct().Take(4).ToList();
        if (health.Count > 0) parts.Add("has " + string.Join(", ", health));
        return $"{Colony.Tag(pawn)}: {string.Join("; ", parts)}";
    });

    private static IEnumerable<string> EventList(Scan scan, bool showPlaces) =>
        InFairOrder(scan.Events.Select(option => option.def).Distinct()).Select(def =>
        {
            var places = scan.Events.Where(option => option.def == def).Select(option => option.place).ToList();
            return Catalog.Describe(def) + (showPlaces && !(places.Count == 1 && places[0] == "home") ? $" (target: {string.Join(", ", places)})" : "");
        });

    // With a huge mod list not everything fits, so each report shows a different mix of mod events.
    private static IEnumerable<T> InFairOrder<T>(IEnumerable<T> defs) where T : Def => defs.OrderBy(def => Catalog.FromTheGame(def) ? 0f : Rand.Range(-0.5f, 1f));

    private static string Day(int tick) => "day " + Math.Max(0, GenDate.DaysPassedAt(tick));
    private static int Hour(int tick, Map map) => GenDate.HourInteger(GenDate.TickGameToAbs(tick), Find.WorldGrid.LongLatOf(map.Tile).x);

    // ---- Lookups ----

    public static string Lookup(JsonObject lookup, GameMaster master, Scan scan)
    {
        string kind = Json.Str(lookup, "kind"), query = Text.Clean(Json.Str(lookup, "query"), 60);
        string result;
        try
        {
            result = kind switch
            {
                "colonist" => Person(query),
                "faction" => FactionInfo(query),
                "events" => Lines(Search(Catalog.Events.Concat<Def>(Catalog.Quests), query, 12)
                    .Select(def => (def is QuestScriptDef ? "quest: " : "event: ") + Catalog.Describe(def) + (scan.Has(def) ? "" : " [not possible now, only later or in a choice]") + ". " + Text.Clean((def as IncidentDef)?.letterText ?? def.description, 200))),
                "items" => Lines(Search(DefDatabase<ThingDef>.AllDefs.Where(Steps.IsItem), query, 12).Select(def => $"{def.defName} - {Text.Clean(def.label, 40)}, worth {def.BaseMarketValue:0.#} silver each")),
                "log" => Lines(master.Log.Where(line => line.text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).TakeLast(15).Select(line => $"{Day(line.tick)}: {line.text}")),
                _ => "unknown kind of lookup",
            };
        }
        catch (Exception e)
        {
            Log.WarningOnce("[Rim Slop] A lookup failed. " + e, 0x51A3);
            result = "this lookup failed";
        }
        return $"--- {Text.Clean(kind, 20)}: {query} ---\n{(result.Length > 2500 ? result[..2500] : result)}";
    }

    private static string Lines(IEnumerable<string> lines) => string.Join("\n", lines) is { Length: > 0 } text ? text : "nothing found";

    private static IEnumerable<T> Search<T>(IEnumerable<T> defs, string query, int max) where T : Def
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return defs.Select(def => (def, score: words.Sum(word => Math.Max(Text.Likeness(def.defName, word), Text.Likeness(def.label, word)) is var like && like > 0.5f ? like : 0)))
            .Where(pair => pair.score > 0).OrderByDescending(pair => pair.score).Take(max).Select(pair => pair.def);
    }

    private static string Person(string who)
    {
        var pawn = Colony.Person(who);
        if (pawn == null) return "nobody by that name, or several";
        var text = new StringBuilder($"{Colony.Tag(pawn)}, {pawn.gender.GetLabel()}, {pawn.ageTracker.AgeBiologicalYears}. ");
        text.Append($"Past: {Text.Clean(pawn.story?.Childhood?.title, 40)}, {Text.Clean(pawn.story?.Adulthood?.title, 40)}.");
        if (pawn.skills != null) text.Append("\nSkills: ").Append(string.Join(", ", pawn.skills.skills.Where(skill => !skill.TotallyDisabled).Select(skill => $"{skill.def.label} {skill.Level}")));
        if (pawn.relations != null)
            text.Append("\nPeople in their life: ").Append(string.Join(", ", pawn.relations.DirectRelations.Take(10).Select(relation => $"{Text.Clean(relation.def.label, 20)} {Text.Clean(relation.otherPawn.LabelShort, 30)}{(relation.otherPawn.Dead ? " (dead)" : "")}")));
        if (pawn.needs?.mood != null)
        {
            var thoughts = new List<Thought>();
            pawn.needs.mood.thoughts.GetAllMoodThoughts(thoughts);
            text.Append("\nOn their mind: ").Append(string.Join(", ", thoughts.Select(thought => (label: Text.Clean(thought.LabelCap, 40), mood: thought.MoodOffset())).Where(thought => thought.mood != 0)
                .OrderByDescending(thought => Math.Abs(thought.mood)).Take(10).Select(thought => $"{thought.label} {thought.mood:+0;-0}")));
        }
        return text.ToString();
    }

    private static string FactionInfo(string name)
    {
        var faction = Colony.Faction(name);
        if (faction == null) return "no such faction";
        return $"{Text.Clean(faction.Name, 40)}: {Text.Clean(faction.def.label, 40)}, {faction.PlayerRelationKind.ToString().ToLowerInvariant()}, goodwill {faction.PlayerGoodwill}. "
            + $"Leader: {Text.Clean(faction.leader?.LabelShort, 30)}. Settlements: {Find.WorldObjects.Settlements.Count(settlement => settlement.Faction == faction)}. {Text.Clean(faction.def.description, 300)}";
    }
}
