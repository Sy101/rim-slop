using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Unwritten;

public enum Fate { Fighting, Downed, Killed, Captured, Fled, Left, Calmed }

public enum Harm { Hurt, Downed, Killed, Kidnapped, LeftBehind }

public enum Verdict { Easy, Costly, Narrow, Lost }

// One attacker. Kept until it is clear what became of them, at most a day after the fight.
public class Foe : IExposable
{
    public int id;
    public string group = ""; // "The Red Hand (pirate gang)", or what they are if they have no name.
    public string kind = "";
    public string weapon = ""; // Empty for those who carry none, such as animals.
    public float power;
    public bool minor; // An animal or one of our own people. A single one is no fight worth telling.
    public Fate fate;
    public bool fleeing;
    public bool fell; // Went down at least once.
    public Pawn pawn; // Not saved, because a link to somebody who is gone for good breaks. Found again by id.

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref group, "group", "");
        Scribe_Values.Look(ref kind, "kind", "");
        Scribe_Values.Look(ref weapon, "weapon", "");
        Scribe_Values.Look(ref power, "power");
        Scribe_Values.Look(ref minor, "minor");
        Scribe_Values.Look(ref fate, "fate");
        Scribe_Values.Look(ref fleeing, "fleeing");
        Scribe_Values.Look(ref fell, "fell");
    }
}

// What a fight did to one of ours.
public class Loss : IExposable
{
    public int id;
    public string name = "";
    public Harm harm;
    public bool person;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref name, "name", "");
        Scribe_Values.Look(ref harm, "harm");
        Scribe_Values.Look(ref person, "person");
    }
}

// An attack the game announced. Waits here until its people are seen fighting, because some land, dig or sleep first.
public class Arrival : IExposable
{
    public int tick;
    public int mapId; // -1 if the map is only being made, as for a caravan.
    public int factionId; // -1 if the event names none.
    public string how = "";
    public float points;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref mapId, "mapId");
        Scribe_Values.Look(ref factionId, "factionId");
        Scribe_Values.Look(ref how, "how", "");
        Scribe_Values.Look(ref points, "points");
    }
}

public class Fight : IExposable
{
    public int mapId;
    public string place = "";
    public bool home;
    public int start, lastDanger;
    public bool over;
    public float points;
    public List<string> arrivals = [];
    public List<Foe> foes = []; // Null once everything about them is in the three texts below.
    public List<Loss> own = [];
    public string attackers = "", kinds = "", fates = "";
    public int had, least = int.MaxValue; // Most and fewest of ours who were able to fight.
    public int buildings, turrets;
    public float worth, wealth; // Of the lost buildings, and of the whole colony.

    public void ExposeData()
    {
        Scribe_Values.Look(ref mapId, "mapId");
        Scribe_Values.Look(ref place, "place", "");
        Scribe_Values.Look(ref home, "home");
        Scribe_Values.Look(ref start, "start");
        Scribe_Values.Look(ref lastDanger, "lastDanger");
        Scribe_Values.Look(ref over, "over");
        Scribe_Values.Look(ref points, "points");
        Scribe_Collections.Look(ref arrivals, "arrivals", LookMode.Value);
        Scribe_Collections.Look(ref foes, "foes", LookMode.Deep);
        Scribe_Collections.Look(ref own, "own", LookMode.Deep);
        Scribe_Values.Look(ref attackers, "attackers", "");
        Scribe_Values.Look(ref kinds, "kinds", "");
        Scribe_Values.Look(ref fates, "fates", "");
        Scribe_Values.Look(ref had, "had");
        Scribe_Values.Look(ref least, "least", int.MaxValue);
        Scribe_Values.Look(ref buildings, "buildings");
        Scribe_Values.Look(ref turrets, "turrets");
        Scribe_Values.Look(ref worth, "worth");
        Scribe_Values.Look(ref wealth, "wealth");
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        arrivals ??= [];
        own = own?.Where(loss => loss != null).ToList() ?? [];
        foes?.RemoveAll(foe => foe == null);
        if (foes == null && attackers == "") foes = [];
    }

