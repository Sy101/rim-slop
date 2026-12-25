using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using Verse;

namespace Unwritten;

// What another mod can add to the storyteller. This one adds nothing. A mod that does sets Make while mods load, before there is a game.
public class AddOn
{
    public static Func<AddOn> Make = () => new AddOn(); // One for each game.

    public virtual bool Alone => false; // True: only the add-on may run, nothing else of ours.
    public virtual void Tick() { }
    public virtual void Update() { } // Every frame.
    public virtual void Stop() { } // Whatever it does in the background.
    public virtual void Loaded() { }
    public virtual void ExposeData() { } // Among the data of GameMaster. Without the add-on nobody reads it there, so the colony still loads.

    // When the player sends each request themselves.
    public virtual bool AwaitsClick => false;
    public virtual void Click() { }

    // The planning talk. Read takes its part out of the AI's plan, and returns what to do once the plan counts, or null.
    public virtual void Offer(ref string rules, ref string schema) { }
    public virtual Action Read(JsonObject answer, int mapId) => null;
    public virtual void Cancel(HashSet<int> ids) { }
    public virtual void Forget(Pawn gone) { }

    // For the report to the AI.
    public virtual IEnumerable<string> OpenLetters => [];
    public virtual void Report(StringBuilder text) { }

    // For the Story tab.
    public virtual string Progress => "";
    public virtual IEnumerable<(string when, string text)> Upcoming => [];
}

// Letters of an add-on that is gone stay as ordinary ones, instead of an error for each. The game keeps old letters for a long time.
[HarmonyLib.HarmonyPatch(typeof(BackCompatibility))]
internal static class LostLetters
{
    [HarmonyLib.HarmonyPostfix, HarmonyLib.HarmonyPatch(nameof(BackCompatibility.GetBackCompatibleType))]
    private static void Class(string providedClassName, ref Type __result)
    {
        if (__result == null && providedClassName == "Unwritten.ChoiceLetter_Custom") __result = typeof(StandardLetter);
    }

    [HarmonyLib.HarmonyPostfix, HarmonyLib.HarmonyPatch(nameof(BackCompatibility.BackCompatibleDefName))]
    private static void Definition(ref string __result)
    {
        if (__result == "Unwritten_CustomChoice" && DefDatabase<LetterDef>.GetNamedSilentFail(__result) == null) __result = "NeutralEvent";
    }
}
