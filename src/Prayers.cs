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

namespace Unwritten;

// How somebody turned to the storyteller. All but Direct happen inside the story.
public enum Way { Prayer, Ritual, Direct }

// Words to the storyteller, and what it answered.
public class Plea : IExposable
{
    public int tick;
    public Way way;
    public string who = ""; // Name and #number, or empty when nobody in particular spoke.
    public string tone = "";
    public string words = "";
    public string with = ""; // Their role in the colony, or how the ritual went.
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

    public IReadOnlyList<Plea> All => all;
    public List<Plea> Waiting => all.Where(plea => plea.waiting).ToList();
    // What the next plan answers. Never both kinds in one answer: the colony knows nothing of a player.
    public List<Plea> Next => Waiting is var waiting && waiting.Any(plea => plea.Direct) ? waiting.Where(plea => plea.Direct).ToList() : waiting;

    public static string Name => Text.Clean(Find.Storyteller.def.LabelCap, 40);

    // Why nobody would hear a prayer now, or null. A ritual has its own waiting time in the game.
    public string WhyNot(bool ritual = false)
    {
        if (GameMaster.Current?.AiInCharge != true) return $"{Name} is far away right now.";
        if (all.Any(plea => plea.waiting && !plea.Direct)) return $"{Name} has not answered the last prayer yet.";
        if (!ritual && PawnsFinder.AllMaps_FreeColonistsSpawned.FirstOrDefault(pawn => pawn.jobs?.curDriver is JobDriver_Pray) is { } busy) return $"{busy.LabelShortCap} is praying already.";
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
        if (!plea.Direct) master.Record($"{(plea.who == "" ? "The colony" : plea.who)} turned to you ({plea.way.ToString().ToLowerInvariant()}) and {plea.tone}", told: true);
        if (plea.Direct) master.PlanNow(byPlayer: true);
        else if (plea.way != Way.Prayer) master.PlanSoon(); // Loud enough to be heard before the next plan is due.
    }

    // ---- A colonist does it ----

    public void Send(Pawn pawn, Plea plea)
    {
        (coming, comingFrom) = (plea, pawn.thingIDNumber);
        pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("Unwritten_Pray"), pawn.Position));
    }

    public void Finish(Pawn pawn)
    {
        if (coming == null || comingFrom != pawn.thingIDNumber || GameMaster.Current is not { Active: true }) return;
        var plea = coming;
        coming = null;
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
                _ => $"{plea.who}{(plea.with == "" ? "" : $", {plea.with},")} prays to you and {plea.tone}",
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
            if (plan.Heard.Any(plea => !plea.Direct)) master.Record(text == "" ? "You ignored them" : $"You answered: {text}", told: true); // A chat is not part of the story.
            // A chat shows its answers itself, except for a deal, which has to be answered.
            if (plan.Heard.Any(plea => !plea.Direct) || choices != "[]") SendLetter(text, choices, plan.MapId, plan.Heard[0].who);
        }
        if (all.Any(plea => plea.waiting && plea.Direct)) master.PlanNow(byPlayer: true);
        else if (Waiting.Count > 0 && plan.Heard.Any(plea => plea.Direct)) master.PlanSoon(); // It had to wait for the chat.
    }

    private static void SendLetter(string text, string choices, int mapId, string who)
    {
        string title = text == "" ? $"{Name} ignored {(who == "" ? "the colony" : Colony.ForPlayer(who))}" : $"{Name} answers";
        if (text == "") text = $"No answer came. {Name} paid no attention.";
        var letter = (ChoiceLetter_Answer)LetterMaker.MakeLetter(title, Colony.ForPlayer(text), DefDatabase<LetterDef>.GetNamed("Unwritten_Answer"));
        (letter.title, letter.about, letter.choices, letter.mapId, letter.teller) = (title, title + "\n" + text, choices, mapId, Find.Storyteller.def);
        if (choices != "[]") letter.StartTimeout(GenDate.TicksPerDay);
        Find.LetterStack.ReceiveLetter(letter);
    }

    public void ExposeData()
    {
        Scribe_Collections.Look(ref all, "all", LookMode.Deep);
        Scribe_Deep.Look(ref coming, "coming");
        Scribe_Values.Look(ref comingFrom, "comingFrom");
        if (Scribe.mode == LoadSaveMode.PostLoadInit) all = all?.Where(plea => plea != null).ToList() ?? [];
    }

    // ---- Where it starts ----

    // With Ideology only a leader or a moral guide, unless the player lets everyone. Without it nobody has such a role.
    public static bool MayPray(Pawn pawn) => !ModsConfig.IdeologyActive || Settings.Current.everyonePrays || pawn.Ideo?.GetRole(pawn)?.def is { } role && (role.leaderRole || role == PreceptDefOf.IdeoRole_Moralist);

    private static Command Button(Pawn pawn)
    {
        var button = new Command_Action
        {
            defaultLabel = "Pray",
            defaultDesc = $"Let {pawn.LabelShort} pray to {Name}, who decides what happens to all of you.",
            icon = Find.Storyteller.def.portraitTinyTex,
            action = () => Find.WindowStack.Add(new Dialog_Plea(pawn)),
        };
        if (GameMaster.Current.Prayers.WhyNot() is { } why) button.Disable(why);
        return button;
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    private static class PawnButton
    {
        private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> all, Pawn __instance)
        {
            foreach (var each in all) yield return each;
            if (GameMaster.Current is { Active: true } && __instance is { IsFreeColonist: true, Drafted: false, Downed: false, InMentalState: false, Spawned: true } && Find.Selector.SingleSelectedThing == __instance && MayPray(__instance))
                yield return Button(__instance);
        }
    }

    // Nearly every ritual ends here, also those of other mods. Not a trial, and nothing without an outcome, such as linking with an anima tree. One that went well opens an ear.
    [HarmonyPatch(typeof(RitualOutcomeEffectWorker_FromQuality), nameof(RitualOutcomeEffectWorker_FromQuality.GetOutcome))]
    private static class RitualHook
    {
        private static void Postfix(RitualOutcomeEffectWorker_FromQuality __instance, float quality, LordJob_Ritual ritual, RitualOutcomePossibility __result)
        {
            try
            {
                if (GameMaster.Current is not { Active: true } master || __result is not { Positive: true } || ritual?.Ritual == null || __instance is RitualOutcomeEffectWorker_ChildBirth) return;
                if (ritual.Map?.IsPlayerHome != true || master.Prayers.WhyNot(ritual: true) != null) return;
                var letter = (Letter_Listening)LetterMaker.MakeLetter(DefDatabase<LetterDef>.GetNamed("Unwritten_Listening"));
                letter.Label = $"{Name} listens";
                letter.with = $"{Text.Clean(ritual.Ritual.LabelCap, 60)}, {Text.Clean(__result.label, 30)}, quality {quality:P0}, {ritual.lord.ownedPawns.Count} people";
                letter.what = $"{Text.Clean(ritual.Ritual.LabelCap, 60)} was {Text.Clean(__result.label, 30).ToLowerInvariant()}. For a moment, {Name} is listening to all of you.";
                letter.disappearAtTick = Find.TickManager.TicksGame + GenDate.TicksPerDay / 2;
                Find.LetterStack.ReceiveLetter(letter, delayTicks: 60); // After the game's own letter on how it went.
            }
            catch (Exception e) { Log.WarningOnce("[Unwritten] A ritual was not heard. " + e, 0x51A9); }
        }
    }
}

