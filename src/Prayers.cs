using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimSlop;

// How somebody turned to the storyteller. All but Direct happen inside the story.
public enum Way { Prayer, Offering, Ritual, Direct }

// Words to the storyteller, and what it answered.
public class Plea : IExposable
{
    public int tick;
    public Way way;
    public string who = ""; // Name and #number, or empty when nobody in particular spoke.
    public string tone = "";
    public string words = "";
    public string with = ""; // What was given, or how the ritual went.
    public string answer = "";
    public bool waiting = true;

    public bool Direct => way == Way.Direct;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref way, "way");
        Scribe_Values.Look(ref who, "who", "");
        Scribe_Values.Look(ref tone, "tone", "");
        Scribe_Values.Look(ref words, "words", "");
        Scribe_Values.Look(ref with, "with", "");
        Scribe_Values.Look(ref answer, "answer", "");
        Scribe_Values.Look(ref waiting, "waiting", true);
    }
}

// What the colony, or the player, says to the storyteller. It goes along with the next plan, so asking costs no request of its own, only writing directly does.
public class Prayers : IExposable
{
    public const int MaxWords = 500;
    private const int Kept = 50;

    public static readonly (string id, string label)[] Tones = [("begs for help", "Beg for help"), ("offers a deal", "Offer a deal"), ("gives thanks", "Give thanks"), ("is defiant", "Defy")];

    private List<Plea> all = []; // Newest last.
    private Plea coming; // Its colonist is still on the way or on their knees.
    private int comingFrom;
    private ThingDef gift;
    private int giftAmount;

    public IReadOnlyList<Plea> All => all;
    public List<Plea> Waiting => all.Where(plea => plea.waiting).ToList();

    public static string Name => Text.Clean(Find.Storyteller.def.LabelCap, 40);

    // Why nobody would hear a prayer now, or null. A ritual has its own waiting time in the game.
    public string WhyNot(bool ritual = false)
    {
        if (GameMaster.Current?.AiInCharge != true) return $"{Name} is far away right now.";
        if (all.Any(plea => plea.waiting && !plea.Direct)) return $"{Name} has not answered the last prayer yet.";
        int next = all.Where(plea => !plea.Direct).Select(plea => plea.tick).DefaultIfEmpty(-GenDate.TicksPerDay).Max() + GenDate.TicksPerDay - Find.TickManager.TicksGame;
        return ritual || next <= 0 ? null : $"{Name} listens once a day. Again in {next.ToStringTicksToPeriod()}.";
    }

    public void Say(Plea plea)
    {
        var master = GameMaster.Current;
        plea.tick = Find.TickManager.TicksGame;
        plea.words = Text.Clean(plea.words, MaxWords, lines: true).Replace("«", "\"").Replace("»", "\"");
        all.Add(plea);
        if (all.Count > Kept) all.RemoveAt(0);
        if (!plea.Direct) master.Record($"{(plea.who == "" ? "The colony" : plea.who)} turned to you ({plea.way.ToString().ToLowerInvariant()}) and {plea.tone}");
        if (plea.Direct) master.PlanNow(byPlayer: true);
        else if (plea.way != Way.Prayer) master.PlanSoon(); // Loud enough to be heard before the next plan is due.
    }

    // ---- A colonist does it ----

