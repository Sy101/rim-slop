using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public class MainButtonWorker_Story : MainButtonWorker_ToggleTab
{
    public override bool Visible => base.Visible && Director.Current != null;
}

public class MainTabWindow_Story : MainTabWindow
{
    private enum Page { Story, Activity, Settings }

    private static Page page;
    private static Vector2 scroll;
    private readonly List<TabRecord> tabs = [];

    public override Vector2 RequestedTabSize => new(900f, 600f);

    public override void PreOpen()
    {
        base.PreOpen();
        tabs.Clear();
        foreach (var one in Enum.GetValues<Page>()) tabs.Add(new TabRecord(one.ToString(), () => { page = one; scroll = default; }, () => page == one));
    }

    public override void PostClose()
    {
        base.PostClose();
        RimSlopMod.Save();
    }

    public override void DoWindowContents(Rect rect)
    {
        if (Director.Current is not { } director) return;
        Header(rect.TopPartPixels(96f), director);
        var body = rect;
        body.yMin += 140f;
        Widgets.DrawMenuSection(body);
        TabDrawer.DrawTabs(body, tabs);
        body = body.ContractedBy(12f);
        if (page == Page.Settings) SettingsPage.Draw(body);
        else Widgets.LabelScrollable(body, page == Page.Story ? Story(director) : Activity(director), ref scroll);
    }

    private static void Header(Rect rect, Director director)
    {
        var settings = RimSlopMod.Settings;
        GUI.DrawTexture(new Rect(rect.x, rect.y, 90f, 96f), StorytellerComp_RimSlop.Def.portraitTinyTex, ScaleMode.ScaleToFit);
        var middle = new Rect(rect.x + 104f, rect.y, rect.width - 104f - 190f, rect.height);
        Verse.Text.Font = GameFont.Small;
        Widgets.Label(middle.TopPartPixels(46f), director.Status);
        if (!string.IsNullOrEmpty(director.comment))
        {
            GUI.color = Color.gray;
            Widgets.Label(new Rect(middle.x, middle.y + 48f, middle.width, 48f), $"\"{director.comment}\"");
            GUI.color = Color.white;
        }

        var right = new Rect(rect.xMax - 180f, rect.y, 180f, 28f);
        if (Widgets.ButtonText(right, settings.paused ? "Let the AI continue" : "Pause the AI"))
        {
            settings.paused = !settings.paused;
            RimSlopMod.Save();
        }
        right.y += 32f;
        bool canPlan = !settings.paused && !director.Thinking && !settings.LimitReached;
        if (Widgets.ButtonText(right, director.Thinking ? "Thinking…" : "Plan now", active: canPlan) && canPlan) director.PlanNow();
        TooltipHandler.TipRegion(right, "Ask the AI for a new plan now. This uses at least one call. The game must be running, not paused.");
        right.y += 34f;
        int calls = settings.CallsLastHour;
        Widgets.FillableBar(right, Mathf.Clamp01(calls / (float)settings.callsPerHour));
        Verse.Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(right, $"{calls} of {settings.callsPerHour} calls");
        Verse.Text.Anchor = TextAnchor.UpperLeft;
        TooltipHandler.TipRegion(right, $"AI calls in the last hour of real time. A plan takes 1 to 4 calls.\n\nThis colony so far: {director.totalCalls} calls.");
    }

    private static string Story(Director director)
    {
        string Heading(string text) => text.Colorize(ColoredText.TipSectionTitleColor) + "\n";
        string text = "";
        if (RimSlopMod.Settings.showPlans)
        {
            string Hours(int tick) => $"in {Mathf.Max(0, tick - Find.TickManager.TicksGame) / (float)Director.Hour:0.#} h";
            text += Heading("Coming up") + (director.scheduled.Count == 0 ? "Nothing is planned.\n" : string.Concat(director.scheduled.OrderBy(item => item.dueTick)
                .Select(item => $"{Hours(item.dueTick)}: {item.summary}. {item.why}\n"))) + "\n";
            if (director.held.Count > 0) text += Heading("Held back until the AI decides") + string.Concat(director.held.Select(item => $"{item.about} ({Hours(item.deadline)} at the latest)\n")) + "\n";
            text += Heading("The AI's notes") + (director.notes == "" ? "None yet.\n" : director.notes + "\n") + "\n";
        }
        else text += $"{director.scheduled.Count} things are planned and {director.held.Count} random events are held back. You can show them under Settings, but that spoils the story.\n\n".Colorize(Color.gray);
        text += Heading("The story so far") + (director.chronicle == "" ? "It has only just begun.\n" : director.chronicle + "\n") + "\n";
        if (director.milestones.Count > 0) text += Heading("Milestones") + string.Join("\n", Enumerable.Reverse(director.milestones).Take(40));
        return text;
    }

