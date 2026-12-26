using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Unwritten;

public class MainButtonWorker_Story : MainButtonWorker_ToggleTab
{
    public override bool Visible => base.Visible && GameMaster.Current is { Active: true };
}

// Shows who is in charge, and what the AI did, wrote down and has in store.
public class MainTabWindow_Story : MainTabWindow
{
    internal enum Page { Decisions, Chronicle, Plans, Talk }

    internal static Page page = Page.Decisions;
    internal static bool spoilers;
    private readonly List<TabRecord> tabs = [];
    private Vector2 scroll;
    private float height;
    internal string message = "";

    public override Vector2 RequestedTabSize => new(760, 560);

    public MainTabWindow_Story() => closeOnAccept = false; // Enter sends the message.

    public override void PreOpen()
    {
        base.PreOpen();
        tabs.Clear();
        if (page == Page.Talk && !Settings.Current.talk) page = Page.Decisions;
        foreach (var each in Enum.GetValues<Page>().Where(each => each != Page.Talk || Settings.Current.talk))
            tabs.Add(new TabRecord(each switch { Page.Decisions => "AI decisions", Page.Chronicle => "Colony history", Page.Talk => "Talk", _ => "Coming up" }, () => { page = each; scroll = Vector2.zero; }, () => page == each));
        spoilers = false;
    }

