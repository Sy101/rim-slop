using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace RimSlop;

public class LogLine : IExposable
{
    public int tick;
    public string text;

    public override string ToString() => $"Day {GenDate.DaysPassedAt(tick)}: {text}";

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick", 0);
        Scribe_Values.Look(ref text, "text", "");
    }
}

// What the storyteller remembers. The full log stays in the save; only limited parts are ever sent.
public class Memory : IExposable
{
    public const int MaxChronicle = 2600, MaxNotes = 1500;
    private const int MaxRecent = 4500, MaxLog = 3000, RecentTicks = 6 * 60000;

    public string chronicle = "";
    public string notes = "";
    public List<LogLine> log = [];
    public List<LogLine> milestones = []; // deaths, births and marriages, always written by the mod itself
    public List<LogLine> decisions = []; // what the AI did and why, for the player
    private int chronicledTick = -1;

    public bool ChronicleFull => chronicle.Length > MaxChronicle;

    private static void Add(List<LogLine> list, string text, int max)
    {
        list.Add(new LogLine { tick = Find.TickManager.TicksGame, text = text });
        if (list.Count > max) list.RemoveRange(0, list.Count - max);
    }

    public void Happened(string text) => Add(log, text, MaxLog);

    public void Milestone(string text)
    {
        Add(milestones, text, 60);
        Happened(text);
    }

    public void Decided(string text) => Add(decisions, text, 200);

    // The newest days in detail. Lines marked * are not in the chronicle yet.
    public string Recent()
    {
        var lines = new List<string>();
        int size = 0;
        for (int i = log.Count - 1; i >= 0; i--)
        {
            if (Find.TickManager.TicksGame - log[i].tick > RecentTicks) break;
            string line = (log[i].tick > chronicledTick ? "* " : "  ") + log[i];
            if ((size += line.Length) > MaxRecent) break;
            lines.Add(line);
        }
        lines.Reverse();
        return lines.Count > 0 ? lines.ToLineList() : "(nothing yet)";
    }

    public string Milestones() => milestones.Count > 0 ? milestones.Skip(milestones.Count - 25).Select(line => line.ToString()).ToLineList() : "(none)";

    public void Chronicle(string text)
    {
        chronicledTick = Find.TickManager.TicksGame;
        if (text.Length == 0) return;
        if (ChronicleFull) chronicle = text; // it was asked for a shorter version of the whole
        else chronicle = $"{chronicle}\nDay {GenDate.DaysPassed}: {text}".Trim();
        // The AI should shorten it in time. If it never does, forget the oldest part.
        if (chronicle.Length > MaxChronicle * 2) chronicle = "..." + chronicle[^MaxChronicle..];
    }

    public string Search(string query)
    {
        var hits = log.Where(line => line.text.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return hits.Count > 0 ? hits.Skip(hits.Count - 20).Select(line => line.ToString()).ToLineList() : "Nothing about that in the log.";
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref chronicle, "chronicle", "");
        Scribe_Values.Look(ref notes, "notes", "");
        Scribe_Values.Look(ref chronicledTick, "chronicledTick", -1);
        Scribe_Collections.Look(ref log, "log", LookMode.Deep);
        Scribe_Collections.Look(ref milestones, "milestones", LookMode.Deep);
        Scribe_Collections.Look(ref decisions, "decisions", LookMode.Deep);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        chronicle ??= "";
        notes ??= "";
        foreach (var list in new[] { log ??= [], milestones ??= [], decisions ??= [] }) list.RemoveAll(line => line?.text == null);
    }
}
