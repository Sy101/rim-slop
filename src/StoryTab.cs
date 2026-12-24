using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public class MainButtonWorker_Story : MainButtonWorker_ToggleTab
{
    public override bool Visible => base.Visible && GameMaster.Current is { Active: true };
}

// Shows who is in charge, how many calls were used, and what the AI did and wrote down.
public class MainTabWindow_Story : MainTabWindow
{
    private enum Page { Decisions, Chronicle, Plans }

    private static Page page = Page.Decisions;
    private static bool spoilers;
    private readonly List<TabRecord> tabs = [];
    private Vector2 scroll;
    private float height;

    public override Vector2 RequestedTabSize => new(760, 560);

    public override void PreOpen()
    {
        base.PreOpen();
        tabs.Clear();
        foreach (var each in Enum.GetValues<Page>())
            tabs.Add(new TabRecord(each.ToString(), () => { page = each; scroll = Vector2.zero; }, () => page == each));
        spoilers = false;
    }

    public override void DoWindowContents(Rect inRect)
    {
        if (GameMaster.Current is not { } master) return;
        var settings = Settings.Current;
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0, 0, inRect.width - 270, 34), Headline(master));
        Verse.Text.Font = GameFont.Small;
        Widgets.Label(new Rect(0, 36, inRect.width - 270, 48), Details(master));

        if (Widgets.ButtonText(new Rect(inRect.width - 125, 0, 125, 32), "Settings")) Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        bool canPlan = settings.aiOn && !master.Thinking && !settings.AtLimit;
        if (Widgets.ButtonText(new Rect(inRect.width - 260, 0, 125, 32), "Plan now", active: canPlan))
        {
            master.PlanNow();
            Messages.Message("The AI will make a new plan as soon as time runs.", MessageTypeDefOf.NeutralEvent, historical: false);
        }
        var bar = new Rect(inRect.width - 260, 40, 260, 22);
        Widgets.FillableBar(bar, Mathf.Clamp01(settings.CallsUsed / (float)settings.callLimit));
        Verse.Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(bar, $"Requests, last {settings.callPeriod.ToString().ToLowerInvariant()}: {settings.CallsUsed} / {settings.callLimit}");
        Verse.Text.Anchor = TextAnchor.UpperLeft;
        TooltipHandler.TipRegion(bar, "How often Claude was asked, and how often it may be. Change it in the settings.");

        var body = new Rect(0, 125, inRect.width, inRect.height - 125);
        Widgets.DrawMenuSection(body);
        TabDrawer.DrawTabs(body, tabs);
        body = body.ContractedBy(12);
        if (page == Page.Plans)
        {
            Widgets.CheckboxLabeled(new Rect(body.x, body.y, 330, 26), "Show what is coming (spoilers)", ref spoilers);
            body.yMin += 34;
        }
        DrawLines(body, Lines(master).ToList());
    }

    private static string Headline(GameMaster master) =>
        !Settings.Current.aiOn ? $"The AI is off. {Settings.Current.StandIn.LabelCap} is in charge."
        : master.AiInCharge ? master.Thinking ? "The AI is planning..." : "The AI is in charge."
        : $"{Settings.Current.StandIn.LabelCap} is standing in.";

    private static string Details(GameMaster master)
    {
        if (!Settings.Current.aiOn) return "Turn it on in the settings.";
        int left = master.NextPlanTick - Find.TickManager.TicksGame;
        string next = master.Thinking ? "Waiting for Claude." : left <= 0 ? "Next plan: as soon as time runs." : $"Next plan in {left.ToStringTicksToPeriod()}.";
        return master.Problem == "" ? next : $"{master.Problem} {next}";
    }

    private static IEnumerable<(string when, string text)> Lines(GameMaster master)
    {
        switch (page)
        {
            case Page.Decisions:
                foreach (var line in master.Decisions.Reverse()) yield return (When(line.tick), line.text);
                break;
            case Page.Chronicle:
                foreach (var line in master.Chronicle.Reverse()) yield return (When(line.tick), line.text);
                break;
            case Page.Plans when !spoilers:
                yield return ("", $"{master.Plans.Count} things are planned, {master.Held.Count} dice rolls are waiting for a decision."
                    + (master.Workshop.Drafts.Count > 0 ? $" A custom event is {master.Workshop.Status}." : ""));
                break;
            case Page.Plans:
                foreach (var item in master.Plans.OrderBy(item => item.tick)) yield return ("in " + Math.Max(0, item.tick - Find.TickManager.TicksGame).ToStringTicksToPeriod(), Text.ForPlayer(item.title));
                foreach (var draft in master.Workshop.Drafts) yield return ("custom", $"{Text.ForPlayer(draft.title)} ({master.Workshop.Status}): {Text.ForPlayer(draft.idea)}");
                foreach (var roll in master.Held) yield return ("waiting", Text.ForPlayer(roll.what));
                foreach (var entry in master.Sky) yield return ("sky", $"{DefDatabase<WeatherDef>.GetNamedSilentFail(entry.weather)?.LabelCap ?? entry.weather} for {entry.ticks.ToStringTicksToPeriod()}");
                if (master.Notes != "") yield return ("notes", Text.ForPlayer(master.Notes));
                break;
        }
    }

    private static string When(int tick) => GenDate.DateShortStringAt(GenDate.TickGameToAbs(tick), Find.CurrentMap != null ? Find.WorldGrid.LongLatOf(Find.CurrentMap.Tile) : Vector2.zero);

    private void DrawLines(Rect rect, List<(string when, string text)> lines)
    {
        if (lines.Count == 0) { Widgets.NoneLabel(rect.y + 10, rect.width, "Nothing yet."); return; }
        const float WhenWidth = 110;
        var view = new Rect(0, 0, rect.width - 20, height);
        Widgets.BeginScrollView(rect, ref scroll, view);
        float y = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            float rowHeight = Mathf.Max(28, Verse.Text.CalcHeight(lines[i].text, view.width - WhenWidth) + 8);
            var row = new Rect(0, y, view.width, rowHeight);
            if (i % 2 == 1) Widgets.DrawLightHighlight(row);
            GUI.color = ColoredText.SubtleGrayColor;
            Widgets.Label(new Rect(4, y + 4, WhenWidth - 8, rowHeight), lines[i].when);
            GUI.color = Color.white;
            Widgets.Label(new Rect(WhenWidth, y + 4, view.width - WhenWidth, rowHeight), lines[i].text);
            y += rowHeight;
        }
        height = y;
        Widgets.EndScrollView();
    }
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
        $"{Settings.Current.StandIn.LabelCap} is standing in, so events are chosen the normal way.\n\n{GameMaster.Current?.Problem}\n\nThe AI tries again by itself. Click to see more.";

    public override AlertReport GetReport() => GameMaster.Current is { Active: true, AiInCharge: false, Problem: not "" } && Settings.Current.aiOn;

    protected override void OnClick() => Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("RimSlop_Story"));
}
