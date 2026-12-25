using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

// Comes up once, in the first colony that is started or loaded with the mod: a thank you, and how to set it up.
public class Dialog_Welcome : Window
{
    private static readonly (string title, string text)[] Steps =
    [
        ("Pick an AI storyteller", "Rim Slop, Martha Mercy, Selma Saga, Jasper Jest, Viktor Valor and Drusilla Dread are played by the AI. With any other storyteller, the mod does nothing. You can switch at any time."),
        ("Connect your AI", "In the settings, choose your AI service: a Claude, ChatGPT or Google AI plan, a free model on your own computer, or an API key. A plan needs that company's program, such as Claude Code, installed and signed in, and is used at your own risk. Then click \"Test the connection\"."),
        ("Play as usual", "The AI makes a plan about once per in-game day. While it can't be reached, a normal storyteller of the game stands in, so your colony never waits."),
        ("Look behind the scenes", "\"Story\" at the bottom of the screen shows what the AI decided and why. It also has a button for the settings, which are under Options > Mod options > Rim Slop too."),
    ];

    internal float height; // Of everything above the buttons.
    internal float Room => InitialSize.y - 2 * Margin - 48;

    public override Vector2 InitialSize => new(680, 500);

    public Dialog_Welcome() => (forcePause, absorbInputAroundWindow) = (true, true);

    public override void DoWindowContents(Rect inRect)
    {
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0, 0, inRect.width, 34), "Welcome to Rim Slop");
        Verse.Text.Font = GameFont.Small;
        float y = 40;
        Write("Thank you for downloading this mod! From now on, an AI can tell the story of your colony. This is how you set it up:", 0);
        for (int i = 0; i < Steps.Length; i++)
        {
            y += 12;
            Write($"{i + 1}.  {Steps[i].title}", 0);
            GUI.color = ColoredText.SubtleGrayColor;
            Write(Steps[i].text, 22);
            GUI.color = Color.white;
        }
        height = y;

        // This window stays open below the other two, to come back to.
        var buttons = new Rect(0, inRect.height - 36, inRect.width, 36);
        if (Widgets.ButtonText(buttons.LeftPartPixels(190), "Choose storyteller")) Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        if (Widgets.ButtonText(new Rect(buttons.center.x - 95, buttons.y, 190, buttons.height), "Open the settings")) Find.WindowStack.Add(new Dialog_ModSettings(RimSlopMod.Instance));
        if (Widgets.ButtonText(buttons.RightPartPixels(190), "Start playing")) Close();

        void Write(string text, float indent)
        {
            float width = inRect.width - indent, tall = Verse.Text.CalcHeight(text, width);
            Widgets.Label(new Rect(indent, y, width, tall), text);
            y += tall;
        }
    }

    // Closed, not only shown: whoever quits the game before that sees it again.
    public override void PostClose()
    {
        base.PostClose();
        Settings.Current.welcomed = true;
        Settings.Current.Write();
    }
}
