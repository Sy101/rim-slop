using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RimWorld;
using Verse;

namespace RimSlop;

// Reads AI output. Anything missing or of the wrong type simply counts as empty.
public static class Js
{
    public static string Str(JsonNode node, string key) => node is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out string text) ? text.Trim() : "";

    public static float Num(JsonNode node, string key, float missing) =>
        node is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out double number) && double.IsFinite(number) ? (float)Math.Clamp(number, -1e6, 1e6) : missing;

    public static JsonArray List(JsonNode node, string key) => node is JsonObject o && o[key] is JsonArray list ? list : [];
}

// A planned piece of story: steps as JSON text, so it can be saved as it is.
public class Happening : IExposable
{
    public int id;
    public string title;
    public string why;
    public int dueTick;
    public string steps;
    public bool started;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id", 0);
        Scribe_Values.Look(ref title, "title", "");
        Scribe_Values.Look(ref why, "why", "");
        Scribe_Values.Look(ref dueTick, "dueTick", 0);
        Scribe_Values.Look(ref steps, "steps", "[]");
        Scribe_Values.Look(ref started, "started", false);
    }
}

// The tested building blocks. The AI combines them; it can not add new ones.
public static class Recipe
{
    public const int MaxDepth = 2;
    private const int MaxSteps = 8, MaxStepsInAll = 30, MaxTries = 6;
    private const float MaxGoodwill = 25f;

    // True while we run an event ourselves, so it is not recorded as forced by someone else.
    public static bool Firing { get; private set; }

    private class NotNow(string reason) : Exception(reason);

    // ---- Checking ----

    public static List<string> Check(JsonArray steps, Catalog catalog)
    {
        var errors = new List<string>();
        int total = 0;
        CheckSteps(steps, "steps", 0, catalog, errors, ref total);
        if (total > MaxStepsInAll) errors.Add($"{total} steps is too many, use at most {MaxStepsInAll}");
        if (BigThreats(steps) > 1) errors.Add("more than one big threat (ThreatBig) on the same path");
        return errors;
    }

    // The most big threats one playthrough of these steps can meet.
    public static int BigThreats(JsonArray steps) => steps.Sum(step =>
        (Str(step, "do") == "event" && Event(step)?.category == IncidentCategoryDefOf.ThreatBig ? 1 : 0)
        + Js.List(step, "choices").Select(choice => BigThreats(Js.List(choice, "steps"))).DefaultIfEmpty().Max());

    private static void CheckSteps(JsonArray steps, string path, int depth, Catalog catalog, List<string> errors, ref int total)
    {
        if (steps.Count > MaxSteps) errors.Add($"{path}: at most {MaxSteps} steps");
        for (int i = 0; i < Math.Min(steps.Count, MaxSteps); i++)
        {
            total++;
            var step = steps[i];
            string here = $"{path}[{i}]";
            if (Problem(step, catalog) is { } problem) errors.Add($"{here} ({Str(step, "do")}): {problem}");
            var choices = Js.List(step, "choices");
            if (choices.Count == 0) continue;
            if (Str(step, "do") != "letter") errors.Add($"{here}: only a letter can have choices");
            if (depth >= MaxDepth) errors.Add($"{here}: choices are nested too deep");
            if (choices.Count is < 2 or > 4) errors.Add($"{here}: give 2 to 4 choices");
            // When the time is up the game insists on an answer, so one must always be possible.
            if (Str(choices[^1], "cost_item").Length > 0) errors.Add($"{here}: the last choice must be free");
            for (int c = 0; c < choices.Count; c++)
            {
                if (Str(choices[c], "label").Length == 0) errors.Add($"{here}.choices[{c}]: label is missing");
                if (Str(choices[c], "cost_item").Length > 0 && (Item(Str(choices[c], "cost_item")) == null || Js.Num(choices[c], "cost_amount", 0f) < 1f))
                    errors.Add($"{here}.choices[{c}]: cost_item must be an item defName with a cost_amount of at least 1");
                if (depth < MaxDepth) CheckSteps(Js.List(choices[c], "steps"), $"{here}.choices[{c}].steps", depth + 1, catalog, errors, ref total);
            }
        }
    }

