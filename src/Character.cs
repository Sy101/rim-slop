using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Unwritten;

// What the AI hears about people: one line each in the report, and on request the whole file of one person. Only reads.
// Modded people may lack anything (a past, skills, needs), so every fact stands alone: what is missing or broken is left out.
public static class Character
{
    public const int MaxFile = 6000; // About 1,500 tokens, for the one or two people a story is about.

    public const string LineTitle = "PEOPLE (name #number: sex and age; past; who is close to them here; mood now and below which they may break down; if not said otherwise they are at home)";

    // ---- One line ----

    public static IEnumerable<string> Lines()
    {
        var all = Colony.People().Concat(Colony.Guests()).Distinct().ToList();
        var here = all.ToHashSet();
        return all.Select(pawn => $"{Tag(pawn)}: {string.Join("; ", Facts.Select(fact => Briefing.Safely("a line in PEOPLE", () => fact(pawn, here))).Where(fact => !fact.NullOrEmpty()))}");
    }

    private static readonly Func<Pawn, HashSet<Pawn>, string>[] Facts =
    [
        (pawn, _) => $"{pawn.gender.GetLabel()} {pawn.ageTracker.AgeBiologicalYears}",
        (pawn, _) => pawn.IsFreeNonSlaveColonist && !pawn.IsQuestLodger() ? "" : Status(pawn),
        (pawn, _) => string.Join(", ", ((BackstoryDef[])[pawn.story?.Childhood, pawn.story?.Adulthood]).Where(past => past != null).Select(past => Text.Clean(past.TitleFor(pawn.gender), 40))),
        (pawn, here) => string.Join(", ", Close(pawn, here).Take(5).Select(other => $"{other.what} {Text.Clean(other.pawn.LabelShort, 30)}")),
        (pawn, _) => string.Join(", ", Ranks(pawn)),
        (pawn, _) => Xenotype(pawn),
        (pawn, _) => Colony.Home is { } home && pawn.Spawned && pawn.Map == home ? "" : Where(pawn),
        (pawn, _) => pawn.needs?.mood == null ? "" : $"mood {pawn.needs.mood.CurLevel:P0}/{pawn.mindState.mentalBreaker.BreakThresholdMinor:P0}",
        (pawn, _) => pawn.InMentalState ? "having a breakdown: " + Text.Clean(pawn.MentalStateDef.label, 40) : "",
        (pawn, _) => pawn.Inspired ? "inspired: " + Text.Clean(pawn.InspirationDef.label, 40) : "",
        (pawn, _) => string.Join("/", (pawn.story?.traits?.allTraits ?? []).Select(trait => Text.Clean(trait.LabelCap, 30))).ToLowerInvariant(),
        (pawn, _) => string.Join(", ", (pawn.skills?.skills ?? []).Where(skill => !skill.TotallyDisabled && skill.Level >= 6).OrderByDescending(skill => skill.Level).Take(3).Select(skill => $"{skill.def.label} {skill.Level}")) is { Length: > 0 } best ? "good at " + best : "",
        (pawn, _) => pawn.Downed ? "DOWNED" : "",
        (pawn, _) => string.Join(", ", pawn.health.hediffSet.hediffs.Where(hediff => hediff.Visible && hediff.def.isBad && hediff is not Hediff_MissingPart).Select(hediff => Text.Clean(hediff.Label, 30)).Distinct()
            .Concat(pawn.health.hediffSet.GetMissingPartsCommonAncestors().Select(missing => "no " + Text.Clean(missing.Part?.Label, 30))).Take(4)) is { Length: > 0 } ills ? "has " + ills : "",
    ];

    // A name can come from a mod too, but the number is always there.
    private static string Tag(Pawn pawn) => Briefing.Safely("somebody's name", () => Colony.Tag(pawn)) ?? "#" + pawn.thingIDNumber;

