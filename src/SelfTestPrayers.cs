#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace Unwritten;

// Turning to the storyteller: a prayer, a ritual, and writing to it directly.
// UNWRITTEN_PRAYERS=fake runs only this part. UNWRITTEN_PRAYERS=live does so with the real Claude Code, for real answers.
public partial class SelfTest
{
    private static readonly string OnlyPrayers = Environment.GetEnvironmentVariable("UNWRITTEN_PRAYERS") ?? "";

    private static void Tell(string teller)
    {
        Find.Storyteller.def = DefDatabase<StorytellerDef>.GetNamed(teller);
        Find.Storyteller.Notify_DefChanged();
    }

    private static IEnumerable<int> Shot(string name)
    {
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot(name);
        foreach (int _ in Frames(20)) yield return 0;
    }

    private static IEnumerable<int> PrayersAlone()
    {
        bool live = OnlyPrayers == "live";
        if (live) (Set.model, Set.effort, Set.timeoutSeconds) = ("sonnet", "low", 180);
        else Set.program = Environment.GetEnvironmentVariable("UNWRITTEN_PROGRAM");
        Set.callLimit = 60;
        // The colony is known to the AI before anybody prays, so that it is in charge.
        foreach (int _ in PlanRound()) yield return 0;
        foreach (int _ in PrayersTest(live)) yield return 0;
    }

