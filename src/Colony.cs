using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

// Finds people and places in the live game. Game thread only.
public static class Colony
{
    public static Map Home =>
        Find.Maps.Where(map => map.IsPlayerHome).OrderByDescending(map => map.mapPawns.FreeColonistsSpawnedCount).FirstOrDefault()
        ?? Find.Maps.Where(map => !map.IsPocketMap && map.mapPawns.FreeColonistsSpawnedCount > 0).FirstOrDefault();

    // The colony with this id. If it is gone, or its people moved on and left the map behind, the main one takes its place, as for -1.
    public static Map HomeOf(int mapId) => Find.Maps.Find(map => map.uniqueID == mapId && Lived(map)) ?? Home;

    private static bool Lived(Map map) => map.IsPlayerHome || (!map.IsPocketMap && map.mapPawns.FreeColonistsSpawnedCount > 0);

    // As seen from this colony, or from the main one.
    public static List<(string key, IIncidentTarget target)> Places(Map home = null)
    {
        home ??= Home;
        var places = new List<(string, IIncidentTarget)>();
        if (home != null) places.Add(("home", home));
        places.AddRange(Find.Maps.Where(map => map != home && !map.IsPocketMap && (map.IsPlayerHome || map.mapPawns.FreeColonistsSpawnedCount > 0))
            .Take(2).Select(map => ("map" + map.uniqueID, (IIncidentTarget)map)));
        places.AddRange(Find.WorldObjects.Caravans.Where(caravan => caravan.IsPlayerControlled)
            .Take(2).Select(caravan => ("caravan" + caravan.ID, (IIncidentTarget)caravan)));
        places.Add(("world", Find.World));
        return places;
    }

    // "home" is the colony the plan was made for. A map keeps its key when it becomes the main one.
    public static IIncidentTarget Place(string key, Map home) =>
        Find.Maps.Find(map => key == "map" + map.uniqueID && Lived(map)) ?? Places(home).FirstOrDefault(place => place.key == key).target;

    public static List<Pawn> People() =>
        PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists
            .Concat(Find.Maps.SelectMany(map => map.mapPawns.PrisonersOfColony).Where(pawn => !pawn.guest.Released)).Where(pawn => pawn.RaceProps.Humanlike).Distinct().ToList();

    // Those who stay with the colony without being part of it: rescued strangers and visitors in its beds. The AI can write about them, but steps need People.
    public static List<Pawn> Guests() => Find.Maps.SelectMany(map => map.mapPawns.AllPawns)
        .Where(pawn => pawn.RaceProps.Humanlike && !pawn.Dead && pawn.HostFaction == RimWorld.Faction.OfPlayer && !pawn.IsPrisoner && !pawn.IsColonist).ToList();

    // Whose dice we take over: our own colonists, slaves and prisoners.
    public static bool IsOurs(Pawn pawn) =>
        pawn != null && pawn.Spawned && !pawn.Dead && pawn.RaceProps.Humanlike && (pawn.IsColonist || pawn.IsPrisonerOfColony);

    public static string Tag(Pawn pawn) => $"{Text.Clean(pawn.LabelShort, 30)} #{pawn.thingIDNumber}";

    // The AI tells people apart by #number, which means nothing to the player: their name stays, or takes its place. Any other number with a # is left alone.
    public static string ForPlayer(string text) => Regex.Replace(text, @" ?(?:[(（]#(?<id>\d+)[)）]|#(?<id>\d+))", match =>
    {
        string tag = "#" + match.Groups["id"].Value, before = text[..match.Index];
        var people = People();
        people.AddRange(Guests());
        var pawn = people.Concat(AllKnown).FirstOrDefault(pawn => pawn != null && "#" + pawn.thingIDNumber == tag);
        string name = pawn == null ? "" : Text.Clean(pawn.LabelShort, 30);
        // Those in a grave are not in the game's lists, but the chronicle has them.
        var names = pawn != null ? Regex.Split(pawn.Name?.ToStringFull ?? "", @"\W+").Append(name)
            : GameMaster.Current?.Chronicle.Where(line => line.lasting).SelectMany(line => Regex.Matches(line.text, $@"\w+(?= {tag}(?!\d))")).Select(found => found.Value) ?? [];
        if (names.Any(each => Text.EndsWithName(before, each))) return "";
        // Only our own people, because somebody far away may have a low number, such as the one of "room #5".
        return !people.Contains(pawn) ? match.Value : match.Value[0] == ' ' ? " " + name : name;
    });

