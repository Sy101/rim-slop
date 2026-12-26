#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

public partial class SelfTest
{
    private static Pawn unlucky;
    private static void Throws() => throw new InvalidOperationException("a broken mod");
    private static void ThrowsForOne(Trait __instance) { if (__instance.pawn == unlucky) Throws(); }

    // Stands in for RimTalk's hidden condition.
    private class Hediff_StandIn<T> : Hediff { public T Personality; public override bool Visible => false; }

    private static IEnumerable<int> WhatTheAiKnows()
    {
        var scan = new Scan();
        while (!scan.Tick()) yield return 0;
        var log = (List<LogLine>)Master.Log;
        string Report() => Briefing.Write(Master, scan, Map, out _);
        string PartOf(string report, string title) => report.Split("\n--- " + title).ElementAtOrDefault(1)?.Split("\n--- ")[0] ?? "";
        string LineOf(Pawn pawn) => PartOf(Report(), "PEOPLE").Split('\n').FirstOrDefault(line => line.StartsWith(Colony.Tag(pawn) + ":")) ?? "";
        string Look(string query) => Briefing.Lookup(new JsonObject { ["kind"] = "colonist", ["query"] = query }, Master, scan);
        var outside = Find.FactionManager.AllFactionsVisible.First(faction => !faction.IsPlayer && faction.HasName && faction.leader != null && faction.CanEverGiveGoodwillRewards && !faction.HostileTo(Faction.OfPlayer));
        int listed = Set.peopleListed;
        Set.peopleListed = 100;
        var made = new List<Pawn>();
        Pawn New(PawnKindDef kind, Faction faction, Gender gender, float age)
        {
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, fixedBiologicalAge: age, fixedChronologicalAge: age + 80, fixedGender: gender, canGeneratePawnRelations: false, mustBeCapableOfViolence: kind == PawnKindDefOf.Colonist));
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(Map.mapPawns.FreeColonistsSpawned.First().Position, Map, 8), Map);
            made.Add(pawn);
            return pawn;
        }

        var rich = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Female, 34);
        Pawn wife = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Female, 36), son = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 14), brother = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 30),
            mother = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Female, 60), rival = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 40);
        (rich.Name, rival.Name) = (new NameTriple("Marianne", "Moss", "Okafor"), new NameTriple("Tobias", "Grit", "Hale"));
        rich.relations.AddDirectRelation(PawnRelationDefOf.Spouse, wife);
        son.relations.AddDirectRelation(PawnRelationDefOf.Parent, rich);
        rich.relations.AddDirectRelation(PawnRelationDefOf.Parent, mother);
        brother.relations.AddDirectRelation(PawnRelationDefOf.Parent, mother);
        for (int i = 0; i < 6; i++) rich.needs.mood.thoughts.memories.TryGainMemory(ThoughtDefOf.HadAngeringFight, rival);
        rich.story.traits.allTraits.Clear();
        rich.story.traits.GainTrait(new Trait(TraitDefOf.Kind));
        (rich.story.Childhood, rich.story.Adulthood) = (Able(BackstorySlot.Childhood), Able(BackstorySlot.Adulthood));
        static BackstoryDef Able(BackstorySlot slot) => DefDatabase<BackstoryDef>.AllDefs.First(past => past.slot == slot && past.workDisables == WorkTags.None && past.shuffleable && past.description != null);
        rich.Notify_DisabledWorkTypesChanged();
        foreach (var old in rich.health.hediffSet.hediffs.ToList()) rich.health.RemoveHediff(old);
        rich.skills.GetSkill(SkillDefOf.Medicine).Level = 14;
        rich.skills.GetSkill(SkillDefOf.Medicine).passion = Passion.Major;
        var body = rich.health.hediffSet;
        rich.health.AddHediff(DefDatabase<HediffDef>.GetNamed("BionicArm"), body.GetNotMissingParts().First(part => part.def == BodyPartDefOf.Shoulder));
        rich.health.AddHediff(HediffDefOf.MissingBodyPart, body.GetNotMissingParts().First(part => part.def.defName == "Toe"));
        rich.health.AddHediff(HediffMaker.MakeHediff(DefDatabase<HediffDef>.GetNamed("AlcoholAddiction"), rich));
        rich.health.AddHediff(DefDatabase<HediffDef>.GetNamed("Flu")).Severity = 0.4f;
        if (ModsConfig.RoyaltyActive) rich.ChangePsylinkLevel(2, false);
        if (ModsConfig.BiotechActive)
        {
            var child = (Hediff_Pregnant)rich.health.AddHediff(HediffDefOf.PregnantHuman);
            child.SetParents(null, brother, null);
            child.Severity = 0.5f;
            rich.genes.SetXenotype(DefDatabase<XenotypeDef>.GetNamed("Dirtmole"));
        }
        if (ModsConfig.IdeologyActive && !Find.IdeoManager.classicMode) rich.Ideo.PreceptsListForReading.OfType<Precept_RoleSingle>().FirstOrDefault(role => role.RequirementsMet(rich))?.Assign(rich, false);
        rich.records.AddTo(RecordDefOf.KillsHumanlikes, 3);
        rich.playerSettings.joinTick = Find.TickManager.TicksGame - 3 * GenDate.TicksPerDay;
        Master.Record($"{Colony.Tag(rich)} opened the old vault");
        Hediff StandIn<T>(T personality)
        {
            var hediff = (Hediff_StandIn<T>)HediffMaker.MakeHediff(new HediffDef { defName = "RimTalk_PersonaData", label = "RimTalk Persona", hediffClass = typeof(Hediff_StandIn<T>), isBad = false }, rich);
            hediff.Personality = personality;
            rich.health.AddHediff(hediff);
            return hediff;
        }
        // With the real mod (-WorkshopMods 2009463077,3551203752), RimTalk has already picked a text itself.
        const string Written = "Haughty, <b>proud</b>, and {pompous}.\nSpeaks down to others with effortless superiority.";
        var rimTalk = AccessTools.TypeByName("RimTalk.Data.PersonaService");
        string picked = "";
        Hediff persona = null;
        if (rimTalk == null) persona = StandIn(Written);
        else
        {
            string given = (string)AccessTools.Method(rimTalk, "GetPersonality").Invoke(null, [rich]);
            picked = Look(Colony.Tag(rich));
            Check(!given.NullOrEmpty() && picked.Contains($"\nHow they talk and act: {Text.Clean(given, 300)}\n"), "the personality the real RimTalk gave somebody is in their file: " + given);
            AccessTools.Method(rimTalk, "SetPersonality").Invoke(null, [rich, Written]);
        }

        string line = LineOf(rich);
        string healer = SkillDefOf.Medicine.label;
        string[] wanted = ["female 34", rich.story.Adulthood.TitleFor(Gender.Female), "wife " + wife.LabelShort, "son " + son.LabelShort, "brother " + brother.LabelShort, "rival Grit", "mood ", healer + " 14", "flu"];
        Check(wanted.All(want => line.Contains(want, StringComparison.OrdinalIgnoreCase)), $"one line says who somebody is ({line.Length} characters), missing: {string.Join(", ", wanted.Where(want => !line.Contains(want, StringComparison.OrdinalIgnoreCase)))}: {line}");
        if (ModsConfig.BiotechActive) Check(line.Contains("dirtmole", StringComparison.OrdinalIgnoreCase), "with what they are, if it is not a plain human");

        string Saved() => Scribe.saver.DebugOutputFor(rich);
        Look(Colony.Tag(rich)); // The game works some things out only when somebody asks, such as thoughts.
        string before = Saved();
        ulong dice = (ulong)AccessTools.PropertyGetter(typeof(Rand), "StateCompressed").Invoke(null, null);
        string file = Look(Colony.Tag(rich));
        Check(Saved() == before && dice == (ulong)AccessTools.PropertyGetter(typeof(Rand), "StateCompressed").Invoke(null, null), "looking somebody up changes neither them nor the dice");
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "person.txt"), $"{line}\n\n{file}\n\n{Look($"#{rich.thingIDNumber} health")}\n\n{Look($"#{rich.thingIDNumber} relationships and genes")}\n\n{picked}");
        wanted = ["Marianne 'Moss' Okafor", "34 years old (born 114 years ago)", "birthday in", "Now: ", "Childhood: ", "Adulthood: ", "Trait: Kind", "\nHow they talk and act: Haughty, proud, and (pompous). Speaks down to others with effortless superiority.\n", healer + " 14++", "flu", "Missing: ", "bionic arm", "Addicted to: alcohol", "Mood ", "On their mind: ",
            "Wife: " + Colony.Tag(wife), "Son: ", "Brother: ", "Mother: ", "Thinks of them", Colony.Tag(rival), "Wears: ", "In the colony since ", "opened the old vault"];
        Check(wanted.All(file.Contains) && file.Length <= Character.MaxFile + 100, $"the file has everything ({file.Length} characters), missing: {string.Join(", ", wanted.Where(want => !file.Contains(want)))}");
        var hidden = rich.health.hediffSet.hediffs.Where(hediff => !hediff.Visible && !hediff.def.isBad).ToList();
        Check(hidden.Count > 0 && !hidden.Any(hediff => file.Contains(hediff.Label)), "and conditions a mod keeps hidden are not named: " + string.Join(", ", hidden.Select(hediff => hediff.Label)));
        Check(!line.Contains("Haughty"), "but how somebody talks is not in their line, which costs tokens with every plan");
        if (rimTalk == null)
        {
            rich.health.RemoveHediff(persona);
            string without = Look(Colony.Tag(rich));
            persona = StandIn(7);
            string changed = Look(Colony.Tag(rich));
            rich.health.RemoveHediff(persona);
            Check(new[] { without, changed }.All(each => each.Contains("Trait: Kind") && each.Contains("Wears: ") && !each.Contains("How they talk")), "without RimTalk, or with one that keeps something else there, only that line is missing");
        }
        if (ModsConfig.BiotechActive) Check(file.Contains($"Pregnant: 50") && file.Contains("father " + Colony.Tag(brother)), "a child on its way is in it");
        if (ModsConfig.RoyaltyActive) Check(Look($"#{rich.thingIDNumber} powers").Contains("Psylink level "), "and so are psychic powers");
        string narrow = Look($"#{rich.thingIDNumber} health"), two = Look($"#{rich.thingIDNumber} relationships, genes");
        Check(narrow.Contains("Missing: ") && !narrow.Contains("Childhood") && two.Contains("Wife: ") && two.Contains("Genes: ") && !two.Contains("Wears"), "one topic or two can be asked for alone: " + narrow + " / " + two);
        Check(Look("Marianne Okafor").Contains("Trait: Kind") && Look("okafor").Contains("Trait: Kind") && Look("Nobody Atall").Contains("knows nobody"), "any of their names will do");
        for (int i = 0; i < 40; i++) log.Add(new LogLine { tick = Find.TickManager.TicksGame, text = $"{Colony.Tag(rich)} {new string((char)('a' + i % 26), 200)} end" });
        string small = Character.File(Colony.Tag(rich), 2000), history = Look($"#{rich.thingIDNumber} history");
        Check(small.Length <= 2000 && small.Contains("No room for everything about: ") && small.Contains($"Look up \"#{rich.thingIDNumber} "), $"what does not fit is named ({small.Length}): {small.Split('\n')[^1]}");
        Check(history.Length <= Character.MaxFile + 100 && history.Split('\n').Where(each => each.Contains("Moss") && each.StartsWith("day")).All(each => each.EndsWith("end") || each.Contains("vault")), "and no line is cut in the middle");
        log.RemoveRange(log.Count - 40, 40);

        var prisoner = New(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction(), Gender.Male, 28);
        prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        var guest = New(PawnKindDefOf.Villager, outside, Gender.Female, 28);
        guest.guest.SetGuestStatus(Faction.OfPlayer);
        var visitor = New(PawnKindDefOf.Villager, outside, Gender.Female, 29);
        string all = PartOf(Report(), "PEOPLE");
        Check(LineOf(prisoner).Contains("prisoner from ") && LineOf(guest).Contains("guest from " + Text.Clean(outside.Name, 40)) && !all.Contains($"#{visitor.thingIDNumber}:"), $"prisoners and guests are marked as such: {LineOf(guest)}");
        Check(Look(Colony.Tag(prisoner)).Contains("As a prisoner: ") && Look("#" + visitor.thingIDNumber).Contains(" of " + Text.Clean(outside.Name, 40)), "a prisoner and a visitor have a file too: " + Look("#" + visitor.thingIDNumber).Split('\n')[1]);
        string leader = Look(outside.leader.Name.ToStringFull);
        Check(leader.Contains("leader of " + Text.Clean(outside.Name, 40)) && leader.Contains("Childhood: ") && leader.Contains("somewhere else in the world"), "and so has the leader of a faction: " + string.Join(" / ", leader.Split('\n').Take(4)));
        Check(Briefing.Lookup(new JsonObject { ["kind"] = "faction", ["query"] = outside.Name }, Master, scan).Contains(Colony.Tag(outside.leader)), "whom the faction lookup names with their number");
        var check = new Check(scan, Map) { At = "test" };
        Steps.CheckList([new JsonObject { ["do"] = "illness", ["name"] = "Flu", ["who"] = Colony.Tag(guest) }], check);
        Check(check.Errors.Count == 1 && check.Errors[0].Contains("only a letter"), "the AI hears why a step can't be about a guest: " + check.Errors.FirstOrDefault());
        Master.Schedule("Guest story", [new JsonObject { ["do"] = "letter", ["title"] = "Guest", ["text"] = $"{Colony.Tag(guest)} sings." }], Find.TickManager.TicksGame + 60_000);
        guest.Kill(null);
        Check(Master.Plans.All(item => item.title != "Guest story") && Look("#" + guest.thingIDNumber).Contains("DEAD."), "what was planned about a guest who died is withdrawn, and the dead can still be looked up");

        int alreadyMade = made.Count;
        Pawn Young(DevelopmentalStage stage)
        {
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, allowDowned: true, developmentalStages: stage));
            GenSpawn.Spawn(pawn, rich.Position, Map);
            made.Add(pawn);
            return pawn;
        }
        bool WentDown(Pawn pawn) => log.Any(entry => entry.text == Colony.Tag(pawn) + " went down");
        string CanFight() => Defences.Report(Map).First();
        Pawn baby = Young(DevelopmentalStage.Newborn), patient = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 30), wounded = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 31);
        HealthUtility.TryAnesthetize(patient);
        HealthUtility.DamageUntilDowned(wounded, false);
        Check(baby.Downed && !WentDown(baby) && !LineOf(baby).Contains("downed", StringComparison.OrdinalIgnoreCase) && CanFight().Contains("still children"), $"a newborn did not collapse: {LineOf(baby)} / {CanFight()}");
        Check(patient.Downed && !WentDown(patient) && LineOf(patient).Contains("; under anaesthetic") && !Look(Colony.Tag(patient)).Contains("downed", StringComparison.OrdinalIgnoreCase) && CanFight().Contains("1 under anaesthetic"), "nor did a patient: " + LineOf(patient));
        Check(WentDown(wounded) && LineOf(wounded).Contains("; downed") && Look(Colony.Tag(wounded)).Contains("Downed.") && CanFight().Contains("1 downed"), "but somebody wounded did: " + LineOf(wounded));
        var woozy = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 32);
        woozy.health.AddHediff(HediffDefOf.Anesthetic).Severity = 0.7f;
        HealthUtility.DamageUntilDowned(woozy, false);
        Check(WentDown(woozy) && LineOf(woozy).Contains("; downed"), "also while an anaesthetic wears off: " + LineOf(woozy));
        if (ModsConfig.BiotechActive)
        {
            Pawn Vampire()
            {
                var pawn = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Female, 33);
                pawn.genes.SetXenotype(XenotypeDefOf.Sanguophage);
                return pawn;
            }
            Pawn resting = Vampire(), slain = Vampire();
            SanguophageUtility.TryStartDeathrest(resting, DeathrestStartReason.PlayerForced);
            slain.TakeDamage(new DamageInfo(DamageDefOf.Bullet, 500, 999, -1, null, slain.RaceProps.body.corePart));
            Check(resting.Downed && !WentDown(resting) && LineOf(resting).Contains("; in deathrest") && CanFight().Contains("1 in deathrest"), "deathrest is no collapse: " + LineOf(resting));
            Check(slain.Deathresting && WentDown(slain) && LineOf(slain).Contains("; downed"), "unless a deadly wound forced it: " + LineOf(slain));
        }

        var worn = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 70);
        foreach (var hediff in worn.health.hediffSet.hediffs.ToList()) worn.health.RemoveHediff(hediff);
        foreach (string harmless in (string[])["BadBack", "Cataract", "HearingLoss", "Frail"]) worn.health.AddHediff(DefDatabase<HediffDef>.GetNamed(harmless));
        worn.health.AddHediff(HediffDefOf.MissingBodyPart, worn.health.hediffSet.GetNotMissingParts().First(part => part.def == BodyPartDefOf.Leg));
        worn.health.AddHediff(HediffDefOf.Plague).Severity = 0.85f;
        Check(LineOf(worn).Contains("has " + HediffDefOf.Plague.label) && LineOf(worn).Contains("no left leg"), "the most dangerous illness comes first, and a missing leg still has room: " + LineOf(worn));

        if (ModsConfig.BiotechActive)
        {
            var child = Young(DevelopmentalStage.Child);
            child.ageTracker.AgeBiologicalTicks = 6L * GenDate.TicksPerYear - 2 * GenDate.TicksPerDay;
            var difficulty = Find.Storyteller.difficulty;
            float ageing = difficulty.childAgingRate;
            difficulty.childAgingRate = 4;
            string fast = Look(Colony.Tag(child)).Split('\n')[1];
            difficulty.childAgingRate = 0;
            string never = Look(Colony.Tag(child)).Split('\n')[1];
            difficulty.childAgingRate = ageing;
            Check(fast.Contains("birthday in 0.5 days") && never.Contains("5 years old") && !never.Contains("birthday"), $"a child's birthday comes as fast as children age: {fast} / {never}");
        }

        string Now() => PartOf(Report(), "COLONY NOW");
        double Loose() => double.Parse(System.Text.RegularExpressions.Regex.Match(Now(), @"and ([\d.]+) more lying").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        while (Loose() < 20)
        {
            var meals = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            meals.stackCount = 10;
            GenSpawn.Spawn(meals, DropCellFinder.RandomDropSpot(Map), Map);
            meals.SetForbidden(false, false);
        }
        int eaters = Map.mapPawns.FreeColonistsAndPrisonersCount;
        double lasts = Loose();
        for (int i = 0; i < 4; i++) New(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction(), Gender.Male, 28).guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        Check(Math.Abs(Loose() - lasts * eaters / (eaters + 4)) < 0.2, $"prisoners eat too: {lasts} days for {eaters}, {Loose()} for {eaters + 4}");

        var slave = New(PawnKindDefOf.Pirate, Find.FactionManager.RandomEnemyFaction(), Gender.Male, 28);
        slave.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
        int slaves = Map.mapPawns.SlavesOfColonySpawned.Count;
        Check(Now().Contains($" {Map.mapPawns.FreeColonistsCount - slaves} colonists, ") || Now().Contains($"\n{Map.mapPawns.FreeColonistsCount - slaves} colonists, "), $"slaves are not counted as colonists too, {slaves} of {Map.mapPawns.FreeColonistsCount}: {Now()}");
        slave.mindState.mentalStateHandler.TryStartMentalState(DefDatabase<MentalStateDef>.GetNamed("Wander_Sad"), forced: true);
        Check(slave.InMentalState && LineOf(slave).Contains("; slave; ") && LineOf(slave).Contains("having a breakdown") && !Colony.People().Contains(slave), "a slave in a breakdown is in the report, but no step can be about them: " + LineOf(slave));

        // Anomaly may not be installed, so one of ours gets what makes the game treat them as a ghoul.
        var ghoul = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 35);
        ghoul.skills.GetSkill(SkillDefOf.Melee).Level = 20;
        var anomaly = AccessTools.Field(typeof(ModsConfig), "anomalyActive");
        bool installed = (bool)anomaly.GetValue(null);
        string asColonist = CanFight();
        ghoul.mutant = new Pawn_MutantTracker(ghoul, new MutantDef { defName = "Ghoul", label = "ghoul", consideredSubhuman = true, canBeDrafted = true }, RotStage.Fresh);
        anomaly.SetValue(null, true);
        try
        {
            Check(!ghoul.IsColonist && LineOf(ghoul).Contains("; ghoul") && Now().Contains(" slaves, 1 ghoul, ") && CanFight() == asColonist && Defences.Lookup(Colony.Tag(ghoul)).Contains("melee 20") && !Colony.People().Contains(ghoul),
                $"so is a ghoul, who also fights: {LineOf(ghoul)} / {asColonist} / {CanFight()} / {Now()}");
        }
        finally
        {
            anomaly.SetValue(null, installed);
            ghoul.mutant = null;
        }

        var flare = GameConditionMaker.MakeCondition(DefDatabase<GameConditionDef>.GetNamed("SolarFlare"), 60_000);
        Find.World.gameConditionManager.RegisterCondition(flare);
        var fire = AccessTools.Field(typeof(FireWatcher), "fireDanger");
        object calm = fire.GetValue(Map.fireWatcher);
        fire.SetValue(Map.fireWatcher, 100f);
        string danger = Now();
        fire.SetValue(Map.fireWatcher, calm);
        flare.End();
        Check(danger.Contains(flare.LabelCap) && danger.Contains("a large fire.") && !Now().Contains("a large fire"), "what goes on in the whole world is in the report, and so is a large fire: " + danger);
        foreach (var pawn in made.Skip(alreadyMade)) if (pawn.Spawned) pawn.Destroy();
        made.RemoveRange(alreadyMade, made.Count - alreadyMade);

        var bare = New(PawnKindDefOf.Colonist, Faction.OfPlayer, Gender.Male, 50);
        bare.health.AddHediff(HediffMaker.MakeHediff(DefDatabase<HediffDef>.GetNamed("AlcoholAddiction"), bare)); // With this and without needs, the game can't tell what they are able to do.
        var (story, skills, needs, genes) = (bare.story, bare.skills, bare.needs, bare.genes);
        (bare.story, bare.skills, bare.needs, bare.genes) = (null, null, null, null);
        (string bareLine, string bareFile) = (LineOf(bare), Look(Colony.Tag(bare)));
        (bare.story, bare.skills, bare.needs, bare.genes) = (story, skills, needs, genes);
        Check(bareLine.Contains("male 50") && bareFile.Contains("50 years old") && bareFile.Contains("Wears: "), "somebody without a past, skills, needs and genes: " + bareLine);

        var harmony = new Harmony("Sy101.Unwritten.Broken");
        var label = AccessTools.PropertyGetter(typeof(Trait), nameof(Trait.LabelCap));
        harmony.Patch(label, new HarmonyMethod(typeof(SelfTest), nameof(ThrowsForOne)));
        unlucky = rich;
        (string brokenLine, string brokenFile) = (LineOf(rich), Look(Colony.Tag(rich)));
        harmony.Unpatch(label, HarmonyPatchType.Prefix, harmony.Id);
        Check(brokenLine.Contains("wife ") && brokenLine.Contains(healer + " 14") && !brokenLine.Contains("kind") && brokenFile.Contains("Wife: ") && !brokenFile.Contains("Trait: "), "a broken trait costs only the traits of that person: " + brokenLine);
        var parts = (System.Reflection.MethodInfo[])[AccessTools.Method(typeof(Briefing), "Among"), AccessTools.Method(typeof(Briefing), "Stores"), AccessTools.Method(typeof(Briefing), "YourTurn")];
        foreach (var part in parts) harmony.Patch(part, new HarmonyMethod(typeof(SelfTest), nameof(Throws)));
        string hurt = Report();
        foreach (var part in parts) harmony.Unpatch(part, HarmonyPatchType.Prefix, harmony.Id);
        string whole = Report();
        Check(PartOf(hurt, "FACTIONS AMONG THEMSELVES").Contains("nothing") && hurt.Contains("Danger on the map") && !hurt.Contains("Medicine:") && hurt.Contains("=== YOUR TURN ===") && PartOf(hurt, "PEOPLE").Contains(Colony.Tag(rich))
            && whole.Contains("Medicine:") && Log.Messages.Count(message => message.type == LogMessageType.Warning && message.text.Contains("because it broke: FACTIONS AMONG THEMSELVES")) == 1, "a broken part costs only that part, and the log has one warning");

        const string Deal = """[{"do":"delay","hours":5},{"do":"letter","title":"A deal","text":"They want silver.","choices":[{"label":"Pay","if_not":"No.","steps":[{"do":"take_items","name":"Silver","amount":50},{"do":"chance","percent":60,"steps":[{"do":"event","name":"TraderCaravanArrival","strength":1}],"otherwise":[{"do":"goodwill","name":"Them","amount":-5}]}]},{"label":"Refuse","if_not":"","steps":[]}]}]""";
        var planned = Master.Schedule("The deal", Json.Array(Deal), Find.TickManager.TicksGame + 60_000);
        string plans = PartOf(Report(), "ALREADY PLANNED");
        Check(plans.Contains("""The deal: 5h later, letter "A deal" with choices: "Pay" [take_items Silver x50, 60% chance [event TraderCaravanArrival] otherwise [goodwill Them -5]]; "Refuse" [nothing]"""), "a planned event says what is still to come: " + plans.Trim());
        var deep = Json.Array(Deal);
        for (int i = 0; i < 4; i++) deep = [new JsonObject { ["do"] = "chance", ["percent"] = 50, ["steps"] = deep.DeepClone(), ["otherwise"] = deep.DeepClone() }];
        Check(Steps.Summary(deep).Length <= 450 && Steps.Summary(deep).StartsWith("50% chance ["), "however much there is: " + Steps.Summary(deep));
        var scene = new Scene(Master, Map, new Planned { title = "Test" });
        Steps.RunList([Json.Array(Deal)[1].DeepClone()], scene);
        string open = PartOf(Report(), "LETTERS THE PLAYER HAS NOT ANSWERED YET");
        Check(open.Contains("A deal (24h left)") && open.Contains("\"Pay\" [take_items Silver x50"), "and so does a letter that waits for an answer: " + open.Trim());
        Find.LetterStack.RemoveLetter(Letter("A deal"));

        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        var after = log.Count;
        foreach (var pawn in made.Where(pawn => !pawn.Dead)) pawn.mindState.mentalStateHandler.CurState?.RecoverFromState();
        WakeAll();
        int goodwill = outside.PlayerGoodwill;
        string rain = Rolls.PossibleWeather(Map).First(def => def != Map.weatherManager.curWeather).defName;
        Steps.RunList(JsonNode.Parse($$"""
            [{"do":"items","name":"Steel","amount":100},{"do":"take_items","name":"Steel","amount":1},{"do":"goodwill","name":"{{outside.Name}}","amount":-4},{"do":"mood","who":"#{{rich.thingIDNumber}}","amount":4,"hours":12,"text":"a good song"},
            {"do":"mood","who":"all","amount":-2,"hours":5,"text":"bad soup"},{"do":"weather","name":"{{rain}}","hours":6},{"do":"social_fight","who":"#{{wife.thingIDNumber}}","with":"#{{rival.thingIDNumber}}"}]
            """).AsArray(), scene);
        string told = string.Join(" / ", log.Skip(after).Select(entry => entry.text));
        Check(told.Contains("100 steel fell from the sky") && told.Contains("The colony paid ") && told.Contains($"went from {goodwill} to {outside.PlayerGoodwill}") && outside.PlayerGoodwill != goodwill && told.Contains($"Mood +4 for 12 hours for {Colony.Tag(rich)}: a good song") && told.Contains("Mood -2 for 5 hours for all ")
            && told.Contains($"The weather turned to {rain}") && told.Contains("came to blows"), "the log says what the steps did: " + told);
        foreach (var pawn in (Pawn[])[wife, rival]) pawn.mindState.mentalStateHandler.CurState?.RecoverFromState();
        Master.Hold("party", "map" + Map.uniqueID, new JsonObject { ["do"] = "party" }, "a party at home");
        after = log.Count;
        var decision = Answer("[]", $$""","cancel":[{{planned.id}}]""");
        decision["rolls"] = new JsonArray(new JsonObject { ["id"] = Master.Held.First(roll => roll.kind == "party").id, ["action"] = "drop", ["why"] = "No time for it." });
        Say(decision);
        foreach (int _ in PlanRound()) yield return 0;
        told = string.Join(" / ", log.Skip(after).Select(entry => entry.text));
        Check(told.Contains("You cancelled \"The deal\"") && told.Contains("Prevented: a party at home. No time for it."), "and what became of its plans and of held rolls: " + told);

        var home = Map;
        var (colony, away) = SecondColony();
        yield return 0;
        brother.DeSpawn();
        GenSpawn.Spawn(brother, away.Center, away);
        mother.DeSpawn();
        prisoner.DeSpawn();
        var infant = Young(DevelopmentalStage.Newborn);
        infant.DeSpawn();
        List<Pawn> travellers = [mother, prisoner, infant];
        if (ModsConfig.BiotechActive) travellers.Add(PawnGenerator.GeneratePawn(PawnKindDef.Named("Mech_Militor"), Faction.OfPlayer));
        var caravan = CaravanMaker.MakeCaravan(travellers, Faction.OfPlayer, Find.WorldGrid.Surface.GetClosestTile_NewTemp(home.Tile), true);
        var silver = ThingMaker.MakeThing(ThingDefOf.Silver);
        silver.stackCount = 77;
        CaravanInventoryUtility.GiveThing(caravan, silver);
        string places = PartOf(Report(), "OTHER PLACES WHERE THE PLAYER HAS PEOPLE");
        Check(places.Contains($"map{away.uniqueID}: ") && places.Contains("a colony. 1 colonists") && places.Contains($"caravan{caravan.ID}: ") && places.Contains(Colony.Tag(mother)) && places.Contains("Silver: 77") && places.Contains("Food for "), "every place with the player's people has its own line: " + places.Trim());
        Check(LineOf(brother).Contains($"at map{away.uniqueID}") && LineOf(mother).Contains($"with caravan{caravan.ID}") && !LineOf(wife).Contains("at home"), $"and the report says who is away: {LineOf(mother)}");
        Check(places.Contains(Colony.Tag(prisoner) + " (prisoner)") && places.Contains(", 0 animals" + (ModsConfig.BiotechActive ? ", 1 mechs." : ".")) && !places.Contains("can't walk"), "with who is a prisoner and what is no animal, and a baby is not hurt: " + places.Trim());
        Check(LineOf(prisoner).Contains($"with caravan{caravan.ID}") && Colony.Person("#" + prisoner.thingIDNumber) == prisoner, "a prisoner in a caravan is still one of the player's people: " + LineOf(prisoner));
        Check(Look(Colony.Tag(mother)).Contains("Daughter: " + Colony.Tag(rich)), "somebody in a caravan can be looked up");
        if (ModsConfig.OdysseyActive)
        {
            var engine = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.GravEngine), away.Center + new IntVec3(12, 0, 0), away, WipeMode.Vanish);
            engine.SetFaction(Faction.OfPlayer);
            foreach (int _ in Ticks(2)) yield return 0; // The game remembers for one tick that there is none.
            Check(PartOf(Report(), "OTHER PLACES").Contains("A gravship is here: fuel 0 of "), "a gravship with its fuel: " + PartOf(Report(), "OTHER PLACES").Trim());
        }
        caravan.Destroy();
        foreach (var pawn in travellers) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn); // The game sometimes fails on a pawn left alive without a caravan.
        foreach (var pawn in made)
        {
            if (pawn.Corpse != null) pawn.Corpse.Destroy();
            else if (pawn.Spawned) pawn.Destroy();
        }
        Current.Game.DeinitAndRemoveMap(away, false);
        if (!colony.Destroyed) colony.Destroy();
        Current.Game.CurrentMap = home;
        Set.peopleListed = listed;
        Check(Map == home && PartOf(Report(), "OTHER PLACES") == "", "one colony has no such list");
    }
}
#endif
