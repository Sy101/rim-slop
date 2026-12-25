using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Unwritten;

// Lets the code of other mods work with our storyteller as it would with the game's own. No mod is named here: what a mod needs is read from its content and its code.
[StaticConstructorOnStartup]
public static class OtherMods
{
    private static readonly FieldInfo Def = AccessTools.Field(typeof(Storyteller), nameof(Storyteller.def)), Comps = AccessTools.Field(typeof(Storyteller), nameof(Storyteller.storytellerComps));

    static OtherMods()
    {
        var harmony = new Harmony("Sy101.Unwritten.OtherMods");
        var readers = Found("the rules of other storytellers", StorytellerReaders);
        var raids = Found("the raids of other mods", RaidPoints);
        foreach (var method in readers) Patch(method, () => harmony.Patch(method, transpiler: new HarmonyMethod(typeof(OtherMods), nameof(SeeBackup))));
        foreach (var method in raids) Patch(method, () => harmony.Patch(method, postfix: new HarmonyMethod(typeof(OtherMods), nameof(LimitPoints))));
        if (Prefs.DevMode) Log.Message($"[Unwritten] Adapted {readers.Count} methods to the backup storyteller, and {raids.Count} kinds of raids.");
    }

    private static List<MethodBase> Found(string what, Func<IEnumerable<MethodBase>> search)
    {
        try { return search().ToList(); }
        catch (Exception e) { Log.Warning($"[Unwritten] Could not look for {what}. {e}"); return []; }
    }

    private static void Patch(MethodBase method, Action patch)
    {
        try { patch(); }
        catch (Exception e) { Log.Warning($"[Unwritten] {method.DeclaringType?.FullName}.{method.Name} could not be adapted, it works as if there were no Unwritten. {e.GetBaseException().Message}"); }
    }

    // ---- The rules of the backup storyteller ----

    // A storyteller can have rules of its own: code that asks who tells the story. While one of ours does, that code is told it is the backup storyteller, so its rules hold.
    // Only for the code that a storyteller of a mod brings along, and for the curves of the game. Everything else, such as the storyteller screen, sees ours.
    private static IEnumerable<MethodBase> StorytellerReaders()
    {
        var tellers = StorytellerScreen.Options.Where(def => !Catalog.FromTheGame(def)).ToList();
        if (tellers.Count == 0) return [];
        var game = typeof(Storyteller).Assembly;
        return tellers.SelectMany(def => def.modContentPack.assemblies.loadedAssemblies
                .Concat((def.modExtensions ?? []).Select(extension => extension.GetType().Assembly)).Concat(def.comps.Select(comp => comp.GetType().Assembly)))
            .Distinct().Where(assembly => assembly != game && assembly != typeof(OtherMods).Assembly).SelectMany(AccessTools.GetTypesFromAssembly)
            .Concat([typeof(StorytellerUtility), typeof(StorytellerUtilityPopulation), typeof(StoryWatcher_Adaptation)])
            .Where(type => !type.ContainsGenericParameters).SelectMany(MethodsOf).Where(method => !method.ContainsGenericParameters && ReadsStoryteller(method));
    }

    private static List<MethodInfo> MethodsOf(Type type)
    {
        try { return AccessTools.GetDeclaredMethods(type); }
        catch (Exception) { return []; } // Built on a mod that isn't there. The others still count.
    }

    // Looks for the instruction in the raw code, because taking every method of a large mod apart would take seconds.
    private static bool ReadsStoryteller(MethodInfo method)
    {
        try
        {
            if (method.GetMethodBody()?.GetILAsByteArray() is not { } code) return false;
            for (int i = 0; i + 4 < code.Length; i++)
                if (code[i] == OpCodes.Ldfld.Value && code[i + 4] is 0x04 or 0x0A && Field(method.Module, BitConverter.ToInt32(code, i + 1)) is { } field && (field == Def || field == Comps)) return true;
        }
        catch (Exception) { } // Code for a mod that isn't there. It never runs.
        return false;
    }

    private static readonly Dictionary<(Module, int), FieldInfo> fields = [];

    private static FieldInfo Field(Module module, int token)
    {
        if (fields.TryGetValue((module, token), out var field)) return field;
        try { field = module.ResolveField(token); }
        catch (Exception) { } // Not an instruction, only bytes that look like one.
        return fields[(module, token)] = field;
    }

    private static IEnumerable<CodeInstruction> SeeBackup(IEnumerable<CodeInstruction> code)
    {
        foreach (var line in code)
        {
            if (line.LoadsField(Def)) (line.opcode, line.operand) = (OpCodes.Call, AccessTools.Method(typeof(OtherMods), nameof(DefOf)));
            else if (line.LoadsField(Comps)) (line.opcode, line.operand) = (OpCodes.Call, AccessTools.Method(typeof(OtherMods), nameof(CompsOf)));
            yield return line;
        }
    }

    public static StorytellerDef DefOf(Storyteller teller) => PlaysFor(teller)?.Backup ?? teller.def;
    public static List<StorytellerComp> CompsOf(Storyteller teller) => PlaysFor(teller)?.StandIn.CompsOf(PlaysFor(teller).Backup) ?? teller.storytellerComps;

    // Those of the game have no such rules.
    private static GameMaster PlaysFor(Storyteller teller) =>
        GameMaster.Current is { Active: true } master && teller == Current.Game.storyteller && !Catalog.FromTheGame(master.Backup) ? master : null;

    // ---- How strong the AI wants an event ----

    // An event is told its strength, but some work it out for themselves from what the colony can take. For those, the colony counts for as much as the AI chose.
    private static IncidentParms asked;
    private static float points;
    public static float Share { get; private set; } = 1;

    public static IDisposable Strength(IncidentParms parms, float share)
    {
        (asked, points, Share) = (parms, parms.points, share);
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => (asked, Share) = (null, 1);
    }

    [HarmonyPatch(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultThreatPointsNow))]
    private static class PointsHook
    {
        private static void Postfix(ref float __result)
        {
            if (Share != 1) __result = Math.Clamp(__result * Share, StorytellerUtility.GlobalPointsMin(), StorytellerUtility.GlobalPointsMax);
        }
    }

    // Raids have one place where they decide on their points, and the game's own keep what they are given.
    private static IEnumerable<MethodBase> RaidPoints() => GenTypes.AllSubclasses(typeof(IncidentWorker_Raid)).Where(type => type.Assembly != typeof(Storyteller).Assembly && !type.ContainsGenericParameters)
        .Select(type => type.GetMethod("ResolveRaidPoints", AccessTools.allDeclared, [typeof(IncidentParms)])).Where(method => method is { IsAbstract: false });

    private static void LimitPoints(IncidentParms parms)
    {
        if (parms == asked && points > 0) parms.points = Math.Min(parms.points, points); // One that is meant to be small stays small.
    }
}

// The game's own tools and many mods ask the storyteller's threat timer how strong a raid should be, and fail if there is none. This one answers, but never starts anything.
// A type of its own, or the backup storyteller's real timer would count as one that ours already has.
public class StorytellerCompProperties_Silent : StorytellerCompProperties_OnOffCycle
{
    public StorytellerCompProperties_Silent() => compClass = typeof(StorytellerComp_Silent);
}

public class StorytellerComp_Silent : StorytellerComp_OnOffCycle
{
    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target) => [];
}