    // Everybody the game still has, the dead too.
    private static IEnumerable<Pawn> AllKnown => PawnsFinder.All_AliveOrDead
        .Concat(Find.Maps.SelectMany(map => map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse)).OfType<Corpse>().Select(corpse => corpse.InnerPawn));

    // For reading only: also people the AI can't make anything happen to. A name can fit several, then those nearest to the colony count.
    public static List<Pawn> Anyone(string who)
    {
        if (Regex.Match(who, @"#(\d+)\s*$") is { Success: true } match)
            return People().Concat(AllKnown).Where(pawn => pawn != null && pawn.thingIDNumber.ToString() == match.Groups[1].Value).Take(1).ToList();
        string plain = Text.Plain(who);
        if (plain == "") return [];
        IEnumerable<Pawn>[] circles =
        [
            People(), Find.Maps.SelectMany(map => map.mapPawns.AllPawns), Find.FactionManager.AllFactionsVisible.Select(faction => faction.leader),
            AllKnown.Where(pawn => pawn?.relations?.RelatedToAnyoneOrAnyoneRelatedToMe == true), AllKnown,
        ];
        return circles.Select(circle => circle.Where(pawn => pawn != null && IsCalled(pawn, plain)).Distinct().ToList()).FirstOrDefault(found => found.Count > 0) ?? [];
    }

    private static bool IsCalled(Pawn pawn, string plain) => Text.IsPlain(pawn.LabelShort, plain) || (pawn.Name != null && Text.IsPlain(pawn.Name.ToStringFull, plain))
        || (pawn.Name is NameTriple name && (Text.IsPlain(name.First, plain) || Text.IsPlain(name.Last, plain) || Text.IsPlain(name.First + name.Last, plain)));

    // Accepts "#123", "Name #123" or a name that only one person has.
    public static Pawn Person(string who)
    {
        var people = People();
        int hash = who.LastIndexOf('#');
        if (hash >= 0 && int.TryParse(who[(hash + 1)..].Trim(), out int id)) return people.Find(pawn => pawn.thingIDNumber == id);
        var named = people.Where(pawn => Text.Plain(pawn.LabelShort) == Text.Plain(who)).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    public static Faction Faction(string name) => name == "" ? null :
        Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer && faction.HasName)
            .OrderByDescending(faction => Text.Likeness(faction.Name, name)).FirstOrDefault(faction => Text.Likeness(faction.Name, name) >= 0.8f);

    // The same, or what is wrong with the name.
    public static Faction Faction(string name, out string problem)
    {
        var found = Faction(name);
        problem = found != null ? null
            : Text.Likeness(RimWorld.Faction.OfPlayer.Name, name) >= 0.8f ? "that is the player's own faction. What others think of the player only changes with goodwill"
            : $"no faction is called \"{Text.Clean(name, 40)}\".{Alike(name, Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer && faction.HasName).Select(faction => faction.Name))}";
        return found;
    }

    // The most alike ones first. The rest keep their order.
    private static string Alike(string name, IEnumerable<string> names)
    {
        string found = string.Join(", ", names.OrderByDescending(each => Text.Likeness(each, name) is var like && like > 0.3f ? like : 0).Take(5).Select(each => Text.Clean(each, 40)));
        return found == "" ? "" : $" Did you mean: {found}?";
    }

    // ---- The world map ----

    public const int NearTiles = 27; // As far as the game itself puts places for the player to visit.

    // Where distances start: the colony, or the land below it if it is in space. Can be invalid, if there is no land.
    public static PlanetTile Ground(Map home) => Find.WorldGrid.Surface.GetClosestTile_NewTemp(home.Tile);

    // Those on the ground, with their distance. Empty if there is no land below the colony.
    public static List<(T place, float tiles)> Nearest<T>(Map home, IEnumerable<T> places) where T : WorldObject
    {
        var ground = Ground(home);
        return !ground.Valid ? [] : places.Where(place => place.Tile.Valid && place.Tile.Layer == ground.Layer)
            .Select(place => (place, tiles: Find.WorldGrid.ApproxDistanceInTiles(ground, place.Tile))).OrderBy(near => near.tiles).ToList();
    }

    // Other factions' settlements on the ground. A new list, so the world may change meanwhile.
    public static List<Settlement> Settlements => Find.WorldObjects.Settlements
        .Where(place => place.Faction is { IsPlayer: false, Hidden: false, temporary: false, HasName: true } && place.HasName && place.Tile.Layer == Find.WorldGrid.Surface).ToList();

    public static Settlement Settlement(string name, Map home, out string problem)
    {
        var all = Settlements;
        float best = all.Select(place => Text.Likeness(place.Name, name)).Append(0.8f).Max();
        var found = all.Where(place => Text.Likeness(place.Name, name) >= best).ToList();
        problem = found.Count == 1 ? null : $"{(found.Count > 1 ? "several settlements are" : "no other faction's settlement on the ground is")} called \"{Text.Clean(name, 40)}\"."
            + Alike(name, Nearest(home, all).Select(near => near.place.Name));
        return found.Count == 1 ? found[0] : null;
    }

    // Best mood break the game itself would allow right now, or None when the mood is fine.
    public static MentalBreakIntensity MoodAllows(Pawn pawn)
    {
        var breaker = pawn.mindState?.mentalBreaker;
        if (breaker == null || pawn.needs?.mood == null) return MentalBreakIntensity.None;
        return breaker.CurMood < breaker.BreakThresholdExtreme ? MentalBreakIntensity.Extreme
            : breaker.CurMood < breaker.BreakThresholdMajor ? MentalBreakIntensity.Major
            : breaker.CurMood < breaker.BreakThresholdMinor ? MentalBreakIntensity.Minor : MentalBreakIntensity.None;
    }

    // The name a player knows. Some of the game's own entries have none, then a related one or the internal name has to do.
    public static string NameOf(Def def, Def related = null) =>
        Text.Clean(!def.label.NullOrEmpty() ? def.label : !(related?.label).NullOrEmpty() ? related.label : GenText.SplitCamelCase(def.defName), 40);

    public static IEnumerable<Thing> Stock(Map map, ThingDef def) =>
        map.listerThings.ThingsOfDef(def).Where(thing => thing.Spawned && !thing.IsForbidden(RimWorld.Faction.OfPlayer) && !thing.Position.Fogged(map));

    // The best match for a name the AI used, by exact name or label. Otherwise null and a few suggestions.
    public static T Match<T>(string name, IEnumerable<T> pool, out string hint) where T : Def
    {
        hint = "";
        var all = pool.ToList();
        string plain = Text.Plain(name);
        var found = plain == "" ? null : all.Find(def => Text.IsPlain(def.defName, plain)) ?? all.Find(def => Text.IsPlain(def.label, plain));
        if (found != null) return found;
        var near = all.Select(def => (def, like: System.Math.Max(Text.Likeness(def.defName, name), Text.Likeness(def.label, name))))
            .Where(pair => pair.like > 0.3f).OrderByDescending(pair => pair.like).Take(5).Select(pair => pair.def.defName).ToList();
        hint = near.Count > 0 ? " Did you mean: " + string.Join(", ", near) + "?" : "";
        return null;
    }
}
