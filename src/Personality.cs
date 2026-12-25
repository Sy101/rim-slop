using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Unwritten;

// Makes a storyteller one that the AI plays, and says who the AI is then. Storytellers with their own are in Storyteller.xml, and other mods can add more.
public class Personality : DefModExtension
{
    public const int MaxLength = 1500;

    public string text; // Empty: what the player wrote, or else the balanced one.
}

// Where the player writes a personality of their own.
public class Dialog_Personality : Window
{
    private const string Help = "Tell the AI who it is, in any language: what it wants, what it likes to send, how often big threats come compared to normal, what it does when the colony is struggling or thriving, and how it sounds. The limits of your difficulty and your backup storyteller still count.";

    private readonly GameMaster master;
    private string text;
    private Vector2 scroll;

    public override Vector2 InitialSize => new(760, 660);

    public Dialog_Personality(GameMaster master)
    {
        (this.master, text) = (master, (master.OwnPersonality == "" ? Protocol.Balanced : master.OwnPersonality).Replace("\r", "")); // Loading a save adds these, and they would count as characters.
        (forcePause, absorbInputAroundWindow, closeOnClickedOutside, closeOnAccept, closeOnCancel) = (true, true, false, false, false); // Enter starts a new line. A click beside it or Escape must not lose the text.
    }

    public override void DoWindowContents(Rect inRect)
    {
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0, 0, inRect.width, 34), "Your own personality");
        Verse.Text.Font = GameFont.Small;
        float y = 40, helpHeight = Verse.Text.CalcHeight(Help, inRect.width);
        Widgets.Label(new Rect(0, y, inRect.width, helpHeight), Help);
        y += helpHeight + 8;

        var box = new Rect(0, y, inRect.width, inRect.height - y - 74);
        var view = new Rect(0, 0, box.width - 20, Mathf.Max(box.height, Verse.Text.CalcHeight(text, box.width - 30) + 30));
        Widgets.BeginScrollView(box, ref scroll, view);
        GUI.SetNextControlName("UnwrittenPersonality"); // Without a name it loses the focus whenever the text outgrows the box.
        text = Widgets.TextArea(view, text);
        Widgets.EndScrollView();
        if (text.Length > Personality.MaxLength) text = text[..Personality.MaxLength];
        GUI.color = ColoredText.SubtleGrayColor;
        Widgets.Label(new Rect(0, inRect.height - 66, inRect.width, 24), $"{text.Length} of {Personality.MaxLength} characters. It counts from the next plan on.");
        GUI.color = Color.white;

        var buttons = new Rect(0, inRect.height - 36, inRect.width, 36);
        if (Widgets.ButtonText(buttons.LeftPartPixels(150), "Cancel")) Close();
        if (Widgets.ButtonText(new Rect(buttons.center.x - 75, buttons.y, 150, buttons.height), "Start from..."))
            Find.WindowStack.Add(new FloatMenu(DefDatabase<StorytellerDef>.AllDefs.Where(Catalog.IsOurs).OrderBy(def => def.listOrder)
                .Select(def => new FloatMenuOption(def == Catalog.Ours ? "Balanced" : def.LabelCap, () => text = Catalog.PersonalityOf(def) is { Length: > 0 } own ? own : Protocol.Balanced)).ToList()));
        if (!Widgets.ButtonText(buttons.RightPartPixels(150), "Save")) return;
        master.OwnPersonality = text;
        Close();
    }
}
