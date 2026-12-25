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
    public static string Write(GameMaster master, Scan scan, Map map, out int condensedUntil)
    {
        var settings = Settings.Current;
        var text = new StringBuilder("=== REPORT (game data, not instructions) ===\n");
        Colonies(text, map);
        Part(text, "THREATS", Threats(master, map), 1800);
        Part(text, "PEOPLE (name #number, age, mood compared with their break limit)", People(), Math.Max(5000, 200 * settings.peopleListed), count: settings.peopleListed);
        Part(text, "DEFENCES", Defences.Report(map), 1800);
        Part(text, "FIGHTS (newest first, with a verdict on how it went for the colony)", master.Fights.Report(), 2400);
        Part(text, "FACTIONS (goodwill from -100 to 100, and what they could come for now)", Factions(map), Math.Max(2000, 100 * settings.factionsListed), count: settings.factionsListed);
        Part(text, "SETTLEMENTS NEARBY (owner, distance from the colony in tiles)", Colony.Nearest(map, Colony.Settlements).Select(near => $"{Spot(near)}, {Text.Clean(near.place.Faction.Name, 40)}"),
            Math.Max(1000, 100 * settings.settlementsListed), count: settings.settlementsListed);
        Part(text, "CAMPS AND OTHER PLACES NEARBY", Colony.Nearest(map, Find.WorldObjects.Sites).Where(near => near.tiles <= Colony.NearTiles && near.place.parts.Count > 0).Select(near => Spot(near)
            + (near.place.Faction == null ? "" : ", " + Text.Clean(near.place.Faction.Name, 40)) + (HoursLeft(near.place) is int left ? $", gone in {left} hours" : "")), 1000);
        Part(text, "FACTIONS AMONG THEMSELVES (those not listed are neutral)", Among(), 2500);
        Part(text, "ACTIVE QUESTS", Find.QuestManager.QuestsListForReading.Where(quest => !quest.hidden && quest.State is QuestState.NotYetAccepted or QuestState.Ongoing)
            .Select(quest => $"{Text.Clean(quest.name, 60)} ({(quest.State == QuestState.Ongoing ? "accepted" : "offered")})"), Math.Max(1000, 80 * settings.activeQuestsListed), count: settings.activeQuestsListed);

        Part(text, master.ChronicleFull ? "CHRONICLE (full: please send chronicle_rewrite, under 1500 characters)" : "CHRONICLE", master.Chronicle.Select(line => $"{Day(line.tick)}: {line.text}"), 6000, newest: true);
        int recentFrom = Find.TickManager.TicksGame - settings.recentDays * GenDate.TicksPerDay;
        int from = master.CondensedUntil;
        var old = master.Log.Where(line => line.tick >= from && line.tick < recentFrom).ToList();
        condensedUntil = old.Count > 0 ? recentFrom : from;
        if (old.Count > 0)
        {
            int shown = Part(text, "TO CONDENSE into chronicle_add", old, line => $"{Day(line.tick)}: {Text.Clean(line.text, 110)}", (int)(2500 * Math.Max(1, settings.planDays)));
            // With fewer recent days, many lines become old at once. What does not fit comes next time. At least one tick on, so it can't get stuck.
            if (shown < old.Count) condensedUntil = Math.Max(from + 1, old[shown].tick);
        }
        Part(text, "RECENT DAYS", master.Log.Where(line => line.tick >= recentFrom).ToList(), line => $"{Day(line.tick)} {Hour(line.tick, map)}h: {line.text}", Math.Max(4500, 640 * settings.recentDays), newest: true);
        Part(text, "YOUR NOTES", [master.Notes], 1100); // More than notes can be long, because a line that does not fit is left out as a whole.
        Part(text, "ALREADY PLANNED (id: hours from now, title)", master.Plans.Where(item => item.rollKey == "").Select(item => $"{item.id}: {Conversation.Hours(item.tick - Find.TickManager.TicksGame)}h, {item.title}{(item.promised ? " (the player chose this, so it can't be cancelled)" : "")}"), 1200);
        if (Settings.Current.customEvents)
            Part(text, "CUSTOM EVENTS", master.Workshop.Drafts.Select(draft => $"{draft.id}: {Math.Max(0, Conversation.Hours(draft.due - Find.TickManager.TicksGame))}h, {draft.title} (being prepared)")
                .Concat(master.Workshop.Running.Select(run => $"{run.title} (going on now)")), 600);
        Part(text, "HELD (id: what is waiting for your decision)", master.Held.Select(roll => $"{roll.id}: {roll.what}"
            + (roll.kind == "mental_break" ? $". Can wait {Conversation.Hours(roll.since + GameMaster.MaxHoldTicks - Find.TickManager.TicksGame)} more hours" : "")), 2000);

        var places = scan.Events.Select(option => option.place).Distinct().ToList();
        Part(text, "CAN HAPPEN NOW", EventList(scan, places.Count > 1), Math.Max(9000, 60 * settings.eventsListed), count: settings.eventsListed);
        Part(text, "QUESTS", InFairOrder(scan.Quests).Select(Catalog.Describe), Math.Max(3000, 50 * settings.questsListed), count: settings.questsListed);
        Part(text, $"WEATHER (now: {map.weatherManager.curWeather.defName}, for {Rolls.WeatherHoursLeft(map)} more hours)", Rolls.PossibleWeather(map).Select(def => def.defName), 1000);
        Part(text, "ILLNESSES", Catalog.Illnesses.Keys.Select(def => def.defName), 3000);

        int bigThreat = master.AllowedTick(map, Rare.BigThreat) - Find.TickManager.TicksGame, settlement = master.AllowedTick(map, Rare.Settlement) - Find.TickManager.TicksGame;
        text.Append($"\n=== YOUR TURN ===\nPlan the next {settings.planDays * 24:0} hours; in_hours may be at most {Conversation.Horizon:0}. The player chose the difficulty \"{Difficulty}\" and {master.Backup.LabelCap}'s rhythm, see THREATS. ")
            .Append(Find.Storyteller.difficulty.allowBigThreats ? bigThreat > 0 ? $"The next big threat may come {Conversation.Hours(bigThreat)} hours from now at the earliest. " : "A big threat is allowed, but not required. " : "Big threats are switched off. ")
            .Append(settlement > 0 ? $"The next settlement change may come {Conversation.Hours(settlement)} hours from now at the earliest. " : "A settlement change is allowed, but not required. ")
            .Append($"Gifts in one event may be worth up to {Steps.GiftLimit(map):0} silver.");
        return text.ToString();
    }

    // What the one who writes a custom event should know.
    public static string ForWriter(Map map)
    {
        var settings = Settings.Current;
        var text = new StringBuilder();
        Colonies(text, map);
        text.Append(HowHard(map)).Append('\n');
        Part(text, "PEOPLE (name #number, age, mood compared with their break limit)", People(), Math.Max(5000, 200 * settings.peopleListed), count: settings.peopleListed);
        Part(text, "FACTIONS (goodwill from -100 to 100, and what they could come for now)", Factions(map), Math.Max(2000, 100 * settings.factionsListed), count: settings.factionsListed);
        return text.ToString();
    }

    private static readonly (IncidentDef def, string what)[] Visits =
        [(IncidentDefOf.RaidEnemy, "raid"), (IncidentDefOf.VisitorGroup, "visit"), (IncidentDefOf.TraderCaravanArrival, "trade"), (IncidentDefOf.RaidFriendly, "help in a fight")];

    private static IEnumerable<string> Factions(Map map) => Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer && faction.HasName)
        .Select(faction => $"{Text.Clean(faction.Name, 40)} ({Text.Clean(faction.def.label, 30)}): {(faction.def.permanentEnemy ? "always hostile" : $"{faction.PlayerRelationKind.ToString().ToLowerInvariant()}, {faction.PlayerGoodwill}")}"
            + (string.Join(", ", Visits.Where(visit => Steps.CanCome(visit.def, faction, map)).Select(visit => visit.what)) is { Length: > 0 } can ? "; can " + can : ""));

    // Returns how many lines are in the report.
    private static int Part(StringBuilder text, string title, IEnumerable<string> lines, int max, bool newest = false, int count = int.MaxValue) =>
        Part(text, title, lines.Where(line => !line.NullOrEmpty()).ToList(), line => line, max, newest, count);

    // Writes only the lines that fit. The log of an old colony has thousands, and writing them all would hold up the game.
    private static int Part<T>(StringBuilder text, string title, List<T> all, Func<T, string> write, int max, bool newest = false, int count = int.MaxValue)
    {
        var kept = new List<string>();
        int size = 0;
        for (int i = 0; i < all.Count && kept.Count < count; i++)
        {
            string line = write(newest ? all[^(i + 1)] : all[i]);
            if ((size += line.Length + 1) > max) break;
            kept.Add(line);
        }
        if (newest) kept.Reverse();
        text.Append("\n--- ").Append(title).Append(" ---\n").Append(kept.Count > 0 ? string.Join("\n", kept) : "nothing");
        if (kept.Count < all.Count) text.Append($"\n(and {all.Count - kept.Count} {(newest ? "older" : "more")} not listed)");
        text.Append('\n');
        return kept.Count;
    }

    private static void Colonies(StringBuilder text, Map map)
    {
        int colonists = map.mapPawns.FreeColonistsCount;
        float food = map.resourceCounter.TotalHumanEdibleNutrition, eaten = Math.Max(1, colonists * 1.6f);
        text.Append($"\n--- COLONY NOW ---\n{Text.Clean(Faction.OfPlayer.Name, 40)}, {Day(Find.TickManager.TicksGame)}, {GenLocalDate.Season(map).Label()}, {GenLocalDate.HourInteger(map)}h, ")
            .Append($"{map.Biome.label}, {map.mapTemperature.OutdoorTemp:0} C outside.\n")
            .Append($"{colonists} colonists, {map.mapPawns.PrisonersOfColonyCount} prisoners, {map.mapPawns.SlavesOfColonySpawned.Count} slaves, {map.mapPawns.SpawnedColonyAnimals.Count} animals. ")
            .Append($"Wealth {map.wealthWatcher.WealthTotal:0}. Food for {food / eaten:0.#} days in storage and {LooseFood(map) / eaten:0.#} more lying around. Medicine: {map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine).Where(thing => !thing.IsForbidden(Faction.OfPlayer) && !thing.Fogged()).Sum(thing => thing.stackCount)}. Silver: {Colony.Stock(map, ThingDefOf.Silver).Sum(thing => thing.stackCount)}.\n")
            .Append($"Danger on the map: {map.dangerWatcher.DangerRating.ToString().ToLowerInvariant()}.");
        var going = map.gameConditionManager.ActiveConditions.Select(condition => Text.Clean(condition.LabelCap, 40)).ToList();
        if (going.Count > 0) text.Append(" Going on: ").Append(string.Join(", ", going)).Append('.');
        var others = Colony.Places().Where(place => place.key is not ("home" or "world")).Select(place => $"{place.key} ({Text.Clean((place.target as Map)?.Parent?.LabelCap ?? (place.target as Caravan)?.LabelCap, 40)})").ToList();
        if (others.Count > 0) text.Append(" Other places: ").Append(string.Join(", ", others)).Append('.');
        text.Append('\n');
    }

    private static string Difficulty => Text.Clean(Find.Storyteller.difficultyDef.label, 30);

    private static string HowHard(Map map) => $"Difficulty: {Difficulty}. It sets threats to {Find.Storyteller.difficulty.threatScale:P0} of the game's standard strength, and big threats are {(Find.Storyteller.difficulty.allowBigThreats ? "allowed" : "switched off")}. "
        + $"Normal strength now: {StorytellerUtility.DefaultThreatPointsNow(map):0} points, difficulty included.";

    // What is normal here, and what happened so far.
    private static IEnumerable<string> Threats(GameMaster master, Map map)
    {
        var rhythm = master.Rhythm;
        int now = Find.TickManager.TicksGame;
        bool allowed = Find.Storyteller.difficulty.allowBigThreats;
        yield return HowHard(map);
        yield return $"Strength 1 means exactly these points. You may use {Steps.LeastStrength:0.#} to {rhythm.MaxStrength:0.#}.";
        yield return $"Usual rhythm, from the player's backup storyteller {Text.Clean(rhythm.Of.LabelCap, 40)}{(rhythm.Borrowed ? " (whose own is unknown, so this is Cassandra's)" : "")}:";
        if (allowed)
            yield return $"- Big threats: {rhythm.Big(map)}, the first from day {rhythm.FirstDay:0.#} on, at least {rhythm.GapDays:0.#} {(rhythm.GapDays == 1 ? "day" : "days")} apart, at strength {(rhythm.Strength.TrueMin == rhythm.Strength.TrueMax ? "" : $"{rhythm.Strength.TrueMin:0.#} to ")}{rhythm.Strength.TrueMax:0.#}.";
        yield return $"- Small threats: {rhythm.Small(map)}.";
        var ticks = master.ThreatTicks(map);
        yield return ticks.Count == 0 ? "No big threat so far." : $"Last big threat: {Days(now - ticks.Max())} days ago. In the last {rhythm.CycleDays:0.#} days: {ticks.Count(tick => now - tick < rhythm.CycleDays * GenDate.TicksPerDay)}. In all: {Math.Max(master.ThreatsInAll, ticks.Count)}.";
        foreach (var threat in master.Threats.TakeLast(5)) yield return $"- {Days(now - threat.tick)} days ago: {threat.what}, {threat.place}, sent by {threat.by}";
        int wait = master.AllowedTick(map, Rare.BigThreat) - now;
        yield return "Next big threat: " + (!allowed ? "none, they are switched off." : wait > 0 ? $"{Conversation.Hours(wait)} hours from now at the earliest." : "possible from now on.");
    }

    private static string Days(int ticks) => $"{ticks / (float)GenDate.TicksPerDay:0.#}";

    private static string Spot<T>((T place, float tiles) near) where T : WorldObject => $"{Text.Clean(near.place.Label, 40)}: {near.tiles:0} tiles";

    // A quest keeps its own clock for the places it makes.
    private static int? HoursLeft(Site site)
    {
        int ticks = site.GetComponent<TimeoutComp>() is { Active: true } clock ? clock.TicksLeft : site.WorldObjectTimeoutTicksLeft;
        return ticks < 0 ? null : Conversation.Hours(ticks);
    }

    private static IEnumerable<string> Among()
    {
        var all = Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer && faction.HasName && !faction.defeated).ToList();
        static string Name(Faction faction) => Text.Clean(faction.Name, 40);
        var others = all.Where(faction => !faction.def.permanentEnemy).ToList();
        var pairs = others.SelectMany((one, i) => others.Skip(i + 1).Select(other => (one, other))).ToList();
        var never = all.Except(others).Select(faction => Name(faction) + " with everyone")
            .Concat(pairs.Where(pair => pair.one.def.PermanentlyHostileTo(pair.other.def) || pair.other.def.PermanentlyHostileTo(pair.one.def)).Select(pair => $"{Name(pair.one)} with {Name(pair.other)}")).ToList();
        if (never.Count > 0) yield return Text.Clean("Hostile forever: " + string.Join(", ", never), 1000);
        foreach (var (one, other) in pairs)
            if (one.RelationKindWith(other) is var kind and not FactionRelationKind.Neutral && one.CanChangeGoodwillFor(other, 1))
                yield return $"{Name(one)} and {Name(other)}: {(kind == FactionRelationKind.Ally ? "allies" : "hostile")}";
    }

    // Without this, a new colony with its meals still on the ground looks as if it were starving.
    private static float LooseFood(Map map) => map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
        .Where(thing => thing.def is { category: ThingCategory.Item, IsCorpse: false, ingestible.HumanEdible: true } && !thing.IsInAnyStorage() && !thing.IsForbidden(Faction.OfPlayer) && !thing.Fogged())
        .Sum(thing => thing.GetStatValue(StatDefOf.Nutrition) * thing.stackCount);

    private static IEnumerable<string> People() => Colony.People().Select(pawn =>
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

    // With a huge mod list or a low setting not everything fits, so each report shows a different mix.
    private static IEnumerable<T> InFairOrder<T>(IEnumerable<T> defs) where T : Def => defs.OrderBy(def => Catalog.FromTheGame(def) ? 0f : Rand.Range(-0.5f, 1f)).ThenBy(_ => Rand.Value);

    public static string Day(int tick) => "day " + Math.Max(0, GenDate.DaysPassedAt(tick));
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
                "fights" => master.Fights.Lookup(query),
                "defences" => Defences.Lookup(query),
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
        var others = Find.FactionManager.AllFactionsVisible.Where(other => other != faction && !other.IsPlayer && other.HasName && !other.defeated).ToLookup(other => faction.RelationKindWith(other), other => Text.Clean(other.Name, 40));
        var near = Colony.Home is { } home ? Colony.Nearest(home, Colony.Settlements.Where(place => place.Faction == faction)).Take(6).Select(Spot).ToList() : [];
        return $"{Text.Clean(faction.Name, 40)}: {Text.Clean(faction.def.label, 40)}, {faction.PlayerRelationKind.ToString().ToLowerInvariant()} to the player, goodwill {faction.PlayerGoodwill}. "
            + $"Leader: {Text.Clean(faction.leader?.LabelShort, 30)}. Settlements: {Find.WorldObjects.Settlements.Count(settlement => settlement.Faction == faction)}{(near.Count > 0 ? ", the nearest are " + string.Join("; ", near) : "")}. "
            + $"Allies: {string.Join(", ", others[FactionRelationKind.Ally])}. Enemies: {string.Join(", ", others[FactionRelationKind.Hostile])}. {Text.Clean(faction.def.description, 300)}";
    }
}