    private static string Status(Pawn pawn)
    {
        string from = pawn.Faction is { IsPlayer: false, HasName: true } faction ? Text.Clean(faction.Name, 40) : "";
        if (pawn.IsPrisonerOfColony) return "prisoner" + (from == "" ? "" : " from " + from);
        if (pawn.IsSlaveOfColony) return "slave";
        if (pawn.IsQuestLodger())
        {
            string quest = Text.Clean(Find.QuestManager.ExtraFactionQuestParts.FirstOrDefault(part => part.affectedPawns.Contains(pawn))?.quest?.name, 60);
            return "stays only for a quest" + (quest == "" ? "" : $" ({quest})") + (pawn.GetExtraHomeFaction() is { HasName: true } home ? ", belongs to " + Text.Clean(home.Name, 40) : "");
        }
        if (pawn.HostFaction == Faction.OfPlayer) return "guest" + (from == "" ? "" : " from " + from);
        if (pawn.IsColonist) return "colonist";
        if (pawn.Faction?.IsPlayer == true) return "belongs to the colony";
        return pawn.Faction?.leader == pawn ? "leader of " + from : Text.Clean(pawn.KindLabel, 40) + (from == "" ? "" : " of " + from);
    }

    private static IEnumerable<string> Ranks(Pawn pawn)
    {
        if (!Find.IdeoManager.classicMode && pawn.Ideo?.GetRole(pawn) is { } role) yield return Text.Clean(role.LabelForPawn(pawn), 40);
        foreach (var title in pawn.royalty?.AllTitlesForReading ?? []) yield return $"{Text.Clean(title.Label, 40)} of {Text.Clean(title.faction.Name, 40)}";
        if (pawn.mutant?.Def is { } mutant) yield return Text.Clean(mutant.label, 40);
    }

    private static string Xenotype(Pawn pawn) => ModsConfig.BiotechActive && pawn.genes is { } genes && (genes.UniqueXenotype || genes.Xenotype != XenotypeDefOf.Baseliner) ? Text.Clean(genes.XenotypeLabel, 40) : "";

    private static string Where(Pawn pawn)
    {
        if (pawn.ParentHolder is Pawn_CarryTracker { pawn: { } carrier }) return (carrier.HostileTo(Faction.OfPlayer) ? "being carried off by " : "being carried by ") + Tag(carrier);
        for (var holder = pawn.ParentHolder; holder != null; holder = holder.ParentHolder)
        {
            if (holder is Caravan caravan) return $"with caravan{caravan.ID}" + (caravan.IsPlayerControlled ? "" : " of others");
            if (holder is TravellingTransporters) return "in the air, in a pod";
            if (holder is Building building) return $"inside a {Text.Clean(building.def.label, 40)}" + (building.Map == Colony.Home ? "" : ", " + Spot(building.Map));
        }
        if (pawn.MapHeld is { } map) return Spot(map);
        var kidnapper = Find.FactionManager.AllFactionsListForReading.Find(faction => faction.kidnapped?.KidnappedPawnsListForReading.Contains(pawn) == true);
        return kidnapper != null ? "kidnapped, held by " + Text.Clean(kidnapper.Name, 40) : "somewhere else in the world";
    }

    private static string Spot(Map map) => map == null ? "somewhere" : map == Colony.Home ? "at home" : $"at map{map.uniqueID} ({Text.Clean(map.Parent?.LabelCap, 40)})";

    // The closest first. Only relations the game keeps anyway, because looking for every kind between everybody takes long.
    private static IEnumerable<(string what, Pawn pawn)> Close(Pawn pawn, HashSet<Pawn> here)
    {
        if (pawn.relations == null) yield break;
        var found = pawn.relations.DirectRelations.Select(relation => (relation.def, other: relation.otherPawn))
            .Concat(pawn.relations.Children.Select(child => (def: PawnRelationDefOf.Child, other: child)))
            .Concat(((Pawn[])[pawn.GetMother(), pawn.GetFather()]).Where(parent => parent != null).SelectMany(parent => parent.relations.Children).Select(sibling => (def: PawnRelationDefOf.Sibling.Worker.InRelation(pawn, sibling) ? PawnRelationDefOf.Sibling : PawnRelationDefOf.HalfSibling, other: sibling)));
        foreach (var (def, other) in found.Where(each => each.other != pawn && here.Contains(each.other)).OrderByDescending(each => each.def.importance).DistinctBy(each => each.other))
            yield return (Text.Clean(def.GetGenderSpecificLabel(other), 20), other);
        // What they really think of each other takes long to work out, so only for the one they have the worst memories of.
        var worst = (pawn.needs?.mood?.thoughts.memories.Memories ?? []).OfType<ISocialThought>().Where(memory => memory.OtherPawn() is { } other && here.Contains(other))
            .GroupBy(memory => memory.OtherPawn()).Select(group => (other: group.Key, sum: group.Sum(memory => memory.OpinionOffset()))).OrderBy(each => each.sum).FirstOrDefault();
        if (worst.sum < 0 && Social(pawn, worst.other) && pawn.relations.OpinionOf(worst.other) <= Pawn_RelationsTracker.RivalOpinionThreshold) yield return ("rival", worst.other);
    }