    private int People(params Harm[] harms) => own.Count(loss => loss.person && harms.Contains(loss.harm));
    private int Gone => People(Harm.Killed, Harm.Kidnapped, Harm.LeftBehind);

    public Verdict Verdict => Judge(had, Gone, People(Harm.Downed), least, wealth > 0 ? worth / wealth : 0);

    // From the numbers alone: those who were able to fight at the start, who is gone, who went down, the fewest still standing, and the share of the wealth in lost buildings.
    public static Verdict Judge(int had, int gone, int downed, int least, float share)
    {
        int struck = gone + downed;
        if (struck > 0 && (least == 0 || gone * 2 >= had)) return Verdict.Lost;
        if (struck > 0 && (least * 3 <= had || gone * 4 >= had)) return Verdict.Narrow;
        return gone > 0 || downed > 0 && downed * 3 >= had || share >= 0.05f ? Verdict.Costly : Verdict.Easy;
    }

    // A mad squirrel, a hunted deer that turns, or somebody who runs amok and hurts nobody.
    public bool Small => foes != null && buildings == 0 && own.All(loss => loss.harm == Harm.Hurt) && foes.All(foe => foe.minor) && foes.Sum(foe => foe.power) < (foes.Count == 1 ? 250 : 100);

    // ---- In words ----

    public string Attackers => foes == null ? attackers : foes.Count == 0 ? "unknown attackers" : string.Join(" and ", foes.GroupBy(foe => foe.group).OrderByDescending(group => group.Count()).Take(3).Select(group =>
        $"{group.Count()} {(group.Key.StartsWith("of ") ? group.Key : Defences.Plural(group.Key, group.Count()))}: {Defences.Grouped(group.Select(foe => foe.weapon == "" ? foe.kind : foe.weapon), 4)}"));

    public string Kinds => foes == null ? kinds : Defences.Grouped(foes.Select(foe => foe.kind), 8);

    public string Fates => foes == null ? fates : string.Join(", ", foes.GroupBy(foe => foe.fate).OrderBy(group => group.Key == Fate.Fighting ? 99 : (int)group.Key).Select(group => $"{group.Count()} " + group.Key switch
    {
        Fate.Fighting => over ? "still there" : "still fighting",
        Fate.Left => "left",
        Fate.Calmed => "gave up or calmed down",
        var fate => fate.ToString().ToLowerInvariant(),
    }));

    private string Names(Harm harm, string what, int most) => own.Where(loss => loss.person && loss.harm == harm).Select(loss => loss.name).ToList() is { Count: > 0 } names
        ? $"{string.Join(", ", names.Take(most))}{(names.Count > most ? $" and {names.Count - most} others" : "")} {what}" : "";

    private string Ours(bool names)
    {
        int most = names ? 12 : 3, downed = People(Harm.Downed), hurt = People(Harm.Hurt), others = own.Count(loss => !loss.person);
        var parts = new[] { Names(Harm.Killed, "killed", most), Names(Harm.Kidnapped, "kidnapped", most), Names(Harm.LeftBehind, "left behind", most),
            names ? Names(Harm.Downed, "downed", most) : downed > 0 ? $"{downed} downed" : "", names ? Names(Harm.Hurt, "hurt", most) : hurt > 0 ? $"{hurt} hurt" : "",
            others == 0 ? "" : $"{others} animals or mechs killed" }.Where(part => part != "").ToList();
        return parts.Count == 0 ? "nobody harmed" : string.Join(", ", parts);
    }

    private string Buildings => buildings == 0 ? "" : $" Buildings lost: {buildings}{(turrets > 0 ? $" ({turrets} turrets)" : "")}, worth {worth:0}.";
    private string How => arrivals.Count == 0 ? "" : $" Came by {string.Join("; then ", arrivals.Take(3))}{(arrivals.Count > 3 ? $"; then {arrivals.Count - 3} more" : "")}{(points > 0 ? $"; {points:0} points" : "")}.";
    private string Lasted => (lastDanger - start) / (float)GenDate.TicksPerHour is var hours && hours < 1 ? "under an hour" : $"{hours:0} hours";

