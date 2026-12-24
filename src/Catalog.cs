using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimSlop;

// The events and quests that can start right now, read from whatever defs are loaded.
// Checks are spread over frames: some modded events are slow to check.
public class Catalog
{
    public readonly Dictionary<string, IncidentDef> Events = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, QuestScriptDef> Quests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<Def> queue;

    public Catalog()
    {
        queue = new Queue<Def>(DefDatabase<IncidentDef>.AllDefs.Where(ForAi).Cast<Def>()
            .Concat(DefDatabase<QuestScriptDef>.AllDefs.Where(quest => quest.IsRootRandomSelected || quest.IsEpic))
            .InRandomOrder());
    }

    // True once everything is checked.
    public bool CheckSome(float milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (queue.TryDequeue(out var def))
        {
            try
            {
                if (def is IncidentDef incident && CanFire(incident)) Events[def.defName] = incident;
                if (def is QuestScriptDef quest && CanGive(quest)) Quests[def.defName] = quest;
            }
            catch (Exception e)
            {
                Log.WarningOnce($"[Rim Slop B] Left out {def.defName}, its own check fails: {e.Message}", def.defName.GetHashCode());
            }
            if (clock.Elapsed.TotalMilliseconds > milliseconds) break;
        }
        return queue.Count == 0;
    }

    private static bool ForAi(IncidentDef def)
    {
        try
        {
            if (def.category == null || Takeover.KeptIncidents.Contains(def)) return false;
            if (def.category == IncidentCategoryDefOf.GiveQuest && def.questScriptDef == null) return false; // quests are listed one by one
            if (def.IsAnomalyIncident && ModsConfig.AnomalyActive && !Find.Storyteller.difficulty.AnomalyPlaystyleDef.enableAnomalyContent) return false;
            return def.diseaseIncident != null || Takeover.TimedByStorytellers.Contains(def) || def.Worker.BaseChanceThisGame > 0f;
        }
        catch (Exception e)
        {
            Log.WarningOnce($"[Rim Slop B] Left out {def.defName}, it does not load: {e.Message}", def.defName.GetHashCode());
            return false;
        }
    }

    public static IIncidentTarget TargetFor(IncidentDef def)
    {
        if (Colony.Target is { } target && def.TargetAllowed(target)) return target;
        return def.TargetAllowed(Find.World) ? Find.World : null;
    }

    public static IncidentParms ParmsFor(IncidentDef def, float strength = 1f)
    {
        var parms = StorytellerUtility.DefaultParmsNow(def.category, TargetFor(def));
        if (parms.points > 0f) parms.points *= strength;
        return parms;
    }

    public static bool CanFire(IncidentDef def) => TargetFor(def) != null && def.Worker.CanFireNow(ParmsFor(def));

    public static bool CanGive(QuestScriptDef quest)
    {
        float points = StorytellerUtility.DefaultThreatPointsNow(Find.World);
        if (quest.IsEpic)
        {
            if (Find.QuestManager.QuestsListForReading.Any(q => q.root is { IsEpic: true } && q.State is QuestState.NotYetAccepted or QuestState.Ongoing)) return false;
        }
        else if (NaturalRandomQuestChooser.GetNaturalRandomSelectionWeight(quest, points, Find.World.StoryState) <= 0f) return false;
        return quest.CanRun(points, Find.World);
    }

    public string Describe(string search, int max)
    {
        var words = search.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = Events.Values.Select(Line).Concat(Quests.Values.Select(Line))
            .Where(line => words.Length == 0 || words.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        var text = new StringBuilder();
        foreach (string line in lines.Take(max).OrderBy(line => line)) text.AppendLine(line); // the queue was shuffled, so a cut is a fair sample
        if (lines.Count > max) text.AppendLine($"({lines.Count - max} more: use the events lookup)");
        return text.Length == 0 ? "(none)\n" : text.ToString();
    }

    private static string Line(IncidentDef def) =>
        $"event {def.defName} | {def.category.defName} | {Clean.Plain(def.label, 50)}{Source(def)} | {Clean.Plain(def.letterText, 90)}";

    private static string Line(QuestScriptDef def) =>
        $"quest {def.defName}{(def.IsEpic ? " | epic" : "")}{Source(def)}";

    private static string Source(Def def) =>
        def.modContentPack is { IsOfficialMod: false } mod ? $" | mod: {Clean.Plain(mod.Name, 40)}" : "";
}