    // What is wrong with this step, or null.
    private static string Problem(JsonNode step, Catalog catalog)
    {
        string name = Str(step, "name"), who = Str(step, "who");
        float amount = Js.Num(step, "amount", 0f);
        switch (Str(step, "do"))
        {
            case "event":
                if (!catalog.Events.ContainsKey(name)) return $"'{name}' is not an event that can start now; use a name from the events list";
                if (Js.Num(step, "amount", 1f) is var strength && (strength < 0.2f || strength > RimSlopMod.Settings.MaxStrength))
                    return $"amount is the strength and must be 0.2 to {RimSlopMod.Settings.MaxStrength}";
                if (who.Length == 0) return null;
                if (Colony.FindFaction(who) is not { } sender) return $"no faction called '{who}'";
                return Event(step) is { } def && Catalog.TargetFor(def) != null && !Fits(sender, def, Catalog.ParmsFor(def, 1f)) ? $"{who} cannot be the ones behind {name} right now; pick another faction or leave who out" : null;
            case "quest":
                return catalog.Quests.ContainsKey(name) ? null : $"'{name}' is not a quest that can start now; use a name from the list";
            case "letter":
                return Str(step, "title").Length == 0 || Str(step, "text").Length == 0 ? "title and text are needed" : null;
            case "items":
                if (Item(name) is not { } item) return $"'{name}' is not an item that can be given; use the items lookup";
                return amount < 1f ? "amount must be at least 1"
                    : amount * item.BaseMarketValue > MaxGift ? $"worth {amount * item.BaseMarketValue:0} silver, the most is {MaxGift:0}" : null;
            case "illness":
                if (Illness(name) == null) return $"'{name}' is not one of: {Illnesses.Select(def => def.defName).ToCommaList()}";
                return Colony.FindColonist(who) == null ? $"no colonist called '{who}'" : null;
            case "goodwill":
                if (Colony.FindFaction(who) is not { } faction) return $"no faction called '{who}'";
                if (!faction.HasGoodwill) return $"{who} has no goodwill to change";
                return amount == 0f || Math.Abs(amount) > MaxGoodwill ? $"amount must be -{MaxGoodwill} to {MaxGoodwill}, not 0" : null;
            case "weather":
                return DefDatabase<WeatherDef>.GetNamedSilentFail(name) is { } weather && Rolls.WeatherPossible(Colony.Map, weather) ? null : $"'{name}' is not a weather possible here now";
            case "delay":
                return Js.Num(step, "hours", 0f) is < 0.5f or > 72f ? "hours must be 0.5 to 72" : null;
            case "inspiration":
            case "mental_break":
                return Colony.FindColonist(who) == null ? $"no colonist called '{who}'" : null;
            case "social_fight":
                return Colony.FindColonist(who) == null || Colony.FindColonist(name) == null || Colony.FindColonist(who) == Colony.FindColonist(name)
                    ? "who and name must be two different colonists" : null;
            case "party":
                return Colony.Map == null ? "there is no home map" : null;
            default:
                return "unknown building block";
        }
    }

    public static float MaxGift => 400f + 0.04f * (Colony.Map?.wealthWatcher.WealthTotal ?? 0f);

    public static bool CanGive(ThingDef def) => def.category == ThingCategory.Item && def.BaseMarketValue > 0.01f && def.tradeability != Tradeability.None
        && !def.IsCorpse && !def.isUnfinishedThing && !def.destroyOnDrop;

    private static ThingDef Item(string name) => DefDatabase<ThingDef>.GetNamedSilentFail(name) is { } def && CanGive(def) ? def : null;

    private static IncidentDef Event(JsonNode step) => DefDatabase<IncidentDef>.GetNamedSilentFail(Str(step, "name"));

    // Only illnesses that some loaded disease event gives to people.
    public static IEnumerable<HediffDef> Illnesses =>
        DefDatabase<IncidentDef>.AllDefs.Where(def => def.diseaseIncident != null && def.category == IncidentCategoryDefOf.DiseaseHuman).Select(def => def.diseaseIncident).Distinct();

    private static HediffDef Illness(string name) => Illnesses.FirstOrDefault(def => def.defName == name);

    private static string Str(JsonNode node, string key) => Js.Str(node, key);

    // ---- Running ----