    public override void DoWindowContents(Rect inRect)
    {
        preventCameraMotion = page == Page.Talk && GUI.GetNameOfFocusedControl() == "UnwrittenTalk"; // Or W, A, S and D would move the map too.
        if (GameMaster.Current is not { } master) return;
        var settings = Settings.Current;
        bool away = settings.aiOn && !master.Thinking && !master.AiInCharge && master.Problem != "";
        Verse.Text.Font = GameFont.Medium;
        GUI.color = away ? ColorLibrary.Yellow : Color.white;
        Widgets.Label(new Rect(0, 0, inRect.width - 270, 34), !settings.aiOn ? "The AI is off" : master.AwaitsClick ? "The AI is waiting for you" : master.Thinking ? "The AI is planning..." : master.AiInCharge ? "The AI is in charge" : away ? "The AI is away" : "The AI is waiting");
        GUI.color = Color.white;
        Verse.Text.Font = GameFont.Small;

        if (Widgets.ButtonText(new Rect(inRect.width - 125, 0, 125, 32), "Settings")) Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        bool send = master.AwaitsClick;
        string whyNot = send ? null : !settings.aiOn ? "The AI is off." : settings.Untouched ? Settings.NoneChosen : master.Thinking ? "The AI is already planning." : settings.AtLimit ? GameMaster.LimitText : null;
        var planNow = new Rect(inRect.width - 260, 0, 125, 32);
        TooltipHandler.TipRegion(planNow, whyNot ?? (send ? Alert_Send.What : "Let the AI plan again now, instead of waiting for the next time."));
        if (Widgets.ButtonText(planNow, send ? "Send" : "Plan now", active: whyNot == null) && !master.JustClicked)
        {
            if (send) { master.Click(); return; }
            master.PlanNow(byPlayer: true);
            Messages.Message("The AI will make a new plan as soon as time runs.", MessageTypeDefOf.NeutralEvent, historical: false);
        }

        string details = Details(master);
        float y = 38, detailsHeight = Verse.Text.CalcHeight(details, inRect.width);
        Widgets.Label(new Rect(0, y, inRect.width, detailsHeight), details);
        y += detailsHeight;
        var report = new Rect(inRect.width - 170, y, 170, 28);
        TooltipHandler.TipRegion(report, "Something went wrong, or the AI did something odd? This copies its last request and answer, to paste into a bug report. Nothing is sent.\n\n" + ProblemReport.Warning);
        if (Widgets.ButtonText(report, "Copy problem report"))
        {
            GUIUtility.systemCopyBuffer = ProblemReport.Write();
            Messages.Message("Problem report copied. It contains your colony and spoilers, but no API keys. Read it before you post it.", MessageTypeDefOf.NeutralEvent, historical: false);
        }
        string used = settings.Usage;
        float usedHeight = Mathf.Max(24, Verse.Text.CalcHeight(used, report.x - 10));
        if (settings.aiOn)
        {
            var usage = new Rect(0, y, report.x - 10, usedHeight);
            GUI.color = ColoredText.SubtleGrayColor;
            Widgets.Label(usage, used);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(usage, "How often the AI was asked, and how often it may be. Change it in the settings." + (settings.UsageDetails is { } cost ? "\n\n" + cost : ""));
        }
        y += usedHeight + 8 + TabDrawer.TabHeight;

        var body = new Rect(0, y, inRect.width, inRect.height - y);
        Widgets.DrawMenuSection(body);
        TabDrawer.DrawTabs(body, tabs);
        body = body.ContractedBy(12);
        if (page == Page.Plans)
        {
            Widgets.CheckboxLabeled(new Rect(body.x, body.y, 150, 26), "Show spoilers", ref spoilers);
            body.yMin += 34;
        }
        else if (page == Page.Chronicle)
        {
            string noChapter = master.WritesChapter ? "The chapter is being written." : ChapterWriter.WhyNot(master);
            var write = new Rect(body.xMax - 270, body.y, 135, 28);
            TooltipHandler.TipRegion(write, noChapter ?? $"Let {Find.Storyteller.def.LabelCap} write a short chapter about what happened since the last one. This sends one request to {settings.Service.Label}.");
            if (Button(write, master.WritesChapter ? "Writing..." : "Write a chapter", noChapter == null)) master.WriteChapter();

            var copy = new Rect(body.xMax - 125, body.y, 125, 28);
            TooltipHandler.TipRegion(copy, "Copy the history as text, from the first day on, to keep or share it. To copy a chapter, open it.");
            if (Button(copy, "Copy history", master.Chronicle.Count > 0))
            {
                GUIUtility.systemCopyBuffer = History(master);
                Messages.Message("The colony history is on your clipboard.", MessageTypeDefOf.NeutralEvent, historical: false);
            }
            body.yMin += 34;
        }
        else if (page == Page.Talk)
        {
            WriteMessage(new Rect(body.x, body.y, body.width, 30), master);
            body.yMin += 40;
        }
        DrawLines(body, Lines(master).ToList(), page switch
        {
            Page.Talk => $"Write to {Prayers.Name}. Each message is a request of its own, and may change the story.",
            Page.Decisions => "Nothing yet. What the AI decides, and why, appears here.",
            Page.Chronicle => "Nothing yet. The big moments of your colony appear here.",
            _ when spoilers => "Nothing is planned.",
            _ => master.Plans.Count switch { 0 => "No events are planned.", 1 => "1 event is planned.", var count => $"{count} events are planned." }
                + master.AddOn.Progress,
        });
    }

    // The same as the page shows, but without the chapters, and the oldest first, so that it reads as a story.
    internal static string History(GameMaster master) =>
        $"{Faction.OfPlayer.Name}: colony history\n\n" + string.Join("\n", master.Chronicle.Select(line => $"{When(line.tick)}: {Text.ForPlayer(line.text)}"));

    // The game's own looks the same whether it can be clicked or not.
    private static bool Button(Rect rect, string label, bool active)
    {
        GUI.color = active ? Color.white : Color.gray;
        bool clicked = Widgets.ButtonText(rect, label, active: active);
        GUI.color = Color.white;
        return clicked;
    }

    private void WriteMessage(Rect row, GameMaster master)
    {
        string whyNot = !Settings.Current.aiOn ? "The AI is off." : Settings.Current.Untouched ? Settings.NoneChosen : master.Prayers.Waiting.Any(plea => plea.Direct) ? $"{Prayers.Name} has not answered yet. Time has to run for that." : Settings.Current.AtLimit ? GameMaster.LimitText : null;
        bool enter = Event.current.type == EventType.KeyDown && Event.current.keyCode is KeyCode.Return or KeyCode.KeypadEnter && GUI.GetNameOfFocusedControl() == "UnwrittenTalk";
        if (enter) Event.current.Use();
        GUI.SetNextControlName("UnwrittenTalk");
        message = Widgets.TextField(row.LeftPartPixels(row.width - 110), message, Prayers.MaxWords);
        var send = row.RightPartPixels(100);
        if (whyNot != null) TooltipHandler.TipRegion(send, whyNot);
        if (!(Widgets.ButtonText(send, "Send", active: whyNot == null) || enter) || whyNot != null || message.Trim() == "") return;
        master.Prayers.Say(new Plea { way = Way.Direct, words = message });
        message = "";
    }