    // The log keeps only the first part of an old line, so what counts most comes first.
    public string Summary => $"Fight {place}, {Verdict.ToString().ToLowerInvariant()}. Ours: {Ours(false)}. Against {Attackers}. {Fates}.";

    public string Line => over
        ? $"{Briefing.Day(start)}, {place}, {Verdict.ToString().ToLowerInvariant()}: {Attackers}.{How} Enemies: {Fates}. Ours: {Ours(false)}.{Buildings} Lasted {Lasted}."
        : $"GOING ON NOW {place}, for {Lasted}: {Attackers}.{How} Enemies so far: {Fates}. Ours: {Ours(false)}.{Buildings}";

    public string Detail => $"{(over ? Briefing.Day(start) : "GOING ON NOW")}, {place}, {Verdict.ToString().ToLowerInvariant()}{(over ? "" : " so far")}: {Attackers}. Kinds: {Kinds}.{How} Enemies: {Fates}. Ours: {Ours(true)}. "
        + $"Able to fight: {had} at most, {Math.Min(had, least)} at the worst moment.{Buildings} Lasted {Lasted}.";

    // Everything about the attackers is known, so only the words are kept.
    public void Settle()
    {
        (attackers, kinds, fates) = (Attackers, Kinds, Fates);
        foes = null;
    }
}

// Writes down how fights go. Looks every 250 ticks, and only at the lists the game already keeps of who is a danger. Saved with the colony.
public class Fights : IExposable
{
    private const int QuietTicks = 750; // After this long without danger a fight is over, if nobody is left to run away.
    private const int LongestWait = 2000; // Shorter than the wait before the next plan, so that plan knows how it ended.
    private const int Kept = 40, Listed = 5, MostFoes = 400;

    private List<Fight> fights = [];
    private List<Arrival> arrivals = [];
    private List<int> older = []; // How many fell out of the list, for each verdict.

    private static int Now => Find.TickManager.TicksGame;
    public IReadOnlyList<Fight> All => fights;

    // The game's own rule for what makes a map dangerous: it leaves out those who sleep, flee or only guard their place.
    private static readonly Func<IAttackTarget, bool> IsDanger = AccessTools.Method(typeof(DangerWatcher), "AffectsStoryDanger") is { } rule
        ? AccessTools.MethodDelegate<Func<IAttackTarget, bool>>(rule) : target => GenHostility.IsActiveThreatToPlayer(target);