    // ---- The whole file ----

    // In this order until the room is used up. A topic also goes by the other words. "all" is set when the AI asked for just this topic.
    private static readonly (string topic, string also, Func<Pawn, bool, IEnumerable<string>> write)[] Topics =
    [
        ("past", "backstory background childhood", Past),
        ("traits", "personality", Traits),
        ("skills", "work", Skills),
        ("health", "injuries illness medical", Health),
        ("mood", "thoughts needs", Mood),
        ("relationships", "relations relatives family friends opinions", Relationships),
        ("gear", "clothes apparel weapon equipment inventory", Gear),
        ("beliefs", "ideology religion titles", Beliefs),
        ("powers", "psycasts abilities mechs", Powers),
        ("genes", "xenotype", Genes),
        ("history", "records kills log", History),
    ];

    // Asks for one person, by "#123", "Ann #123" or a name, and maybe for one topic or more after it, as in "#123 health".
    public static string File(string query, int max = MaxFile)
    {
        var asked = new List<string>();
        var found = Colony.Anyone(query);
        while (found.Count == 0 && query.LastIndexOfAny([' ', ',']) is var cut && cut > 0 && Topic(query[(cut + 1)..]) is { } topic)
        {
            if (topic != "") asked.Add(topic);
            found = Colony.Anyone(query = query[..cut].TrimEnd(' ', ','));
        }
        if (found.Count == 0) return "The game knows nobody by that name or number.";
        if (found.Count > 1) return "Several people fit. Ask again with the number:\n" + string.Join("\n", found.Take(12).Select(pawn => $"{Tag(pawn)}: {Briefing.Safely("a person", () => Status(pawn))}{(pawn.Dead ? ", dead" : "")}"));

        var who = found[0];
        var text = new StringBuilder();
        foreach (string line in Briefing.Lines("a person's file (who)", () => Who(who))) text.Append(line).Append('\n');
        var left = new List<string>();
        foreach (var (topic, _, write) in Topics.Where(topic => asked.Count == 0 || asked.Contains(topic.topic)))
        {
            foreach (string line in Briefing.Lines($"a person's file ({topic})", () => write(who, asked.Count > 0)))
            {
                if (text.Length + line.Length + 200 <= max) text.Append(line).Append('\n'); // Keeps room for the line about what is missing.
                else if (left.LastOrDefault() != topic) left.Add(topic);
            }
        }
        if (left.Count > 0) text.Append($"No room for everything about: {string.Join(", ", left)}. ").Append(asked.Count > 0 ? "" : $"Look up \"#{who.thingIDNumber} {left[0]}\" for that.");
        return text.ToString().TrimEnd();
    }

    // Null if the word is not a topic. Empty for a word that says nothing.
    private static string Topic(string word)
    {
        string plain = Text.Plain(word);
        if (plain is "" or "and" or "file" or "all") return "";
        return Topics.FirstOrDefault(topic => (topic.topic + " " + topic.also).Split(' ').Any(name => name == plain || (plain.Length >= 4 && name.StartsWith(plain)))).topic;
    }

