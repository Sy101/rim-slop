#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace Unwritten;

// Fights in the real game, and what the AI reads about them. The texts are also written to fights.txt in the test's data folder.
public partial class SelfTest
{
    private static IEnumerable<int> FightRecords()
    {
        // The AI is in charge, so the stand-in sends no raid of its own into this.
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        ((List<Planned>)Master.Plans).Clear();
        Pawn New(PawnKindDef kind, Faction faction, IntVec3 spot, Map map = null)
        {
            var pawn = kind.RaceProps.Humanlike ? PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, fixedBiologicalAge: 30, canGeneratePawnRelations: false, mustBeCapableOfViolence: true)) : PawnGenerator.GeneratePawn(kind, faction);
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(spot, map ?? Map, 6), map ?? Map);
            return pawn;
        }
        // Enemies who are there but do nothing by themselves, so that only the test decides what happens.
        void Freeze() { foreach (var pawn in Find.Maps.SelectMany(map => map.mapPawns.AllPawnsSpawned).Where(pawn => pawn.HostileTo(Faction.OfPlayer)).ToList()) pawn.stances.stunner.StunFor(100_000, null); }
        // Where real raids walk in. Just any cell can be in the fog, where the game sees no danger.
        IntVec3 Edge(Map map = null) => RCellFinder.TryFindRandomPawnEntryCell(out var cell, map ?? Map, 0) ? cell : CellFinder.RandomEdgeCell(map ?? Map);
        var center = Map.mapPawns.FreeColonistsSpawned.First().Position;
        List<Pawn> Attack(Faction faction, string kind, int count, IntVec3 spot, Map map = null)
        {
            var group = Enumerable.Range(0, count).Select(_ => New(DefDatabase<PawnKindDef>.GetNamed(kind), faction, spot, map)).ToList();
            LordMaker.MakeNewLord(faction, new LordJob_AssaultColony(faction, canKidnap: false, canSteal: false), map ?? Map, group);
            Freeze();
            return group;
        }
        var all = (List<Fight>)Master.Fights.All;
        void Clear()
        {
            foreach (var pawn in Map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.HostileTo(Faction.OfPlayer) || PrisonBreakUtility.IsPrisonBreaking(pawn)).ToList()) pawn.Destroy();
            all.Clear();
            ((List<Arrival>)AccessTools.Field(typeof(Fights), "arrivals").GetValue(Master.Fights)).Clear();
        }
        static void Slay(Pawn pawn) => pawn.TakeDamage(new DamageInfo(DamageDefOf.Bullet, 9999, 999, hitPart: pawn.RaceProps.body.corePart));
        string LastLog() => Master.Log.LastOrDefault(line => line.text.StartsWith("Fight "))?.text ?? "";
        Clear();

        // What the colony can do: mixed weapons, turrets that work and don't, a mortar with shells.
        string[] weapons = ["Gun_AssaultRifle", "Gun_AssaultRifle", "MeleeWeapon_LongSword", ""];
        var guards = weapons.Select(weapon =>
        {
            var guard = New(PawnKindDefOf.Colonist, Faction.OfPlayer, center);
            guard.equipment.DestroyAllEquipment();
            if (weapon == "") return guard;
            var def = ThingDef.Named(weapon);
            var made = (ThingWithComps)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            made.TryGetComp<CompQuality>().SetQuality(QualityCategory.Good, ArtGenerationContext.Outsider);
            guard.equipment.AddEquipment(made);
            return guard;
        }).ToList();
        guards[0].skills.GetSkill(SkillDefOf.Shooting).Level = 20;
        guards[0].apparel.Wear((Apparel)ThingMaker.MakeThing(ThingDef.Named("Apparel_FlakVest")), false);
        Building Build(string name)
        {
            var def = ThingDef.Named(name);
            CellFinder.TryFindRandomCellNear(center, Map, 25, cell => CellRect.CenteredOn(cell, 3).Cells.All(near => near.InBounds(Map) && near.Standable(Map) && near.GetFirstBuilding(Map) == null && near.GetFirstPawn(Map) == null), out var spot);
            var building = (Building)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            building.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(building, spot, Map);
            return building;
        }
        var turrets = Enumerable.Range(0, 3).Select(_ => Build("Turret_MiniTurret")).ToList();
        Build("Turret_Mortar");
        Build("TrapSpike");
        turrets[0].GetComp<CompPowerTrader>().PowerOn = true;
        var shells = ThingMaker.MakeThing(ThingDefOf.Shell_HighExplosive);
        shells.stackCount = 7;
        GenPlace.TryPlaceThing(shells, center, Map, ThingPlaceMode.Near);
        shells.SetForbidden(false, false);
        string defences = string.Join("\n", Defences.Report(Map));
        Check(defences.Contains(" can fight") && defences.Contains("2 assault rifles") && defences.Contains("1 longsword") && defences.Contains(" unarmed") && defences.Contains(Colony.Tag(guards[0]) + " shooting 20"), "the report knows who can fight, with what, and who is best");
        Check(defences.Contains("3 mini-turrets, 1 working (2 without power)") && defences.Contains("1 mortar") && defences.Contains("7 high-explosive shell") && defences.Contains("Traps: 1 ") && defences.Contains("For the wounded: "), "and the turrets, mortars, traps and medicine");
        string armed = Defences.Lookup(Colony.Tag(guards[0])).Split('\n')[0]; // Then the line with the best fighters.
        Check(armed.Contains("assault rifle (good)") && armed.Contains("flak vest") && !armed.Contains(Colony.Tag(guards[1])) && Defences.Lookup("").Length <= 2500, "the lookup has each fighter: " + armed);

        // How a fight is judged.
        Check((Fight.Judge(8, 0, 0, 8, 0), Fight.Judge(8, 0, 1, 7, 0), Fight.Judge(8, 1, 0, 7, 0), Fight.Judge(8, 0, 0, 8, 0.1f), Fight.Judge(8, 2, 0, 6, 0), Fight.Judge(8, 0, 6, 2, 0), Fight.Judge(8, 4, 0, 4, 0), Fight.Judge(1, 0, 1, 0, 0), Fight.Judge(3, 0, 0, 0, 0))
            == (Verdict.Easy, Verdict.Easy, Verdict.Costly, Verdict.Costly, Verdict.Narrow, Verdict.Narrow, Verdict.Lost, Verdict.Lost, Verdict.Easy), "easy, costly, narrow and lost fights are told apart");

        // 1. A real raid that is beaten, with a save and load in the middle.
        var enemy = Find.FactionManager.AllFactionsVisible.First(faction => faction.def.permanentEnemy && faction.def.humanlikeFaction);
        var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, Map);
        (parms.faction, parms.points, parms.raidStrategy, parms.raidArrivalMode, parms.forced) = (enemy, 500, RaidStrategyDefOf.ImmediateAttack, PawnsArrivalModeDefOf.EdgeWalkIn, true);
        bool came = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
        Freeze();
        foreach (int _ in Ticks(251)) yield return 0;
        int raiders = Map.mapPawns.SpawnedPawnsInFaction(enemy).Count; // With their animals.
        var fight = all.FirstOrDefault();
        string going = Master.Fights.Report().FirstOrDefault() ?? "";
        Check(came && all.Count == 1 && fight.foes.Count == raiders && going.StartsWith("GOING ON NOW at home") && going.Contains($"{raiders} of {Text.Clean(enemy.Name, 40)}") && going.Contains("immediate attack, edge walk in") && fight.points > 0, $"a fight that is going on is in the report: {going}");
        Slay(Map.mapPawns.SpawnedPawnsInFaction(enemy)[0]);
        string before = fight.Line;
        GameDataSaveLoader.SaveGame("unwritten");
        GameDataSaveLoader.LoadGame("unwritten");
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Prefs.AutomaticPauseMode = AutomaticPauseMode.Never;
        all = (List<Fight>)Master.Fights.All;
        enemy = Find.FactionManager.AllFactionsVisible.First(faction => faction.def.permanentEnemy && faction.def.humanlikeFaction);
        fight = all.FirstOrDefault();
        Check(fight?.Line == before && !fight.over && before.Contains("1 killed"), $"a fight survives saving and loading in its middle: {fight?.Line}");
        guards = guards.Select(old => Map.mapPawns.FreeColonistsSpawned.Find(pawn => pawn.thingIDNumber == old.thingIDNumber)).ToList();
        center = guards[0].Position;
        Freeze();
        var left = Map.mapPawns.SpawnedPawnsInFaction(enemy).OrderByDescending(pawn => pawn.RaceProps.Humanlike).ToList(); // The first is captured later, so no animal.
        left[0].Position = CellFinder.RandomClosewalkCellNear(center, Map, 6); // Too far from the edge to crawl off the map.
        left[0].Notify_Teleported();
        HealthUtility.DamageLegsUntilIncapableOfMoving(left[0], allowBleedingWounds: false);
        foreach (var pawn in left.Skip(1)) Slay(pawn);
        int logged = Master.Log.Count;
        foreach (int _ in Ticks(1300)) yield return 0;
        Check(all.Count == 1 && fight.over && fight.foes?.Count == raiders && fight.Fates == $"1 downed, {raiders - 1} killed" && LastLog().StartsWith($"Fight at home, {fight.Verdict.ToString().ToLowerInvariant()}. Ours: ") && Master.Log.Skip(logged).Count(line => line.text.StartsWith("Fight ")) == 1
            && !Master.Log.Any(line => line.text == "The fighting is over."), $"a beaten raid, whose people are found again after loading: {LastLog()} {all.Count} fights, {string.Join(" / ", all.Select(one => one.Line))}, log {string.Join(" / ", Master.Log.Skip(logged).Select(line => line.text))}");
        // Gets up again, and is no new fight.
        left[0].health.RemoveAllHediffs();
        Freeze();
        foreach (int _ in Ticks(251)) yield return 0;
        Check(!left[0].Downed && all.Count == 1, $"one who gets up after the fight starts no new one: downed {left[0].Downed}, {all.Count} fights");
        left[0].guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        foreach (int _ in Ticks(251)) yield return 0;
        Check(fight.foes == null && fight.Line.Contains($"{raiders - 1} killed, 1 captured"), "who is captured after the fight still counts: " + fight.Line);
        left[0].Destroy();

        // 2. Another fight soon after, with losses of our own, a second wave by others, and at the same time one on another map.
        var first = Attack(enemy, "Mercenary_Gunner", 3, Edge());
        foreach (int _ in Ticks(251)) yield return 0;
        TileFinder.TryFindNewSiteTile(out var tile);
        var camp = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Camp);
        camp.Tile = tile;
        Find.WorldObjects.Add(camp);
        var field = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(75, 1, 75), WorldObjectDefOf.Camp);
        foreach (var pawn in field.mapPawns.AllPawnsSpawned.ToList()) pawn.Destroy(); // A random place may have dangers of its own.
        var traveller = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Edge(field), field);
        var bandits = Attack(enemy, "Drifter", 2, Edge(field), field);
        var machines = Attack(Faction.OfMechanoids, "Mech_Scyther", 2, Edge());
        turrets = Map.listerBuildings.allBuildingsColonist.Where(building => building.def.defName == "Turret_MiniTurret").ToList();
        turrets[0].TakeDamage(new DamageInfo(DamageDefOf.Blunt, 9999));
        turrets[1].Destroy(DestroyMode.Deconstruct);
        Slay(guards[3]); // One blow, without any harm before it.
        HealthUtility.DamageLegsUntilIncapableOfMoving(guards[2], allowBleedingWounds: false);
        foreach (int _ in Ticks(251)) yield return 0;
        var (home, away) = (all.Find(one => one.home && !one.over), all.Find(one => !one.home));
        Check(home != null && away != null && all.Count == 3 && home.foes.Count == 5 && away.foes.Count == 2 && home.Attackers.Contains("2 mechanoids: 2 scythers") && away.place == "at a caravan's camp" && !away.own.Any(loss => loss.harm >= Harm.Killed),
            $"a fight on another map and a second wave: {string.Join(" / ", all.Select(one => one.Line))}");
        foreach (var pawn in bandits) Slay(pawn);
        foreach (var pawn in first.Concat(machines)) Slay(pawn);
        foreach (int _ in Ticks(1300)) yield return 0;
        Check(home.over && home.Fates == "5 killed" && home.own.Any(loss => loss.name == Colony.Tag(guards[3]) && loss.harm == Harm.Killed) && home.own.Any(loss => loss.name == Colony.Tag(guards[2]) && loss.harm == Harm.Downed) && (home.buildings, home.turrets) == (1, 1) && home.worth > 0 && home.Verdict != Verdict.Easy,
            "own losses are counted, a turret taken down by ourselves is not: " + home.Line);
        Check(away.over && away.Fates == "2 killed" && !away.own.Any(loss => guards.Any(guard => guard.thingIDNumber == loss.id)), "and the other fight keeps to itself: " + away.Line);
        traveller.Destroy();
        Current.Game.DeinitAndRemoveMap(field, false);
        if (!camp.Destroyed) camp.Destroy();

        // 3. One that ends with the enemies running away.
        var cowards = Attack(enemy, "Drifter", 4, Edge());
        foreach (int _ in Ticks(251)) yield return 0;
        Slay(cowards[0]);
        foreach (var pawn in cowards.Skip(1)) pawn.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.PanicFlee, forced: true, forceWake: true);
        foreach (int _ in Ticks(251)) yield return 0;
        Check(!all[^1].over, "while they run, the fight is not over yet");
        foreach (var pawn in cowards.Skip(1).Where(pawn => pawn.Spawned)) pawn.ExitMap(false, Rot4.North);
        foreach (int _ in Ticks(1300)) yield return 0;
        Check(all.Count == 4 && all[^1].over && all[^1].Fates == "1 killed, 3 fled" && LastLog().Contains("1 killed, 3 fled"), "enemies who ran away: " + all[^1].Line);

        // 4. A mad squirrel is nothing, prisoners who break out are.
        int fights = all.Count;
        var squirrel = New(DefDatabase<PawnKindDef>.GetNamed("Squirrel"), null, Edge());
        squirrel.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Manhunter, forced: true);
        Freeze();
        foreach (int _ in Ticks(251)) yield return 0;
        bool noticed = all.Count == fights + 1;
        Check(noticed && !Master.Fights.Report().Any(line => line.StartsWith("GOING ON")), "a mad squirrel is not in the report");
        Slay(squirrel);
        foreach (int _ in Ticks(1300)) yield return 0;
        Check(all.Count == fights, "and leaves nothing behind");
        var prisoner = New(PawnKindDefOf.Pirate, enemy, Edge());
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        LordMaker.MakeNewLord(enemy, new LordJob_PrisonBreak(prisoner.Position, prisoner.Position, -1), Map, [prisoner]);
        prisoner.stances.stunner.StunFor(100_000, null);
        foreach (int _ in Ticks(251)) yield return 0;
        Check(all[^1].Attackers.StartsWith("1 of our prisoners breaking out"), "a prison break is a fight: " + all[^1].Line);
        prisoner.Destroy();
        foreach (int _ in Ticks(2300)) yield return 0;

        // 5. What the AI reads.
        string report = Briefing.Write(Master, new Scan(), Map, out _);
        string Section(string title) => report.Split($"\n--- {title}")[1].Split("\n--- ")[0];
        string detail = Master.Fights.Lookup(""), some = Master.Fights.Lookup("scyther");
        Check(detail.Contains("Kinds: ") && detail.Length <= 2500 && some.Contains("mechanoids") && !some.Contains("3 fled") && Master.Fights.Lookup("nonsense") == "nothing found", "fights can be looked up, all or by a word");
        Check(Section("DEFENCES").Length < 1900 && Section("FIGHTS").Length < 2500, $"both parts are short: {Section("DEFENCES").Length} and {Section("FIGHTS").Length} characters");
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "fights.txt"), $"{defences}\n\n--- DEFENCES{Section("DEFENCES")}\n--- FIGHTS{Section("FIGHTS")}\n--- lookup fights\n{detail}\n\n--- lookup defences\n{Defences.Lookup("")}\n\n--- log\n{string.Join("\n", Master.Log.Where(line => line.text.StartsWith("Fight ")).Select(line => line.text))}\n");
        // The oldest only stay as numbers.
        var worst = all.Find(one => one.Verdict != Verdict.Easy);
        for (int i = 0; i < 50; i++) all.Insert(0, new Fight { over = true, attackers = "2 of Nobody", fates = "2 killed", place = "at home", start = i, lastDanger = i, had = 5, least = 5, wealth = 100, worth = i < 2 ? 50 : 0 });
        int total = all.Count;
        var last = Attack(enemy, "Drifter", 1, Edge());
        foreach (int _ in Ticks(251)) yield return 0;
        Slay(last[0]);
        foreach (int _ in Ticks(1300)) yield return 0;
        string rest = Master.Fights.Report().Last();
        Check(all.Count == 40 && worst != null && rest.StartsWith($"{total + 1 - 5} fights before: ") && rest.Contains(" costly"), $"a long history stays short: {all.Count} kept, {rest}");
        Clear();
    }
}
#endif