    public void Send(Pawn pawn, Thing shrine, Plea plea, ThingDef gift = null, int amount = 0)
    {
        (coming, comingFrom, this.gift, giftAmount) = (plea, pawn.thingIDNumber, gift, amount);
        pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("RimSlop_Pray"), shrine != null ? shrine : pawn.Position));
    }

    // They are done. The offering is taken only now, so nothing is lost if they were called away.
    public void Finish(Pawn pawn)
    {
        if (coming == null || comingFrom != pawn.thingIDNumber || GameMaster.Current is not { Active: true } master) return;
        var plea = coming;
        coming = null;
        if (plea.way == Way.Offering)
        {
            var price = new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["do"] = "take_items", ["name"] = gift.defName, ["amount"] = giftAmount }) };
            if (!Steps.Pay(price, new Scene(master, pawn.Map, new Planned { title = "Offering" })))
            {
                Messages.Message($"There is not enough {gift.label} left for the offering.", pawn, MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            float worth = gift.BaseMarketValue * giftAmount;
            plea.with = $"{giftAmount} {gift.label}, worth {worth:0} silver, {worth / Math.Max(1, pawn.Map.wealthWatcher.WealthTotal):P1} of all the colony owns";
        }
        Say(plea);
    }

    // ---- For the AI ----

    public string Report(List<Plea> heard)
    {
        if (heard.Count == 0) return "";
        var text = new StringBuilder("\n\n=== SPOKEN TO YOU ===\n");
        foreach (var plea in heard)
        {
            text.Append(plea.way switch
            {
                Way.Direct => "The player writes to you",
                Way.Ritual => $"The colony held a ritual ({plea.with}). Then somebody spoke for all of them and {plea.tone}",
                Way.Offering => $"{plea.who} laid down an offering ({plea.with}) and {plea.tone}",
                _ => $"{plea.who} prays to you and {plea.tone}",
            });
            text.Append(plea.words == "" ? ", without words.\n" : $": «{plea.words}»\n");
        }
        bool direct = heard.Any(plea => plea.Direct);
        var before = all.Where(plea => !plea.waiting && plea.Direct == direct).TakeLast(direct ? 8 : 4).ToList();
        if (before.Count > 0) text.Append("Before that:\n");
        foreach (var plea in before)
            text.Append($"{Briefing.Day(plea.tick)}, {(plea.Direct ? "the player" : plea.who == "" ? "the colony" : plea.who)}{(plea.Direct ? "" : $" ({plea.tone}{(plea.with == "" ? "" : ", " + plea.with)})")}: «{Text.Clean(plea.words, 200)}» You: {(plea.answer == "" ? "silence" : Text.Clean(plea.answer, 300))}\n");
        return text.ToString();
    }

    public void Answer(GameMaster master, Plan plan)
    {
        if (plan.Heard.Count > 0)
        {
            string text = plan.Answer == null ? "" : Json.Str(plan.Answer, "text"), choices = (plan.Answer?["choices"] as JsonArray)?.ToJsonString() ?? "[]";
            foreach (var plea in plan.Heard) (plea.waiting, plea.answer) = (false, Colony.ForPlayer(text));
            master.Record(text == "" ? "You kept silent" : $"You answered: {text}");
            // A chat shows its answers itself, except for a deal, which has to be answered.
            if (plan.Heard.Any(plea => !plea.Direct) || choices != "[]") SendLetter(text, choices, plan.MapId);
        }
        // Written while this plan was being made.
        if (all.Any(plea => plea.waiting && plea.Direct)) master.PlanNow(byPlayer: true);
        else if (all.Any(plea => plea.waiting && plea.way != Way.Prayer)) master.PlanSoon();
    }

    private static void SendLetter(string text, string choices, int mapId)
    {
        string title = text == "" ? $"{Name} is silent" : $"{Name} answers";
        if (text == "") text = "Nothing stirs. Whoever listens up there has nothing to say to this.";
        var letter = (ChoiceLetter_Answer)LetterMaker.MakeLetter(title, Colony.ForPlayer(text), DefDatabase<LetterDef>.GetNamed("RimSlop_Answer"));
        (letter.title, letter.about, letter.choices, letter.mapId, letter.teller) = (title, title + "\n" + text, choices, mapId, Find.Storyteller.def);
        if (choices != "[]") letter.StartTimeout(GenDate.TicksPerDay);
        Find.LetterStack.ReceiveLetter(letter);
    }

    public void ExposeData()
    {
        Scribe_Collections.Look(ref all, "all", LookMode.Deep);
        Scribe_Deep.Look(ref coming, "coming");
        Scribe_Values.Look(ref comingFrom, "comingFrom");
        Scribe_Defs.Look(ref gift, "gift");
        Scribe_Values.Look(ref giftAmount, "giftAmount");
        if (Scribe.mode == LoadSaveMode.PostLoadInit) all = all?.Where(plea => plea != null).ToList() ?? [];
    }

    // ---- Where it starts ----

    public static Command Button(Way way, Pawn pawn, Thing shrine) => new Command_Action
    {
        defaultLabel = way == Way.Offering ? "Make an offering" : "Pray",
        defaultDesc = way == Way.Offering ? $"Give something to {Name}, and say what you hope for in return." : $"Let {pawn.LabelShort} pray to {Name}, who decides what happens to all of you.",
        icon = Find.Storyteller.def.portraitTinyTex,
        action = () => Find.WindowStack.Add(new Dialog_Plea(way, pawn, shrine)),
    };

    public static Command Checked(Command button)
    {
        if (GameMaster.Current.Prayers.WhyNot() is { } why) button.Disable(why);
        return button;
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    private static class PawnButton
    {
        private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> all, Pawn __instance)
        {
            foreach (var each in all) yield return each;
            if (GameMaster.Current is { Active: true } && __instance is { IsFreeColonist: true, Drafted: false, Downed: false, InMentalState: false, Spawned: true } && Find.Selector.SingleSelectedThing == __instance)
                yield return Checked(Button(Way.Prayer, __instance, null));
        }
    }

    // Every ritual of the game ends here, also those of other mods. One that went well opens an ear.
    [HarmonyPatch(typeof(RitualOutcomeEffectWorker_FromQuality), nameof(RitualOutcomeEffectWorker_FromQuality.GetOutcome))]
    private static class RitualHook
    {
        private static void Postfix(RitualOutcomeEffectWorker_FromQuality __instance, float quality, LordJob_Ritual ritual, RitualOutcomePossibility __result)
        {
            try
            {
                if (GameMaster.Current is not { Active: true } master || __result is not { Positive: true } || ritual?.Ritual == null || __instance is RitualOutcomeEffectWorker_ChildBirth) return;
                if (ritual.Map?.IsPlayerHome != true || master.Prayers.WhyNot(ritual: true) != null) return;
                var letter = (Letter_Listening)LetterMaker.MakeLetter(DefDatabase<LetterDef>.GetNamed("RimSlop_Listening"));
                letter.Label = $"{Name} listens";
                letter.with = $"{Text.Clean(ritual.Ritual.LabelCap, 60)}, {Text.Clean(__result.label, 30)}, quality {quality:P0}, {ritual.lord.ownedPawns.Count} people";
                letter.what = $"{Text.Clean(ritual.Ritual.LabelCap, 60)} was {Text.Clean(__result.label, 30).ToLowerInvariant()}. For a moment, {Name} is listening to all of you.";
                letter.disappearAtTick = Find.TickManager.TicksGame + GenDate.TicksPerDay / 2;
                Find.LetterStack.ReceiveLetter(letter, delayTicks: 60); // After the game's own letter on how it went.
            }
            catch (Exception e) { Log.WarningOnce("[Rim Slop] A ritual was not heard. " + e, 0x51A9); }
        }
    }
}