    private static IEnumerable<string> Who(Pawn pawn)
    {
        var age = pawn.ageTracker;
        string name = Text.Clean(pawn.Name?.ToStringFull ?? pawn.LabelShort, 80);
        string frozen = age.AgeChronologicalYears > age.AgeBiologicalYears ? $" (born {age.AgeChronologicalYears} years ago)" : "";
        yield return $"{name} #{pawn.thingIDNumber}, {pawn.gender.GetLabel()}, {age.AgeBiologicalYears} years old{frozen}{(pawn.Dead ? "" : $", birthday in {(GenDate.TicksPerYear - age.AgeBiologicalTicks % GenDate.TicksPerYear) / GenDate.TicksPerDay} days")}. "
            + string.Join(", ", Ranks(pawn).Prepend(Xenotype(pawn)).Prepend(Status(pawn)).Where(part => part != "")) + ".";
        if (pawn.Faction is { IsPlayer: false } faction)
            yield return $"{(faction.HasName ? Text.Clean(faction.Name, 40) : "Their faction")} is {faction.PlayerRelationKind.ToString().ToLowerInvariant()} to the player.{(pawn.relations?.everSeenByPlayer == false ? " The player has never met this person." : "")}";
        if (pawn.Dead) { yield return "DEAD." + (pawn.Corpse?.MapHeld is { } grave ? $" The body is {Spot(grave)}." : ""); yield break; }
        string doing = pawn.Spawned ? Briefing.Safely("a person's job", () => Text.Clean(pawn.GetJobReport(), 100)) ?? "" : "";
        yield return $"Now: {(doing == "" ? "" : doing.TrimEnd('.') + ", ")}{Where(pawn)}{(pawn.Spawned && pawn.GetRoom() is { PsychologicallyOutdoors: false } room ? $", in the {Text.Clean(room.GetRoomRoleLabel(), 40)}" : "")}."
            + (pawn.Downed ? " DOWNED." : "") + (pawn.Drafted ? " Drafted." : "") + (pawn.InMentalState ? $" Having a breakdown: {Text.Clean(pawn.MentalStateDef.label, 40)}." : "") + (pawn.Inspired ? $" Inspired: {Text.Clean(pawn.InspirationDef.label, 40)}." : "");
        if (pawn.ownership?.OwnedBed is { } bed) yield return $"Sleeps in: {Text.Clean(bed.LabelShort, 40)}{(bed.GetRoom() is { PsychologicallyOutdoors: false } bedroom ? $", {Text.Clean(bedroom.GetRoomRoleLabel(), 40)}" : ", outdoors")}.";
        if (pawn.IsPrisonerOfColony && pawn.guest is { } guest)
            yield return guest.Recruitable ? $"As a prisoner: resistance to joining {Math.Max(0, guest.resistance):0.#}, will against slavery {Math.Max(0, guest.will):0.#}." : "As a prisoner: can never be recruited.";
    }

    private static IEnumerable<string> Past(Pawn pawn, bool all)
    {
        foreach (var (when, past) in ((string, BackstoryDef)[])[("Childhood", pawn.story?.Childhood), ("Adulthood", pawn.story?.Adulthood)])
            if (past != null) yield return $"{when}: {Text.Clean(past.TitleFor(pawn.gender), 40)}. {About(pawn, past.description, all ? 1000 : 300)}";
        if (pawn.creepjoiner is not { } secret) yield break;
        yield return $"A stranger with a secret the player may not know: {string.Join(", ", ((Def[])[secret.form, secret.benefit, secret.downside, secret.aggressive, secret.rejection]).Where(def => def != null).Select(def => Colony.NameOf(def)))}.";
    }

    private static IEnumerable<string> Traits(Pawn pawn, bool all)
    {
        foreach (var trait in pawn.story?.traits?.allTraits ?? [])
            yield return $"Trait: {Text.Clean(trait.LabelCap, 40)}{(trait.Suppressed ? " (suppressed)" : "")}. {About(pawn, trait.CurrentData.description, all ? 500 : 170)}";
        // RimTalk keeps the personality it gives somebody in a hidden condition. Found by the field's name, so any mod can do the same, and without one there is no line.
        foreach (var hediff in pawn.health.hediffSet.hediffs)
            if (Short(AccessTools.Field(hediff.GetType(), "Personality")?.GetValue(hediff) as string, all ? 1000 : 500) is { Length: > 0 } personality) yield return $"How they talk and act: {personality}";
    }

    // Written by the game or a mod, with marks for the name and for he or she.
    private static string About(Pawn pawn, string text, int max) => text.NullOrEmpty() ? "" : Short(text.Formatted(pawn.Named("PAWN")).AdjustedFor(pawn).Resolve(), max);

    // Ends with a whole sentence if there is one.
    private static string Short(string text, int max)
    {
        text = Text.Clean(text, 3000);
        if (text.Length <= max) return text;
        int end = text.LastIndexOf(". ", max, StringComparison.Ordinal);
        return end > 0 ? text[..(end + 1)] : text[..max] + "...";
    }