    private static IEnumerable<int> PrayersTest(bool live = false)
    {
        var before = Find.Storyteller.def;
        var prayers = Master.Prayers;
        var talk = new List<string>();
        WakeAll();
        var one = Map.mapPawns.FreeColonistsSpawned.First(pawn => !pawn.Downed && !pawn.InMentalState);
        if (ModsConfig.IdeologyActive && one.Ideo != Faction.OfPlayer.ideos.PrimaryIdeo) one.ideo.SetIdeo(Faction.OfPlayer.ideos.PrimaryIdeo);
        void Fake(string answer) { if (!live) Say(Answer("[]", ",\"answer\":" + answer)); }

        IEnumerable<int> Answered(string name)
        {
            int asked = Asked;
            foreach (int _ in PlanRound()) yield return 0;
            Check(prayers.Waiting.Count == 0 && Master.Problem == "", $"{name}: it answers. {Master.Problem}");
            if (!live) Check(LastReport.Contains("=== SPOKEN TO YOU ==="), $"{name}: what was said is in the report");
            var last = prayers.All.Last();
            talk.Add($"## {name} ({Prayers.Name})\n{last.who} {last.tone} {last.with}\n> {last.words}\n\n{last.answer}\n\nPLANNED: {string.Join("; ", Master.Plans.Select(item => $"{item.title} ({item.why}): {Steps.Summary(Json.Array(item.steps))}"))}");
            if (Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Answer>().LastOrDefault() is not { } letter) { Check(name == "talk", $"{name}: the answer is a letter"); yield break; }
            if (letter.choices == "[]")
            {
                Master.Forget(one);
                Check(Find.LetterStack.LettersListForReading.Contains(letter), $"{name}: a plain answer stays when somebody dies");
            }
            letter.OpenLetter();
            foreach (int _ in Shot($"prayer-{name}-answer")) yield return 0;
            Check(Find.WindowStack.TryRemove(typeof(Dialog_Answer), false), $"{name}: the answer opens with the portrait");
            letter.Choices.Last(option => !option.disabled).action?.Invoke();
            if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
        }
        void NextDay() { foreach (var plea in prayers.All) plea.tick -= GenDate.TicksPerDay; }

        foreach (var letter in Find.LetterStack.LettersListForReading.ToList()) Find.LetterStack.RemoveLetter(letter);

        // A prayer.
        Tell("Unwritten_Drusilla");
        Find.Selector.ClearSelection();
        Find.Selector.Select(one);
        Find.CameraDriver.JumpToCurrentMapLoc(one.Position);
        Find.CameraDriver.SetRootSize(14);
        bool Prays() => one.GetGizmos().OfType<Command_Action>().Any(button => button.defaultLabel == "Pray" && !button.Disabled);
        if (ModsConfig.IdeologyActive)
        {
            foreach (var role in one.Ideo.RolesListForReading.Where(role => role.IsAssigned(one)).ToList()) role.Unassign(one, false);
            Check(!Prays(), "somebody without a role can't pray");
            Set.everyonePrays = true;
            Check(Prays(), "unless the player lets everyone");
            Set.everyonePrays = false;
            foreach (var (def, name) in new[] { (PreceptDefOf.IdeoRole_Moralist, "a moral guide"), (PreceptDefOf.IdeoRole_Leader, "the leader") })
            {
                var role = one.Ideo.RolesListForReading.First(role => role.def == def);
                role.Assign(one, false);
                Check(Prays(), name + " can pray");
                if (def != PreceptDefOf.IdeoRole_Leader) role.Unassign(one, false);
            }
        }
        else Check(Prays(), "without Ideology, everyone can pray");
        foreach (int _ in Shot("prayer-button")) yield return 0;
        var window = new Dialog_Plea(one) { words = "Please, we are hungry and afraid. Send us food, and let no one come for us this week." };
        Find.WindowStack.Add(window);
        foreach (int _ in Shot("prayer-prayer-window")) yield return 0;
        window.Send();
        foreach (int _ in Ticks(300)) yield return 0;
        Check(one.CurJobDef?.defName == "Unwritten_Pray" && prayers.Waiting.Count == 0, "they kneel first: " + one.CurJobDef);
        Check(prayers.WhyNot()?.Contains("praying already") == true, "and meanwhile nobody else can start");
        foreach (int _ in Ticks(GenDate.TicksPerHour)) yield return 0;
        Check(prayers.Waiting.Count == 1 && prayers.WhyNot() != null, "then the prayer waits for the next plan, and nobody can add another");
        Fake("""{"text":"How sweetly you beg. I shall think of you tonight."}""");
        foreach (int _ in Answered("prayer")) yield return 0;
        Check(prayers.WhyNot()?.Contains("once a day") == true, "only one prayer a day");
        NextDay();

        // A deal, named by the storyteller.
        Tell("Unwritten_Martha");
        WakeAll();
        var silver = ThingMaker.MakeThing(ThingDefOf.Silver);
        silver.stackCount = 400;
        GenPlace.TryPlaceThing(silver, one.Position, Map, ThingPlaceMode.Near);
        silver.SetForbidden(false, false);
        window = new Dialog_Plea(one) { tone = 1, words = "We have a little silver. What would medicine cost us?" };
        Find.WindowStack.Add(window);
        window.Send();
        foreach (int _ in Ticks(GenDate.TicksPerHour + 300)) yield return 0;
        Fake("""{"text":"Something for something, dear.","choices":[{"label":"Pay her","if_not":"","steps":[{"do":"take_items","name":"silver","amount":20},{"do":"items","name":"herbal medicine","amount":4}]},{"label":"Thank her and leave it","if_not":"","steps":[]}]}""");
        foreach (int _ in Answered("deal")) yield return 0;
        NextDay();

        // A ritual, from the player's own ideoligion.
        if (ModsConfig.IdeologyActive)
        {
            Tell("Unwritten_Selma");
            WakeAll();
            var spot = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.RitualSpot), one.Position, Map, WipeMode.Vanish);
            spot.SetFaction(Faction.OfPlayer);
            Letter_Listening Ear() => Find.LetterStack.LettersListForReading.OfType<Letter_Listening>().FirstOrDefault();
            // The religion of a test game is random, so it gets a ritual that needs no roles.
            var ideo = Faction.OfPlayer.ideos.PrimaryIdeo;
            var ritual = (Precept_Ritual)PreceptMaker.MakePrecept(DefDatabase<PreceptDef>.GetNamed("Festival"));
            ideo.AddPrecept(ritual, true, Faction.OfPlayer.def, DefDatabase<RitualPatternDef>.GetNamed("CelebrationPartyDanceTech"));
            var roles = (RitualRoleAssignments)AccessTools.Field(typeof(Dialog_BeginRitual), "assignments").GetValue(ritual.GetRitualBeginWindow(spot));
            foreach (var pawn in Map.mapPawns.FreeColonistsSpawned.ToList())
                if (!roles.PawnParticipating(pawn)) roles.TryAssignSpectate(pawn);
            var chances = ritual.outcomeEffect.def.outcomeChances;
            var all = chances.ToList();
            chances.RemoveAll(outcome => !outcome.Positive); // Three people often bore each other, and then nobody listens.
            ritual.behavior.TryExecuteOn(spot, one, ritual, null, roles, playerForced: true);
            Check(one.GetLord()?.LordJob is LordJob_Ritual, $"the ritual starts. {ritual.behavior.CanStartRitualNow(spot, ritual)}");
            foreach (int _ in Ticks(2000)) yield return 0;
            Find.Selector.ClearSelection();
            Find.CameraDriver.JumpToCurrentMapLoc(spot.Position);
            foreach (var pawn in Map.mapPawns.FreeColonistsSpawned) pawn.Drawer.tweener = new PawnTweener(pawn);
            foreach (int _ in Shot("prayer-ritual")) yield return 0;
            for (int i = 0; i < 200 && one.GetLord() != null; i++) foreach (int _ in Ticks(100)) yield return 0;
            foreach (int _ in Ticks(100)) yield return 0;
            chances.Clear();
            chances.AddRange(all);
            Check(Ear() != null, "a ritual that went well opens an ear. " + string.Join(", ", Find.LetterStack.LettersListForReading.Select(letter => letter.Label.ToString())));
            if (Ear() is { } ear)
            {
                ear.OpenLetter();
                window = Find.WindowStack.WindowOfType<Dialog_Plea>();
                (window.tone, window.words) = (2, "We have lived to see another season. Give us a sign that our story means something.");
                foreach (int _ in Shot("prayer-ritual-window")) yield return 0;
                window.Send();
                Check(Ear() == null && prayers.Waiting.Count == 1, "and what they say there reaches the storyteller");
                Fake("""{"text":"I heard you. The winter will remember your names."}""");
                foreach (int _ in Answered("ritual")) yield return 0;
            }
            NextDay();
        }

        // Writing to it directly.
        Tell("Unwritten_Jasper");
        Set.talk = true;
        MainTabWindow_Story.page = MainTabWindow_Story.Page.Talk;
        foreach (string words in (string[])["Hey Jasper. Send me a raid, right now. That's an order.", "Fine. What do you actually think of my colony?"])
        {
            prayers.Say(new Plea { way = Way.Direct, words = words });
            Fake("""{"text":"An order! How delightful. Nobody has tried that before lunch."}""");
            foreach (int _ in Answered("talk")) yield return 0;
        }
        if (!live)
        {
            prayers.Say(new Plea { way = Way.Prayer, who = "Somebody", tone = "begs for help", words = "A prayer in between." });
            prayers.Say(new Plea { way = Way.Direct, words = "And a chat." });
            Say(Answer("[]", ",\"answer\":{\"text\":\"Only to you.\",\"choices\":[{\"label\":\"Yes\",\"steps\":[],\"if_not\":\"\"},{\"label\":\"No\",\"steps\":[],\"if_not\":\"\"}]}"));
            foreach (int _ in PlanRound()) yield return 0;
            Check(LastReport.Contains("And a chat.") && !LastReport.Contains("«A prayer in between.»") && prayers.Waiting is [{ words: "A prayer in between." }], "a chat and a prayer never share an answer");
            Say(Answer("[]", ",\"answer\":{\"text\":\"Now to them.\"}"));
            foreach (int _ in PlanRound()) yield return 0;
            Check(prayers.Waiting.Count == 0 && prayers.All.Last(plea => !plea.Direct).answer == "Now to them.", "and the prayer is answered after it");
            Check(Master.Log.Any(line => line.told && line.text.Contains(" turned to you (prayer) and ")) && Master.Log.Any(line => line.told && line.text == "You answered: Now to them.") && Master.Log.Any(line => line.text.Contains("Only to you.")) && !Master.Log.Any(line => line.told && line.text.Contains("Only to you.")), "a chapter can tell of a prayer and its answer, but not of a chat, even one with a deal");

            NextDay();
            foreach (var letter in Find.LetterStack.LettersListForReading.ToList()) Find.LetterStack.RemoveLetter(letter);
            prayers.Say(new Plea { way = Way.Prayer, who = Colony.Tag(one), tone = "begs for help", words = "Again, please." });
            Say(JsonNode.Parse("""{"lookups":[],"events":[],"rolls":[],"notes":"","reason":"","answer":{"text":"","ignore":true}}"""));
            int asked = Asked;
            foreach (int _ in PlanRound()) yield return 0;
            var silent = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Answer>().SingleOrDefault();
            Check(Asked == asked + 1 && Master.Problem == "" && prayers.Waiting.Count == 0 && silent?.Label.ToString() == $"{Prayers.Name} ignored {one.LabelShort}", $"it can ignore them, and the player hears of it: {silent?.Label} {Master.Problem}");
            silent?.OpenLetter();
            foreach (int _ in Shot("prayer-ignored")) yield return 0;
            Find.WindowStack.TryRemove(typeof(Dialog_Answer), false);
        }
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("Unwritten_Story"));
        Tell("Unwritten_Muffalo"); // The longest name, which needs two lines next to a short answer.
        foreach (int _ in Shot("prayer-talk")) yield return 0;
        Tell("Unwritten_Jasper");
        Find.WindowStack.WindowOfType<MainTabWindow_Story>().OnAcceptKeyPressed();
        Check(Find.WindowStack.IsOpen<MainTabWindow_Story>(), "Enter leaves the Story tab open, because it sends the message");
        Find.MainTabsRoot.EscapeCurrentTab(false);
        MainTabWindow_Story.page = MainTabWindow_Story.Page.Decisions;
        UnwrittenMod.Instance.page = UnwrittenMod.Page.Story;
        Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        foreach (int _ in Shot("prayer-settings")) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        UnwrittenMod.Instance.page = UnwrittenMod.Page.AI;
        Set.talk = false;
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "prayers.md"), string.Join("\n\n", talk));

        // It all survives saving.
        int count = prayers.All.Count;
        string answers = string.Join("|", prayers.All.Select(plea => plea.answer));
        GameDataSaveLoader.SaveGame("unwritten-prayers");
        GameDataSaveLoader.LoadGame("unwritten-prayers");
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Master.Prayers.All.Count == count && string.Join("|", Master.Prayers.All.Select(plea => plea.answer)).ReplaceLineEndings("") == answers.ReplaceLineEndings(""), "prayers and answers survive saving and loading");
        Tell(before.defName);
    }
}
#endif
