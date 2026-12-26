#if DEBUG
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Unwritten;

public partial class SelfTest
{
    private static IEnumerable<int> PlansAndMemory()
    {
        var plans = (List<Planned>)Master.Plans;
        plans.Clear();
        static JsonArray Steps(string steps) => JsonNode.Parse(steps).AsArray();
        static string Tale(string title) => $$"""{"do":"letter","title":"{{title}}","text":"It happened."}""";
        const string Later = """{"do":"delay","hours":1}""";
        int now = Find.TickManager.TicksGame;

        int id = Master.Schedule("Two parts", Steps($"[{Tale("Part one")},{Later},{Tale("Part two")}]"), now).id;
        foreach (int _ in Ticks(120)) yield return 0;
        Check(Letter("Part one") != null && plans is [{ title: "Two parts" } rest] && rest.id == id, $"the next part of an event keeps its id: {id}, {string.Join(", ", plans.Select(item => item.id))}");
        if (plans.Count > 0)
        {
            var again = plans[0];
            plans.Clear();
            Master.PlanRest(again, Steps($"[{Tale("Part two")}]").OfType<JsonObject>(), GenDate.TicksPerHour, retry: true);
        }
        var cancel = Answer("[]", $$""","cancel":[{{id}}]""");
        Say(cancel);
        foreach (int _ in PlanRound()) yield return 0;
        Check(plans.Count == 0 && Master.Log[^1].text == "You cancelled \"Two parts\"", $"and so does one that is tried again, so the AI can still cancel it: {plans.Count} left, {Master.Log[^1].text}");

        Master.Sky.Clear();
        Master.Sky.Add(new SkyPlan { mapId = -77, weather = "Clear", ticks = 1000 });
        Master.Sky.Add(new SkyPlan { mapId = Map.uniqueID, weather = "Clear", ticks = 1000 });
        AccessTools.Field(typeof(WeatherDecider), "curWeatherDuration").SetValue(Map.weatherDecider, 10 * GenDate.TicksPerDay);
        foreach (int _ in Ticks(251)) yield return 0;
        Check(Master.Sky.Count == 1 && Master.Sky[0].mapId == Map.uniqueID, $"weather planned for a place that is gone is dropped: {Master.Sky.Count} left");
        string weather = $$""","weather":[{"name":"{{Map.weatherManager.curWeather.defName}}","hours":5},{"name":"{{Map.weatherManager.curWeather.defName}}","hours":5}]""";
        string Sent() => File.ReadAllText(Directory.GetFiles(Fake, "args-*.txt").Order().Last());
        Set.leftToGame.Add("weather");
        foreach (int _ in Ticks(251)) yield return 0;
        int waiting = Master.Sky.Count, asked = Asked;
        Say(Answer("[]", weather));
        foreach (int _ in PlanRound()) yield return 0;
        Check(waiting == 0 && Master.Sky.Count == 0 && Asked == asked + 1 && Master.Problem == "", $"weather left to the game: what waited is gone, and nothing is taken from an answer: {waiting}, {Master.Sky.Count}, {Master.Problem}");
        Check(!LastReport.Contains("--- WEATHER") && !Sent().Contains("- weather:") && !Sent().Contains("\"weather\"") && !Sent().Contains("\\\"weather"), "and the AI is neither told nor asked about it");
        var scan = new Scan();
        while (!scan.Tick()) yield return 0;
        string Refused()
        {
            var check = new Check(scan, Map) { At = "test" };
            Unwritten.Steps.CheckList(Steps($$"""[{"do":"weather","name":"{{Map.weatherManager.curWeather.defName}}","hours":5}]"""), check);
            return string.Join("; ", check.Errors);
        }
        string refused = Refused();
        Set.leftToGame.Remove("weather");
        Check(refused.Contains("leaves the weather to the game") && Refused() == "", $"nor may an event of its own change it: {refused} / {Refused()}");
        Say(Answer("[]", weather));
        foreach (int _ in PlanRound()) yield return 0;
        Check(Master.Sky.Count == 1 && LastReport.Contains("--- WEATHER") && Sent().Contains("- weather:"), $"otherwise it is asked for as before: {Master.Sky.Count}");

        var talk = AccessTools.Field(typeof(GameMaster), "talk");
        IEnumerable<int> Asking()
        {
            Master.PlanNow();
            for (int i = 0; i < 6000 && talk.GetValue(Master) == null; i++) foreach (int _ in Ticks(1)) yield return 0;
        }
        Say(Answer("[]"));
        foreach (int _ in Asking()) yield return 0;
        Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        Tell("Cassandra");
        foreach (int _ in Frames(10)) yield return 0;
        bool thinking = Master.Thinking;
        Tell(Catalog.Ours.defName);
        Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
        while (Master.Thinking) yield return 0;
        Check(thinking && Master.Problem == "", "reading about another storyteller stops no plan: " + Master.Problem);

        foreach (int _ in Asking()) yield return 0;
        var reply = (Task)AccessTools.Field(typeof(Conversation), "waiting").GetValue(talk.GetValue(Master));
        now = Find.TickManager.TicksGame;
        plans.Clear();
        Master.Answered("A bargain", "Pay", Steps($"[{Tale("As promised")},{Later},{Tale("The rest of it")}]"));
        Master.Schedule("Not promised", Steps($"[{Tale("Not promised")}]"), now, now + 60);
        ((List<HeldRoll>)Master.Held).Add(new HeldRoll { id = -5, kind = "illness", key = "test", step = Tale("Weeks later"), what = "A test roll", since = now });
        Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        Tell("Cassandra");
        foreach (int _ in Frames(5)) yield return 0;
        bool before = Master.Thinking;
        Find.WindowStack.TryRemove(typeof(Page_SelectStorytellerInGame), false);
        foreach (int _ in Frames(5)) yield return 0;
        Check(before && !Master.Thinking, "but once the page is closed, the other storyteller is the choice");
        while (!reply.IsCompleted) yield return 0;
        foreach (int _ in Ticks(GenDate.TicksPerHour + 200)) yield return 0;
        Check(Letter("As promised") != null && Letter("The rest of it") != null && Letter("Not promised") == null, $"what the player was promised still comes then, and nothing else: {string.Join(", ", plans.Select(item => item.title))}");
        Check(Master.Held.Count == 0 && Master.Log.Any(line => line.text.StartsWith("Back to the game's dice, because another storyteller") && line.text.EndsWith("A test roll")), $"held rolls go back to the game's dice: {Master.Held.Count}");
        Tell(Catalog.Ours.defName);
        foreach (int _ in Ticks(300)) yield return 0;
        Check(Letter("Weeks later") == null && Letter("Not promised") == null, "and don't come once the AI is back");

        var chronicle = (List<LogLine>)Master.Chronicle;
        var history = (List<LogLine>)Master.History;
        var (chronicleBefore, historyBefore) = (chronicle.ToList(), history.ToList());
        chronicle.Clear();
        history.Clear();
        for (int i = 0; i < 300; i++)
        {
            var death = new LogLine { tick = i, text = $"Settler{i} #{987000000 + i} died", lasting = true };
            chronicle.Add(death);
            history.Add(death);
        }
        chronicle.Add(new LogLine { tick = now, text = "The AI's own words." });
        for (int i = 0; i < 2; i++)
        {
            Say(Answer("[]", $$""","chronicle_rewrite":"Shorter.","chronicle_add":"Plan {{i}}." """));
            foreach (int _ in PlanRound()) yield return 0;
        }
        Check(!LastReport.Contains("CHRONICLE (full") && LastReport.Contains("The AI's own words.") && LastReport.Contains("Plan 0.") && LastReport.Contains("Settler299 ") && chronicle.All(line => line.text != "Shorter."), "many deaths alone don't make the chronicle full, and leave room for the AI's own words");
        Check(history.Count == 302 && history[0].text.StartsWith("Settler0 ") && history[^1].text == "Plan 1." && Text.ForPlayer(history[0].text) == "Settler0 died" && chronicle.Count < 100, $"the player's history keeps every line, while the AI reads only the latest: {history.Count} and {chronicle.Count}");

        GameDataSaveLoader.SaveGame("unwritten-old");
        string path = GenFilePaths.FilePathForSavedGame("unwritten-old");
        var save = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        save.Descendants("li").Single(node => (string)node.Attribute("Class") == typeof(GameMaster).FullName).Element("history").Remove();
        save.Save(path, SaveOptions.DisableFormatting);
        foreach (int _ in Load("unwritten-old")) yield return 0;
        Check(Master.History.Count == chronicle.Count && Master.History.Select(line => line.text).SequenceEqual(chronicle.Select(line => line.text)), $"a save from before keeps the history it still has: {Master.History.Count} of {chronicle.Count}");
        foreach (var (list, was) in new[] { (Master.Chronicle, chronicleBefore), (Master.History, historyBefore) })
        {
            ((List<LogLine>)list).Clear();
            ((List<LogLine>)list).AddRange(was);
        }
    }
}
#endif