    // Runs steps until the end, a delay or a choice. A step that fails is written down and skipped; it never stops the rest or the game.
    public static void Run(Happening happening, Director director)
    {
        JsonArray steps;
        try { steps = JsonNode.Parse(happening.steps) as JsonArray ?? []; }
        catch (Exception e)
        {
            Log.Warning($"[Rim Slop B] Dropped '{happening.title}', its saved steps are damaged: {e.Message}");
            return;
        }
        if (!happening.started) director.memory.Decided($"{happening.title}. {happening.why}");
        happening.started = true;
        while (steps.Count > 0)
        {
            var step = steps[0];
            steps.RemoveAt(0);
            string what = Str(step, "do");
            try
            {
                if (what == "delay")
                {
                    Wait(Math.Clamp(Js.Num(step, "hours", 1f), 0.5f, 72f));
                    return;
                }
                if (what == "letter" && Js.List(step, "choices").Count > 0)
                {
                    ChoiceLetter_Recipe.Send(happening, step, steps);
                    return;
                }
                Do(what, step, director);
            }
            catch (NotNow reason)
            {
                int tries = (int)Js.Num(step, "tries", 0f) + 1;
                if (tries < MaxTries)
                {
                    step["tries"] = tries;
                    steps.Insert(0, step);
                    Wait(2f);
                    return;
                }
                director.memory.Happened($"Your {what} {Str(step, "name")} could not start: {reason.Message}");
            }
            catch (Exception e)
            {
                director.memory.Happened($"Your {what} {Str(step, "name")} failed and was skipped");
                director.memory.Decided($"{what} {Str(step, "name")} failed and was skipped.");
                Log.Warning($"[Rim Slop B] {what} {Str(step, "name")} in '{happening.title}' failed: {e}");
            }
        }

        void Wait(float hours)
        {
            happening.steps = steps.ToJsonString();
            happening.dueTick = Find.TickManager.TicksGame + (int)(hours * 2500f);
            if (!director.happenings.Contains(happening)) director.happenings.Add(happening);
        }
    }

    // Someone died or was lost: take out what was planned about them, so no letter speaks of them as if nothing happened.
    // Parts that don't name them, such as a gift the player paid for, still come.
    public static void Forget(string person, Director director)
    {
        var name = new Regex($@"(?<!\w){Regex.Escape(person)}(?!\w)", RegexOptions.IgnoreCase);
        foreach (var happening in director.happenings.ToList())
        {
            if (JsonNode.Parse(happening.steps) is not JsonArray steps || !Strip(steps, name)) continue;
            happening.steps = steps.ToJsonString();
            if (steps.Any(step => Str(step, "do") != "delay")) continue;
            director.happenings.Remove(happening);
            director.memory.Happened($"Your plan \"{happening.title}\" was cancelled, because it was about {person}");
        }
        foreach (var letter in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Recipe>().ToList())
            if (letter.Forget(name)) director.memory.Happened($"Your letter \"{letter.Label.RawText}\" was withdrawn unanswered, because it was about {person}");
    }

    // True if anything was taken out.
    public static bool Strip(JsonArray steps, Regex name)
    {
        bool changed = false;
        foreach (var step in steps.ToList())
        {
            if (new[] { "title", "text", "who", "name" }.Any(key => name.IsMatch(Str(step, key)))) changed |= steps.Remove(step);
            else foreach (var choice in Js.List(step, "choices")) changed |= Strip(Js.List(choice, "steps"), name);
        }
        return changed;
    }

    // The game skips this check once a faction is set: allies would raid and enemies would trade.
    internal static bool Fits(Faction faction, IncidentDef def, IncidentParms parms) =>
        def.Worker is not IncidentWorker_PawnsArrive arrive || parms.target is not Map || arrive.FactionCanBeGroupSource(faction, parms);