    private static string Details(GameMaster master)
    {
        string standIn = $"{master.Backup.LabelCap}, your backup storyteller, runs the story";
        if (!Settings.Current.aiOn) return $"{standIn}. Turn the AI on in the settings.";
        if (Settings.Current.Untouched) return $"{standIn}. Choose an AI in the settings.";
        int left = master.NextPlanTick - Find.TickManager.TicksGame;
        string next = master.AwaitsClick ? "A request is ready. Click \"Send\" to send it." : master.Thinking ? "Waiting for its answer." : left <= 0 ? "It plans as soon as time runs." : $"Next plan in {left.ToStringTicksToPeriod()}.";
        return string.Join(" ", new[] { master.Thinking ? "" : master.Problem, next, master.AiInCharge ? "" : standIn + " until then." }.Where(part => part != ""));
    }

    // A line has the tick it is from, or in words when it is. Turning a tick into a date takes long, so that is left until the line is drawn.
    private static IEnumerable<(int tick, string when, string text, bool quiet, LogLine chapter)> Lines(GameMaster master)
    {
        switch (page)
        {
            case Page.Decisions:
                foreach (var line in master.Decisions.Reverse()) yield return (line.tick, null, line.text, line.problem, null);
                break;
            case Page.Chronicle:
                int number = master.Chapters.Count;
                foreach (var line in master.Chronicle.Concat(master.Chapters).OrderBy(line => line.tick).Reverse())
                    yield return master.Chapters.Contains(line) ? (line.tick, null, $"Chapter {number--}: {ChapterWriter.TitleOf(line)}", false, line) : (line.tick, null, Text.ForPlayer(line.text), false, null);
                break;
            case Page.Talk:
                foreach (var plea in master.Prayers.All.Where(plea => plea.Direct).Reverse())
                {
                    yield return (0, Prayers.Name, plea.waiting ? "..." : plea.answer == "" ? "(ignored you)" : plea.answer, plea.waiting, null);
                    yield return (0, "You", plea.words, false, null);
                }
                break;
            case Page.Plans when spoilers:
                foreach (var item in master.Plans.OrderBy(item => item.tick)) yield return (0, "in " + Math.Max(0, item.tick - Find.TickManager.TicksGame).ToStringTicksToPeriod(), Text.ForPlayer(item.title), false, null);
                foreach (var (when, text) in master.AddOn.Upcoming) yield return (0, when, text, false, null);
                foreach (var roll in master.Held) yield return (0, "undecided", Text.ForPlayer(roll.what), false, null);
                foreach (var entry in master.Sky) yield return (0, "weather", $"{DefDatabase<WeatherDef>.GetNamedSilentFail(entry.weather)?.LabelCap ?? entry.weather} for {entry.ticks.ToStringTicksToPeriod()}", false, null);
                if (master.Notes != "") yield return (0, "AI's notes", Text.ForPlayer(master.Notes), false, null);
                break;
        }
    }

    private static string When(int tick) => GenDate.DateShortStringAt(GenDate.TickGameToAbs(tick), Find.CurrentMap != null ? Find.WorldGrid.LongLatOf(Find.CurrentMap.Tile) : Vector2.zero);

