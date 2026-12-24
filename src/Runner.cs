using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimSlop;

// Carries out checked steps. Every step is isolated: one that fails or throws is logged and the rest go on.
public static class Runner
{
    // True while the AI's own steps run, so the hooks let them through and the log knows whose event it was.
    public static bool Running { get; private set; }
    // The AI's own words for the event that is starting. The first letter the event sends gets them.
    public static Step StoryWords;

    private static readonly AccessTools.FieldRef<WeatherDecider, int> WeatherDuration =
        AccessTools.FieldRefAccess<WeatherDecider, int>("curWeatherDuration");

    // Returns true if at least one step did something.
    public static bool Run(Director director, List<Step> steps, string why, int choiceLevel = 0)
    {
        bool any = false;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.@do == "wait")
            {
                if (i + 1 < steps.Count) director.Schedule(step.hours ?? 6, steps.Skip(i + 1).ToList(), why, followUp: true);
                return true;
            }
            string problem;
            Running = true;
            try { problem = One(director, step, why); }
            catch (Exception e)
            {
                problem = "it threw an error and won't be used again this session";
                if (Broken(step) is { } def) Catalog.Broken.Add(def);
                Log.Warning($"[Rim Slop] {Describe(step)} failed, the game goes on: {e}");
            }
            finally
            {
                Running = false;
                StoryWords = null;
            }
            any |= problem == null;
            director.Note(problem == null ? $"The storyteller did: {Describe(step)}" : $"The storyteller's {Describe(step)} did not happen: {problem}");
        }
        return any;
    }

    private static Def Broken(Step step) => step.@do switch
    {
        "event" => DefDatabase<IncidentDef>.GetNamedSilentFail(step.name),
        "quest" => DefDatabase<QuestScriptDef>.GetNamedSilentFail(step.name),
        _ => null,
    };

    public static string Describe(Step step)
    {
        string text = step.@do;
        if (!string.IsNullOrEmpty(step.name)) text += " " + step.name;
        if (!string.IsNullOrEmpty(step.target)) text += " (" + step.target + ")";
        if (step.@do is "items" or "relations" or "mood") text += $" {step.amount:0.#}";
        if (step.@do == "wait") text += $" {step.hours:0.#}h";
        if (!string.IsNullOrEmpty(step.title)) text += $" \"{step.title}\"";
        return text;
    }

    public static string Describe(List<Step> steps) => string.Join(", then ", steps.Select(Describe));

    // Null means it worked. Names are looked up again: the plan may be days old or from before a mod change.
    private static string One(Director director, Step step, string why)
    {
        var map = Names.Home;
        if (map == null) return "there is no colony map";
        Pawn colonist = Names.Named(Names.Colonists, step.target, Names.Of);
        switch (step.@do)
        {
            case "event":
                return DefDatabase<IncidentDef>.GetNamedSilentFail(step.name) is { } incident ? Fire(incident, null, step) : "it no longer exists";
            case "quest":
                return DefDatabase<QuestScriptDef>.GetNamedSilentFail(step.name) is { } quest ? Fire(IncidentDefOf.GiveQuest_Random, quest, step) : "it no longer exists";
            case "letter":
                SendLetter(step, why);
                return null;
            case "items":
                if (Names.Named(Names.Items, step.name) is not { } item) return "the item no longer exists";
                var spot = DropCellFinder.TradeDropSpot(map);
                DropPodUtility.DropThingsNear(spot, map, Make(item, (int)(step.amount ?? 1)), forbid: false);
                if (step.title != "") Letter(step, LetterDefOf.PositiveEvent, new TargetInfo(spot, map));
                return null;
            case "illness":
                if (Names.Named(Names.Illnesses, step.name, def => def.diseaseIncident.defName) is not { } illness) return "the illness no longer exists";
                if (colonist == null) return "that colonist is gone";
                if (!HediffGiverUtility.TryApply(colonist, illness.diseaseIncident, illness.diseasePartsToAffect)) return "the colonist can't get it now";
                if (step.title == "") step.title = $"{illness.diseaseIncident.LabelCap}: {Names.Of(colonist)}";
                if (step.text == "") step.text = $"{Names.Of(colonist)} has fallen ill with {illness.diseaseIncident.label}.";
                Letter(step, LetterDefOf.NegativeEvent, colonist);
                return null;
            case "relations":
                if (Names.Named(Names.Factions, step.target, Names.Of) is not { } faction) return "that faction is gone";
                bool changed = faction.TryAffectGoodwillWith(Faction.OfPlayer, Mathf.RoundToInt(step.amount ?? 0));
                if (changed && step.title != "") Letter(step, step.amount < 0 ? LetterDefOf.NegativeEvent : LetterDefOf.PositiveEvent, null);
                return changed ? null : "that faction's opinion can't change now";
            case "weather":
                if (Names.Named(Names.Weathers(map), step.name) is not { } weather) return "that weather is not possible now";
                if (map.weatherDecider.ForcedWeather != null) return "something else controls the weather now";
                map.weatherManager.TransitionTo(weather);
                WeatherDuration(map.weatherDecider) = (int)((step.hours ?? 12) * GenDate.TicksPerHour);
                if (step.title != "") Letter(step, LetterDefOf.NeutralEvent, null);
                return null;
            case "mood":
                var moved = colonist != null ? [colonist] : string.Equals(step.target, Names.Everyone, StringComparison.OrdinalIgnoreCase) ? Names.Colonists : [];
                moved.RemoveAll(pawn => pawn.needs?.mood == null);
                foreach (var pawn in moved)
                {
                    var thought = (Thought_Story)ThoughtMaker.MakeThought(DefDatabase<ThoughtDef>.GetNamed("RimSlopC_StoryMood"));
                    thought.label = step.title;
                    thought.moodOffset = Mathf.RoundToInt(step.amount ?? 0);
                    thought.durationTicksOverride = (int)((step.hours ?? 24) * GenDate.TicksPerHour);
                    pawn.needs.mood.thoughts.memories.TryGainMemory(thought);
                }
                return moved.Count > 0 ? null : "that colonist is gone";
            case "mental_break":
                if (colonist == null) return "that colonist is gone";
                if (Names.Named(Names.Breaks(colonist), step.name) is not { } mental) return "that break no longer fits their mood";
                return colonist.mindState.mentalBreaker.TryDoMentalBreak(step.text == "" ? null : step.text, mental) ? null : "they can't have a break now";
            case "inspiration":
                if (colonist == null) return "that colonist is gone";
                return Names.Named(Names.Inspirations, step.name) is { } inspiration
                    && colonist.mindState.inspirationHandler.TryStartInspiration(inspiration, step.text == "" ? null : step.text) ? null : "it does not suit them now";
            case "gathering":
                return Names.Named(Names.Gatherings, step.name) is { } gathering && gathering.CanExecute(map)
                    && map.lordsStarter.TryStartGathering(gathering) ? null : "nobody can hold it now";
            case "social_fight":
                var other = Names.Named(Names.Colonists, step.other, Names.Of);
                if (colonist == null || other == null || colonist.Map == null || colonist.Map != other.Map) return "they are not together";
                if (colonist.InMentalState || other.InMentalState || !colonist.interactions.SocialFightPossible(other)) return "they can't fight now";
                colonist.interactions.StartSocialFight(other);
                return null;
            case "prison_break":
                if (Names.Named(Names.Prisoners, step.target, Names.Of) is not { Spawned: true } prisoner
                    || !PrisonBreakUtility.CanParticipateInPrisonBreak(prisoner)) return "that prisoner can't break out now";
                PrisonBreakUtility.StartPrisonBreak(prisoner);
                return null;
            case "slave_rebellion":
                return Names.Named(Names.Slaves, step.target, Names.Of) is { } slave && SlaveRebellionUtility.CanParticipateInSlaveRebellion(slave)
                    && SlaveRebellionUtility.StartSlaveRebellion(slave) ? null : "that slave can't rebel now";
            case "breakdown":
                var machines = map.listerBuildings.allBuildingsColonist.Select(building => building.GetComp<CompBreakdownable>())
                    .Where(comp => comp is { BrokenDown: false }).ToList();
                var machine = machines.FirstOrDefault(comp => comp.parent.ThingID == step.other)
                    ?? machines.Where(comp => string.IsNullOrEmpty(step.target) || comp.parent.def.label.EqualsIgnoreCase(step.target)).RandomElementWithFallback();
                if (machine == null) return "there is no such machine";
                machine.DoBreakdown();
                return null;
            default:
                return "it is not a known step";
        }
    }

    private static string Fire(IncidentDef def, QuestScriptDef quest, Step step)
    {
        var target = Catalog.TargetFor(def);
        if (target == null) return "there is nowhere for it to happen";
        var parms = StorytellerUtility.DefaultParmsNow(def.category, target);
        parms.questScriptDef = quest;
        // Below the game's own minimum no faction can send anyone, and the raid would silently not happen.
        if (parms.points > 0) parms.points = Mathf.Clamp(parms.points * (step.amount ?? 1), StorytellerUtility.GlobalPointsMin(), StorytellerUtility.GlobalPointsMax);
        parms.faction = Names.Named(Names.Factions.Where(faction => Catalog.Suits(def, faction)), step.target, Names.Of); // null: the game picks one
        // Not through the event's own custom letter text: every event treats that differently.
        StoryWords = step;
        if (!Find.Storyteller.TryFire(new FiringIncident(def, null, parms))) return "the game did not allow it at that moment";
        // An event without a letter still gets its story told.
        if (StoryWords != null && step.title != "" && step.text != "")
        {
            StoryWords = null;
            Letter(step, LetterDefOf.NeutralEvent, null);
        }
        return null;
    }

    private static void Letter(Step step, LetterDef def, LookTargets look) =>
        Find.LetterStack.ReceiveLetter(step.title, step.text == "" ? step.title : step.text, def, look);

    private static void SendLetter(Step step, string why)
    {
        if (step.choices == null)
        {
            Letter(step, step.tone switch
            {
                "good" => LetterDefOf.PositiveEvent, "bad" => LetterDefOf.NegativeEvent, "threat" => LetterDefOf.ThreatSmall, _ => LetterDefOf.NeutralEvent,
            }, null);
            return;
        }
        string def = step.tone switch { "good" => "RimSlopC_ChoiceGood", "bad" or "threat" => "RimSlopC_ChoiceBad", _ => "RimSlopC_ChoiceNeutral" };
        var letter = (ChoiceLetter_Story)LetterMaker.MakeLetter(step.title, step.text, DefDatabase<LetterDef>.GetNamed(def));
        letter.title = step.title;
        letter.SetChoices(step.choices, why);
        letter.StartTimeout(GenDate.TicksPerDay);
        Find.LetterStack.ReceiveLetter(letter);
    }

    private static IEnumerable<Thing> Make(ThingDef def, int count)
    {
        while (count > 0)
        {
            var thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            thing.stackCount = Math.Min(count, def.stackLimit);
            count -= thing.stackCount;
            yield return thing;
        }
    }
}

