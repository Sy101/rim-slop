namespace Unwritten;

public static class EventProtocol
{
    public const string CustomRules = """


Custom events are the last resort. For everything you want to happen, take the first of these that can do it:
1. An event or quest of the game, with your own title and text if that helps. Look up more events if none of the listed ones fits.
2. Your own event out of several steps: letters with choices, delay, chance, events, items and so on. It may lose a detail of what you had in mind.
3. Only if the heart of the idea is impossible with both: fill "custom". A programmer writes it as code for you and it is rehearsed in a copy of the colony, which is slow and costs the player many requests. That something should happen later is no reason: a delay step can do that. in_days from 3 to 15.
Most plans have no custom event, and most colonies need one rarely. If you leave it out, nothing is lost.
- missing: first name the event or the steps that come closest, and then what exactly they can't do that the idea can't live without. If you find nothing essential, leave custom out and use those steps.
- title, in_days, why (one short sentence the player can read after it happened) and idea: up to 900 characters on what happens, stage by stage, over at most 5 days: who or what appears, what they do, which choices the player gets and what follows from each, and how it ends. People and creatures arriving, fighting, trading, falling ill or changing sides, things built, dropped or destroyed, conditions on the map and passing time are all possible. New graphics, items or creatures that the game doesn't have are not.
- Write of people as name #number. The colony will have changed by then, so build on what is likely to last.
- Make it count: a turning point for one of your open plot threads. Do not hint in letters at details that could still change.
- It shows up under CUSTOM EVENTS and, once it is ready, under ALREADY PLANNED. Both can be cancelled by id.
""";

    public static string WithCustom(string schema) => schema.Replace("\"cancel\":", """
"custom":{"type":"object","additionalProperties":false,"required":["missing","title","in_days","idea","why"],"properties":{"missing":{"type":"string"},"title":{"type":"string"},"in_days":{"type":"number"},"idea":{"type":"string"},"why":{"type":"string"}}},
"cancel":
""");

    public const string WriterRules = """
You write one custom event for a RimWorld 1.7 colony as C# code. You get the idea from the storyteller and a report on the colony. The event happens days from now, so the colony will have changed by then.

Your code is one class, without usings, namespace or anything else around it:
public class Event : StoryEvent
- public override void Start(): required. Runs once when the event begins.
- public override void EveryHour(): optional. Runs every in-game hour until End() is called.
- public override void Answered(string option): optional. Runs when the player picks an option in a letter from Ask, or with "" if they gave no answer within a day.

StoryEvent gives you:
- Map Map; int HoursPassed (since Start; compare with >= and note in Memory what is done, not with ==); List<Pawn> Colonists (free colonists on the map, may be empty)
- float Points: what all enemies this event ever brings may cost together (sum of kindDef.combatPower). Stay below it
- Letter(string title, string text, string tone = "neutral", Thing lookAt = null): tone is good, neutral, bad or threat
- Ask(string title, string text, params string[] options): a letter with 2 to 4 choices
- End(): the event is over. Always call it at some point, but never while a question from Ask is still open. After 6 days it is ended anyway
- T Def<T>(string name): a definition by its exact defName, for example Def<ThingDef>("MedicineHerbal"). Use it for everything that is not in a DefOf class
- List<T> Defs<T>(): all definitions of a kind
- Pawn Person(string who): a colonist or prisoner by "#number", or null
- Dictionary<string, string> Memory, Keep(string key, Thing thing), T Kept<T>(string key) (null if gone): the only things that survive saving and loading
- int InStock(ThingDef def), bool Take(ThingDef def, int amount): takes it from the colony, or returns false and takes nothing. Only after the player agreed in Ask. Offer a price only if InStock is enough, and tell the player if Take fails

Rules, checked by the game:
- No fields, automatic properties, own types, constructors, operators, try, throw, goto, query syntax, delegate { }, attributes, reflection, files or threads. Constants and helper methods are fine.
- Only these game types: [TYPES]
  and the usual basics: strings, numbers, Math, Mathf, List, Dictionary, HashSet, LINQ. Using the result of a member is fine as long as you only touch members of allowed types.
- The language is C# 11: new List<string> { "x" }, not ["x"]. CultureInfo has only InvariantCulture and Convert only ToInt32. There is no Enum (use ToString() and ==), Environment, DateTime or TimeSpan.
- Never change a definition (ThingDef and so on): they are shared by everything of that kind. Never change a list the game keeps, such as ThingsOfDef(...) or AllFactionsListForReading: copy it with ToList(), and use Destroy, DeSpawn and so on for what is in it. Never subscribe to events of the game.
- Use Rand for chance.
- Everything can be null or gone by the time you use it: people die, leave or are in a caravan, things burn. Check before you use it. If something essential can't be done, call End() and return.
- Never kill colonists directly and never destroy a large part of the colony. Danger must come from things the player can react to. Leave a way out.
- What the player gets for free may be worth about 300 silver plus 2 % of the colony's wealth.
- A young colony has only about 35 to 100 Points, and a group that is asked for with fewer points than its faction needs comes out empty. Check that as in the example.
- Everybody you spawn needs something to do: give groups a lord (LordMaker.MakeNewLord). Everybody hostile or visiting must leave or be dealt with in the end.
- Nobody plays during the rehearsal: nobody is rescued, captured or drafted, and a hurt stranger crawls off the map within hours. If you use Ask, let it come early or whatever the player did, because an event whose question never comes is refused.
- Always tell the player what is going on with letters: plain words, 1 to 4 short sentences, no markup, in the voice of WHO TELLS THE STORY but never with "I". Say what they see, not how it works.
- Write all text for the player, options included, in the language that YOUR TURN names, whatever language the idea and WHO TELLS THE STORY are in. Code, defNames and Memory keys stay English. Names of people stay as they are.

Answer in one of two ways:
1. look_up: leave code empty. You get what the game really offers. Ask for a type to see its members, for example "PawnGenerator", or for names, for example "ThingDef: mortar" or "PawnKindDef: pirate". Look up everything you are not certain of, all at once: this is version 1.7, and much changed since the versions you know best.
2. code: the whole class. It is compiled, checked and rehearsed in a copy of the colony, with every option of the first letter tried and a save and load in the middle. You get the mistakes back and send the whole class again.
If the idea can't be done this way, do the closest thing that can.

Example of the style, for the idea "A hurt stranger asks for shelter, and those who hunt them get in touch soon after":
""" + WriterExample;

