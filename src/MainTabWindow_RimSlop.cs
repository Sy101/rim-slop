using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

// Only shows the button while our storyteller runs the colony.
public class MainButtonWorker_RimSlop : MainButtonWorker_ToggleTab
{
    public override bool Visible => base.Visible && Director.Active != null;
    public override float ButtonBarPercent => Director.Active is { Thinking: true } ? 1f : 0f;
}

public class MainTabWindow_RimSlop : MainTabWindow
{
    private enum Page { Decisions, Story, Planned }

    private Page page;
    private bool showPlanned;
    private Vector2 scroll;
    private float height;

    public override Vector2 RequestedTabSize => new(960f, 560f);

    public override void PreOpen()
    {
        base.PreOpen();
        showPlanned = false; // the player asks for spoilers each time
    }

    public override void PreClose()
    {
        base.PreClose();
        RimSlopMod.Settings.Write();
    }

    public override void DoWindowContents(Rect rect)
    {
        if (Director.Active is not { } director) { Close(); return; }
        DrawLeft(rect.LeftPartPixels(330f), director);
        var right = rect;
        right.xMin += 350f;
        right.yMin += 32f;
        Widgets.DrawMenuSection(right);
        TabDrawer.DrawTabs(right, new List<TabRecord>
        {
            Tab("Decisions", Page.Decisions), Tab("Story so far", Page.Story), Tab("Planned", Page.Planned),
        });
        DrawPage(right.ContractedBy(14f), director);
    }

    private TabRecord Tab(string label, Page target) => new(label, () => { page = target; scroll = Vector2.zero; }, page == target);

    private static void DrawLeft(Rect rect, Director director)
    {
        var settings = RimSlopMod.Settings;
        Text.Font = GameFont.Medium;
        Widgets.Label(rect.TopPartPixels(32f), "Rim Slop");
        Text.Font = GameFont.Small;
        float y = rect.y + 38f;
        Widgets.Label(rect.x, ref y, rect.width, director.Status);
        if (director.LastError is { } error)
        {
            GUI.color = ColorLibrary.RedReadable;
            Widgets.Label(rect.x, ref y, rect.width, error);
            GUI.color = Color.white;
        }
        y += 8f;
        var bar = new Rect(rect.x, y, rect.width, 24f);
        Widgets.FillableBar(bar, Mathf.Clamp01(settings.CallsToday / (float)settings.callsPerDay));
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(bar, $"Calls today: {settings.CallsToday} of {settings.callsPerDay}");
        Text.Anchor = TextAnchor.UpperLeft;
        TooltipHandler.TipRegion(bar, "Each call starts your own Claude Code once and uses some of your Claude plan. One plan takes one to four calls.");
        y += 32f;
        bool canPlan = settings.aiOn && !director.Thinking && !settings.LimitReached;
        if (Widgets.ButtonText(new Rect(rect.x, y, rect.width, 30f), "Make a new plan now", active: canPlan) && canPlan) director.PlanNow();
        y += 42f;
        Widgets.DrawLineHorizontal(rect.x, y, rect.width, Widgets.SeparatorLineColor);
        y += 10f;
        settings.Draw(new Rect(rect.x, y, rect.width, rect.yMax - y));
    }

    private void DrawPage(Rect rect, Director director)
    {
        if (page == Page.Planned && !showPlanned)
        {
            int count = director.happenings.Count;
            var box = new Rect(rect.center.x - 170f, rect.center.y - 50f, 340f, 100f);
            Text.Anchor = TextAnchor.UpperCenter;
            Widgets.Label(box.TopHalf(), count == 0 ? "Nothing is planned right now." : count == 1 ? "1 thing is planned." : $"{count} things are planned.");
            Text.Anchor = TextAnchor.UpperLeft;
            if (count > 0 && Widgets.ButtonText(new Rect(box.x + 70f, box.center.y, 200f, 34f), "Show spoilers")) showPlanned = true;
            return;
        }
        var view = new Rect(0f, 0f, rect.width - 20f, height);
        Widgets.BeginScrollView(rect, ref scroll, view);
        float y = 0f;
        switch (page)
        {
            case Page.Decisions:
                Lines(director.memory.decisions, "Claude has not decided anything yet.");
                break;
            case Page.Story:
                Heading("Chronicle");
                Line(director.memory.chronicle.Length > 0 ? director.memory.chronicle : "The story starts here.");
                if (director.memory.milestones.Count > 0)
                {
                    Heading("Deaths, births and marriages");
                    Lines(director.memory.milestones, "");
                }
                break;
            case Page.Planned:
                foreach (var happening in director.happenings.OrderBy(h => h.dueTick))
                    Row($"In {Math.Max(0, happening.dueTick - Find.TickManager.TicksGame).ToStringTicksToPeriod(shortForm: true)}", $"{happening.title}. {happening.why}");
                if (director.weather.Count > 0)
                    Row("Weather", director.weather.Select(slot => DefDatabase<WeatherDef>.GetNamedSilentFail(slot.name)?.label ?? slot.name).ToCommaList());
                break;
        }
        height = y;
        Widgets.EndScrollView();

        void Lines(List<LogLine> lines, string none)
        {
            if (lines.Count == 0) Line(none);
            foreach (var line in Enumerable.Reverse(lines)) Row($"Day {GenDate.DaysPassedAt(line.tick)}", line.text);
        }

        void Row(string left, string text)
        {
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, y, 80f, 24f), left);
            GUI.color = Color.white;
            Widgets.Label(88f, ref y, view.width - 88f, text);
            y += 6f;
        }

        void Line(string text)
        {
            Widgets.Label(0f, ref y, view.width, text);
            y += 6f;
        }

        void Heading(string text)
        {
            if (y > 0f) y += 8f;
            Widgets.ListSeparator(ref y, view.width, text);
        }
    }
}
