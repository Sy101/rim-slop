using RimWorld;
using UnityEngine;
using Verse;

namespace Unwritten;

// Comes up once, in the first colony that is started or loaded with the mod: the two things to set up, and how far they are.
public class Dialog_Welcome : Window
{
    internal float height; // Of everything above the last button.
    internal float Room => InitialSize.y - 2 * Margin - 48;

    public override Vector2 InitialSize => new(680, 350);

    public Dialog_Welcome() => (forcePause, absorbInputAroundWindow) = (true, true);

    // Says no more than what is known: a test of a plan only shows that the player is signed in.
    internal static string Status(Settings settings)
    {
        var service = settings.Service;
        if (UnwrittenMod.Instance.Works) return UnwrittenMod.Worked(service);
        if (UnwrittenMod.Instance.Looking) return "Looking for an AI on this computer...";
        if (UnwrittenMod.Instance.Failed) return "The test found a problem. The settings show what to do.";
        if (settings.MissingWith(UnwrittenMod.ShownPath(settings)) is { } missing)
            return settings.Untouched ? "With a Claude, ChatGPT or Google AI plan,\na free model on your own computer, or an API key." : missing;
        return service.Program == null ? $"{service.Label} is chosen, but not tested yet."
            : $"{service.Label} was found, but not tested yet." + (service.Id == "antigravity" ? "\nAt your own risk: Google may ban you for this." : service.OnPlan ? "\nUsing a plan is at your own risk." : "");
    }

    public override void DoWindowContents(Rect inRect)
    {
        var settings = Settings.Current;
        UnwrittenMod.Instance.LookAround(settings);
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0, 0, inRect.width, 34), "Welcome to Unwritten");
        Verse.Text.Font = GameFont.Small;
        Widgets.Label(new Rect(0, 40, inRect.width, 24), "Thank you for downloading this mod! An AI can now tell the story of your colony.");

        // This window stays open below the other two, to come back to.
        height = 76;
        bool works = UnwrittenMod.Instance.Works;
        if (Step(ref height, inRect.width, "Your AI", Status(settings), works, works ? "AI settings" : "Connect your AI"))
        {
            UnwrittenMod.Instance.page = UnwrittenMod.Page.AI;
            Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        }
        height += 10;
        var teller = Find.Storyteller.def;
        bool ours = Catalog.IsOurs(teller);
        if (Step(ref height, inRect.width, "Your storyteller", ours ? $"{teller.LabelCap} is played by the AI." : $"{teller.LabelCap} is not played by the AI. Pick one that is.", ours, "Choose storyteller"))
            Find.WindowStack.Add(new Page_SelectStorytellerInGame());

        var start = new Rect(inRect.center.x - ButtonSize.x / 2, inRect.height - ButtonSize.y, ButtonSize.x, ButtonSize.y);
        TooltipHandler.TipRegion(start, "You can change all of this later: the settings are under Options > Mod options > Unwritten.");
        if (Widgets.ButtonText(start, "Start playing")) Close();
    }

    internal static readonly Vector2 ButtonSize = new(190, 38);

    // One thing to set up: always the same box, with a tick once it is done.
    internal static bool Step(ref float height, float width, string title, string status, bool done, string button)
    {
        const float Padding = 14, TitleHeight = 24;
        float textWidth = width - ButtonSize.x - 3 * Padding, statusHeight = Verse.Text.CalcHeight(status, textWidth), text = TitleHeight + statusHeight;
        var box = new Rect(0, height, width, 84);
        height += Mathf.Max(box.height, text + 8); // Only higher if the text doesn't fit, which the test then notices.
        Widgets.DrawMenuSection(box);
        float y = box.center.y - text / 2;
        Widgets.Label(new Rect(Padding, y, textWidth, TitleHeight), title);
        if (done) GUI.DrawTexture(new Rect(Padding + Verse.Text.CalcSize(title).x + 6, y + 1, 20, 20), Widgets.CheckboxOnTex);
        GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(new Rect(Padding, y + TitleHeight, textWidth, statusHeight), status);
        GUI.color = Color.white;
        return Widgets.ButtonText(new Rect(box.xMax - Padding - ButtonSize.x, box.center.y - ButtonSize.y / 2, ButtonSize.x, ButtonSize.y), button);
    }

    // Closed, not only shown: whoever quits the game before that sees it again.
    public override void PostClose()
    {
        base.PostClose();
        UnwrittenMod.Instance.test = null; // Kept until now, to show it here.
        Settings.Current.welcomed = true;
        Settings.Current.Write();
    }
}