    private void DrawLines(Rect rect, List<(int tick, string when, string text, bool quiet, LogLine chapter)> lines, string none)
    {
        if (lines.Count == 0) { Widgets.NoneLabel(rect.y + 10, rect.width, none); return; }
        const float WhenWidth = 110;
        var view = new Rect(0, 0, rect.width - 20, height);
        Widgets.BeginScrollView(rect, ref scroll, view);
        float y = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            float rowHeight = Mathf.Max(28, Verse.Text.CalcHeight(lines[i].text, view.width - WhenWidth) + 8);
            if (lines[i].when is { } who) rowHeight = Mathf.Max(rowHeight, Verse.Text.CalcHeight(who, WhenWidth - 8) + 8); // A storyteller's name can need several lines.
            var row = new Rect(0, y, view.width, rowHeight);
            y += rowHeight;
            // Out of view. Not to the pixel, because a long date can be taller than its row.
            if (row.yMax < scroll.y - 100 || row.y > scroll.y + rect.height) continue;
            if (i % 2 == 1) Widgets.DrawLightHighlight(row);
            GUI.color = ColoredText.SubtleGrayColor;
            string when = WhenOf(lines[i]);
            if (i == 0 || when != WhenOf(lines[i - 1])) Widgets.Label(new Rect(4, row.y + 4, WhenWidth - 8, rowHeight), when);
            if (!lines[i].quiet) GUI.color = Color.white;
            if (lines[i].chapter is { } chapter)
            {
                GUI.color = Mouse.IsOver(row) ? Widgets.MouseoverOptionColor : Widgets.NormalOptionColor;
                TooltipHandler.TipRegion(row, "Click to read or copy this chapter.");
                if (Widgets.ButtonInvisible(row)) ChapterWriter.Read(chapter);
            }
            Widgets.Label(new Rect(WhenWidth, row.y + 4, view.width - WhenWidth, rowHeight), lines[i].text);
            GUI.color = Color.white;
        }
        height = y;
        Widgets.EndScrollView();

        static string WhenOf((int tick, string when, string text, bool quiet, LogLine chapter) line) => line.when ?? When(line.tick);
    }
}

// Only when the player sends every request: the next one is ready.
public class Alert_Send : Alert
{
    public static string What => $"The mod wants to ask {Settings.Current.Service.Label}. Nothing is sent until you click.";

    public Alert_Send()
    {
        defaultLabel = "Send request to the AI";
        defaultPriority = AlertPriority.Medium;
    }

    public override TaggedString GetExplanation() => $"{What}\n\nClick to send this one request. You can switch this off in the mod's settings, under Advanced.";

    public override AlertReport GetReport() => GameMaster.Current is { AwaitsClick: true };

    protected override void OnClick() => GameMaster.Current?.Click();
}

// The same as a letter, which is harder to miss. The alert stays if the player dismisses it.
public class ChoiceLetter_Send : ChoiceLetter
{
    public override IEnumerable<DiaOption> Choices =>
    [
        new DiaOption("Send") { resolveTree = true, action = () => GameMaster.Current?.Click() },
        Option_Postpone,
    ];

    public override void Removed()
    {
        if (GameMaster.Current is { } master && master.SendLetter == this) master.SendLetter = null;
    }
}

// It is only among the game's letters while they are drawn. The game's archive and other mods take what is there for something that happened in the colony.
[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.LettersOnGUI))]
public static class SendLetterHook
{
    private static void Prefix(List<Letter> ___letters, out Letter __state)
    {
        __state = GameMaster.Current?.SendLetter;
        if (__state != null) ___letters.Add(__state);
    }

    private static void Finalizer(List<Letter> ___letters, Letter __state) => ___letters.Remove(__state);
}

// Tells the player when the AI is not the one telling the story.
public class Alert_StandIn : Alert
{
    public Alert_StandIn()
    {
        defaultLabel = "AI storyteller away";
        defaultPriority = AlertPriority.Medium;
    }

    public override TaggedString GetExplanation() =>
        $"{GameMaster.Current?.Backup.LabelCap}, your backup storyteller, is standing in, so events are chosen the normal way.\n\n{GameMaster.Current?.Problem}\n\nThe AI tries again by itself. Click to see more, or to copy a problem report.";

    public override AlertReport GetReport() => GameMaster.Current is { Active: true, AiInCharge: false, Problem: not "" } && Settings.Current.aiOn;

    protected override void OnClick() => Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("Unwritten_Story"));
}