    public void ExposeData()
    {
        Scribe_Collections.Look(ref fights, "fights", LookMode.Deep);
        Scribe_Collections.Look(ref arrivals, "arrivals", LookMode.Deep);
        Scribe_Collections.Look(ref older, "older", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        fights = fights?.Where(fight => fight != null).ToList() ?? [];
        arrivals = arrivals?.Where(arrival => arrival != null).ToList() ?? [];
        older ??= [];
    }

    private Fight Open(Map map) => fights.Find(fight => !fight.over && fight.mapId == map.uniqueID);

    // ---- Watching ----

    public void Look(GameMaster master)
    {
        foreach (var map in Find.Maps)
        {
            var attackers = Attackers(map);
            if (attackers.Count == 0) continue;
            var fight = Open(map) ?? Begin(map);
            fight.lastDanger = Now;
            foreach (var pawn in attackers) Add(fight, pawn);
        }
        if (!fights.Any(fight => fight.foes != null)) return;
        foreach (var fight in fights.Where(fight => fight.foes != null).ToList())
        {
            var map = Find.Maps.Find(map => map.uniqueID == fight.mapId);
            Update(fight, map);
            if (fight.over)
            {
                // A day is enough to capture somebody or let them bleed to death.
                if (map == null || Now - fight.lastDanger > GenDate.TicksPerDay || !fight.foes.Any(foe => foe.fate is Fate.Downed or Fate.Fighting)) fight.Settle();
                continue;
            }
            int quiet = Now - fight.lastDanger;
            if (map != null && (quiet < QuietTicks || quiet < LongestWait && fight.foes.Any(foe => foe.fate == Fate.Fighting))) continue;
            End(master, fight, map);
        }
    }

    private List<Pawn> Attackers(Map map)
    {
        var found = new List<Pawn>();
        if (!map.IsPlayerHome && map.mapPawns.FreeColonistsSpawnedCount == 0) return found;
        // The game doesn't count prisoners as a danger, not even when they break out.
        foreach (var lord in map.lordManager.lords)
            if (lord.LordJob is LordJob_PrisonBreak) found.AddRange(lord.ownedPawns.Where(pawn => !pawn.Downed));
        if (map.dangerWatcher.DangerRating != StoryDanger.None)
            foreach (var target in map.attackTargetsCache.TargetsHostileToColony)
                if (target.Thing is Pawn pawn && IsDanger(target)) found.Add(pawn);
        // Those who were left lying after a fight and get up again are no new one.
        if (found.Count > 0) found.RemoveAll(pawn => fights.Any(fight => fight.over && fight.foes?.Any(foe => foe.id == pawn.thingIDNumber && foe.fell && Undecided(foe)) == true));
        return found;
    }

    private Fight Begin(Map map)
    {
        var fight = new Fight
        {
            mapId = map.uniqueID, start = Now, lastDanger = Now, home = map.IsPlayerHome,
            place = map.IsPlayerHome ? Find.Maps.Count(other => other.IsPlayerHome) > 1 ? "at " + Text.Clean(map.Parent?.LabelCap, 40) : "at home"
                : map.Parent is CaravansBattlefield or Camp ? "at a caravan's camp" : "away at " + Text.Clean(map.Parent?.LabelCap, 40),
        };
        fights.Add(fight);
        return fight;
    }

    private Foe Add(Fight fight, Pawn pawn)
    {
        if (fight.foes.Find(foe => foe.id == pawn.thingIDNumber) is { } known) return known;
        var (group, minor, armed) = Kind(pawn);
        var foe = new Foe { id = pawn.thingIDNumber, group = group, minor = minor, kind = Text.Clean(pawn.kindDef.label, 30), weapon = armed ? Defences.Weapon(pawn) : "", power = Math.Max(0, pawn.kindDef.combatPower), pawn = pawn };
        if (fight.foes.Count < MostFoes) fight.foes.Add(foe); // More than that would only make the save bigger.
        int faction = pawn.Faction?.loadID ?? -1;
        var arrival = arrivals.Find(arrival => (arrival.mapId == fight.mapId || arrival.mapId == -1 && !fight.home) && (arrival.factionId == -1 ? Now - arrival.tick < 5000 : arrival.factionId == faction && Now - arrival.tick < 5 * GenDate.TicksPerDay));
        if (arrival != null)
        {
            arrivals.Remove(arrival);
            fight.arrivals.Add(arrival.how);
            fight.points += arrival.points;
        }
        return foe;
    }

    private static (string group, bool minor, bool armed) Kind(Pawn pawn)
    {
        if (PrisonBreakUtility.IsPrisonBreaking(pawn)) return ("of our prisoners breaking out", false, true);
        if (pawn.Faction == Faction.OfPlayer) return SlaveRebellionUtility.IsRebelling(pawn) ? ("of our slaves in revolt", false, true) : pawn.RaceProps.Humanlike ? ("of our own in a breakdown", true, true) : ("of our animals or mechs gone wild", true, false);
        if (pawn.RaceProps.IsMechanoid) return ("mechanoid", false, false);
        if (pawn.RaceProps.Insect) return ("insect", pawn.Faction == null, false);
        if (pawn.IsEntity || pawn.IsMutant) return ("inhuman creature", false, false);
        if (pawn.Faction is { } faction) return ($"of {Text.Clean(faction.Name, 40)} ({Text.Clean(faction.def.label, 30)})", false, pawn.RaceProps.Humanlike);
        return pawn.RaceProps.Humanlike ? ("stranger", false, true) : ("wild animal", true, false);
    }

    private static void Update(Fight fight, Map map)
    {
        foreach (var foe in fight.foes)
        {
            if (!Undecided(foe)) continue;
            foe.pawn ??= map?.mapPawns.AllPawns.Find(pawn => pawn.thingIDNumber == foe.id); // Once after loading.
            foe.fate = FateOf(foe, map);
        }
        if (fight.over || map == null) return;
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
            if (pawn.mindState?.lastHarmTick >= fight.start && !fight.foes.Any(foe => foe.id == pawn.thingIDNumber)) Hit(fight, pawn, Harm.Hurt);
        Count(fight, map, null);
    }

    private static bool Undecided(Foe foe) => foe.fate is Fate.Fighting or Fate.Downed or Fate.Calmed;

    private static Fate FateOf(Foe foe, Map map)
    {
        if (map == null && foe.fate == Fate.Downed) return Fate.Downed; // They stay behind as they are.
        if (foe.pawn is not { } pawn || map == null) return foe.fleeing ? Fate.Fled : Fate.Left;
        if (pawn.Dead) return Fate.Killed;
        if (pawn.IsPrisonerOfColony && !PrisonBreakUtility.IsPrisonBreaking(pawn)) return Fate.Captured;
        if (pawn.MapHeld != map) return foe.fleeing ? Fate.Fled : Fate.Left;
        if (pawn.Downed)
        {
            foe.fell = true;
            return Fate.Downed;
        }
        foe.fleeing = pawn.MentalStateDef == MentalStateDefOf.PanicFlee;
        return pawn.HostileTo(Faction.OfPlayer) ? Fate.Fighting : Fate.Calmed;
    }

    private static void Count(Fight fight, Map map, Pawn except)
    {
        int standing = 0;
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned) if (pawn != except && Defences.WhyNot(pawn) == null) standing++;
        (fight.had, fight.least) = (Math.Max(fight.had, standing), Math.Min(fight.least, standing));
    }

