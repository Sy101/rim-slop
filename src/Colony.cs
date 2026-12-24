using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimSlopA;

// Finds people and places in the live game. Game thread only.
public static class Colony
{
    public static Map Home =>
        Find.Maps.Where(map => map.IsPlayerHome).OrderByDescending(map => map.mapPawns.FreeColonistsSpawnedCount).FirstOrDefault()
        ?? Find.Maps.Where(map => !map.IsPocketMap && map.mapPawns.FreeColonistsSpawnedCount > 0).FirstOrDefault();

    public static List<(string key, IIncidentTarget target)> Places()
    {
        var home = Home;
        var places = new List<(string, IIncidentTarget)>();
        if (home != null) places.Add(("home", home));
        places.AddRange(Find.Maps.Where(map => map != home && !map.IsPocketMap && (map.IsPlayerHome || map.mapPawns.FreeColonistsSpawnedCount > 0))
            .Take(2).Select(map => ("map" + map.uniqueID, (IIncidentTarget)map)));
        places.AddRange(Find.WorldObjects.Caravans.Where(caravan => caravan.IsPlayerControlled)
            .Take(2).Select(caravan => ("caravan" + caravan.ID, (IIncidentTarget)caravan)));
        places.Add(("world", Find.World));
        return places;
    }

    public static IIncidentTarget Place(string key) => Places().FirstOrDefault(place => place.key == key).target;

    public static List<Pawn> People() =>
        PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists
            .Concat(Find.Maps.SelectMany(map => map.mapPawns.PrisonersOfColony)).Where(pawn => pawn.RaceProps.Humanlike).Distinct().ToList();

    // Whose dice we take over: our own colonists, slaves and prisoners.
    public static bool IsOurs(Pawn pawn) =>
        pawn != null && pawn.Spawned && !pawn.Dead && pawn.RaceProps.Humanlike && (pawn.IsColonist || pawn.IsPrisonerOfColony);

    public static string Tag(Pawn pawn) => $"{Text.Clean(pawn.LabelShort, 30)} #{pawn.thingIDNumber}";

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
        var found = plain == "" ? null : all.Find(def => Text.Plain(def.defName) == plain) ?? all.Find(def => Text.Plain(def.label) == plain);
        if (found != null) return found;
        var near = all.Select(def => (def, like: System.Math.Max(Text.Likeness(def.defName, name), Text.Likeness(def.label, name))))
            .Where(pair => pair.like > 0.3f).OrderByDescending(pair => pair.like).Take(5).Select(pair => pair.def.defName).ToList();
        hint = near.Count > 0 ? " Did you mean: " + string.Join(", ", near) + "?" : "";
        return null;
    }
}
