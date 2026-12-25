using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace Unwritten;

public class CustomEventsSettings : ModSettings
{
    public static CustomEventsSettings Current = new();

    public bool customEvents;
    public bool welcomed; // Has seen Dialog_CustomEvents.
    public string customModel = "", customEffort = "medium"; // Without a model: chosen by CustomModel.
    public string repairModel = "", repairEffort = ""; // Empty: the same as for writing.
    public string service = "claude"; // The one the models were chosen for. Another one doesn't have them.

    private string Own(string typed) => service == Settings.Current.service ? Settings.Own(typed) : null;

    // Writing code is harder than planning. Of other services we don't know what the player can use, so there it is the model they already chose.
    private string CustomModel => Own(customModel) ?? (Settings.Current.Service.Id == "claude" ? "opus" : Settings.Current.Model);
    public (string model, string effort, TimeSpan timeout) Writing => Coding(CustomModel, customEffort);
    public (string model, string effort, TimeSpan timeout) Repairing => Coding(Own(repairModel) ?? CustomModel, repairEffort == "" ? customEffort : repairEffort);

    // Code takes longer than a plan, and is written days ahead.
    private static (string, string, TimeSpan) Coding(string model, string effort) => (model, effort, TimeSpan.FromSeconds(Math.Max(400, 2 * Settings.Seconds(effort))));

    public override void ExposeData()
    {
        Scribe_Values.Look(ref customEvents, "customEvents");
        Scribe_Values.Look(ref welcomed, "welcomed");
        Scribe_Values.Look(ref customModel, "customModel", "");
        Scribe_Values.Look(ref customEffort, "customEffort", "medium");
        Scribe_Values.Look(ref repairModel, "repairModel", "");
        Scribe_Values.Look(ref repairEffort, "repairEffort", "");
        Scribe_Values.Look(ref service, "service", "claude");
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        if (!Settings.Efforts.Any(each => each.id == customEffort)) customEffort = "medium";
        if (!Settings.Efforts.Any(each => each.id == repairEffort)) repairEffort = "";
    }
}

public class CustomEventsMod : Mod
{
    public static CustomEventsMod Instance { get; private set; }

    public CustomEventsMod(ModContentPack content) : base(content)
    {
        Instance = this;
        if (Fits) Begin();
        else Log.Error($"[Unwritten: Custom Events] {Mismatch}");
    }

    // Steam can update one of the two mods before the other. Then what this one calls in Unwritten may be gone, which would stop the whole storyteller.
    // Built is a constant, so it is the number of the Unwritten this was built with. Loaded is that of the one in the game.
    private static readonly bool Fits = BuildNumber.Built == BuildNumber.Loaded;
    private const string Mismatch = "Custom events are off, because this mod and Unwritten are not from the same version. Update both and restart the game. "
        + "If your colony has custom events, don't save it before that: they would be lost.";

    [MethodImpl(MethodImplOptions.NoInlining)] // So that nothing in it is looked up when the two don't fit.
    private void Begin()
    {
        CustomEventsSettings.Current = GetSettings<CustomEventsSettings>();
        AddOn.Make = () => new Workshop();
        Steps.Blocks["custom"] = new((_, check) => check.Fail("not a step. Use the field custom of the plan"), (step, scene) => Workshop.Current.Begin(step, scene), "a custom event"); // Only the workshop makes these.
        (UnwrittenMod.AddOnPage, UnwrittenMod.SaveAddOn) = (Page, WriteSettings);
        UnwrittenMod.OtherModels = () => CustomEventsSettings.Current is { customEvents: true } on ? [on.Writing.model, on.Repairing.model] : [];
        Rolls.PatchAll("Sy101.Unwritten.CustomEvents", GetType().Assembly);
        if (Rehearsal.On) Rehearsal.Watchdog();
        else Task.Run(RehearsalRun.DeleteOld);
#if DEBUG
        CustomTest.Prepare();
#endif
    }

    // The settings are on the Advanced page of Unwritten. Only when that is not possible this mod has a page of its own, to say so.
    public override string SettingsCategory() => Fits ? "" : "Unwritten: Custom Events";
    public override void DoSettingsWindowContents(Rect inRect) => Widgets.Label(inRect, Mismatch);