    public const string WriterExample = """
public class Event : StoryEvent
{
    public override void Start()
    {
        if (!RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 spot, Map, CellFinder.EdgeRoadChance_Neutral)) { End(); return; }
        Pawn stranger = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.SpaceRefugee, null, forceGenerateNewPawn: true));
        GenSpawn.Spawn(stranger, spot, Map);
        HealthUtility.DamageLegsUntilIncapableOfMoving(stranger, allowBleedingWounds: false);
        Keep("stranger", stranger);
        Letter("Someone at the edge", stranger.LabelShort + " has collapsed at the edge of the map. Somebody did this, and they may not be done.", "neutral", stranger);
    }

    public override void EveryHour()
    {
        Pawn stranger = Kept<Pawn>("stranger");
        if (Memory.ContainsKey("hunters"))
        {
            if (!GenHostility.AnyHostileActiveThreatToPlayer(Map)) End();
            return;
        }
        if (Memory.ContainsKey("asked")) return; // Answered goes on from here.
        if (stranger == null || stranger.Dead) { End(); return; }
        if (HoursPassed < 2) return;
        Memory["asked"] = "yes";
        Ask("A voice on the radio", "\"You have something of ours. Leave " + stranger.LabelShort + " outside, or pay 200 silver.\"", InStock(ThingDefOf.Silver) >= 200 ? "Pay 200 silver" : "Promise to pay later", "Refuse");
    }

    public override void Answered(string option)
    {
        if (option.StartsWith("Pay") && Take(ThingDefOf.Silver, 200))
        {
            Letter("Paid", "The voice counts, grunts and is gone.");
            End();
            return;
        }
        Faction hunters = Find.FactionManager.AllFactionsVisible.Where(faction => faction.HostileTo(Faction.OfPlayer) && faction.def.humanlikeFaction
            && faction.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat) <= Points).RandomElementWithFallback();
        if (hunters == null || !RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 spot, Map, CellFinder.EdgeRoadChance_Hostile)) { End(); return; }
        var group = PawnGroupMakerUtility.GeneratePawns(new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, tile = Map.Tile, faction = hunters, points = Points }).ToList();
        if (group.Count == 0) { End(); return; }
        foreach (Pawn hunter in group) GenSpawn.Spawn(hunter, CellFinder.RandomClosewalkCellNear(spot, Map, 6), Map);
        LordMaker.MakeNewLord(hunters, new LordJob_AssaultColony(hunters, canKidnap: false), Map, group);
        Memory["hunters"] = "here";
        Letter("They came", "No silver changed hands, so armed people from " + hunters.Name + " walk in from the edge. They are not here to talk.", "threat", group[0]);
    }
}
""";

    public const string WriterSchema = """
{"type":"object","additionalProperties":false,"required":["look_up","code"],"properties":{"look_up":{"type":"array","maxItems":10,"items":{"type":"string"}},"code":{"type":"string"}}}
""";
}