    private static void Do(string what, JsonNode step, Director director)
    {
        string name = Str(step, "name"), who = Str(step, "who"), title = Clean.Safe(Str(step, "title"), 60), text = Clean.Safe(Str(step, "text"), 1500);
        float amount = Js.Num(step, "amount", 1f);
        switch (what)
        {
            case "event":
                var def = Event(step) ?? throw new InvalidOperationException("this event no longer exists");
                if (Catalog.TargetFor(def) == null) throw new NotNow("there is no place for it");
                var parms = Catalog.ParmsFor(def, Math.Clamp(amount, 0.2f, RimSlopMod.Settings.MaxStrength));
                parms.points = Math.Min(parms.points, 10000f);
                parms.faction = Colony.FindFaction(who);
                if (parms.faction != null && !Fits(parms.faction, def, parms)) throw new NotNow($"{who} can't come now");
                Fire(def, parms, title, text);
                break;
            case "quest":
                var quest = DefDatabase<QuestScriptDef>.GetNamedSilentFail(name) ?? throw new InvalidOperationException("this quest no longer exists");
                if (!Catalog.CanGive(quest)) throw new NotNow("it does not fit right now");
                var questParms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.GiveQuest, Find.World);
                questParms.questScriptDef = quest;
                Fire(IncidentDefOf.GiveQuest_Random, questParms, title, text);
                break;
            case "letter":
                Find.LetterStack.ReceiveLetter(title, text, Tone(step));
                break;
            case "items":
                Drop(Item(name) ?? throw new InvalidOperationException("this item no longer exists"), (int)amount);
                break;
            case "illness":
                var patient = Colony.FindColonist(who) ?? throw new NotNow($"{who} is not here");
                var illness = Illness(name) ?? throw new InvalidOperationException("this illness no longer exists");
                var source = DefDatabase<IncidentDef>.AllDefs.First(i => i.diseaseIncident == illness);
                if (Rand.Chance(patient.health.immunity.DiseaseContractChanceFactor(illness, out _)))
                    HediffGiverUtility.TryApply(patient, illness, source.diseasePartsToAffect);
                break;
            case "goodwill":
                (Colony.FindFaction(who) ?? throw new NotNow($"{who} is gone"))
                    .TryAffectGoodwillWith(Faction.OfPlayer, (int)Math.Clamp(amount, -MaxGoodwill, MaxGoodwill));
                break;
            case "weather":
                director.PlanWeather(name, Js.Num(step, "hours", 12f), atOnce: true);
                break;
            case "inspiration":
                if (!Rolls.Inspire(Colony.FindColonist(who) ?? throw new NotNow($"{who} is not here"), name)) throw new NotNow("they can't be inspired right now");
                break;
            case "mental_break":
                // The colonist's mood still has to be bad enough for the game.
                if (!Rolls.Break(Colony.FindColonist(who) ?? throw new NotNow($"{who} is not here"), name, needsBadMood: true)) throw new NotNow("their mood is not bad enough");
                break;
            case "social_fight":
                if (!Rolls.Fight(Colony.FindColonist(who) ?? throw new NotNow($"{who} is not here"), Colony.FindColonist(name) ?? throw new NotNow($"{name} is not here")))
                    throw new NotNow("they can't fight right now");
                break;
            case "party":
                if (Colony.Map == null || !Rolls.Party(Colony.Map, name)) throw new NotNow("no party can start right now");
                break;
            default:
                throw new InvalidOperationException("unknown building block");
        }
    }

    private static void Fire(IncidentDef def, IncidentParms parms, string title, string text)
    {
        // {BASETEXT} is the game's own letter text, so the facts stay next to the AI's story.
        if (title.Length > 0) parms.customLetterLabel = title;
        if (text.Length > 0) parms.customLetterText = text + "\n\n{BASETEXT}";
        if (!def.Worker.CanFireNow(parms)) throw new NotNow("the game does not allow it right now");
        var before = Find.LetterStack.LettersListForReading.ToHashSet();
        Firing = true;
        bool fired;
        try { fired = Find.Storyteller.TryFire(new FiringIncident(def, null, parms)); }
        finally { Firing = false; }
        if (!fired) throw new NotNow("the game could not place it");
        // Not every event uses the custom text. If the story was not shown, show it in a letter of its own.
        if (text.Length > 0 && !Find.LetterStack.LettersListForReading.Any(letter => !before.Contains(letter) && letter is ChoiceLetter shown && shown.Text.RawText.Contains(text)))
            Find.LetterStack.ReceiveLetter(title.Length > 0 ? title : def.LabelCap.RawText, text, LetterDefOf.NeutralEvent);
    }

    public static LetterDef Tone(JsonNode step) => Str(step, "tone") switch
    {
        "good" => LetterDefOf.PositiveEvent,
        "bad" => LetterDefOf.NegativeEvent,
        _ => LetterDefOf.NeutralEvent,
    };

    private static void Drop(ThingDef def, int count)
    {
        var map = Colony.Map ?? throw new NotNow("there is no home map");
        count = Math.Clamp(count, 1, Math.Max(1, (int)(MaxGift / def.BaseMarketValue)));
        var things = new List<Thing>();
        while (count > 0 && things.Count < 40)
        {
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            thing.stackCount = Math.Min(count, def.stackLimit);
            count -= thing.stackCount;
            thing.TryGetComp<CompQuality>()?.SetQuality(QualityUtility.GenerateQualityRandomEqualChance(), ArtGenerationContext.Outsider);
            things.Add(def.Minifiable ? thing.MakeMinified() : thing);
        }
        DropPodUtility.DropThingsNear(DropCellFinder.TradeDropSpot(map), map, things, forbid: false);
    }

    public static bool CanPay(ThingDef def, int count) => Colony.Map is { } map && Stored(map, def).Sum(thing => thing.stackCount) >= count;

    public static void Pay(ThingDef def, int count)
    {
        foreach (var thing in Stored(Colony.Map, def).ToList())
        {
            if (count <= 0) return;
            int part = Math.Min(count, thing.stackCount);
            count -= part;
            thing.SplitOff(part).Destroy();
        }
    }

    private static IEnumerable<Thing> Stored(Map map, ThingDef def) => map.listerThings.ThingsOfDef(def).Where(thing => thing.IsInAnyStorage() && !thing.IsForbidden(Faction.OfPlayer));
}