public class CompShrine : ThingComp
{
    public override IEnumerable<Gizmo> CompGetGizmosExtra()
    {
        if (GameMaster.Current is not { Active: true }) yield break;
        var pawn = parent.Map.mapPawns.FreeColonistsSpawned.Where(pawn => pawn is { Downed: false, Drafted: false, InMentalState: false } && pawn.CanReserveAndReach(parent, PathEndMode.InteractionCell, Danger.Some))
            .OrderBy(pawn => pawn.Position.DistanceToSquared(parent.Position)).FirstOrDefault();
        var button = Prayers.Checked(Prayers.Button(Way.Offering, pawn, parent));
        if (pawn == null) button.Disable("Nobody can get there.");
        yield return button;
    }
}

public class JobDriver_Appeal : JobDriver
{
    private const int Duration = GenDate.TicksPerHour;

    public override bool TryMakePreToilReservations(bool errorOnFailed) => !TargetA.HasThing || pawn.Reserve(TargetA, job, errorOnFailed: errorOnFailed);

    protected override IEnumerable<Toil> MakeNewToils()
    {
        bool shrine = TargetA.HasThing;
        if (shrine) this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
        yield return Toils_Goto.Goto(TargetIndex.A, shrine ? PathEndMode.InteractionCell : PathEndMode.OnCell);
        var pray = Toils_General.Wait(Duration, shrine ? TargetIndex.A : TargetIndex.None);
        pray.socialMode = RandomSocialMode.Off;
        pray.AddPreTickAction(() =>
        {
            if (pawn.IsHashIntervalTick(100)) FleckMaker.ThrowMetaIcon(pawn.Position, pawn.Map, FleckDefOf.Meditating);
            if (!shrine || !pawn.IsHashIntervalTick(20)) return;
            FleckMaker.ThrowFireGlow(TargetThingA.TrueCenter(), pawn.Map, 0.7f);
            FleckMaker.ThrowSmoke(TargetThingA.TrueCenter(), pawn.Map, 1);
        });
        yield return pray;
        yield return Toils_General.Do(() => GameMaster.Current?.Prayers.Finish(pawn));
    }
}