    private static string List(string title, IEnumerable<string> entries) => string.Join(", ", entries.Where(entry => !entry.NullOrEmpty())) is { Length: > 0 } text ? $"{title}: {text}." : "";

    private static IEnumerable<string> Skills(Pawn pawn, bool all)
    {
        yield return List("Skills (+ interested, ++ passionate, usual speed 100%)", (pawn.skills?.skills ?? []).Where(skill => !skill.TotallyDisabled).OrderByDescending(skill => skill.Level)
            .Select(skill => $"{skill.def.label} {skill.Level}{skill.passion switch { Passion.None => "", Passion.Minor => "+", Passion.Major => "++", var other => $" ({Text.Clean(other.GetLabel(), 30)}, learns at {other.GetLearningFactor():0%} speed)" }}"));
        yield return List("Can't or won't do", pawn.CombinedDisabledWorkTags.GetAllSelectedItems<WorkTags>().Where(tag => tag != WorkTags.None).Select(tag => Text.Clean(tag.LabelTranslated(), 30)));
    }

    private static IEnumerable<string> Health(Pawn pawn, bool all)
    {
        var body = pawn.health.hediffSet;
        static string On(Hediff hediff) => hediff.Part == null ? "" : " (" + Text.Clean(hediff.Part.Label, 30) + ")";
        var ills = body.hediffs.Where(hediff => hediff is not (Hediff_MissingPart or Hediff_Implant or Hediff_Psylink or Hediff_Pregnant or Hediff_Addiction)).ToList();
        yield return List("Health", ills.Where(hediff => hediff.def.isBad).OrderByDescending(hediff => hediff.def.lethalSeverity > 0 ? hediff.Severity / hediff.def.lethalSeverity : 0).Select(hediff => Text.Clean(hediff.Label, 50) + On(hediff)
            + (hediff.def.lethalSeverity > 0 ? $" {hediff.Severity / hediff.def.lethalSeverity:P0} of the way to death" + (hediff.TryGetComp<HediffComp_Immunizable>() is { Immunity: > 0 } fight ? $", immunity {fight.Immunity:P0}" : "") : "")
            + (hediff.Visible ? "" : " (the player can't see this yet)")).Distinct().Take(all ? 40 : 12));
        // Hidden ones are where mods keep their data.
        yield return List("Other conditions", ills.Where(hediff => !hediff.def.isBad && hediff.Visible).Select(hediff => Text.Clean(hediff.Label, 50) + On(hediff)).Distinct().Take(all ? 40 : 8));
        yield return List("Missing", body.GetMissingPartsCommonAncestors().Select(missing => Text.Clean(missing.Part?.Label, 30)));
        yield return List("Artificial parts and implants", body.hediffs.OfType<Hediff_Implant>().Select(part => Text.Clean(part.Label, 40) + On(part)));
        yield return List("Addicted to", body.hediffs.OfType<Hediff_Addiction>().Select(addiction => Text.Clean(addiction.Chemical?.label ?? addiction.Label, 40)));
        foreach (var child in body.hediffs.OfType<Hediff_Pregnant>()) yield return $"Pregnant: {child.GestationProgress:P0} done{(child.Father == null ? "" : ", father " + Tag(child.Father))}.";
        int bleeding = pawn.Dead ? int.MaxValue : HealthUtility.TicksUntilDeathDueToBloodLoss(pawn);
        yield return List("State", [body.PainTotal >= 0.01f ? $"pain {body.PainTotal:P0}" : "", bleeding < GenDate.TicksPerDay * 3 ? $"bleeding, dead in {Conversation.Hours(bleeding)} hours if nobody helps" : "",
            .. pawn.Dead ? [] : DefDatabase<PawnCapacityDef>.AllDefs.Where(def => pawn.RaceProps.body != null && def.showOnHumanlikes).Select(def => (def, level: pawn.health.capacities.GetLevel(def))).Where(each => each.level < 0.9f).Select(each => $"{Text.Clean(each.def.label, 30)} {each.level:P0}")]);
    }

