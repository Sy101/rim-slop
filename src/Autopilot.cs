#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimSlop;

// The colony of a long run (LongRun.cs) and the simple player who runs it.
public partial class SelfTest
{
    private const int StartDay = 60; // In spring again, and old enough for every event of the game.
    private const int NearBase = 25; // Enemies this close are fought from behind the sandbags.

    // Top is north. # wall, + door, e end table, B bed, l lamp, h heater, C cooler, S stove, U butcher's table, T table, c and d chairs, p horseshoes, X chess,
    // R research bench, M hospital bed, Q prisoner's bed, f cold store, s store, b battery, O solar generator, g field, w sandbags, t turret, . floor or yard.
    // Things larger than a cell stand where the game puts their position.
    private static readonly string[] Blueprint =
    [
        "#########################################",
        "#eB.l#eB.l#eB.l#eB.l#eB.l#eB.l#eB.l#eB.l#",
        "#...h#...h#...h#...h#...h#...h#...h#...h#",
        "#....#....#....#....#....#....#....#....#",
        "#....#....#....#....#....#....#....#....#",
        "##+####+####+####+####+####+####+####+###",
        "#.........l.........l.........l.........#",
        "#.......................................#",
        "##############+###+####+######+######+###",
        "#fffffff#..S...#..........#M.M.M.l#Q..lQ#",
        "Cfffffff#......#..c..d....#......h#.....#",
        "#fffffff+......#..c..d..p.#.......#.....#",
        "#fffffff#......#..cT.d....#.......#.....#",
        "#fffffff#..U...#..c..d....#M.M....#.....#",
        "Cfffffff#......+..........#.......#.....#",
        "#fffffff#......#cXd...R...#.......#.....#",
        "#fffffff#l....h#l........l#l......#..h..#",
        "####################+####################",
        "#ssssssssssss#..............gggggggggggg#",
        "#ssssssssssss#..............gggggggggggg#",
        "#ssssssssssss+..............gggggggggggg#",
        "#ssssssssssss#..............gggggggggggg#",
        "#...sssssssss#......l.......gggggggggggg#",
        "#bbbsssssssss#..............gggggggggggg#",
        "##############..............gggggggggggg#",
        "#...........................gggggggggggg#",
        "#...........................gggggggggggg#",
        "#..............wwwww.wwwww..gggggggggggg#",
        "#.O....O....................gggggggggggg#",
        "#...........................gggggggggggg#",
        "#.............t...........t.gggggggggggg#",
        "#...........................gggggggggggg#",
        "#...........................gggggggggggg#",
        "#.O....O.........t.....t....gggggggggggg#",
        "#...........................gggggggggggg#",
        "#...........................gggggggggggg#",
        "#.......................................#",
        "#.......................................#",
        "#.......................................#",
        "###################...###################",
    ];
    private const int Width = 41, PostRow = 13; // Where the defenders stand, just north of the sandbags.
    private static readonly int[] PostColumns = [19, 21, 18, 22, 17, 23, 16, 24, 15, 25, 20];

    private static readonly Dictionary<Pawn, bool> Known = []; // Everyone who was ever ours, and if they were down when last seen.
    private static int fightStart = -1, lastThreat, lastNear, fightDown, fightLost, mostEnemies, shotsTaken;
    private static string fightWith = "";