// Comes after a ritual, and leads to the window where the player says what the colony hopes for.
public class Letter_Listening : LetterWithTimeout
{
    public string with = "", what = "";

    public override bool ShouldAutomaticallyOpenLetter => false; // Its time can simply run out.
    protected override string GetMouseoverText() => what;
    public override void OpenLetter()
    {
        if (!ArchivedOnly) Find.WindowStack.Add(new Dialog_Plea(Way.Ritual, null, null, this));
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref with, "with", "");
        Scribe_Values.Look(ref what, "what", "");
    }
}

// The storyteller's own words, with its portrait. A deal is a letter with choices like any other.
public class ChoiceLetter_Answer : ChoiceLetter_Story
{
    public StorytellerDef teller;

    private bool Deal => choices != "[]";
    public override bool CanDismissWithRightClick => !Deal;
    public override IEnumerable<DiaOption> Choices => Deal ? base.Choices : [Option_Close];

    public override void OpenLetter()
    {
        var node = new DiaNode(Text);
        node.options.AddRange(Choices);
        Find.WindowStack.Add(new Dialog_Answer(node, title, teller ?? Find.Storyteller.def));
    }

    public override void Removed()
    {
        answered |= !Deal;
        base.Removed();
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Defs.Look(ref teller, "teller");
    }
}

public class Dialog_Answer(DiaNode node, string heading, StorytellerDef teller) : Dialog_NodeTree(node, title: heading)
{
    public override Vector2 InitialSize => new(740, 380);

    public override void DoWindowContents(Rect inRect)
    {
        float left = Dialog_Plea.DrawTeller(inRect, teller);
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(left, 0, inRect.width - left, 34), title);
        DrawNode(new Rect(left, 44, inRect.width - left, inRect.height - 44));
    }
}

// Where the player says what the colony asks for.
public class Dialog_Plea : Window
{
    private readonly GameMaster master = GameMaster.Current;
    private readonly Way way;
    private readonly Pawn pawn;
    private readonly Thing shrine;
    private readonly Letter_Listening listening;
    private readonly List<(ThingDef def, int count)> stock = [];
    internal int tone;
    internal string words = "";
    internal ThingDef gift;
    internal float amount;

    public override Vector2 InitialSize => new(740, way == Way.Offering ? 470 : 410);

    public Dialog_Plea(Way way, Pawn pawn, Thing shrine, Letter_Listening listening = null)
    {
        (this.way, this.pawn, this.shrine, this.listening) = (way, pawn, shrine, listening);
        (forcePause, absorbInputAroundWindow, closeOnClickedOutside, closeOnAccept) = (true, true, false, false);
        if (way != Way.Offering) return;
        stock = shrine.Map.listerThings.AllThings.Where(thing => thing.Spawned && Steps.IsItem(thing.def) && !thing.IsForbidden(Faction.OfPlayer) && !thing.Position.Fogged(shrine.Map))
            .GroupBy(thing => thing.def).Select(group => (def: group.Key, count: group.Sum(thing => thing.stackCount))).OrderByDescending(entry => entry.def == ThingDefOf.Silver).ThenBy(entry => entry.def.label).ToList();
        if (stock.Count > 0) Choose(stock[0]);
    }

