using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using UnityEngine;
using Verse;

namespace RimSlop;

public class CustomEventsSettings : ModSettings
{
    public static CustomEventsSettings Current = new();

    public bool customEvents;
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
    internal float height; // Of what the settings show.

    public CustomEventsMod(ModContentPack content) : base(content)
    {
        Instance = this;
        if (Fits) Begin();
        else Log.Error($"[Rim Slop: Custom Events] {Mismatch}");
    }

    // Steam can update one of the two mods before the other. Then what this one calls in Rim Slop may be gone, which would stop the whole storyteller.
    // Built is a constant, so it is the number of the Rim Slop this was built with. Loaded is that of the one in the game.
    private static readonly bool Fits = BuildNumber.Built == BuildNumber.Loaded;
    private const string Mismatch = "Custom events are off, because this mod and Rim Slop are not from the same version. Update both and restart the game. "
        + "If your colony has custom events, don't save it before that: they would be lost.";

    [MethodImpl(MethodImplOptions.NoInlining)] // So that nothing in it is looked up when the two don't fit.
    private void Begin()
    {
        CustomEventsSettings.Current = GetSettings<CustomEventsSettings>();
        AddOn.Make = () => new Workshop();
        Steps.Blocks["custom"] = new((_, check) => check.Fail("not a step. Use the field custom of the plan"), (step, scene) => Workshop.Current.Begin(step, scene), "a custom event"); // Only the workshop makes these.
        RimSlopMod.OtherModels = () => CustomEventsSettings.Current is { customEvents: true } on ? [on.Writing.model, on.Repairing.model] : [];
        Rolls.PatchAll("Sy101.RimSlop.CustomEvents", GetType().Assembly);
        if (Rehearsal.On) Rehearsal.Watchdog();
        else Task.Run(RehearsalRun.DeleteOld);
#if DEBUG
        CustomTest.Prepare();
#endif
    }

    public override string SettingsCategory() => "Rim Slop: Custom Events";

    // The game calls this when the window closes.
    public override void WriteSettings()
    {
        if (Fits) Save();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Save()
    {
        base.WriteSettings();
        RimSlopMod.Instance.typing = null;
    }

    public override void DoSettingsWindowContents(Rect inRect)
    {
        if (Fits) Show(inRect);
        else Widgets.Label(inRect, Mismatch);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Show(Rect inRect)
    {
        var (own, main, settings) = (CustomEventsSettings.Current, RimSlopMod.Instance, Settings.Current);
        main.ShowInstalled();
        if (own.service != settings.service) (own.service, own.customModel, own.repairModel) = (settings.service, "", "");
        var list = new Listing_Standard { ColumnWidth = inRect.width, maxOneColumn = true };
        list.Begin(inRect);
        RimSlopMod.Warn(list, "Experimental. With this on, your computer runs program code written by an AI:\n"
            + "-  The AI writes a new event as C# code, and this mod compiles that code while you play.\n"
            + "-  It starts a second, hidden copy of RimWorld and plays the event through there, with a copy of your colony.\n"
            + "-  Only what passes is then run in your own game.\n"
            + "The code may only use an approved part of the game: no files, internet or other programs. No check is perfect, so leave this off if you are not comfortable with it.");
        list.GapLine();
        list.CheckboxLabeled("Let the AI write custom events", ref own.customEvents, "The last resort: when neither the game's events nor the AI's own mix of them can do what the story needs, it invents a new event, days ahead. Switching this off also ends one that is going on.");
        if (own.customEvents)
        {
            list.GapLine();
            RimSlopMod.Hint(list, "Each one takes several requests, and is only written while less than half of the request limit is used. The second copy of the game needs memory and may slow your game for a few minutes. Your game stops for a moment before each test, as when it saves.\n"
                + "Just before the event, the game is saved as \"Before a custom event\", except in commitment mode. Load that if you don't like what happened: the event won't come again.");
            // Whoever picks a model here has chosen its service too, so the first setup may not change it any more.
            main.Job(list, settings, "Write custom events", own.customModel, own.Writing.model, value => (own.customModel, settings.serviceChosen) = (value, true), own.customEffort, value => own.customEffort = value, null,
                "Writing code is harder than planning, so a stronger model gets there with fewer tries. Next to it is its reasoning level.");
            main.Job(list, settings, "Fix custom events", own.repairModel, own.Repairing.model, value => (own.repairModel, settings.serviceChosen) = (value, true), own.repairEffort, value => own.repairEffort = value, "Same as writing",
                "A custom event that has mistakes or fails its test goes back up to six times. This model then corrects the code.");
        }
        height = list.CurHeight;
        list.End();
    }
}