    private static string Activity(Director director)
    {
        if (director.log.Count == 0) return "Nothing has happened yet.";
        return string.Join("\n", Enumerable.Reverse(director.log).Take(120).Select(entry =>
            $"Day {entry.tick / Director.Day}, {entry.tick % Director.Day / Director.Hour}h  ".Colorize(Color.gray) + entry.text));
    }
}

// The same page in the game's mod options and in the Story tab.
public static class SettingsPage
{
    private static readonly (string model, string label)[] Models =
        [("haiku", "Haiku (fastest, uses the least of your plan)"), ("sonnet", "Sonnet (better stories)"), ("opus", "Opus (uses the most)")];

    public static void Draw(Rect rect)
    {
        var settings = RimSlopMod.Settings;
        var list = new Listing_Standard { ColumnWidth = Mathf.Min(rect.width, 700f) };
        list.Begin(rect);
        if (list.ButtonTextLabeled("AI model", Models.FirstOrDefault(one => one.model == settings.model).label ?? settings.model))
            Find.WindowStack.Add(new FloatMenu(Models.Select(one => new FloatMenuOption(one.label, () => settings.model = one.model)).ToList()));
        settings.callsPerHour = Mathf.RoundToInt(list.SliderLabeled($"AI calls per hour, at most: {settings.callsPerHour}", settings.callsPerHour, 2, 120,
            tooltip: "Real time. A game day usually needs 1 to 4 calls. When the limit is reached, the normal storyteller takes over until a call is free again."));
        settings.maxStrength = Mathf.Round(list.SliderLabeled($"Strongest event: {settings.maxStrength:P0} of normal", settings.maxStrength, 0.5f, 2.5f,
            tooltip: "The AI chooses how strong each raid or threat is. It can never go above this. 100% is what the game would normally send at your difficulty.") * 20) / 20;
        settings.bigThreatGapDays = Mathf.Round(list.SliderLabeled($"Days between big threats, at least: {settings.bigThreatGapDays:0.#}", settings.bigThreatGapDays, 0f, 10f,
            tooltip: "Raids, infestations and the like. A choice you make yourself in a story letter can still bring one sooner.") * 2) / 2;
        if (list.ButtonTextLabeled("When the AI is unavailable, use", StorytellerComp_RimSlop.FallbackDef.LabelCap))
            Find.WindowStack.Add(new FloatMenu(StorytellerComp_RimSlop.FallbackChoices.Select(teller => new FloatMenuOption(teller.LabelCap, () => settings.fallback = teller.defName)).ToList()));
        list.Gap(6f);
        list.CheckboxLabeled("The AI also decides mental breaks, weather and other random moments", ref settings.controlRolls,
            "Mental breaks, weather, inspirations, parties, social fights, prison breaks, slave rebellions and breakdowns. The AI can hold a mental break back for two days at most.");
        list.CheckboxLabeled("Show what is planned (spoilers)", ref settings.showPlans);
        list.Gap(6f);
        var row = list.GetRect(28f);
        Widgets.Label(row.LeftHalf(), "Path to Claude Code (empty: find it)");
        settings.claudePath = Widgets.TextField(row.RightHalf(), settings.claudePath).Trim().Trim('"');
        list.Gap(6f);
        GUI.color = Color.gray;
        list.Label("Rim Slop starts the Claude Code installed on this computer, with its tools switched off, and sends it a summary of your colony. It never reads your login.");
        GUI.color = Color.white;
        list.End();
    }
}