    private static void Page(Listing_Standard list)
    {
        var (own, main, settings) = (CustomEventsSettings.Current, UnwrittenMod.Instance, Settings.Current);
        if (own.service != settings.service) (own.service, own.customModel, own.repairModel) = (settings.service, "", "");
        list.GapLine();
        list.CheckboxLabeled("Custom events (experimental)", ref own.customEvents, "The last resort: when neither the game's events nor the AI's own mix of them can do what the story needs, it invents a new event, days ahead. Switching this off also ends one that is going on.");
        UnwrittenMod.Warn(list, "With this on, your computer runs program code written by an AI. This mod compiles it while you play, and first tests it in a second, hidden copy of RimWorld. The code can't use files, the internet or other programs, but no check is perfect.");
        if (own.customEvents)
        {
            UnwrittenMod.Hint(list, "Each one takes several requests. The hidden copy needs memory and may slow your game for a few minutes.",
                "A custom event is only written while less than half of the request limit is used. Your game stops for a moment before each test, as when it saves.\n\n"
                + "Just before the event, the game is saved as \"Before a custom event\", except in commitment mode. Load that if you don't like what happened: the event won't come again.");
            // Whoever picks a model here has chosen its service too, so the first setup may not change it any more.
            main.Job(list, settings, "Write custom events", own.customModel, own.Writing.model, value => (own.customModel, settings.serviceChosen) = (value, true), own.customEffort, value => own.customEffort = value, null,
                "Writing code is harder than planning, so a stronger model gets there with fewer tries. Next to it is its reasoning level.");
            main.Job(list, settings, "Fix custom events", own.repairModel, own.Repairing.model, value => (own.repairModel, settings.serviceChosen) = (value, true), own.repairEffort, value => own.repairEffort = value, "Same as writing",
                "A custom event that has mistakes or fails its test goes back up to six times. This model then corrects the code.");
        }
    }
}

// Comes up once, after the welcome of Unwritten, in the first colony that our storyteller tells with this add-on.
public class Dialog_CustomEvents : Window
{
    internal float height; // Of everything above the last button.
    internal float Room => InitialSize.y - 2 * Margin - 48;

    public override Vector2 InitialSize => new(680, 390);

    public Dialog_CustomEvents() => (forcePause, absorbInputAroundWindow) = (true, true);

    public override void DoWindowContents(Rect inRect)
    {
        Verse.Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0, 0, inRect.width, 34), "Unwritten: Custom Events");
        Verse.Text.Font = GameFont.Small;
        var list = new Listing_Standard { ColumnWidth = inRect.width, maxOneColumn = true };
        list.Begin(new Rect(0, 40, inRect.width, inRect.height - 40));
        list.Label("Thank you for downloading this add-on! When nothing else fits the story, the AI can now invent a completely new event. This is experimental, and off until you switch it on.");
        list.Gap(6);
        UnwrittenMod.Warn(list, "Know what it does before you switch it on:\n"
            + "-  The AI writes the event as program code, and this mod compiles it while you play.\n"
            + "-  A second, hidden copy of RimWorld tests it with a copy of your colony.\n"
            + "-  What passes is then run in your own game.\n"
            + "The code can't use files, the internet or other programs, but no check is perfect.");
        height = 40 + list.CurHeight + 10;
        list.End();

        // This window stays open below the settings, to come back to.
        bool on = CustomEventsSettings.Current.customEvents;
        if (Dialog_Welcome.Step(ref height, inRect.width, "Custom events", on ? "Switched on." : "Switched off. You find the switch in the settings of Unwritten, on the Advanced page.", on, "Open settings"))
        {
            UnwrittenMod.Instance.page = UnwrittenMod.Page.Advanced;
            Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        }

        var size = Dialog_Welcome.ButtonSize;
        var done = new Rect(inRect.center.x - size.x / 2, inRect.height - size.y, size.x, size.y);
        TooltipHandler.TipRegion(done, "You can change this at any time under Options > Mod options > Unwritten > Advanced.");
        if (Widgets.ButtonText(done, "Continue")) Close();
    }

    // Closed, not only shown: whoever quits the game before that sees it again.
    public override void PostClose()
    {
        base.PostClose();
        CustomEventsSettings.Current.welcomed = true;
        CustomEventsSettings.Current.Write();
    }
}