// A letter whose choices carry their own steps. They are saved with it as text.
public class ChoiceLetter_Story : ChoiceLetter
{
    private string stepsJson, why, chosen;
    private List<Choice> choices;

    public void SetChoices(List<Choice> list, string reason)
    {
        choices = list;
        why = reason;
        // Wrapped in a step, so there is one saved format.
        stepsJson = Plan.Write([new Step { @do = "letter", choices = list }]);
    }

    private List<Choice> Read()
    {
        if (choices != null) return choices;
        try { choices = Plan.ReadSteps(stepsJson)[0].choices; }
        catch (Exception e) { Log.Warning($"[Rim Slop] The choices of a saved letter could not be read: {e.Message}"); }
        return choices ??= [];
    }

    public override bool CanDismissWithRightClick => false;

    public override IEnumerable<DiaOption> Choices
    {
        get
        {
            if (chosen != null || ArchivedOnly || Read().Count == 0)
            {
                yield return Option_Close;
                yield break;
            }
            foreach (var choice in Read())
            {
                var cost = choice.costItem == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(choice.costItem);
                int count = (int)(choice.costCount ?? 1);
                var option = new DiaOption(cost == null ? choice.label : $"{choice.label} ({count}x {cost.label})") { resolveTree = true };
                option.action = () => Choose(choice, cost, count);
                if (cost != null && Stored(cost).Sum(thing => thing.stackCount) < count) option.Disable("not enough in storage");
                yield return option;
            }
            yield return Option_Postpone;
        }
    }

