#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using Verse;
using static Unwritten.SelfTest;

namespace Unwritten;

// Debug builds only: ./test.ps1 -Custom. Built on the tools of SelfTest.
public static class CustomTest
{
    private static readonly string Idea = Environment.GetEnvironmentVariable("UNWRITTEN_LIVE_IDEA") ?? "";
    private static Workshop Workshop => Workshop.Current;
    private static Map Map => Find.CurrentMap;
    private static CustomEventsSettings Own => CustomEventsSettings.Current;

    // Called when the mod loads.
    public static void Prepare()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        if (arguments.Any(each => each.StartsWith("-unwritten"))) Own.welcomed = true; // Its window would pause the game and cover the screenshots.
        if (arguments.Contains("-unwrittenlive") && Idea != "") SelfTest.Other = LiveIdea;
        else if (arguments.Contains("-unwrittencustom")) SelfTest.Other = Saved != null ? WithAddOn : CustomEvents;
    }

    // From an idea in a plan to the event itself, with a real rehearsal in a second copy of the game.
    private static IEnumerable<int> CustomEvents()
    {
        Set.program = Environment.GetEnvironmentVariable("UNWRITTEN_PROGRAM");
        (Set.callLimit, Set.timeoutSeconds, Own.customModel, Own.repairModel, Own.repairEffort) = (1000, 5, "claude-haiku-5-5", "claude-sonnet-5-6", "high");
        (Set.service, Own.service) = ("claude-key", "claude-key"); // Paid, to see that these requests are counted too.
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "api_key");
        Set.Key = "sk-not-for-the-copy";
        void Write(string code, string more = "[]") => Say(new JsonObject { ["look_up"] = JsonNode.Parse(more), ["code"] = code });

        // Its window comes once, after the welcome of Unwritten.
        (Set.welcomed, Own.welcomed) = (false, false);
        foreach (int _ in Frames(40)) yield return 0;
        bool waits = Find.WindowStack.IsOpen<Dialog_Welcome>() && !Find.WindowStack.IsOpen<Dialog_CustomEvents>();
        Find.WindowStack.TryRemove(typeof(Dialog_Welcome), false);
        foreach (int _ in Frames(40)) yield return 0;
        var notice = Find.WindowStack.WindowOfType<Dialog_CustomEvents>();
        Check(waits && notice != null && notice.height > 100 && notice.height <= notice.Room, $"the add-on's window comes after the welcome, and its text fits: {notice?.height:0} of {notice?.Room:0}");
        ScreenshotTaker.TakeNonSteamShot("custom-welcome");
        foreach (int _ in Frames(20)) yield return 0;
        notice?.Close(false);
        foreach (int _ in Frames(5)) yield return 0;
        Check(!Find.WindowStack.IsOpen<Dialog_CustomEvents>() && LoadedModManager.ReadModSettings<CustomEventsSettings>(CustomEventsMod.Instance.Content.FolderName, nameof(CustomEventsMod)).welcomed, "once closed, it never comes again");

        // Switched off, the AI hears nothing of it.
        Say(Answer());
        foreach (int _ in PlanRound()) yield return 0;
        Check(!File.ReadAllText(Path.Combine(Fake, "args-01.txt")).Contains("in_days") && !LastReport.Contains("CUSTOM EVENTS"), "switched off, custom events are not offered");
        Own.customEvents = true;
        Own.Write(); // The hidden copy reads it.
        Set.Write();
        // Files of mods that we know nothing of.
        string[] strange = ["Mod_Unknown_Settings.xml", "Unknown/keys.xml"];
        foreach (string name in strange)
        {
            string path = Path.Combine(GenFilePaths.ConfigFolderPath, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, $"<a>{Set.Key}</a>");
        }

        Say(Answer("[]", ""","custom":{"missing":"","title":"A raid","in_days":3,"why":"x","idea":"Raiders come."}"""));
        foreach (int _ in PlanRound()) yield return 0;
        Check(Workshop.Drafts.Count == 0, "an idea without a reason why nothing else can do it is not taken");

        Say(Answer("[]", ""","custom":{"missing":"No step can bring in a hurt stranger.","title":"The hunted stranger","in_days":1,"why":"Mercy has a price.","idea":"A hurt stranger asks for shelter.\nThose who hunt them get in touch soon after."}"""));
        Write("", """["PawnGenerator","ThingDef: steel","Settings"]""");
        Write("public class Event : StoryEvent { public override void Start() { System.IO.File.Delete(\"x\"); Def<ThingDef>(\"Steeel\"); } }");
        Write("public class Event : StoryEvent { public override void Start() { Def<ThingDef>(\"Steeel\"); End(); } }");
        Write("public class Event : StoryEvent { public override void Start() { } public override void EveryHour() { if (HoursPassed > 30) Letter(Kept<Pawn>(\"nobody\").LabelShort, \"x\"); } }");
        Write("```csharp\nusing System;\n" + EventProtocol.WriterExample + "\n```");
        foreach (int _ in PlanRound()) yield return 0;
        Check(Workshop.Drafts.Count == 1 && Workshop.Drafts[0].due - Find.TickManager.TicksGame > 2.9f * GenDate.TicksPerDay, "the idea is taken, and never for sooner than three days");
        Set.callLimit = Set.CallsUsed + 1;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Status.StartsWith("waiting: half") && Directory.GetFiles(Fake, "prompt-*.txt").Length == 3, "half of the requests are left for planning: " + Workshop.Status);
        for (int i = 0; i < 3; i++)
        {
            Workshop.Stop(); // As when a save is loaded.
            foreach (int _ in Frames(2)) yield return 0;
        }
        Check(Workshop.Drafts.Count == 1 && Workshop.Drafts[0].tries == 0, "waiting does not count as a try, however often the game is loaded");
        Set.callLimit = 1000;
        Set.askFirst = true;
        Workshop.Stop();
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.AwaitsClick && Master.AwaitsClick && Workshop.Drafts[0].tries == 0 && Directory.GetFiles(Fake, "prompt-*.txt").Length == 3, "a custom event waits for the player's click too: " + Workshop.Status);
        string now = Set.service;
        Set.service = "mistral"; // Without a key.
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Drafts.Count == 1 && !Master.AwaitsClick, "while the player sets up another service, it is kept and can't be sent");
        Set.service = now;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.AwaitsClick, "and then it waits again");
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "none"); // It is refused, so the answers below are still there.
        Master.Click();
        foreach (int _ in Frames(5)) yield return 0;
        Check(!Workshop.AwaitsClick, "and goes on after it: " + Workshop.Status);
        while (!Workshop.Status.StartsWith("waiting:")) yield return 0;
        Set.askFirst = false;
        var clock = Stopwatch.StartNew();
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "none");
        for (int i = 0; i < 3; i++)
        {
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 6 * GenDate.TicksPerHour);
            foreach (int _ in Frames(5)) yield return 0;
            while (Workshop.Drafts.Count > 0 && !Workshop.Status.StartsWith("waiting:") && clock.Elapsed.TotalSeconds < 30) yield return 0;
        }
        Check(Workshop.Drafts.Count == 1 && Workshop.Status.Contains("not signed in"), "signed out, an idea waits and is not given up: " + Workshop.Status);
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "api_key");
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 6 * GenDate.TicksPerHour);
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Drafts.Count == 1 && Workshop.Drafts[0].tries == 1, "a request that is sent does");
        clock.Restart();
        bool shown = false;
        while (Workshop.Drafts.Count > 0 && clock.Elapsed.TotalMinutes < 12 && !Workshop.Status.StartsWith("waiting:"))
        {
            if (!shown && Workshop.Status == "in rehearsal" && !LongEventHandler.AnyEventNowOrWaiting)
            {
                shown = true;
                Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("Unwritten_Story"));
                AccessTools.Field(typeof(MainTabWindow_Story), "page").SetValue(null, Enum.ToObject(AccessTools.Field(typeof(MainTabWindow_Story), "page").FieldType, 2));
                AccessTools.Field(typeof(MainTabWindow_Story), "spoilers").SetValue(null, true);
                foreach (int _ in Frames(40)) yield return 0;
                ScreenshotTaker.TakeNonSteamShot("custom-rehearsal");
                foreach (int _ in Frames(20)) yield return 0;
                Find.MainTabsRoot.EscapeCurrentTab(false);
                string own = GenFilePaths.ConfigFolderPath, copy = Path.Combine(Path.GetTempPath(), "Unwritten-rehearsal-" + Environment.ProcessId, "Config");
                int With(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Count(file => File.ReadAllText(file).Contains(Set.Key));
                Check(With(own) == 1 + strange.Length && With(copy) == 0, $"API keys are not copied for the rehearsal: {With(own)} files with one, {With(copy)} copied");
                Check(Directory.GetFiles(copy, "Mod_*_CustomEventsMod.xml").Any(file => File.ReadAllText(file).Contains("<customEvents>True<")), "but the settings of a mod that can't go online are: " + string.Join(", ", Directory.GetFiles(copy).Select(Path.GetFileName)));
                foreach (string name in strange) File.Delete(Path.Combine(own, name));
            }
            yield return 0;
        }
        var prompts = Directory.GetFiles(Fake, "prompt-*.txt").Order().Skip(1).Select(File.ReadAllText).ToList();
        Check(prompts.Count > 6 && Set.UsageDetails.Contains($": {(prompts.Count + 1) * 12_000:N0} tokens sent"), $"every request for a custom event is in the cost: {prompts.Count + 1} requests. {Set.Usage} {Set.UsageDetails}");
        Check(prompts[1].Contains("CUSTOM EVENTS") || prompts.Count > 1, "the report has its part");
        Check(prompts.Count > 3 && prompts[3].Contains("static Pawn GeneratePawn(") && prompts[3].Contains("Steel (steel)") && prompts[3].Contains("not an allowed type"), "lookups show what the game offers, and nothing else");
        Check(prompts.Count > 4 && prompts[4].Contains("System.IO.File.Delete is not allowed"), "forbidden code is sent back");
        Check(UsedModels().Skip(3).Take(3).SequenceEqual(["claude-haiku-5-5 medium", "claude-haiku-5-5 medium", "claude-sonnet-5-6 high"]), "writing and fixing each use their own model and reasoning level: " + string.Join(", ", UsedModels()));
        Check(prompts.Count > 5 && prompts[5].Contains("no ThingDef called") && prompts[5].Contains("Did you mean: Steel"), "a name the game doesn't have is sent back");
        Check(prompts.Count > 6 && prompts[6].Contains("PROBLEMS IN THE REHEARSAL") && prompts[6].Contains("NullReferenceException"), "a mistake that only shows after hours is found in the rehearsal: " + (prompts.Count > 6 ? prompts[6].Split("PROBLEMS IN THE REHEARSAL").Last().Split('\n').ElementAtOrDefault(1) : ""));
        var item = Master.Plans.FirstOrDefault(Workshop.IsCustom);
        Check(item != null, $"the good one passes and is planned, after {clock.Elapsed.TotalSeconds:0} s: {item?.steps} {Workshop.Status} {string.Join(" / ", Master.Decisions.TakeLast(2).Select(line => line.text))}");
        if (item == null) yield break;
        Check(!Workshop.WantsIdea, "the next idea is a while off");
        GameDataSaveLoader.SaveGame("unwritten-custom");
        foreach (int _ in Load("unwritten-custom")) yield return 0;
        item = Master.Plans.FirstOrDefault(Workshop.IsCustom);
        Check(item != null && item.mapId == Map.uniqueID, "it is still planned after saving and loading, for the colony it was thought of for");
        if (item == null) yield break;

        item.tick = Find.TickManager.TicksGame;
        foreach (int _ in Ticks(120)) yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
        Check(Workshop.Running.Count == 1 && Letter("Someone at the edge") != null, "it begins");
        Check(!Json.Bool((JsonObject)Json.Array(item.steps)[0], "threat") || Master.RareTicks(Map, []).Any(rare => rare.what == Rare.BigThreat && Math.Abs(rare.tick - Find.TickManager.TicksGame) < 1000), "its enemies count as a big threat, so the next one keeps its distance");
        Check(File.Exists(GenFilePaths.FilePathForSavedGame("Before a custom event")), "the game was saved just before");
        GameDataSaveLoader.SaveGame("unwritten-custom");
        Check(!File.ReadAllText(GenFilePaths.FilePathForSavedGame("unwritten-custom")).Contains("override void"), "the save holds no code");
        foreach (int _ in Load("unwritten-custom")) yield return 0;
        var run = Workshop.Running.FirstOrDefault();
        Check(run?.memory.Count == 1, "it goes on after loading");
        if (run == null) yield break;
        run.startTick -= GenDate.TicksPerHour;
        foreach (int _ in Ticks(GenDate.TicksPerHour + 100)) yield return 0;
        var question = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>().FirstOrDefault();
        Check(question?.Choices.Count() == 3, "its question comes: " + question?.Label.Resolve());
        // For the test without the add-on: one of everything.
        var draft = new Draft { id = Master.NextId(), title = "Only a draft", idea = "x", due = Find.TickManager.TicksGame + 9 * GenDate.TicksPerDay };
        var planned = Master.Schedule("Planned for later", [new JsonObject { ["do"] = "custom", ["name"] = run.code, ["text"] = "x", ["threat"] = false }], Find.TickManager.TicksGame + 5 * GenDate.TicksPerDay);
        Workshop.Add(draft);
        GameDataSaveLoader.SaveGame("unwritten-with");
        Workshop.Cancel([draft.id]);
        ((List<Planned>)Master.Plans).Remove(planned);
        question?.OpenLetter();
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-choice");
        foreach (int _ in Frames(20)) yield return 0;
        Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), false);
        question?.Choices.ElementAt(1).action();
        Check(Letter("They came") != null && Map.mapPawns.AllPawnsSpawned.Any(pawn => pawn.HostileTo(Faction.OfPlayer)), "the answer has its consequence: enemies are here");
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-attack");
        foreach (int _ in Frames(20)) yield return 0;

        string plain = "public class Event : StoryEvent { public override void Start() { var who = Colonists[0]; string name = who.LabelShort + \" #\" + who.thingIDNumber; Letter(\"Told \" + name, name); Ask(\"Asked \" + name, name, \"Thank \" + name, \"No\"); } public override void Answered(string option) { Memory[\"said\"] = option; } }";
        EventBuilder.Approve(plain);
        var talked = Workshop.Start(EventBuilder.Fingerprint(plain), "Numbers", Map);
        var thanks = Letter("Asked ") as ChoiceLetter_Custom;
        string words = string.Join(" / ", new[] { Letter("Told "), thanks }.OfType<ChoiceLetter>().Select(letter => $"{letter.Label.Resolve()} / {letter.title} / {letter.Text.Resolve()}")) + " / " + AccessTools.Field(typeof(DiaOption), "text").GetValue(thanks?.Choices.First());
        thanks?.Choices.First().action();
        Check(words.Contains("Told ") && words.Contains("Thank ") && !words.Contains('#') && talked.memory["said"].Contains('#'), "people's numbers are not shown, but the event still gets the option as it wrote it: " + words);

        var blank = (ChoiceLetter_Custom)LetterMaker.MakeLetter("Nothing to choose", "x", DefDatabase<LetterDef>.GetNamed("Unwritten_CustomChoice"));
        CloseEmpty(blank, () =>
        {
            blank.options = [" "];
            Check(blank.Choices.Count(option => !option.disabled) == 2, "a question with only a blank choice has a way out that can be seen");
            blank.options = [];
        });

        // What can still go wrong at the real moment.
        Steps.RunList([new JsonObject { ["do"] = "custom", ["name"] = new string('A', 64) }], new Scene(Master, Map, new Planned { title = "Not from here" }));
        Check(Workshop.Running.All(one => one.title != "Not from here") && Master.Decisions.Last().text.Contains("has not tested it"), "code this computer never tested is not started");
        foreach (string bad in (string[])["while (true) { }", "Again();", "Letter(Kept<Pawn>(\"x\").LabelShort, \"\");", "Ask(\"x\", \"y\", \" \", null);"])
        {
            string source = "public class Event : StoryEvent { public override void Start() { " + bad + " } void Again() { Again(); } }";
            EventBuilder.Approve(source);
            clock.Restart();
            Workshop.Start(EventBuilder.Fingerprint(source), "Broken", Map);
            Check(Workshop.Running.All(one => one.title != "Broken") && clock.Elapsed.TotalSeconds < 8 && Master.Decisions.Last().text.Contains("was stopped"), $"stopped without harm in {clock.Elapsed.TotalSeconds:0.0} s: {bad}");
        }
        const string Endless = "public class Event : StoryEvent { public override void Start() => Ask(\"Still there?\", \"y\", \"Yes\"); }";
        EventBuilder.Approve(Endless);
        var endless = Workshop.Start(EventBuilder.Fingerprint(Endless), "Endless", Map);
        foreach (int _ in Ticks(120)) yield return 0;
        bool asked = Letter("Still there?") != null;
        endless.startTick -= RunningEvent.MaxDays * GenDate.TicksPerDay;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(asked && !Workshop.Running.Contains(endless) && Letter("Still there?") == null && Master.Decisions.Any(line => line.text.Contains("\"Still there?\" was withdrawn")), "an event that ends at its time limit takes its question with it");
        Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("Unwritten_Story"));
        AccessTools.Field(typeof(MainTabWindow_Story), "page").SetValue(null, Enum.ToObject(AccessTools.Field(typeof(MainTabWindow_Story), "page").FieldType, 0));
        foreach (int _ in Frames(40)) yield return 0;
        ScreenshotTaker.TakeNonSteamShot("custom-decisions");
        foreach (int _ in Frames(20)) yield return 0;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        UnwrittenMod.Instance.page = UnwrittenMod.Page.Advanced;
        Check(CustomEventsMod.Instance.SettingsCategory() == "", "the add-on has no settings page of its own");
        foreach (bool on in (bool[])[true, false])
        {
            (Own.customEvents, UnwrittenMod.Instance.typing) = (on, on ? "Fix custom events" : null);
            foreach (int _ in Frames(40)) yield return 0;
            ScreenshotTaker.TakeNonSteamShot(on ? "custom-settings" : "custom-settings-off");
            // Switched off, the page fits without scrolling. Switched on, only the last sliders are below the edge.
            Check(UnwrittenMod.Instance.height > 100 && UnwrittenMod.Instance.height <= (on ? 640 : 528), $"the Advanced settings have room for the add-on, switched {(on ? "on" : "off")}: {UnwrittenMod.Instance.height:0}");
            foreach (int _ in Frames(20)) yield return 0;
        }
        Set.service = "codex";
        Check(Own.Writing.model == Set.Model && Own.Repairing.model == Set.Model, "a model of another service is not used");
        (Own.service, Own.customModel, Own.customEffort, Own.repairModel, Own.repairEffort) = ("codex", "", "xhigh", "gpt-6.3-astra", "high");
        Own.Write();
        // What the game does when it starts.
        var loaded = LoadedModManager.ReadModSettings<CustomEventsSettings>(CustomEventsMod.Instance.Content.FolderName, nameof(CustomEventsMod));
        Check(loaded.Writing == (Set.Model, "xhigh", TimeSpan.FromSeconds(840)) && loaded.Repairing == ("gpt-6.3-astra", "high", TimeSpan.FromSeconds(480)), $"the settings are still there after a restart: {loaded.Writing}, {loaded.Repairing}");
        Set.service = "claude";
        Check(Own.Writing.model == "opus" && Own.Repairing.model == "opus", "and not used for another service");
        Own.customEvents = true;
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        Workshop.Start(EventBuilder.Fingerprint(plain), "Numbers", Map);
        Own.customEvents = false;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(Workshop.Running.Count == 0, "switching it off ends what is going on");

        var harmony = new Harmony("Unwritten.CustomTest");
        harmony.Patch(AccessTools.Method(typeof(EventWriter), "Report"), new HarmonyMethod(typeof(CustomTest), nameof(Break)));
        Own.customEvents = true;
        Workshop.Add(new Draft { id = -4, title = "Never begun", idea = "x", due = Find.TickManager.TicksGame + 3 * GenDate.TicksPerDay });
        Workshop.Update();
        Own.customEvents = false;
        harmony.UnpatchAll(harmony.Id);
        Check(Workshop.Drafts.Count == 0 && Master.Decisions[^1].text.Contains("Never begun"), "a custom event that breaks before it is written is given up: " + Master.Decisions[^1].text);
    }

    private static void Break() => throw new InvalidOperationException("broken report");

    // The colony went on without the add-on for a while, and now it is back.
    private static IEnumerable<int> WithAddOn()
    {
        Set.program = Environment.GetEnvironmentVariable("UNWRITTEN_PROGRAM");
        (Set.timeoutSeconds, Set.callLimit) = (5, 1000);
        foreach (int _ in Load(Saved)) yield return 0;
        Check(Workshop is { Drafts.Count: 0, Running.Count: 0 } && Map.mapPawns.FreeColonistsCount > 0, "a colony saved without the add-on loads with it");
        Own.customEvents = true;
        Say(Answer("[]", ""","custom":{"missing":"No step can do it.","title":"Back again","in_days":3,"why":"x","idea":"Something new."}"""));
        foreach (int _ in PlanRound()) yield return 0;
        Check(File.ReadAllText(Directory.GetFiles(Fake, "args-*.txt").Order().Last()).Contains("in_days") && LastReport.Contains("--- CUSTOM EVENTS ---") && Workshop.Drafts.Any(draft => draft.title == "Back again"), "and the AI can invent events again: " + Workshop.Status);
        Workshop.Cancel([.. Workshop.Drafts.Select(draft => draft.id)]);
        foreach (int _ in Ticks(120)) yield return 0;
    }

    // The real Claude writes one event from the idea in UNWRITTEN_LIVE_IDEA. Everything it was told and wrote ends up in live\.
    private static IEnumerable<int> LiveIdea()
    {
        Set.callLimit = 2 * int.Parse(Environment.GetEnvironmentVariable("UNWRITTEN_LIVE_CALLS") ?? "12"); // Custom events get half.
        Own.customModel = Environment.GetEnvironmentVariable("UNWRITTEN_LIVE_MODEL") ?? "opus";
        Own.customEvents = true;
        AccessTools.Field(typeof(GameMaster), "nextPlanTick").SetValue(Master, int.MaxValue);
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 12 * GenDate.TicksPerDay);
        Workshop.Add(new Draft { id = Master.NextId(), title = "Live idea", idea = Idea, due = Find.TickManager.TicksGame + 3 * GenDate.TicksPerDay });
        var folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "live");
        Directory.CreateDirectory(folder);
        var clock = Stopwatch.StartNew();
        object writer = null;
        while (Workshop.Drafts.Count > 0 && clock.Elapsed.TotalMinutes < 40)
        {
            writer = AccessTools.Field(typeof(Workshop), "writer").GetValue(Workshop) ?? writer;
            yield return 0;
        }
        File.WriteAllText(Path.Combine(folder, "custom.txt"), AccessTools.Field(typeof(EventWriter), "message").GetValue(writer).ToString());
        File.WriteAllText(Path.Combine(folder, "custom.cs"), ((EventWriter)writer).Source);
        Check(Master.Plans.Any(Workshop.IsCustom), $"{Own.customModel}: {Set.CallsUsed} requests, {clock.Elapsed.TotalMinutes:0.0} minutes. {Master.Decisions.Last().text}");
    }
}
#endif