    private void End(GameMaster master, Fight fight, Map map)
    {
        fight.over = true;
        if (fight.Small) { fights.Remove(fight); return; }
        if (fight.worth > 0 && map != null) fight.wealth = map.wealthWatcher.WealthTotal;
        master.Record(fight.Summary, told: true);
        while (fights.Count > Kept && fights.Find(old => old.over) is { } oldest)
        {
            while (older.Count <= (int)oldest.Verdict) older.Add(0);
            older[(int)oldest.Verdict]++;
            fights.Remove(oldest);
        }
    }

    // ---- What the game tells us ----

    public void Arrived(IncidentDef def, IncidentParms parms)
    {
        if (def.category != IncidentCategoryDefOf.ThreatBig && def.category != IncidentCategoryDefOf.ThreatSmall) return;
        static string Words(Def what) => GenText.SplitCamelCase(what.defName).ToLowerInvariant();
        arrivals.Add(new Arrival
        {
            tick = Now, mapId = (parms.target as Map)?.uniqueID ?? -1, factionId = parms.faction?.loadID ?? -1, points = Math.Max(0, parms.points),
            how = Text.Clean(parms.raidStrategy == null ? Colony.NameOf(def) : Words(parms.raidStrategy) + (parms.raidArrivalMode == null ? "" : ", " + Words(parms.raidArrivalMode)), 60),
        });
        if (arrivals.Count > 10) arrivals.RemoveAt(0);
    }