    private static IEnumerable<string> Mood(Pawn pawn, bool all)
    {
        if (pawn.Dead) yield break;
        yield return List("Needs", (pawn.needs?.AllNeeds ?? []).Where(need => need is not Need_Mood && need.ShowOnNeedList).Select(need => $"{Text.Clean(need.LabelCap, 30).ToLowerInvariant()} {need.CurLevelPercentage:P0}"));
        // Far away people have no thoughts worth asking for, and the game never asks either.
        if (pawn.needs?.mood is not { } mood || (pawn.MapHeld == null && pawn.GetCaravan() == null)) yield break;
        var breaker = pawn.mindState.mentalBreaker;
        yield return $"Mood {mood.CurLevel:P0}, going towards {mood.CurInstantLevelPercentage:P0}. Breakdowns become possible below {breaker.BreakThresholdMinor:P0}, serious ones below {breaker.BreakThresholdMajor:P0}, the worst below {breaker.BreakThresholdExtreme:P0}.";
        var thoughts = new List<Thought>();
        mood.thoughts.GetDistinctMoodThoughtGroups(thoughts);
        yield return List("On their mind", thoughts.Select(thought => (label: Text.Clean(thought.LabelCap, 60), mood: mood.thoughts.MoodOffsetOfGroup(thought))).Where(thought => Math.Abs(thought.mood) >= 0.5f)
            .OrderByDescending(thought => Math.Abs(thought.mood)).Take(all ? 40 : 14).Select(thought => $"{thought.label} {thought.mood:+0;-0}"));
    }

    private static IEnumerable<string> Relationships(Pawn pawn, bool all)
    {
        if (pawn.relations == null) yield break;
        var related = pawn.relations.RelatedPawns.Where(other => other != pawn).Select(other => (other, def: pawn.GetMostImportantRelation(other))).Where(each => each.def != null)
            .OrderByDescending(each => each.def.importance).ThenBy(each => each.other.Dead).ToList();
        foreach (var (other, def) in related.Take(all ? 30 : 10))
            yield return $"{Text.Clean(def.GetGenderSpecificLabel(other), 30).CapitalizeFirst()}: {Tag(other)}, {(other.Dead ? "dead" : Status(other) + (other.MapHeld == Colony.Home ? "" : ", " + Where(other)))}{Opinions(pawn, other)}";
        if (related.Count > (all ? 30 : 10)) yield return $"And {related.Count - (all ? 30 : 10)} more distant relatives.";
        if (pawn.Dead || pawn.MapHeld == null && pawn.GetCaravan() == null) yield break;
        var others = Colony.People().Where(other => other != pawn && Social(pawn, other) && related.All(each => each.other != other)).Select(other => (other, opinion: pawn.relations.OpinionOf(other)))
            .Where(each => Math.Abs(each.opinion) >= 10).OrderByDescending(each => Math.Abs(each.opinion)).Take(all ? 20 : 6).ToList();
        yield return List("What they think of others here, and the others of them (-100 to 100)", others.Select(each => $"{Tag(each.other)} {each.opinion:+0;-0} and {each.other.relations.OpinionOf(pawn):+0;-0;0}"));
    }

    // The game's thoughts about others look at the traits of both, and write an error of their own into the log if there are none.
    private static bool Social(Pawn pawn, Pawn other) => ((Pawn[])[pawn, other]).All(one => !one.Dead && one.RaceProps.Humanlike && one.relations != null && one.story?.traits != null && one.needs != null);

    private static string Opinions(Pawn pawn, Pawn other) => !Social(pawn, other) ? "."
        : $". Thinks of them {pawn.relations.OpinionOf(other):+0;-0;0}, they of {pawn.ProObj()} {other.relations.OpinionOf(pawn):+0;-0;0}.";

    private static IEnumerable<string> Gear(Pawn pawn, bool all)
    {
        yield return List("Weapon", (pawn.equipment?.AllEquipmentListForReading ?? []).Select(thing => Text.Clean(thing.LabelCap, 60)));
        yield return List("Wears", (pawn.apparel?.WornApparel ?? []).Select(thing => Text.Clean(thing.LabelCap, 60)));
        yield return List("Carries", (pawn.inventory?.innerContainer ?? Enumerable.Empty<Thing>()).Take(all ? 30 : 8).Select(thing => Text.Clean(thing.LabelCap, 50)));
    }