    private static Map LongMap => Find.Maps.First(map => map.IsPlayerHome);
    private static List<Pawn> Ours => PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.ToList();
    private static IntVec3 At(int column, int row) => new(run.baseX + column, 0, run.baseZ + row);
    private static CellRect Base => new(run.baseX, run.baseZ, Width, Blueprint.Length);
    private static IntVec3 BaseCenter => At(Width / 2, Blueprint.Length / 2);
    private static float FoodDays(Map map) => map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree).Where(food => food.def.IsNutritionGivingIngestible && food.def.ingestible.HumanEdible && !food.def.IsCorpse && !food.IsForbidden(Faction.OfPlayer) && Base.Contains(food.Position))
        .Sum(food => food.stackCount * food.GetStatValue(StatDefOf.Nutrition)) / (1.6f * Math.Max(1, map.mapPawns.FreeColonistsAndPrisonersCount));

    // ---- The colony ----

    private static void BuildColony(Map map)
    {
        // Only the clock is moved. The colony counts as settled on day 0, so the time limits of the game and of the mod see a colony of this age.
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + StartDay * GenDate.TicksPerDay);
        // What a real colony has by then without losses: nothing in the first 30 days, then one a day.
        Find.StoryWatcher.watcherAdaptation.Debug_OffsetAdaptDays(StartDay - Find.Storyteller.def.adaptDaysGameStartGraceDays);

        ChoosePlace(map);
        ClearPlace(map);
        foreach (string name in (string[])["Stonecutting", "ComplexFurniture", "ComplexClothing", "Smithing", "Electricity", "Batteries", "SolarPanels", "AirConditioning", "Machining", "Gunsmithing", "FlakArmor", "BlowbackOperation", "GunTurrets"])
            Find.ResearchManager.FinishProject(DefDatabase<ResearchProjectDef>.GetNamed(name), false, null, false);
        // The three who landed make room. First, because the most common belief among the colonists becomes the colony's own.
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned.ToList()) pawn.Destroy();
        // A random belief may demand that people eat each other. This is what the game offers as "classic": no special demands.
        if (ModsConfig.IdeologyActive)
        {
            var calm = IdeoGenerator.GenerateClassicIdeo(Faction.OfPlayer.ideos.PrimaryIdeo.culture, new IdeoGenerationParms(Faction.OfPlayer.def), false);
            Find.IdeoManager.Add(calm);
            Faction.OfPlayer.ideos.SetPrimary(calm);
        }
        Construct(map);
        Settle(map);
        Supply(map);

        // One friend, one good neighbour. Pirates and others are enemies from the start.
        var neighbours = Find.FactionManager.AllFactionsVisible.Where(faction => !faction.IsPlayer && faction.def.humanlikeFaction && faction.def.CanEverBeNonHostile && !faction.def.permanentEnemy).Take(2).ToList();
        for (int i = 0; i < neighbours.Count; i++) neighbours[i].TryAffectGoodwillWith(Faction.OfPlayer, (i == 0 ? 85 : 30) - neighbours[i].PlayerGoodwill, false, false);
        // Otherwise the game asks for names in the middle of the run.
        Faction.OfPlayer.Name = "Hopewell";
        if (map.Parent is Settlement home) (home.Name, home.namedByPlayer) = ("Hopewell", true);
        map.wealthWatcher.ForceRecount();
        map.resourceCounter.UpdateResourceCounts(); // For the first report.
    }

    // Flat dry ground near the middle, away from ruins, which may hold sleeping enemies.
    private static void ChoosePlace(Map map)
    {
        float Trouble(CellRect rect) => rect.ExpandedBy(6).Cells.Sum(cell =>
            (cell.Fogged(map) ? 5 : 0) + (cell.GetEdifice(map) is { } wall ? wall.def.destroyable ? 1 : 500 : 0) + (map.roofGrid.RoofAt(cell)?.isThickRoof == true ? 20 : 0) + (cell.GetTerrain(map).IsWater ? 3 : 0));
        var middle = map.Center - new IntVec3(Width / 2, 0, Blueprint.Length / 2);
        var best = (from x in Enumerable.Range(-5, 11) from z in Enumerable.Range(-5, 11) select middle + new IntVec3(x * 8, 0, z * 8))
            .MinBy(corner => Trouble(new CellRect(corner.x, corner.z, Width, Blueprint.Length)) + corner.DistanceTo(middle) / 10);
        (run.baseX, run.baseZ) = (best.x, best.z);
    }

    private static void ClearPlace(Map map)
    {
        foreach (var cell in Base.ExpandedBy(14).ClipInsideMap(map).Cells)
        {
            foreach (var thing in cell.GetThingList(map).Where(thing => thing is not Pawn && thing.def.destroyable && (Base.Contains(cell) || thing.def.passability != Traversability.Standable || thing.def.category is ThingCategory.Item or ThingCategory.Building)).ToList())
                if (!thing.Destroyed) thing.Destroy();
            map.roofGrid.SetRoof(cell, null);
            if (Base.Contains(cell) || cell.GetTerrain(map).passability == Traversability.Impassable || cell.GetTerrain(map).IsWater) map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
        }
        map.fogGrid.Unfog(BaseCenter);
        foreach (var cell in Base.ExpandedBy(14).ClipInsideMap(map).Cells) map.fogGrid.Unfog(cell);
    }

    private static Thing Put(Map map, string name, IntVec3 cell, Rot4 turned = default, ThingDef stuff = null)
    {
        var def = DefDatabase<ThingDef>.GetNamed(name);
        var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? stuff ?? GenStuff.DefaultStuffFor(def) : null);
        thing.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, null);
        thing.SetFaction(Faction.OfPlayer);
        return GenSpawn.Spawn(thing, cell, map, turned);
    }

    private static void Construct(Map map)
    {
        var stone = DefDatabase<ThingDef>.GetNamed("BlocksGranite");
        int top = Blueprint.Length - 1;
        bool Inside(int column, int row) => row >= 22 || (row >= 15 && column <= 13);

        // Cables first: what needs power connects to one within 6 cells by itself.
        foreach (int row in (int[])[5, 10, 15, 22, 33]) for (int column = 1; column < Width - 1; column++) Put(map, "HiddenConduit", At(column, row));
        for (int row = 1; row < 33; row++) if (row is not (5 or 10 or 15 or 22)) Put(map, "HiddenConduit", At(20, row));

        var (cold, store, field) = (new List<IntVec3>(), new List<IntVec3>(), new List<IntVec3>());
        for (int row = 0; row <= top; row++)
        {
            string line = Blueprint[top - row];
            if (line.Length != Width) throw new InvalidOperationException($"Row {row} of the blueprint has {line.Length} cells");
            for (int column = 0; column < Width; column++)
            {
                var cell = At(column, row);
                if (Inside(column, row)) map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);
                switch (line[column])
                {
                    case '#': Put(map, "Wall", cell, stuff: stone); break;
                    case '+': Put(map, "Door", cell, stuff: stone); break;
                    case 'e': Put(map, "EndTable", cell); break;
                    case 'l': Put(map, "StandingLamp", cell); break;
                    case 'h': Put(map, "Heater", cell); break;
                    case 'C': Put(map, "Cooler", cell, Rot4.West).TryGetComp<CompTempControl>().targetTemperature = -8; break;
                    case 'S': Put(map, "ElectricStove", cell, Rot4.North); break;
                    case 'U': Put(map, "TableButcher", cell, Rot4.North); break;
                    case 'T': Put(map, "Table2x4c", cell, Rot4.North); break;
                    case 'c': Put(map, "DiningChair", cell, Rot4.East); break;
                    case 'd': Put(map, "DiningChair", cell, Rot4.West); break;
                    case 'p': Put(map, "HorseshoesPin", cell); break;
                    case 'X': Put(map, "ChessTable", cell); break;
                    case 'R': Put(map, "SimpleResearchBench", cell, Rot4.North); break;
                    case 'B': Put(map, "Bed", cell, Rot4.South); break;
                    case 'M': ((Building_Bed)Put(map, "Bed", cell, Rot4.South)).Medical = true; break;
                    case 'Q': Put(map, "Bed", cell, Rot4.South); break; // Becomes a prison bed once the room is closed.
                    case 'b': Put(map, "Battery", cell, Rot4.North).TryGetComp<CompPowerBattery>().SetStoredEnergyPct(0.8f); break;
                    case 'O': Put(map, "SolarGenerator", cell); break;
                    case 'w': Put(map, "Sandbags", cell); break;
                    case 't': Put(map, "Turret_MiniTurret", cell).TryGetComp<CompRefuelable>()?.Refuel(1000); break;
                    case 'f': cold.Add(cell); break;
                    case 's': store.Add(cell); break;
                    case 'g': field.Add(cell); break;
                }
            }
        }
        for (int row = 0; row <= top; row++) for (int column = 0; column < Width; column++) if (Inside(column, row)) map.roofGrid.SetRoof(At(column, row), RoofDefOf.RoofConstructed);
        map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
        foreach (int column in (int[])[35, 39]) At(column, 30).GetFirstThing<Building_Bed>(map).ForPrisoners = true;
        // Without this the room does not count as a cell, and nobody brings food.
        At(37, 27).GetRoom(map).Notify_RoomShapeChanged();
        if (!At(37, 27).IsInPrisonCell(map)) throw new InvalidOperationException("The prison room is not a prison cell");

        var food = Stockpile(map, cold, StorageSettingsPreset.DefaultStockpile, StoragePriority.Important);
        food.settings.filter.SetDisallowAll();
        food.settings.filter.SetAllow(ThingCategoryDefOf.Foods, true);
        var things = Stockpile(map, store, StorageSettingsPreset.DefaultStockpile, StoragePriority.Normal);
        things.settings.filter.SetAllow(ThingCategoryDefOf.Foods, false);
        // Bodies go outside, out of sight of the base.
        Stockpile(map, new CellRect(run.baseX - 13, run.baseZ + 24, 9, 12).Cells.Where(cell => cell.InBounds(map) && cell.Standable(map)).ToList(), StorageSettingsPreset.CorpseStockpile, StoragePriority.Low);
        var rice = new Zone_Growing(map.zoneManager);
        map.zoneManager.RegisterZone(rice);
        foreach (var cell in field) rice.AddCell(cell);
        rice.SetPlantDefToGrow(DefDatabase<ThingDef>.GetNamed("Plant_Rice"));
        foreach (var cell in field.Where((_, i) => i % 3 != 0)) ((Plant)GenSpawn.Spawn(rice.GetPlantDefToGrow(), cell, map)).Growth = 0.2f + 0.7f * (cell.x - run.baseX - 28) / 12;
        foreach (var cell in Base.ExpandedBy(3).Cells) map.areaManager.Home[cell] = true; // Fires are put out and damage is repaired there.
        Find.PlaySettings.autoRebuild = true;

        void Bill(int column, int row, string recipe, Action<Bill_Production> set)
        {
            var bill = (Bill_Production)DefDatabase<RecipeDef>.GetNamed(recipe).MakeNewBill();
            set(bill);
            ((IBillGiver)At(column, row).GetEdifice(map)).BillStack.AddBill(bill);
        }
        Bill(11, 30, "CookMealSimple", bill => (bill.repeatMode, bill.targetCount) = (BillRepeatModeDefOf.TargetCount, 24));
        Bill(11, 26, "ButcherCorpseFlesh", bill => bill.repeatMode = BillRepeatModeDefOf.Forever);
    }

    private static Zone_Stockpile Stockpile(Map map, List<IntVec3> cells, StorageSettingsPreset preset, StoragePriority priority)
    {
        var zone = new Zone_Stockpile(preset, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (var cell in cells) zone.AddCell(cell);
        zone.settings.Priority = priority;
        return zone;
    }

    private static void Settle(Map map)
    {
        (string skill, string gun, bool vest)[] roles =
            [("Cooking", "Gun_BoltActionRifle", false), ("Medicine", "Gun_BoltActionRifle", false), ("Construction", "Gun_AssaultRifle", true), ("Plants", "Gun_HeavySMG", true), ("Social", "Gun_AssaultRifle", true), ("Crafting", "Gun_PumpShotgun", true), ("Intellectual", "Gun_MachinePistol", false)];
        for (int i = 0; i < roles.Length; i++)
        {
            Pawn pawn;
            int tries = 0;
            do pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, mustBeCapableOfViolence: true, allowAddictions: false, prohibitedTraits: [TraitDefOf.Brawler], fixedIdeo: Faction.OfPlayer.ideos?.PrimaryIdeo,
                forcedXenotype: ModsConfig.BiotechActive ? XenotypeDefOf.Baseliner : null, biologicalAgeRange: new FloatRange(21, 48)));
            while (pawn.CombinedDisabledWorkTags != WorkTags.None && ++tries < 200);
            GenSpawn.Spawn(pawn, At(4 + 5 * i, 32), map);
            foreach (var skill in pawn.skills.skills)
            {
                bool own = skill.def.defName == roles[i].skill;
                skill.Level = own ? 12 : skill.def == SkillDefOf.Shooting ? 7 + i % 3 : 3 + Pick(4);
                if (own) skill.passion = Passion.Major;
            }
            pawn.playerSettings.selfTend = true; // When nobody else can.
            pawn.equipment.DestroyAllEquipment();
            Arm(pawn, roles[i].gun);
            foreach (string name in roles[i].vest ? (string[])["Apparel_FlakVest", "Apparel_SimpleHelmet"] : ["Apparel_SimpleHelmet"])
            {
                var def = DefDatabase<ThingDef>.GetNamed(name);
                var worn = (Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
                pawn.apparel.Wear(worn, false);
                pawn.outfits.forcedHandler.SetForced(worn, true);
            }
            Employ(pawn, roles[i].skill);
            foreach (var need in pawn.needs.AllNeeds) need.CurLevelPercentage = 0.8f; // An ordinary morning, not the day they landed.
        }
        Find.PlaySettings.useWorkPriorities = true;
        Find.GameEnder.CheckOrUpdateGameOver(); // For a moment there was nobody.

        // With Biotech there may be no ordinary pirates, but always some kind of permanent enemy.
        if (Find.FactionManager.AllFactionsVisible.FirstOrDefault(faction => faction.def.humanlikeFaction && faction.def.permanentEnemy) is not { } pirates) return;
        var prisoner = PawnGenerator.GeneratePawn(new PawnGenerationRequest(pirates.RandomPawnKind(), pirates, forceGenerateNewPawn: true, forceNoGear: true, developmentalStages: DevelopmentalStage.Adult));
        GenSpawn.Spawn(prisoner, At(37, 27), map);
        foreach (var need in prisoner.needs.AllNeeds) need.CurLevelPercentage = 0.7f;
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        prisoner.guest.SetExclusiveInteraction(PrisonerInteractionModeDefOf.AttemptRecruit);
    }

    private static void Arm(Pawn pawn, string gun)
    {
        var weapon = (ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(gun));
        weapon.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, null);
        pawn.equipment.AddEquipment(weapon);
    }

    // 1 is first. What someone is good at comes first, and there is always a second one for what the colony can't do without.
    private static void Employ(Pawn pawn, string skill)
    {
        pawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
        foreach (var work in DefDatabase<WorkTypeDef>.AllDefs.Where(work => !pawn.WorkTypeIsDisabled(work)))
            pawn.workSettings.SetPriority(work, work.defName switch
            {
                "Firefighter" or "Patient" or "PatientBedRest" or "BasicWorker" => 1,
                "Doctor" => skill is "Medicine" or "Social" ? 1 : 2,
                "Cooking" => skill == "Cooking" ? 1 : skill == "Crafting" ? 3 : 0,
                "Warden" => skill == "Social" ? 1 : 4,
                "Construction" => skill is "Construction" or "Crafting" ? 1 : 3,
                "Growing" => skill == "Plants" ? 1 : skill is "Construction" or "Social" ? 2 : 3,
                "Hauling" => skill is "Crafting" or "Intellectual" ? 2 : 3,
                "Cleaning" => 3,
                "Research" => skill == "Intellectual" ? 3 : 4,
                "PlantCutting" or "Handling" => 4,
                _ => 0, // Nobody leaves the base to hunt, mine or fish.
            });
    }

    private static void Supply(Map map)
    {
        foreach (var (name, count) in ((string, int)[])[("Steel", 900), ("WoodLog", 300), ("BlocksGranite", 450), ("ComponentIndustrial", 25), ("Cloth", 150), ("Silver", 3000), ("Gold", 250), ("Plasteel", 250), ("ComponentSpacer", 4), ("MedicineIndustrial", 25), ("MedicineHerbal", 20)])
            Give(map, name, count, At(8, 19));
        foreach (string coat in (string[])["Apparel_Parka", "Apparel_Duster"]) for (int i = 0; i < 7; i++) Give(map, coat, 1, At(8, 19)); // They put them on when it gets cold or hot.
        foreach (var (name, count) in ((string, int)[])[("RawRice", 700), ("MealSurvivalPack", 30), ("MealSimple", 20)])
            Give(map, name, count, At(4, 27));
    }

    private static void Give(Map map, string name, int count, IntVec3 near)
    {
        var def = DefDatabase<ThingDef>.GetNamed(name);
        var room = near.GetRoom(map);
        while (count > 0)
        {
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            thing.stackCount = Math.Min(count, def.stackLimit);
            count -= thing.stackCount;
            GenPlace.TryPlaceThing(thing, near, map, ThingPlaceMode.Near, null, cell => cell.GetRoom(map) == room);
        }
    }

    // ---- The player: fighting, twice a second ----

    private static void Defend()
    {
        var map = LongMap;
        int now = Find.TickManager.TicksGame;
        var threats = map.attackTargetsCache.TargetsHostileToColony.Where(target => target.Thing.Spawned && GenHostility.IsActiveThreatToPlayer(target)).Select(target => target.Thing).ToList();
        if (threats.Count == 0)
        {
            if (fightStart >= 0 && now - lastThreat > GenDate.TicksPerHour / 2) EndFight(map);
            return;
        }
        lastThreat = now;
        var center = BaseCenter;
        var closest = threats.MinBy(threat => threat.Position.DistanceToSquared(center));
        bool near = Base.ExpandedBy(NearBase).Contains(closest.Position);
        if (fightStart < 0)
        {
            (fightStart, lastNear, fightDown, fightLost, mostEnemies, shotsTaken) = (now, now, run.wentDown, run.lost.Count, 0, 0);
            run.fights++;
            var cause = run.events.LastOrDefault(each => each.Kind != "" && DayNow - each.Day < 1.5f);
            fightWith = $"{cause?.Short ?? "no threat of the last day"}; {string.Join(", ", threats.GroupBy(threat => threat.def.label).Select(group => $"{group.Count()} {group.Key}"))}";
        }
        mostEnemies = Math.Max(mostEnemies, threats.Count);
        if (near) lastNear = now;
        // Two pictures of each fight: when they come close, and in the middle of it.
        if (near && shotsTaken == 0) Picture(BaseCenter, 34);
        else if (shotsTaken == 1 && now - fightStart > 1500 && closest.Position.DistanceTo(center) < NearBase) Picture(new IntVec3((closest.Position.x + center.x) / 2, 0, (closest.Position.z + center.z) / 2), 26);
        void Picture(IntVec3 at, float size) => Shots.Enqueue(($"day-{(int)DayNow:000}-fight-{run.fights}-{(shotsTaken++ == 0 ? "a" : "b")}", at, size));
        // Those who only wait or besiege are attacked after a while, as nobody can stay awake forever.
        // Those who land inside the base are first awaited at the sandbags, where everyone and the turrets shoot together, instead of one by one in the bedrooms.
        bool inside = Base.Contains(closest.Position);
        bool attack = now - lastNear > 3 * GenDate.TicksPerHour || inside && now - fightStart > GenDate.TicksPerHour;

        if (!near) Nurse();
        int post = 0;
        var ours = map.mapPawns.FreeColonistsSpawned.OrderBy(pawn => pawn.thingIDNumber).ToList(); // A copy: the game fills the same list again each time someone asks for it.
        foreach (var pawn in ours)
        {
            if (pawn.Downed || pawn.InMentalState || pawn.WorkTagIsDisabled(WorkTags.Violent) || pawn.DevelopmentalStage != DevelopmentalStage.Adult) continue;
            var place = At(PostColumns[post++ % PostColumns.Length], PostRow);
            if (!near && pawn.CurJobDef == JobDefOf.TendPatient) continue;
            // The badly hurt go to bed, where the doctor finds them.
            if (pawn.health.summaryHealth.SummaryHealthPercent < 0.5f || pawn.health.hediffSet.BleedRateTotal > 1.5f || pawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving) < 0.4f)
            {
                if (pawn.Drafted) pawn.drafter.Drafted = false;
                continue;
            }
            // On fire, they only put themselves out while they are not drafted.
            if (pawn.IsBurning())
            {
                if (pawn.Drafted) pawn.drafter.Drafted = false;
                continue;
            }
            if (!pawn.Drafted) pawn.drafter.Drafted = true;
            if (pawn.CurJobDef == JobDefOf.Rescue || pawn.stances.FullBodyBusy) continue;
            if (Fetch(pawn, ours, threats)) continue;
            var verb = pawn.CurrentEffectiveVerb;
            if (verb != null && !verb.IsMeleeAttack && threats.Any(threat => verb.CanHitTarget(threat)))
            {
                if (pawn.CurJobDef == JobDefOf.Goto && pawn.Position != place && attack) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced); // Close enough to shoot.
                if (attack || pawn.Position == place) continue;
            }
            if (attack)
            {
                var target = inside ? threats.MinBy(threat => threat.Position.DistanceToSquared(pawn.Position)) : closest;
                if (pawn.CurJobDef == JobDefOf.Goto) continue;
                if (verb == null || verb.IsMeleeAttack) pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.AttackMelee, target));
                else if (CastPositionFinder.TryFindCastPosition(new CastPositionRequest { caster = pawn, target = target, verb = verb, maxRangeFromTarget = verb.EffectiveRange * 0.9f, wantCoverFromTarget = true }, out var spot)) Go(pawn, spot);
            }
            else if (pawn.Position != place) Go(pawn, place);
        }
    }

    private static void Go(Pawn pawn, IntVec3 cell)
    {
        if (pawn.CurJobDef == JobDefOf.Goto && pawn.CurJob.targetA.Cell == cell || !pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly)) return;
        pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, cell));
    }

    // Someone is down and nobody dangerous is close: the nearest one brings them to a bed.
    private static bool Fetch(Pawn pawn, List<Pawn> ours, List<Thing> threats)
    {
        var down = ours.Where(each => each.Downed && !each.InBed() && !threats.Any(threat => threat.Position.InHorDistOf(each.Position, 14))
            && !ours.Any(other => other.CurJobDef == JobDefOf.Rescue && other.CurJob.targetA.Thing == each)).OrderBy(each => each.Position.DistanceToSquared(pawn.Position)).FirstOrDefault();
        if (down == null || !pawn.CanReserveAndReach(down, PathEndMode.ClosestTouch, Danger.Deadly) || RestUtility.FindBedFor(down, pawn, false) is not { } bed) return false;
        var job = JobMaker.MakeJob(JobDefOf.Rescue, down, bed);
        job.count = 1;
        return pawn.jobs.TryTakeOrderedJob(job);
    }

    // The worst wounds first, each by the best doctor who is free, even one who is hurt too. Left to their work priorities, both doctors would lie in bed while the others cook.
    private static void Nurse()
    {
        var ours = LongMap.mapPawns.FreeColonistsSpawned.ToList();
        var free = ours.Where(pawn => !pawn.Downed && !pawn.InMentalState && !pawn.IsBurning() && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) && pawn.DevelopmentalStage == DevelopmentalStage.Adult && pawn.CurJobDef != JobDefOf.TendPatient && pawn.CurJobDef != JobDefOf.Rescue)
            .OrderBy(pawn => pawn.health.hediffSet.BleedRateTotal > 1).ThenByDescending(pawn => pawn.skills.GetSkill(SkillDefOf.Medicine).Level).ToList();
        foreach (var down in ours.Where(pawn => pawn.Downed && !pawn.InBed())) if (free.Find(pawn => Fetch(pawn, ours, [])) is { } carrier) free.Remove(carrier);
        foreach (var patient in ours.Where(pawn => pawn.InBed() && HealthAIUtility.ShouldBeTendedNowByPlayer(pawn) && !ours.Any(other => other.CurJobDef == JobDefOf.TendPatient && other.CurJob.targetA.Thing == pawn)).OrderByDescending(pawn => pawn.health.hediffSet.BleedRateTotal))
        {
            if (free.Find(pawn => pawn != patient && pawn.CanReserveAndReach(patient, PathEndMode.ClosestTouch, Danger.Deadly)) is not { } doctor) continue;
            var medicine = HealthAIUtility.FindBestMedicine(doctor, patient);
            if (doctor.jobs.TryTakeOrderedJob(medicine == null ? JobMaker.MakeJob(JobDefOf.TendPatient, patient) : JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine))) free.Remove(doctor);
        }
    }

    private static void EndFight(Map map)
    {
        Watch();
        var ours = map.mapPawns.FreeColonistsSpawned.ToList();
        var standing = ours.Where(pawn => !pawn.Downed).ToList();
        foreach (var pawn in standing) if (pawn.Drafted) pawn.drafter.Drafted = false;
        Nurse();
        if (standing.Count > 0) run.won++;
        string Day(int tick) => $"{tick / (float)GenDate.TicksPerDay:0.00}";
        run.fightLog.Add($"day {Day(fightStart)} to {Day(lastThreat)}: {fightWith}. At most {mostEnemies} enemies at once. {run.wentDown - fightDown} times one of us went down, {run.lost.Count - fightLost} lost. {(standing.Count > 0 ? "Won" : "Nobody was left standing")}.");
        fightStart = -1;
        // Loot and bodies are cleared away, as a player would.
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(thing => thing.IsForbidden(Faction.OfPlayer) && Base.ExpandedBy(NearBase).Contains(thing.Position)).ToList()) thing.SetForbidden(false, false);
        // One of the enemies who are down goes to prison, if there is a bed.
        var enemy = map.mapPawns.AllPawnsSpawned.FirstOrDefault(pawn => pawn.RaceProps.Humanlike && pawn.Downed && pawn.HostileTo(Faction.OfPlayer) && !pawn.IsPrisoner && Base.ExpandedBy(NearBase).Contains(pawn.Position));
        if (enemy == null || standing.FirstOrDefault(pawn => pawn.CurJobDef != JobDefOf.Rescue && pawn.CurJobDef != JobDefOf.TendPatient && pawn.CanReserveAndReach(enemy, PathEndMode.ClosestTouch, Danger.Some)) is not { } guard) return;
        if (RestUtility.FindBedFor(enemy, guard, false, false, GuestStatus.Prisoner) is not { } cell) return;
        var capture = JobMaker.MakeJob(JobDefOf.Capture, enemy, cell);
        capture.count = 1;
        guard.jobs.TryTakeOrderedJob(capture);
    }

    // ---- The player: everything else ----

    // Who went down or is gone, and who runs the story.
    private static void Watch()
    {
        string who = Master.AiInCharge ? "AI" : Master.Backup.defName;
        InCharge[who] = InCharge.GetValueOrDefault(who) + 1;
        var ours = Ours;
        foreach (var pawn in ours) if (Known.TryAdd(pawn, false)) { if (DayNow > 0.01f) run.joined.Add($"{When}: {Colony.Tag(pawn)}"); }
        foreach (var (pawn, wasDown) in Known.ToList())
        {
            if (pawn.Downed && !wasDown && !pawn.Dead) run.wentDown++;
            Known[pawn] = pawn.Downed;
            if (ours.Contains(pawn)) continue;
            Known.Remove(pawn);
            run.lost.Add($"{When}: {Colony.Tag(pawn)} {(pawn.Dead ? "died" : "is gone (taken, left or banished)")}{(fightStart >= 0 ? " during a fight" : "")}");
        }
    }

    private static readonly AccessTools.FieldRef<DiaOption, string> OptionText = AccessTools.FieldRefAccess<DiaOption, string>("text");

    private static void CloseQuestions()
    {
        foreach (var window in Find.WindowStack.Windows.Where(window => window.forcePause).ToList()) window.Close(false);
    }

    // Every hour of the game.
    private static void Chores()
    {
        var map = LongMap;
        CloseQuestions();
        AnswerLetters();
        if (fightStart >= 0) return;
        AcceptQuests();
        // What the colony can't live without. Every time is written down, because a real player would have to earn it.
        int people = map.mapPawns.FreeColonistsAndPrisonersCount;
        if (FoodDays(map) < 2) Help(map, "RawRice", 60 * people, At(4, 27), "less than two days of food");
        int Stock(string name) => Colony.Stock(map, DefDatabase<ThingDef>.GetNamed(name)).Sum(thing => thing.stackCount);
        if (Stock("MedicineIndustrial") + Stock("MedicineHerbal") < 6) Help(map, "MedicineIndustrial", 15, At(8, 19), "medicine was running out");
        if (Stock("Steel") < 100) Help(map, "Steel", 300, At(8, 19), "steel for repairs was running out");
        if (Stock("ComponentIndustrial") < 4) Help(map, "ComponentIndustrial", 8, At(8, 19), "components for repairs were running out");
        if (Stock("BlocksGranite") < 50) Help(map, "BlocksGranite", 150, At(8, 19), "stone for repairs was running out");

        foreach (var pawn in map.mapPawns.FreeColonistsSpawned.Where(pawn => !pawn.Downed && !pawn.Drafted && !pawn.InMentalState).ToList())
        {
            // Those who joined get work, and those without a gun take one from the store.
            if (pawn.workSettings is { EverWork: true } work && !run.employed.Contains(pawn.thingIDNumber))
            {
                run.employed.Add(pawn.thingIDNumber);
                if (DayNow > 0.1f) Employ(pawn, pawn.skills.skills.MaxBy(skill => skill.Level).def.defName);
            }
            if (pawn.equipment?.Primary != null || pawn.WorkTagIsDisabled(WorkTags.Violent) || pawn.CurJobDef == JobDefOf.Equip) continue;
            var gun = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Where(thing => thing.def.IsRangedWeapon && !thing.IsForbidden(Faction.OfPlayer) && pawn.CanReserveAndReach(thing, PathEndMode.ClosestTouch, Danger.Some) && EquipmentUtility.CanEquip(thing, pawn))
                .MaxByWithFallback(thing => thing.MarketValue);
            if (gun != null) pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Equip, gun));
        }
        if (Find.ResearchManager.GetProject() == null && DefDatabase<ResearchProjectDef>.AllDefs.Where(each => each.baseCost > 0 && each.CanStartNow).OrderBy(each => each.baseCost).FirstOrDefault() is { } next) Find.ResearchManager.SetCurrentProject(next);
    }

    private static void Help(Map map, string name, int count, IntVec3 where, string why)
    {
        Give(map, name, count, where);
        run.help.Add($"{When}: {count} {name}, because {why}");
    }

    private static void AnswerLetters()
    {
        string[] notAnswers = ["PostponeLetter", "JumpToLocation", "ViewRelatedQuest", "Close"];
        foreach (var letter in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().ToList())
        {
            if (letter is ChoiceLetter_Story or ChoiceLetter_Custom or ChoiceLetter_AcceptJoiner or ChoiceLetter_AcceptVisitors or ChoiceLetter_RansomDemand or ChoiceLetter_AcceptCreepJoiner)
            {
                var options = letter.Choices.Where(option => !option.disabled && option.action != null && !notAnswers.Any(key => OptionText(option) == key.Translate())).ToList();
                if (options.Count == 0) continue;
                var chosen = options[Pick(options.Count)];
                // Nobody who needs every hand sends a newcomer away. The first option is to accept.
                if (letter is ChoiceLetter_AcceptJoiner && LongMap.mapPawns.FreeColonistsSpawned.Count(pawn => !pawn.Downed) < 4) chosen = options[0];
                run.answers.Add($"{When}: \"{Text.Clean(letter.Label.Resolve(), 60)}\": {Text.Clean(OptionText(chosen), 100)} ({options.Count} possible)");
                chosen.action();
            }
            else if (letter is not ChoiceLetter_BabyBirth && Find.TickManager.TicksGame - letter.arrivalTick > GenDate.TicksPerDay / 2) Find.LetterStack.RemoveLetter(letter);
        }
    }

    // About half of what is offered, decided once for each.
    private static void AcceptQuests()
    {
        foreach (var quest in Find.QuestManager.QuestsListForReading.Where(quest => quest.State == QuestState.NotYetAccepted && !quest.hidden && !run.quests.Contains(quest.id)).ToList())
        {
            run.quests.Add(quest.id);
            string name = Text.Clean(quest.name, 60);
            if (Pick(2) == 0) { run.answers.Add($"{When}: quest \"{name}\" left alone"); continue; }
            var by = quest.RequiresAccepter ? LongMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(pawn => QuestUtility.CanPawnAcceptQuest(pawn, quest)) : null;
            if (!QuestUtility.CanAcceptQuest(quest) || (quest.RequiresAccepter && by == null)) { run.answers.Add($"{When}: quest \"{name}\" can't be accepted"); continue; }
            foreach (var rewards in quest.PartsListForReading.OfType<QuestPart_Choice>().Where(part => part.choices.Count > 1).ToList()) rewards.Choose(rewards.choices[Pick(rewards.choices.Count)]);
            quest.Accept(by);
            run.answers.Add($"{When}: quest \"{name}\" accepted");
        }
    }
}
#endif
