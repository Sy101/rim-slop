using System.Collections.Generic;
using System.Linq;

namespace Unwritten;

// Before adding a type, read its members: none may reach files, the internet or other programs, take a System.Type or run code by name.
public static class Allowed
{
    private const string Game = """
        Verse: Thing ThingWithComps Entity Pawn Building Corpse Map IntVec3 IntVec3Utility IntVec2 Rot4 CellRect LocalTargetInfo TargetInfo LookTargets Rand GenSpawn GenPlace GenExplosion GenRadial GenAdj
         GenGrid GridsUtility GenCollection ThingMaker PawnGenerator PawnGenerationRequest HediffMaker Hediff HediffWithComps HediffSet Hediff_Injury Pawn_HealthTracker HealthUtility DamageInfo DamageWorker/DamageResult
         MapPawns ListerThings ListerBuildings ThingOwner ThingOwner`1 RoofGrid TerrainGrid FogGrid EdificeGrid ThingGrid CellFinder CellFinderLoose Reachability ReachabilityUtility TraverseParms BodyPartRecord
         Pawn_InventoryTracker Pawn_EquipmentTracker Pawn_CarryTracker Pawn_AgeTracker Name NameTriple NameSingle MapTemperature Find TickManager TaggedString
         Def BuildableDef ThingDef PawnKindDef HediffDef DamageDef TerrainDef BodyPartDef BodyDef RaceProperties GameConditionDef WeatherDef MentalStateDef
        Verse.AI: Pawn_MindState MentalStateHandler MentalState
        Verse.AI.Group: Lord LordJob LordMaker LordManager LordUtility LordJob_DefendPoint LordJob_ExitMapBest LordJob_ExitMapNear LordJob_Travel LordJob_TravelAndExit
        RimWorld: RCellFinder DropCellFinder DropPodUtility SkyfallerMaker RestUtility LordJob_AssaultColony LordJob_AssistColony LordJob_VisitColony LordJob_DefendBase LordJob_Steal LordJob_Kidnap
         LordJob_WaitForDurationThenExit LordJob_StageThenAttack Faction FactionManager FactionUtility IncidentParms IncidentWorker StorytellerUtility PawnGroupMakerUtility PawnGroupMakerParms PawnsArrivalModeWorker
         GameCondition GameConditionMaker GameConditionManager WeatherManager Thought Thought_Memory ThoughtHandler MemoryThoughtHandler ThoughtMaker Need Need_Mood Need_Food Need_Rest Pawn_NeedsTracker
         Pawn_SkillTracker SkillRecord Pawn_StoryTracker TraitSet Trait Pawn_RelationsTracker DirectPawnRelation Pawn_GuestTracker Pawn_ApparelTracker Pawn_InteractionsTracker Filth FilthMaker
         FireUtility Fire StatExtension GenDate GenLocalDate RecruitUtility Plant CompPowerBattery CompBreakdownable CompRefuelable CompRottable CompQuality CompForbiddable ForbidUtility PawnUtility
         InspirationHandler WealthWatcher GenHostility FactionDef IncidentDef BuildingProperties InspirationDef ThoughtDef StatDef TraitDef SkillDef NeedDef PawnsArrivalModeDef RaidStrategyDef PawnGroupKindDef
         ThingDefOf PawnKindDefOf HediffDefOf DamageDefOf FactionDefOf IncidentDefOf GameConditionDefOf ThoughtDefOf StatDefOf SkillDefOf TraitDefOf PawnsArrivalModeDefOf RaidStrategyDefOf PawnGroupKindDefOf
         TerrainDefOf MentalStateDefOf InspirationDefOf PawnRelationDefOf JobDefOf BodyPartDefOf WeatherDefOf FleckDefOf NeedDefOf
        """;

