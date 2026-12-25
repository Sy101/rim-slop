using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Unwritten;

// The choice of the backup storyteller, and the player's own personality and portrait, on the game's own storyteller screen, below the description of ours.
// The same screen is used for a new colony and in a running game. The colony exists before the first of them, so the choice always has a place.
[HarmonyPatch(typeof(StorytellerUI), nameof(StorytellerUI.DrawStorytellerSelectionInterface))]
public static class StorytellerScreen
{
    private const string Tooltip = "It sends events while the AI is off or can't be reached. While the AI tells the story, this storyteller's rhythm is its reference: how often big threats come, from which day on, and how strong they may be. The AI may deviate when the story calls for it, but on easier difficulties it has to leave more days between big threats. If it comes from a mod, the special rules of that mod for it count too. You can change this at any time.";

    public static IEnumerable<StorytellerDef> Options => DefDatabase<StorytellerDef>.AllDefs.Where(def => def.listVisible && !Catalog.IsOurs(def)).OrderBy(def => def.listOrder);

    private static readonly FieldInfo Description = AccessTools.Field(typeof(Def), nameof(Def.description));
    private static readonly MethodInfo Label = AccessTools.Method(typeof(Listing_Standard), nameof(Listing_Standard.Label), [typeof(string), typeof(float), typeof(TipSignal?)]);

    private static void Prefix()
    {
        try { Portrait.Show(GameMaster.Current?.Portrait ?? "", GameMaster.Current is { OwnPersonality: not "" }); }
        catch (Exception e) { Log.WarningOnce("[Unwritten] The portrait could not be shown. " + e, 0x51A8); }
    }

    // Swaps the one call that writes the description, so everything below it moves down by itself.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
    {
        bool near = false, done = false;
        foreach (var line in code)
        {
            if (near && !done && line.Calls(Label))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_1); // ref StorytellerDef chosenStoryteller
                yield return new CodeInstruction(OpCodes.Ldind_Ref);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StorytellerScreen), nameof(Describe)));
                done = true;
                continue;
            }
            near |= line.LoadsField(Description);
            yield return line;
        }
        if (!done) throw new InvalidOperationException("The storyteller screen is not as expected."); // The game then keeps its own.
    }

    private static Rect Describe(Listing_Standard list, string text, float maxHeight, TipSignal? tip, StorytellerDef chosen)
    {
        var place = list.Label(text, maxHeight, tip);
        if (!Catalog.IsOurs(chosen) || GameMaster.Current is not { } master) return place;
        try { Choose(list, master, chosen); }
        catch (Exception e) { Log.WarningOnce("[Unwritten] The choices for our storyteller could not be shown. " + e, 0x51A7); }
        finally { (GUI.color, Verse.Text.Anchor, Verse.Text.Font) = (Color.white, TextAnchor.UpperLeft, GameFont.Small); }
        return place;
    }

    private static void Choose(Listing_Standard list, GameMaster master, StorytellerDef chosen)
    {
        list.Gap(6);
        if (Catalog.PersonalityOf(chosen) == "")
        {
            if (list.ButtonTextLabeledPct("Personality", master.OwnPersonality == "" ? "Balanced" : "Your own", 0.45f, TextAnchor.MiddleLeft, null, "Write who this storyteller is: what it wants, what it sends and how it sounds. You can change it at any time."))
                Find.WindowStack.Add(new Dialog_Personality(master));
            if (list.ButtonTextLabeledPct("Portrait", master.Portrait == "" ? "Default" : "Your own", 0.45f, TextAnchor.MiddleLeft, null, "Give this storyteller a picture of your own, as PNG or JPG. It is cut to 580 x 620 pixels, and see-through parts stay see-through."))
            {
                if (master.Portrait == "") Portrait.Choose(master);
                else Find.WindowStack.Add(new FloatMenu([new FloatMenuOption("Choose another picture...", () => Portrait.Choose(master)), new FloatMenuOption("Default", () => master.Portrait = "")]));
            }
        }
        if (list.ButtonTextLabeledPct("Backup storyteller", master.Backup.LabelCap, 0.45f, TextAnchor.MiddleLeft, null, Tooltip))
            Find.WindowStack.Add(new FloatMenu(Options.Select(def => new FloatMenuOption(def.LabelCap, () => master.Backup = def)).ToList()));
        GUI.color = ColoredText.SubtleGrayColor;
        list.Label("Stands in for the AI and sets its rhythm.", -1, (TipSignal?)Tooltip);
        GUI.color = Color.white;
        list.Gap(6);
    }
}