    private static List<Thing> Stored(ThingDef def) => Names.Home?.listerThings.ThingsOfDef(def).Where(thing => thing.IsInAnyStorage()).ToList() ?? [];

    private void Choose(Choice choice, ThingDef cost, int count)
    {
        if (chosen != null) return;
        chosen = choice.label;
        if (cost != null)
        {
            foreach (var thing in Stored(cost))
            {
                if (count <= 0) break;
                int taken = Math.Min(count, thing.stackCount);
                thing.SplitOff(taken).Destroy();
                count -= taken;
            }
        }
        Find.LetterStack.RemoveLetter(this);
        Director.Current?.Chosen(Label, choice, why);
    }

    // After a day the game opens the letter by itself and the player has to choose. Should it go away
    // without an answer anyway, the last choice counts: that one never has a price.
    public override void Removed()
    {
        base.Removed();
        if (chosen == null && Read().Count > 0) Choose(Read()[^1], null, 0);
    }

    protected override string GetMouseoverText() => base.GetMouseoverText() + (chosen == null ? "" : $"\n\nYou chose: {chosen}");

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref stepsJson, "steps");
        Scribe_Values.Look(ref why, "why");
        Scribe_Values.Look(ref chosen, "chosen");
    }
}

public class Thought_Story : Thought_Memory
{
    public string label;
    public override string LabelCap => string.IsNullOrEmpty(label) ? base.LabelCap : label.CapitalizeFirst();

    public override bool GroupsWith(Thought other) => other is Thought_Story story && story.label == label && base.GroupsWith(other);

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref label, "label");
    }

    public override void CopyFrom(Thought_Memory other)
    {
        base.CopyFrom(other);
        label = (other as Thought_Story)?.label;
    }
}
