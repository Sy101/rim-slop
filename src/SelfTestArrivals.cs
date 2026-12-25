#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace Unwritten;

// The AI chooses who raids, visits and trades. No time passes in here.
public partial class SelfTest
{
    private class OwnRaiders : IncidentWorker_RaidEnemy
    {
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            parms.faction = Faction.OfMechanoids;
            return base.TryExecuteWorker(parms);
        }
    }

    private class LouderRaiders : IncidentWorker_RaidEnemy
    {
        protected override string GetLetterLabel(IncidentParms parms) => "Loud " + parms.faction.Name;
    }

    private static IEnumerable<int> WhoComes()
    {
        foreach (var condition in Map.gameConditionManager.ActiveConditions.ToList()) condition.End();
        IncidentDef[] visits = [IncidentDefOf.RaidEnemy, IncidentDefOf.RaidFriendly, IncidentDefOf.TraderCaravanArrival, IncidentDefOf.VisitorGroup, IncidentDefOf.TravelerGroup];
        void Calm()
        {
            NoThreats(); // Or each raid would wait for its distance to the one before.
            foreach (var def in visits) Map.StoryState.lastFireTicks.Remove(def);
            foreach (var pawn in Map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.Faction is { IsPlayer: false } && !pawn.IsPrisonerOfColony).ToList()) pawn.Destroy();
            foreach (var pod in Map.listerThings.AllThings.Where(thing => thing is Skyfaller or ActiveTransporter).ToList()) pod.Destroy();
            AccessTools.Field(typeof(DangerWatcher), "lastUpdateTick").SetValue(Map.dangerWatcher, -10000);
            AccessTools.Field(typeof(DangerWatcher), "lastColonistHarmedTick").SetValue(Map.dangerWatcher, -10000);
        }
        void SetTie(Faction faction, FactionRelationKind kind) => faction.RelationWith(Faction.OfPlayer).kind = Faction.OfPlayer.RelationWith(faction).kind = kind;
        Faction Called(string name) => Find.FactionManager.AllFactionsVisible.First(faction => faction.Name == name);
        var (north, south, knives) = (Called("Northern Pact"), Called("Southern League"), Called("Red Knives"));
        var (tieNorth, tieSouth) = (north.PlayerRelationKind, south.PlayerRelationKind);
        SetTie(north, FactionRelationKind.Hostile);
        SetTie(south, FactionRelationKind.Neutral);
        float scale = Find.Storyteller.difficulty.threatScale;
        void Strength(float points)
        {
            for (Find.Storyteller.difficulty.threatScale = 0.01f; StorytellerUtility.DefaultThreatPointsNow(Map) < points; Find.Storyteller.difficulty.threatScale *= 1.03f) { }
        }
        Strength(300); // The colony of the test is too weak for some factions.
        Calm();
        // The nasty name of an earlier test breaks the game's own letters when a trader turns out to be related.
        foreach (var pawn in Map.mapPawns.FreeColonists.Where(pawn => pawn.Name.ToStringFull.Contains('{'))) pawn.Name = new NameTriple("Ann", "Ann", "Smith");
        var scan = new Scan();
        while (!scan.Tick()) yield return 0;

        string Event(string name, Faction who, string more = "") => $$"""{"do":"event","name":"{{name}}","faction":"{{who?.Name}}"{{more}}}""";
        string Problems(string steps)
        {
            var check = new Check(scan, Map) { At = "test" };
            Steps.CheckList(Json.Array($"[{steps}]"), check);
            return string.Join("; ", check.Errors);
        }
        void Refused(string steps, string what, params string[] because)
        {
            string problems = Problems(steps);
            Check(because.All(problems.Contains), $"{what}: {problems}");
        }
        // Checks and runs it. Returns the factions of those who came.
        List<Faction> Come(string step, string title = "Who comes")
        {
            Calm();
            var steps = Json.Array($"[{step}]");
            var check = new Check(scan, Map) { At = "test", InChoice = true };
            Steps.CheckList(steps, check);
            var here = Map.mapPawns.AllPawnsSpawned.ToHashSet();
            Steps.RunList(steps, new Scene(Master, Map, new Planned { title = title, giveUpTick = Find.TickManager.TicksGame }));
            return Map.mapPawns.AllPawnsSpawned.Where(pawn => !here.Contains(pawn)).Select(pawn => pawn.Faction).Distinct().ToList();
        }
        string Names(IEnumerable<Faction> factions) => string.Join(", ", factions.Select(faction => faction?.Name ?? "nobody's"));
        string LastEvent() => Master.Log.Last(line => line.text.StartsWith("[")).text;

        // Which events let someone choose.
        var takes = DefDatabase<IncidentDef>.AllDefs.Where(Catalog.TakesFaction).ToList();
        Check(visits.All(takes.Contains) && !takes.Any(def => def.Worker is IncidentWorker_OrbitalTraderArrival or IncidentWorker_Ambush or IncidentWorker_CaravanDemand or IncidentWorker_CaravanMeeting
            or IncidentWorker_CaravanArrivalTributeCollector or IncidentWorker_PsychicRitualSiege or IncidentWorker_ShamblerAssault), "events that let the AI choose who comes: " + string.Join(", ", takes.Select(def => def.defName)));
        Check(Catalog.TakesFaction(new IncidentDef { workerClass = typeof(LouderRaiders) }) && !Catalog.TakesFaction(new IncidentDef { workerClass = typeof(OwnRaiders) }), "so do raids of other mods, but not those that bring their own people");
        Refused("""{"do":"delay","hours":30},""" + Event("OrbitalTraderArrival", south), "an event that ignores the faction is refused", "leave faction out", "TraderCaravanArrival");

        // The ones that were chosen really come.
        foreach (var raiders in (Faction[])[north, knives, north])
        {
            var came = Come(Event("RaidEnemy", raiders, ""","arrival":"EdgeWalkIn","title":"Old quarrel","text":"They are back." """));
            Check(came.SequenceEqual([raiders]) && LastEvent() == $"[RaidEnemy by {raiders.Name}, started by you]", $"a raid by {raiders.Name} is theirs: {Names(came)}, {LastEvent()}");
        }
        foreach (string visit in (string[])["TraderCaravanArrival", "VisitorGroup", "TravelerGroup"])
        {
            var came = Come(Event(visit, south));
            Check(came.Contains(south) && came.All(faction => faction == south || faction == null) && LastEvent() == $"[{visit} by Southern League, started by you]", $"{visit} by a chosen faction: {Names(came)}, {LastEvent()}, {Master.Decisions.LastOrDefault()?.text}");
        }
        var any = Come("""{"do":"event","name":"TraderCaravanArrival"}""").Find(faction => faction != null);
        Check(any != null && LastEvent() == $"[TraderCaravanArrival by {any.Name}, started by you]", "the log names them too when the game picked them: " + LastEvent());

        // Who can't come is refused, with a reason and with others who can.
        Calm();
        Check(Problems(Event("RaidEnemy", north)) == "" && Problems(Event("TraderCaravanArrival", south)) == "", $"who can come is accepted: {Problems(Event("RaidEnemy", north))} {Problems(Event("TraderCaravanArrival", south))}");
        Refused(Event("RaidEnemy", south), "a raid by someone who isn't hostile is refused", "Southern League is not hostile", "Who could come now: ");
        Refused(Event("TraderCaravanArrival", north), "so is trade with an enemy", "Northern Pact is hostile", "Who could come now: ");
        Refused(Event("RaidFriendly", south, "").Insert(0, """{"do":"delay","hours":30},""") + "," + Event("VisitorGroup", knives), "and a visit by those who are always hostile, however late", "Red Knives is hostile");
        string insult = $$"""{"do":"goodwill","name":"Southern League","amount":-25}""";
        Check(Problems(insult + "," + Event("RaidEnemy", south)) == "" && Problems("""{"do":"delay","hours":30},""" + Event("RaidEnemy", south)) == "" && Problems(insult.Replace("Southern League", "Northern Pact") + "," + Event("RaidEnemy", south)) != "",
            "unless the player may have fallen out with them by then: " + Problems(insult + "," + Event("RaidEnemy", south)));
        Refused(Event("ResourcePodCrash", null, ""","tactic":"Siege" """), "a tactic is only for raids", "only for enemy raids");
        var bearable = south.def.allowedArrivalTemperatureRange;
        south.def.allowedArrivalTemperatureRange = new FloatRange(300, 400);
        Refused(Event("VisitorGroup", south), "nobody comes when it is too cold for them", "too hot or too cold here for Southern League");
        var frozen = Come(Event("VisitorGroup", south));
        Check(frozen.Count == 0 && Master.Decisions[^1].text.Contains("never came, so it was skipped: it is too hot or too cold"), "also not later, and the reason is written down: " + Master.Decisions[^1].text);
        south.def.allowedArrivalTemperatureRange = bearable;

        // Peace was made before the raid was due.
        SetTie(north, FactionRelationKind.Neutral);
        var nobody = Come($$"""{"do":"letter","title":"x","text":"x"}""" + "," + Event("RaidEnemy", north, ""","title":"Revenge of the north","text":"They are here." """), "Peace");
        Check(nobody.Count == 0 && Letter("Revenge of the north") == null && Letter("Peace") == null && Master.Decisions[^1].text.Contains("Northern Pact is not hostile"), $"a faction that made peace doesn't raid, and nobody comes under its name: {Names(nobody)}, {Master.Decisions[^1].text}");
        var steps = Json.Array($"[{Event("RaidEnemy", north, ""","target":"home","if_not":"The north has laid down its arms." """)}]");
        Steps.RunList(steps, new Scene(Master, Map, new Planned { title = "Hired enemies", giveUpTick = Find.TickManager.TicksGame + 60_000 }));
        Check(Letter("Hired enemies") is ChoiceLetter { Text: var told } && told.Resolve() == "The north has laid down its arms.", "and the player hears why, if they paid for it");
        SetTie(north, FactionRelationKind.Hostile);

        // A weak colony and a faction that sends nobody for so few points.
        float least = north.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat);
        Strength(least * 1.1f);
        float asked = Steps.Points(StorytellerUtility.DefaultThreatPointsNow(Map), new JsonObject { ["strength"] = 0.3f });
        var kinds = north.def.pawnGroupMakers.Where(maker => maker.options != null).SelectMany(maker => maker.options).Select(option => option.kind).Distinct().ToDictionary(kind => kind, kind => kind.combatPower);
        var few = Come(Event("RaidEnemy", north, ""","strength":0.3"""));
        Check(asked < least && few.SequenceEqual([north]), $"a raid that is too weak for the faction gets what it needs at least: {asked:0} to {least:0} points, {Names(few)}");
        foreach (var kind in kinds.Keys) kind.combatPower *= 1000;
        Calm();
        Refused(Event("RaidEnemy", north), "but not more than the colony may get", "Northern Pact sends nobody for less than", "Who could come now: ");
        few = Come(Event("RaidEnemy", north));
        Check(few.Count == 0 && Master.Decisions[^1].text.Contains("sends nobody for less than"), "nor does anybody else come: " + Names(few));
        foreach (var (kind, power) in kinds) kind.combatPower = power;

        // How they attack.
        Strength(2000);
        var siege = Come(Event("RaidEnemy", knives, ""","tactic":"siege","arrival":"EdgeWalkIn" """));
        Check(siege.SequenceEqual([knives]) && Map.lordManager.lords.Any(lord => lord.faction == knives && lord.LordJob is LordJob_Siege), $"a siege is a siege: {Names(siege)}, {string.Join(", ", Map.lordManager.lords.Select(lord => lord.LordJob.GetType().Name))}, {Master.Decisions[^1].text}");
        Come(Event("RaidEnemy", knives, ""","arrival":"CenterDrop" """));
        Check(Map.listerThings.AllThings.Any(thing => thing is DropPodIncoming) && LastEvent().Contains("Red Knives"), "and those who drop from the sky do");
        Calm();
        Refused(Event("RaidEnemy", knives, ""","tactic":"Siege","arrival":"CenterDrop" """), "a way that doesn't go together is refused", "can't attack like that now", "Siege with ");
        int raids = Master.Log.Count(line => line.text.StartsWith("[RaidEnemy by Red Knives"));
        Come(Event("RaidEnemy", knives, ""","tactic":"Siege","arrival":"CenterDrop" """)); // As in a choice, where it is not refused.
        Check(Master.Log.Count(line => line.text.StartsWith("[RaidEnemy by Red Knives")) == raids + 1, "but when it was planned long before, they come in another way: " + Master.Decisions[^1].text);
        Calm();
        Refused(Event("RaidEnemy", knives, ""","tactic":"dancing" """), "so is one that doesn't exist", "is no tactic");
        var hive = Faction.OfMechanoids;
        var earliest = hive.def.earliestRaidDays;
        hive.def.earliestRaidDays = 0;
        var machines = Come("""{"do":"event","name":"RaidEnemy","faction":"mechanoids","arrival":"EdgeWalkIn"}""");
        Check(machines.SequenceEqual([hive]), $"mechanoids can be sent too: {Names(machines)}, {Master.Decisions[^1].text}");
        Calm();
        Check(Briefing.Write(Master, scan, Map, out _).Split('\n').Any(line => line.StartsWith(Text.Clean(hive.Name, 40) + " (") && line.EndsWith("always hostile; can raid")), "and the report says so");
        hive.def.earliestRaidDays = earliest;
        // One that is held back by another.
        Master.RecordThreat("test", PastThreat.ByAi, Map);
        Steps.RunList(Json.Array($"[{Event("RaidEnemy", knives, ""","target":"home" """)}]"), new Scene(Master, Map, new Planned { title = "Held back", giveUpTick = Find.TickManager.TicksGame }));
        Check(Master.Decisions[^1].text.Contains("too close to another big threat"), "a raid that is dropped because of another one says so: " + Master.Decisions[^1].text);
        Calm();
        Strength(300);

        // What the AI reads.
        string report = Briefing.Write(Master, scan, Map, out _);
        string factions = report.Split("\n--- FACTIONS")[1].Split("\n--- ")[0];
        string Row(Faction faction) => factions.Split('\n').FirstOrDefault(line => line.StartsWith(faction.Name + " (")) ?? "";
        Check(Row(north).EndsWith("; can raid") && Row(knives).EndsWith("; can raid") && Row(south).EndsWith("; can visit, trade"), "the report says who could come for what:" + factions);
        Check(report.Contains("[big threat] [faction]") && !report.Split('\n').Any(line => line.StartsWith("OrbitalTraderArrival") && line.Contains("[faction]")), "and which events let it choose");
        Find.Storyteller.difficulty.threatScale = scale;
        SetTie(north, tieNorth);
        SetTie(south, tieSouth);
        Calm();
    }
}
#endif