// A letter whose choices carry their own consequences. After a day the game opens it and the player has to choose.
// Should the letter vanish without an answer, the last choice happens.
public class ChoiceLetter_Recipe : ChoiceLetter
{
    private string choices = "[]";
    private string rest = "[]"; // steps that follow whatever is chosen
    private int happeningId;
    private string story, why;
    private bool answered;

    public static void Send(Happening happening, JsonNode step, JsonArray rest)
    {
        var letter = new ChoiceLetter_Recipe
        {
            def = Recipe.Tone(step),
            ID = Find.UniqueIDsManager.GetNextLetterID(),
            Label = Clean.Safe(Js.Str(step, "title"), 60),
            Text = Clean.Safe(Js.Str(step, "text"), 1500),
            choices = Js.List(step, "choices").ToJsonString(),
            rest = rest.ToJsonString(),
            happeningId = happening.id,
            story = happening.title,
            why = happening.why,
        };
        letter.title = letter.Label;
        letter.StartTimeout(60000);
        Find.LetterStack.ReceiveLetter(letter);
    }

    private JsonArray ChoiceList => JsonNode.Parse(choices) as JsonArray ?? [];

    public override bool CanDismissWithRightClick => false;

    public override IEnumerable<DiaOption> Choices
    {
        get
        {
            if (answered || ArchivedOnly)
            {
                yield return Option_Close;
                yield break;
            }
            var list = ChoiceList;
            for (int i = 0; i < list.Count; i++)
            {
                int index = i;
                string label = Clean.Safe(Js.Str(list[i], "label"), 120);
                bool affordable = true;
                if (Cost(list[i]) is var (item, count) && item != null)
                {
                    label += $" ({count} {item.label})";
                    affordable = Recipe.CanPay(item, count);
                }
                var option = new DiaOption(label) { action = () => Choose(index), resolveTree = true };
                if (!affordable) option.Disable("you can't afford this");
                yield return option;
            }
            yield return Option_Postpone;
        }
    }

    private static (ThingDef item, int count) Cost(JsonNode choice) =>
        (DefDatabase<ThingDef>.GetNamedSilentFail(Js.Str(choice, "cost_item")), Math.Max(1, (int)Js.Num(choice, "cost_amount", 1f)));

    public void Choose(int index)
    {
        if (answered) return;
        answered = true;
        Find.LetterStack.RemoveLetter(this);
        if (Director.Instance is not { } director) return;
        var list = ChoiceList;
        if (index < 0 || index >= list.Count) return;
        var (item, count) = Cost(list[index]);
        if (item != null) Recipe.Pay(item, count);
        director.memory.Happened($"The player chose \"{Clean.Plain(Js.Str(list[index], "label"), 80)}\" in \"{Label.RawText}\"");
        var steps = new JsonArray();
        foreach (var step in Js.List(list[index], "steps")) steps.Add(step?.DeepClone());
        foreach (var step in JsonNode.Parse(rest) as JsonArray ?? []) steps.Add(step?.DeepClone());
        Recipe.Run(new Happening { id = happeningId, title = story, why = why, steps = steps.ToJsonString(), started = true }, director);
    }

    // True if the whole letter was about this person and is now gone.
    public bool Forget(Regex name)
    {
        if (name.IsMatch(Label.RawText) || name.IsMatch(Text.RawText))
        {
            answered = true;
            Find.LetterStack.RemoveLetter(this);
            return true;
        }
        var list = ChoiceList;
        foreach (var choice in list) Recipe.Strip(Js.List(choice, "steps"), name);
        choices = list.ToJsonString();
        if (JsonNode.Parse(rest) is JsonArray after && Recipe.Strip(after, name)) rest = after.ToJsonString();
        return false;
    }

    public override void Removed()
    {
        base.Removed();
        if (!answered && TimeoutPassed) Choose(ChoiceList.Count - 1);
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref choices, "choices", "[]");
        Scribe_Values.Look(ref rest, "rest", "[]");
        Scribe_Values.Look(ref happeningId, "happeningId", 0);
        Scribe_Values.Look(ref story, "story", "");
        Scribe_Values.Look(ref why, "why", "");
        Scribe_Values.Look(ref answered, "answered", false);
    }
}