    private void Choose((ThingDef def, int count) entry) => (gift, amount) = (entry.def, Math.Max(1, entry.count / 4));

    // The portrait of who listens, on the left. Returns where the rest of the window begins.
    public static float DrawTeller(Rect inRect, StorytellerDef teller)
    {
        if (teller == Catalog.Ours) Portrait.Show(GameMaster.Current?.Portrait ?? "", GameMaster.Current is { OwnPersonality: not "" });
        const float Width = 250;
        float height = Width * 620 / 580;
        GUI.DrawTexture(new Rect(-10, inRect.height - height + 10, Width, height), teller.portraitLargeTex);
        return Width + 10;
    }

    public override void DoWindowContents(Rect inRect)
    {
        float left = DrawTeller(inRect, Find.Storyteller.def), width = inRect.width - left, y = 44;
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(left, 0, width, 34), way == Way.Offering ? $"An offering to {Prayers.Name}" : way == Way.Ritual ? $"{Prayers.Name} listens" : $"{pawn.LabelShortCap} prays to {Prayers.Name}");
        Verse.Text.Font = GameFont.Small;

        if (way == Way.Ritual)
        {
            float tall = Verse.Text.CalcHeight(listening.what, width);
            Widgets.Label(new Rect(left, y, width, tall), listening.what);
            y += tall + 8;
        }
        if (way == Way.Offering)
        {
            if (gift == null) Widgets.Label(new Rect(left, y, width, 28), "The colony has nothing to give.");
            else
            {
                if (Widgets.ButtonText(new Rect(left, y, 170, 30), gift.LabelCap)) Find.WindowStack.Add(new FloatMenu(stock.Select(entry => new FloatMenuOption($"{entry.def.LabelCap} ({entry.count})", () => Choose(entry), entry.def)).ToList()));
                int most = stock.Find(entry => entry.def == gift).count;
                amount = Widgets.HorizontalSlider(new Rect(left + 185, y, width - 185, 30), amount, 1, most, label: $"{amount:0} of {most}, worth {gift.BaseMarketValue * Mathf.Round(amount):0} silver", roundTo: 1);
            }
            y += 42;
        }
        for (int i = 0; i < Prayers.Tones.Length; i++)
            if (Widgets.RadioButtonLabeled(new Rect(left + i % 2 * (width / 2), y + i / 2 * 28, width / 2 - 30, 26), Prayers.Tones[i].label, tone == i)) tone = i;
        y += 2 * 28 + 8;

        var box = new Rect(left, y, width, inRect.height - y - 82);
        GUI.SetNextControlName("RimSlopPlea");
        words = Widgets.TextArea(box, words);
        if (words.Length > Prayers.MaxWords) words = words[..Prayers.MaxWords];
        GUI.color = ColoredText.SubtleGrayColor;
        if (words == "" && GUI.GetNameOfFocusedControl() != "RimSlopPlea") Widgets.Label(box.ContractedBy(6), "In your own words, if you like.");
        Widgets.Label(new Rect(left, inRect.height - 72, width, 24), way == Way.Prayer ? "The answer comes with the next plan." : "The answer comes within a few hours.");
        GUI.color = Color.white;

        var buttons = new Rect(left, inRect.height - 36, width, 36);
        if (Widgets.ButtonText(buttons.LeftPartPixels(150), "Cancel")) Close();
        if (Widgets.ButtonText(buttons.RightPartPixels(150), way switch { Way.Offering => "Lay it down", Way.Ritual => "Speak", _ => "Pray" }, active: way != Way.Offering || gift != null)) Send();
    }

    internal void Send()
    {
        var plea = new Plea { way = way, tone = Prayers.Tones[tone].id, words = words, who = pawn == null ? "" : Colony.Tag(pawn), with = listening?.with ?? "" };
        if (way == Way.Ritual)
        {
            master.Prayers.Say(plea);
            Find.LetterStack.RemoveLetter(listening);
        }
        else master.Prayers.Send(pawn, shrine, plea, gift, (int)amount);
        Close();
    }
}