    private static IEnumerable<string> Beliefs(Pawn pawn, bool all)
    {
        foreach (var title in pawn.royalty?.AllTitlesForReading ?? []) yield return $"Royal title: {Text.Clean(title.Label, 40)} of {Text.Clean(title.faction.Name, 40)}, honor {pawn.royalty.GetFavor(title.faction)}.";
        if (!ModsConfig.IdeologyActive || Find.IdeoManager.classicMode || pawn.Ideo is not { } ideo) yield break;
        yield return $"Believes in {Text.Clean(ideo.name, 40)}{(pawn.ideo is { } own ? $", certainty {own.Certainty:P0}" : "")}{(ideo.GetRole(pawn) is { } role ? ", role: " + Text.Clean(role.LabelForPawn(pawn), 40) : "")}. It stands for: {string.Join(", ", ideo.memes.Select(meme => Text.Clean(meme.label, 30)))}.";
        if (all) yield return Short(ideo.description, 600);
    }

    private static IEnumerable<string> Powers(Pawn pawn, bool all)
    {
        if (pawn.GetPsylinkLevel() is > 0 and var level) yield return $"Psylink level {level}, psyfocus {pawn.psychicEntropy?.CurrentPsyfocus ?? 0:P0}.";
        var abilities = (pawn.abilities?.abilities ?? []).ToLookup(ability => ability.def.IsPsycast, ability => Text.Clean(ability.def.label, 40));
        yield return List("Psycasts", abilities[true]);
        yield return List("Abilities", abilities[false]);
        if (pawn.mechanitor is { } mechs) yield return $"Mechanitor with {mechs.OverseenPawns.Count} mechs{List("", mechs.OverseenPawns.GroupBy(mech => mech.kindDef).Select(group => $"{group.Count()} {Text.Clean(group.Key.label, 30)}"))}";
    }

    private static IEnumerable<string> Genes(Pawn pawn, bool all)
    {
        if (!ModsConfig.BiotechActive || pawn.genes is not { } genes) yield break;
        if (Xenotype(pawn) is { Length: > 0 } type) yield return $"Xenotype: {type}. {(genes.UniqueXenotype ? "" : Short(genes.Xenotype.description, all ? 800 : 250))}";
        // Those that cost nothing are looks: hair, skin, a beard.
        yield return List("Genes", genes.GenesListForReading.Where(gene => gene.Active && (all || gene.def.biostatCpx != 0 || gene.def.biostatMet != 0 || gene.def.biostatArc != 0)).Take(all ? 60 : 15)
            .Select(gene => Text.Clean(gene.Label, 40) + (gene is Gene_Resource store ? $" ({store.ValuePercent:P0} full)" : "")));
    }

    private static readonly string[] Records = ["KillsHumanlikes", "KillsAnimals", "KillsMechanoids", "KillsEntities", "TimesInMentalState", "OperationsPerformed", "TimesTendedOther", "PeopleCaptured", "PrisonersRecruited", "AnimalsTamed"];

    private static IEnumerable<string> History(Pawn pawn, bool all)
    {
        if (pawn.Faction?.IsPlayer == true && pawn.playerSettings is { } settings) yield return settings.joinTick <= 0 ? "In the colony since the first day." : $"In the colony since {Briefing.Day(settings.joinTick)}.";
        if (pawn.records != null)
            yield return List("Records", (all ? DefDatabase<RecordDef>.AllDefs.Where(def => def.type == RecordType.Int) : Records.Select(DefDatabase<RecordDef>.GetNamedSilentFail).Where(def => def != null))
                .Select(def => (def, count: pawn.records.GetAsInt(def))).Where(each => each.count > 0).Select(each => $"{Text.Clean(each.def.label, 40)} {each.count}"));
        if (GameMaster.Current is not { } master) yield break;
        var told = master.Chronicle.Where(line => Steps.Names(line.text, pawn)).TakeLast(all ? 20 : 5).ToList();
        foreach (var line in told) yield return $"{Briefing.Day(line.tick)}: {line.text}";
        // Newest first: when the room runs out, the old ones go.
        foreach (var line in master.Log.Reverse().Where(line => Steps.Names(line.text, pawn) && told.All(other => other.text != line.text)).Take(all ? 25 : 7)) yield return $"{Briefing.Day(line.tick)}: {Text.Clean(line.text, all ? 260 : 170)}";
    }
}
