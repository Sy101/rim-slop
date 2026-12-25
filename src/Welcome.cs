using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

// Comes up once, in the first colony that is started or loaded with the mod: the two things to set up, and how far they are.
public class Dialog_Welcome : Window
{
    internal float height; // Of everything above the last button.
    internal float Room => InitialSize.y - 2 * Margin - 48;

    public override Vector2 InitialSize => new(580, 350);

    public Dialog_Welcome() => (forcePause, absorbInputAroundWindow) = (true, true);

    // Says no more than what is known: a test of a plan only shows that the player is signed in.
    internal static string Status(Settings settings)
    {
        var service = settings.Service;
        if (RimSlopMod.Instance.Works) return RimSlopMod.Worked(service);
        if (RimSlopMod.Instance.Looking) return "Looking for an AI on this computer...";
        if (RimSlopMod.Instance.Failed) return "The test found a problem. The settings show what to do.";
        if (settings.MissingWith(RimSlopMod.ShownPath(settings)) is { } missing)
            return settings.Untouched ? "With a Claude, ChatGPT or Google AI plan,\na free model on your own computer, or an API key." : missing;
        return service.Program == null ? $"{service.Label} is chosen, but not tested yet."
            : $"{service.Label} was found, but not tested yet." + (service.Id == "antigravity" ? "\nAt your own risk: Google may ban you from Antigravity for this." : service.OnPlan ? "\nUsing a plan is at your own risk." : "");
    }

    public override void DoWindowContents(Rect inRect)
    {
        var settings = Settings.Current;
        RimSlopMod.Instance.LookAround(settings);
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0, 0, inRect.width, 34), "Welcome to Rim Slop");
        Verse.Text.Font = GameFont.Small;
        Widgets.Label(new Rect(0, 40, inRect.width, 24), "Thank you for downloading this mod! An AI can now tell the story of your colony.");

        // This window stays open below the other two, to come back to.
        bool works = RimSlopMod.Instance.Works;
        if (Widgets.ButtonText(new Rect(inRect.center.x - 150, 82, 300, 48), works ? "AI settings" : "Connect your AI"))
        {
            RimSlopMod.Instance.page = RimSlopMod.Page.AI;
            Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        }
        string status = Status(settings);
        var size = Verse.Text.CalcSize(status);
        var line = new Rect(inRect.center.x - size.x / 2, 136, size.x + 1, size.y);
        if (works) GUI.DrawTexture(new Rect(line.x - 26, line.y, 22, 22), Widgets.CheckboxOnTex);
        else GUI.color = ColoredText.SubtleGrayColor;
        Verse.Text.Anchor = TextAnchor.UpperCenter;
        Widgets.Label(line, status);
        Verse.Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;

        Widgets.DrawLineHorizontal(0, 190, inRect.width, new Color(1, 1, 1, 0.2f));
        var teller = Find.Storyteller.def;
        bool ours = Catalog.IsOurs(teller);
        var row = new Rect(0, 202, inRect.width, 44);
        Widgets.Label(row, $"Your storyteller: {teller.LabelCap}");
        GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(new Rect(0, row.y + 22, row.width, 24), ours ? "Played by the AI." : "Not played by the AI. Pick one that is.");
        GUI.color = Color.white;
        if (Widgets.ButtonText(row.RightPartPixels(190).ContractedBy(0, 4), "Choose storyteller")) Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        height = row.yMax;

        var start = new Rect(inRect.center.x - 95, inRect.height - 36, 190, 36);
        TooltipHandler.TipRegion(start, "You can change all of this later: the settings are under Options > Mod options > Rim Slop.");
        if (Widgets.ButtonText(start, "Start playing")) Close();
    }

    // Closed, not only shown: whoever quits the game before that sees it again.
    public override void PostClose()
    {
        base.PostClose();
        RimSlopMod.Instance.test = null; // Kept until now, to show it here.
        Settings.Current.welcomed = true;
        Settings.Current.Write();
    }
}