    private const string Basics = """
        Unwritten: StoryEvent Guard.Tick
        Verse: CellRect/Enumerator GenList.Shuffle ThingCompUtility.TryGetComp
        UnityEngine: Color Vector2 Vector3 Mathf
        System: Object String Char Boolean Byte Int32 Int64 UInt32 Single Double Math MathF Nullable`1 Array IDisposable.Dispose Random IComparable`1 IEquatable`1
         Func`1 Func`2 Func`3 Func`4 Func`5 Action Action`1 Action`2 Action`3 Action`4 Predicate`1 Comparison`1 ReadOnlySpan`1..ctor NotSupportedException..ctor InvalidOperationException..ctor
         ValueTuple`1 ValueTuple`2 ValueTuple`3 ValueTuple`4 ValueTuple`5 Index Range Environment.get_CurrentManagedThreadId ParamArrayAttribute Convert.ToInt32
        System.Globalization: CultureInfo.get_InvariantCulture
        System.Collections: IEnumerable IEnumerator
        System.Collections.Generic: List`1 List`1/Enumerator Dictionary`2 Dictionary`2/Enumerator Dictionary`2/KeyCollection Dictionary`2/KeyCollection/Enumerator Dictionary`2/ValueCollection Dictionary`2/ValueCollection/Enumerator
         HashSet`1 HashSet`1/Enumerator Queue`1 Queue`1/Enumerator Stack`1 Stack`1/Enumerator KeyValuePair`2 IEnumerable`1 IEnumerator`1 ICollection`1 IList`1 IDictionary`2 ISet`1 IReadOnlyList`1 IReadOnlyCollection`1
         IReadOnlyDictionary`2 EqualityComparer`1 Comparer`1 CollectionExtensions
        System.Linq: Enumerable IGrouping`2 IOrderedEnumerable`1
        System.Text: StringBuilder StringBuilder/AppendInterpolatedStringHandler
        System.Runtime.CompilerServices: DefaultInterpolatedStringHandler CompilerGeneratedAttribute IteratorStateMachineAttribute CompilationRelaxationsAttribute RuntimeCompatibilityAttribute RefSafetyRulesAttribute
         IsReadOnlyAttribute ExtensionAttribute TupleElementNamesAttribute NullableAttribute NullableContextAttribute RuntimeHelpers.InitializeArray RuntimeHelpers.GetSubArray SwitchExpressionException..ctor
        System.Diagnostics: DebuggableAttribute DebuggerHiddenAttribute DebuggerBrowsableAttribute
        """;

    // Reflection, and what only the game itself should call. * is any type.
    private const string Refused = """
        -System.Object.GetType -System.Object.MemberwiseClone -System.Array.CreateInstance -System.Array.CreateInstanceFromArrayType
        -Verse.Map..ctor
        -*.ExposeData -*.PostExposeData -*.PostLoad -*.ResolveReferences -*.ClearCachedData -*.FinalizeLoading -*.FinalizeInit -*.ConstructComponents -*.InitializeComps
        -Verse.Map.Dispose -Verse.TickManager.DoSingleTick -Verse.TickManager.DebugSetTicksGame -Verse.TickManager.TickManagerUpdate -Verse.Rand.PopState -Verse.Rand.PushState -Verse.Rand.set_Seed
        -RimWorld.StatExtension.SetStatBaseValue -RimWorld.FactionManager.Remove -RimWorld.FactionManager.Add -RimWorld.FactionUtility.ResetAllFactionRelations
        -Verse.ListerThings.Add -Verse.ListerThings.Remove -Verse.ListerThings.Clear -Verse.ListerBuildings.Add -Verse.ListerBuildings.Remove -Verse.MapPawns.RegisterPawn -Verse.MapPawns.DeRegisterPawn
        -Verse.ThingGrid.Register -Verse.ThingGrid.Deregister -Verse.EdificeGrid.Register -Verse.EdificeGrid.DeRegister
        """;

    public static readonly HashSet<string> Names = [.. Read(Game), .. Read(Basics), .. Refused.Split((char[])[' ', '\n', '\r'], System.StringSplitOptions.RemoveEmptyEntries)];

    public static readonly List<string> GameTypes = Read(Game).ToList();

    private static IEnumerable<string> Read(string list)
    {
        string space = "";
        foreach (string word in list.Split((char[])[' ', '\n', '\r'], System.StringSplitOptions.RemoveEmptyEntries))
            if (word[^1] == ':') space = word[..^1] + ".";
            else yield return space + word;
    }
}