public class JobDriver_Pray : JobDriver
{
    public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

    protected override IEnumerable<Toil> MakeNewToils()
    {
        AddFinishAction(how => { if (how != JobCondition.Succeeded) Messages.Message($"{pawn.LabelShortCap} was interrupted while praying. Nobody heard it.", pawn, MessageTypeDefOf.NeutralEvent, historical: false); });
        var pray = Toils_General.Wait(GenDate.TicksPerHour);
        pray.socialMode = RandomSocialMode.Off;
        pray.AddPreTickAction(() => { if (pawn.IsHashIntervalTick(100)) FleckMaker.ThrowMetaIcon(pawn.Position, pawn.Map, FleckDefOf.Meditating); });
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
        if (!ArchivedOnly) Find.WindowStack.Add(new Dialog_Plea(null, this));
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
    private readonly Pawn pawn; // Who prays. Null after a ritual.
    private readonly Letter_Listening listening;
    internal int tone;
    internal string words = "";

    public override Vector2 InitialSize => new(740, 410);

    public Dialog_Plea(Pawn pawn, Letter_Listening listening = null)
    {
        (this.pawn, this.listening) = (pawn, listening);
        (forcePause, absorbInputAroundWindow, closeOnClickedOutside, closeOnAccept, closeOnCancel) = (true, true, false, false, false); // Escape must not lose the text.
    }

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
        Widgets.Label(new Rect(left, 0, width, 34), pawn == null ? $"{Prayers.Name} listens" : $"{pawn.LabelShortCap} prays to {Prayers.Name}");
        Verse.Text.Font = GameFont.Small;

        if (pawn == null)
        {
            float tall = Verse.Text.CalcHeight(listening.what, width);
            Widgets.Label(new Rect(left, y, width, tall), listening.what);
            y += tall + 8;
        }
        for (int i = 0; i < Prayers.Tones.Length; i++)
            if (Widgets.RadioButtonLabeled(new Rect(left + i % 2 * (width / 2), y + i / 2 * 28, width / 2 - 30, 26), Prayers.Tones[i].label, tone == i)) tone = i;
        y += 2 * 28 + 8;

        var box = new Rect(left, y, width, inRect.height - y - 82);
        GUI.SetNextControlName("UnwrittenPlea");
        words = Widgets.TextArea(box, words);
        if (words.Length > Prayers.MaxWords) words = words[..Prayers.MaxWords];
        GUI.color = ColoredText.SubtleGrayColor;
        if (words == "" && GUI.GetNameOfFocusedControl() != "UnwrittenPlea") Widgets.Label(box.ContractedBy(6), "In your own words, if you like.");
        Widgets.Label(new Rect(left, inRect.height - 72, width, 24), pawn == null ? "The answer comes within a few hours." : "The answer comes with the next plan.");
        GUI.color = Color.white;

        var buttons = new Rect(left, inRect.height - 36, width, 36);
        if (Widgets.ButtonText(buttons.LeftPartPixels(150), "Cancel")) Close();
        if (Widgets.ButtonText(buttons.RightPartPixels(150), pawn == null ? "Speak" : "Pray")) Send();
    }

    internal void Send()
    {
        var plea = new Plea { way = pawn == null ? Way.Ritual : Way.Prayer, tone = Prayers.Tones[tone].id, words = words, who = pawn == null ? "" : Colony.Tag(pawn), with = listening?.with ?? (pawn.Ideo?.GetRole(pawn) is { } role ? Text.Clean(role.LabelForPawn(pawn), 40) : "") };
        if (pawn == null)
        {
            master.Prayers.Say(plea);
            Find.LetterStack.RemoveLetter(listening);
        }
        else master.Prayers.Send(pawn, plea);
        Close();
    }
}