    public void PawnEvent(Pawn pawn, AdaptationEvent what)
    {
        if (fights.Count == 0) return;
        bool ours = pawn.Faction == Faction.OfPlayer;
        var foe = fights.Where(fight => fight.foes != null).SelectMany(fight => fight.foes).FirstOrDefault(foe => foe.id == pawn.thingIDNumber && Undecided(foe));
        if (foe != null)
        {
            foe.fell |= what == AdaptationEvent.Downed;
            foe.fate = what switch { AdaptationEvent.Died => Fate.Killed, AdaptationEvent.Downed => Fate.Downed, _ => foe.fate };
        }
        var map = pawn.MapHeld;
        var fight = map == null ? null : Open(map);
        if (!ours)
        {
            // Came and fell between two looks. One who was already down belongs to an earlier fight.
            if (foe == null && fight != null && (what == AdaptationEvent.Downed || what == AdaptationEvent.Died && !pawn.Downed) && pawn.HostileTo(Faction.OfPlayer))
                Add(fight, pawn).fate = what == AdaptationEvent.Died ? Fate.Killed : Fate.Downed;
            return;
        }
        if (what == AdaptationEvent.Downed && (foe != null || !pawn.RaceProps.Humanlike)) return;
        if (fight != null && what is AdaptationEvent.Died or AdaptationEvent.Downed && !HarmedSince(pawn, fight.start)) fight = null; // An illness, or the butcher.
        // Those who die of their wounds later, or are carried off.
        fight ??= fights.FindLast(fight => Now - fight.lastDanger < GenDate.TicksPerDay && fight.own.Any(loss => loss.id == pawn.thingIDNumber && loss.harm < Harm.Killed));
        if (fight == null) return;
        Hit(fight, pawn, what switch { AdaptationEvent.Downed => Harm.Downed, AdaptationEvent.Died => Harm.Killed, AdaptationEvent.Kidnapped => Harm.Kidnapped, _ => Harm.LeftBehind });
        if (map != null && !fight.over) Count(fight, map, pawn);
    }

    // The blow itself comes before the game notes the time of it, but the wound is already there.
    private static bool HarmedSince(Pawn pawn, int tick) => pawn.mindState?.lastHarmTick >= tick
        || pawn.health.hediffSet.hediffs.Any(hediff => hediff is Hediff_Injury or Hediff_MissingPart && hediff.tickAdded >= tick);

    private static void Hit(Fight fight, Pawn pawn, Harm harm)
    {
        var loss = fight.own.Find(loss => loss.id == pawn.thingIDNumber);
        if (loss == null) fight.own.Add(loss = new Loss { id = pawn.thingIDNumber, name = Colony.Tag(pawn), person = pawn.RaceProps.Humanlike, harm = harm });
        if (harm > loss.harm) loss.harm = harm;
    }

    // Only what is destroyed, not what the player takes down or moves.
    [HarmonyPatch(typeof(Building), nameof(Building.Destroy))]
    private static class BuildingHook
    {
        private static void Prefix(Building __instance, DestroyMode mode)
        {
            if (mode != DestroyMode.KillFinalize) return;
            try
            {
                if (GameMaster.Current is not { Active: true } master || __instance.Faction != Faction.OfPlayer || __instance.Map is not { } map || master.Fights.Open(map) is not { } fight) return;
                fight.buildings++;
                if (__instance is Building_Turret) fight.turrets++;
                fight.worth += __instance.GetStatValue(StatDefOf.MarketValueIgnoreHp);
            }
            catch (Exception e) { Log.WarningOnce("[Unwritten] Could not count a lost building. " + e, 0x51A6); }
        }
    }

    // ---- For the AI ----

    public IEnumerable<string> Report()
    {
        foreach (var fight in fights.Where(fight => !fight.over && !fight.Small)) yield return Text.Clean(fight.Line, 420);
        var ended = fights.Where(fight => fight.over).Reverse().ToList();
        foreach (var fight in ended.Take(Listed)) yield return Text.Clean(fight.Line, 420);
        var before = Enum.GetValues<Verdict>().Select(verdict => (verdict, count: ended.Skip(Listed).Count(fight => fight.Verdict == verdict) + older.ElementAtOrDefault((int)verdict))).Where(each => each.count > 0).ToList();
        if (before.Count > 0) yield return $"{before.Sum(each => each.count)} fights before: {string.Join(", ", before.Select(each => $"{each.count} {each.verdict.ToString().ToLowerInvariant()}"))}";
    }

    public string Lookup(string query) => Defences.Fit(fights.Where(fight => fight.over || !fight.Small).Reverse().Select(fight => Text.Clean(fight.Detail, 900)).Where(line => Defences.Has(line, query)));
}
