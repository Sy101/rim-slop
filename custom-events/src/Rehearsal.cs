using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Unwritten;

public sealed class RehearsalRun : IDisposable
{
    private const string Prefix = "Unwritten-rehearsal-";
    private static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(30);
    private static readonly HashSet<Process> Processes = [];

    private readonly string folder = Path.Combine(Path.GetTempPath(), NameFor(Environment.ProcessId.ToString()));
    private readonly string source, title;
    private readonly int mapId;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Process process;
    private bool disposed, playing;
    private Task starting;

    public string Broken { get; private set; }
    public List<string> Problems { get; private set; } = [];
    public bool Threat { get; private set; }

    static RehearsalRun() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        lock (Processes) foreach (var process in Processes) Kill(process);
    };

    public RehearsalRun(string source, string title, int mapId) => (this.source, this.title, this.mapId) = (source, title, mapId);

    // The game ignores a save folder with a second "=" in it, and the hidden copy would then use the player's own.
    public static string Refusal(string temp) => temp.Contains('=') ? "it can't be rehearsed, because the path of the folder for temporary files contains \"=\"" : null;

    public static string NameFor(string processId) => Prefix + processId;

    // Without its graphics, the copy needs about half of what this game uses.
    public static bool EnoughMemory(out string why)
    {
        GC.Collect(0);
        var memory = GC.GetGCMemoryInfo(GCKind.Any);
        long free = memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes, needed = (long)(Environment.WorkingSet * 0.6);
        why = $"a rehearsal needs {needed >> 20} MB of free memory, and there are {free >> 20}";
        return free > needed;
    }

    public bool Poll()
    {
        if (starting == null)
        {
            if ((Broken = Refusal(folder)) != null) return true;
            if (LongEventHandler.AnyEventNowOrWaiting || GameDataSaveLoader.SavingIsTemporarilyDisabled || Colony.Home == null) return false;
            Save();
            if (Broken != null) return true;
            starting = Task.Run(Launch);
        }
        if (!starting.IsCompleted) return false;
        if (starting.IsFaulted) { Broken = "the hidden copy of the game did not start: " + Text.Clean(starting.Exception.GetBaseException().Message, 150); return true; }
        if (!playing && File.Exists(Path.Combine(folder, "report.json")))
        {
            playing = true;
            clock.Restart(); // Many mods take long to load, which is not the event's fault.
        }
        bool late = clock.Elapsed > MaxTime;
        if (!process.HasExited && !late) return false;
        Read(late);
        return true;
    }

    // Not the game's own saving, which would count as the player's save.
    private void Save()
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(Path.Combine(folder, "Saves"));
            SafeSaver.Save(Path.Combine(folder, "Saves", "autostart.rws"), "savegame", () =>
            {
                ScribeMetaHeaderUtility.WriteMetaHeader();
                var game = Current.Game;
                Scribe_Deep.Look(ref game, "game");
            });
        }
        catch (Exception e) { Broken = "the colony could not be copied: " + Text.Clean(e.Message, 150); }
    }

    public static void DeleteOld()
    {
        foreach (string old in Directory.GetDirectories(Path.GetTempPath(), Prefix + "*"))
        {
            if (!int.TryParse(Path.GetFileName(old)[Prefix.Length..], out int id)) continue;
            try { Process.GetProcessById(id).Dispose(); }
            catch (ArgumentException)
            {
                try { Directory.Delete(old, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    // Mods may keep the player's API keys anywhere in their settings, so the files of those that could go online, and files of unknown origin, are not copied.
    private static IEnumerable<string> SettingsFiles() => ((string[])["Prefs.xml", "KeyPrefs.xml", "ModsConfig.xml", "Knowledge.xml"])
        .Concat(LoadedModManager.ModHandles.Where(mod => !CanGoOnline(mod.Content)).Select(mod => GenText.SanitizeFilename($"Mod_{mod.Content.FolderName}_{mod.GetType().Name}.xml")));

    // shortcut: only sees what a mod's own code names, look into the mods it needs too once one keeps a key but leaves the sending to another.
    private static bool CanGoOnline(ModContentPack mod) => ModContentPack.GetAllFilesForModPreserveOrder(mod, "Assemblies/", extension => extension.ToLower() == ".dll").Any(dll =>
    {
        if (dll.Item2.Name == "0Harmony.dll") return false; // Many mods bring it along, and it names a network class.
        try
        {
            using var file = new PEReader(dll.Item2.OpenRead());
            var reader = file.GetMetadataReader();
            return reader.TypeReferences.Select(reader.GetTypeReference).Any(type => reader.GetString(type.Namespace) is var name
                && (name.StartsWith("System.Net") || name.StartsWith("UnityEngine.Networking") || (name == "UnityEngine" && reader.GetString(type.Name) == "WWW")));
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException) { return true; }
    });

    private void Launch()
    {
        File.WriteAllText(Path.Combine(folder, "event.cs"), source);
        File.WriteAllText(Path.Combine(folder, "title.txt"), title);
        File.WriteAllText(Path.Combine(folder, "map.txt"), mapId.ToString());
        string config = Path.Combine(folder, "Config"), own = GenFilePaths.ConfigFolderPath;
        Directory.CreateDirectory(config);
        foreach (var file in SettingsFiles().Select(name => new FileInfo(Path.Combine(own, name))).Where(file => file.Exists && file.Length < 5_000_000)) file.CopyTo(Path.Combine(config, file.Name), true);
        // In dev mode the game loads "autostart" by itself.
        string prefs = Path.Combine(config, "Prefs.xml");
        string text = File.Exists(prefs) ? Regex.Replace(File.ReadAllText(prefs), "<devMode>.*?</devMode>", "") : "<PrefsData></PrefsData>";
        File.WriteAllText(prefs, text.Replace("</PrefsData>", "<devMode>True</devMode></PrefsData>"));

        var start = new ProcessStartInfo(Environment.ProcessPath)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath),
            RedirectStandardOutput = true, RedirectStandardError = true, // Otherwise it opens a console window.
        };
        foreach (string argument in (string[])["-headless", "-NoFileLog", "-NoCrashDialog", "-unwrittenrehearse", "-savedatafolder=" + folder]) start.ArgumentList.Add(argument);
        start.Environment["UNWRITTEN_PARENT"] = Environment.ProcessId.ToString();
        lock (Processes)
        {
            if (disposed) return;
            process = Process.Start(start);
            Processes.Add(process);
        }
        var log = new StreamWriter(Path.Combine(folder, "log.txt")) { AutoFlush = true };
        void Write(object _, DataReceivedEventArgs line)
        {
            try { lock (log) log.WriteLine(line.Data); }
            catch (Exception) { }
        }
        process.OutputDataReceived += Write;
        process.ErrorDataReceived += Write;
        process.Exited += (_, _) => { lock (log) log.Dispose(); };
        process.EnableRaisingEvents = true;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception) { }
    }

    private void Read(bool late)
    {
        string file = Path.Combine(folder, "report.json");
        var report = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null;
        string stage = report == null ? "" : Json.Str(report, "stage");
        Threat = report != null && Json.Bool(report, "threat");
        if (report != null) Log.Message($"[Unwritten] Rehearsal of \"{title}\" took {clock.Elapsed.TotalSeconds:0} s:\n{Json.Str(report, "story")}");
        if (report?["problems"] is JsonArray problems) Problems = problems.Select(problem => (string)problem).ToList();
        if (stage == "done" || Problems.Count > 0) return;
        if (stage is "" or "before" or "slow") Broken = "the hidden copy of the game did not work" + (late || stage == "slow" ? " in time" : "");
        else Problems.Add($"the game {(late ? "hung" : "crashed")} {stage}");
    }

    public void Dispose()
    {
        lock (Processes)
        {
            disposed = true;
            if (process == null) return;
            Kill(process);
            Processes.Remove(process);
        }
        process.WaitForExit(3000);
        try { if (!Prefs.DevMode) Directory.Delete(folder, true); }
        catch (Exception) { }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(GenScene), nameof(GenScene.GoToMainMenu))]
public static class LeavingTheGame
{
    public static void Prefix()
    {
        if (Rehearsal.On) Process.GetCurrentProcess().Kill(); // The game goes there when it can't load a colony.
        Workshop.Current?.Stop();
    }
}

// Hives, tunnels and the like bring their enemies long after the event placed them.
[HarmonyPatch(typeof(Thing), nameof(Thing.DoTick))]
public static class LateArrivals
{
    public static bool Prepare() => Rehearsal.On;
    public static void Prefix(Thing __instance, out int __state) => __state = Rehearsal.IsOwn(__instance) ? Rehearsal.NextThing : -1;
    public static void Postfix(int __state) { if (__state >= 0) Rehearsal.Claim(__state); }
}

public static class Rehearsal
{
    private const int WarmUpTicks = 6 * GenDate.TicksPerHour;
    private const double MaxMinutes = 20;

    public static readonly bool On = GenCommandLine.CommandLineArgPassed("unwrittenrehearse");

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly HashSet<string> KnownErrors = [];
    private static readonly HashSet<string> Problems = [];
    private static readonly List<string> Story = [];
    private static IEnumerator<int> script;
    private static string stage = "";
    private static bool threat;

    private static readonly AccessTools.FieldRef<UniqueIDsManager, int> NextThingId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextThingID");
    private static readonly HashSet<int> LoggedOnce = (HashSet<int>)AccessTools.Field(typeof(Log), "usedKeys").GetValue(null);

    private static readonly Stopwatch Pace = new();
    private static int mapId;
    private static HashSet<int> own = []; // Only what the event made or turned is judged: raids, hives and quests come by themselves too.
    private static Dictionary<int, (string name, float worth)> enemies = [];
    private static readonly Dictionary<string, (HashSet<int> own, Dictionary<int, (string name, float worth)> enemies)> Saved = [];
    private static float gifts;
    private static float limit; // The most that Points has been: it falls as soon as the enemies hurt someone.
    private static readonly Dictionary<int, Dictionary<string, string>> memories = [];

    private static string InFolder(string name) => Path.Combine(GenFilePaths.SaveDataFolderPath, name);
    private static Workshop Workshop => Workshop.Current;

    public static bool InOwnFolder(string folder, string parent) => int.TryParse(parent, out _) && Path.GetFileName(folder) == RehearsalRun.NameFor(parent);

    public static void Watchdog()
    {
        string id = Environment.GetEnvironmentVariable("UNWRITTEN_PARENT");
        if (!InOwnFolder(GenFilePaths.SaveDataFolderPath, id)) Process.GetCurrentProcess().Kill(); // It would play with the player's own saves.
        int parent = int.Parse(id);
        new Thread(() =>
        {
            while (Clock.Elapsed.TotalMinutes < 35)
            {
                try { if (Process.GetProcessById(parent).HasExited) break; }
                catch (ArgumentException) { break; }
                Thread.Sleep(3000);
            }
            Process.GetCurrentProcess().Kill();
        }) { IsBackground = true }.Start();
    }

    public static void Update()
    {
        LongEventHandler.SetCurrentEventText(""); // Work with a text waits until the text was drawn. Without a window that is never.
        if (LongEventHandler.AnyEventNowOrWaiting || Find.CurrentMap == null) return;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        script ??= Script().GetEnumerator();
        bool more = false;
        try { more = script.MoveNext(); }
        catch (Exception e) { Problems.Add($"{stage}: {Text.Clean(e.ToString(), 400)}"); }
        if (more && Problems.Count == 0) return;
        Stage("done");
        Process.GetCurrentProcess().Kill(); // Mods may ask questions on a normal way out.
    }

    private static void Stage(string now)
    {
        stage = now;
        File.WriteAllText(InFolder("report.json"), new JsonObject { ["stage"] = now, ["threat"] = threat, ["story"] = string.Join("\n", Story), ["problems"] = new JsonArray([.. Problems.Select(problem => (JsonNode)problem)]) }.ToJsonString());
    }

    private static IEnumerable<int> Script()
    {
        Stage("before");
        Clock.Restart();
        DebugSettings.enableStoryteller = false; // Raids and allies that come by themselves would get in the event's way.
        // So would the man in black, who comes through the queue. Also out of the def, because every load builds the storyteller anew.
        Find.Storyteller.storytellerComps.RemoveAll(comp => comp is StorytellerComp_Triggered);
        Find.Storyteller.def.comps.RemoveAll(comp => comp is StorytellerCompProperties_Triggered);
        string source = File.ReadAllText(InFolder("event.cs")), code = EventBuilder.Fingerprint(source), title = File.ReadAllText(InFolder("title.txt"));
        var built = EventBuilder.Build(source).Result;
        Problems.UnionWith(built.Problems);
        if (built.Broken != null) Problems.Add(built.Broken);
        if (Problems.Count > 0) yield break;
        Workshop.Clear();
        Pace.Restart();
        foreach (int _ in Ticks(WarmUpTicks)) yield return 0;
        double normalSpeed = Pace.Elapsed.TotalMilliseconds / WarmUpTicks;
        Save("without");
        NewErrors();

        Stage("when it began");
        var map = Colony.HomeOf(int.Parse(File.ReadAllText(InFolder("map.txt"))));
        mapId = map.uniqueID;
        int id = Workshop.Start(code, title, map).id;
        foreach (int _ in Hour()) yield return 0;

        Stage("when it was saved and loaded while it was going on");
        foreach (int _ in SaveAndLoad("middle")) yield return 0;
        Stage("while it went on");
        int passed = 1;
        Pace.Restart();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0)
            {
                foreach (int _ in Load("middle")) yield return 0;
                passed = 1;
                Pace.Restart();
            }
            for (; Question(id) == null && Workshop.Running.Count > 0 && Clock.Elapsed.TotalMinutes < MaxMinutes; passed++) foreach (int _ in Hour()) yield return 0;
            if (Question(id) == null && Workshop.Running.Count > 0) TooSlow();
            Story.Add($"try {attempt + 1}: {(Question(id) is { } asked ? "asked \"" + asked.title + "\"" : "ended")} after {passed} hours. {WhatHappened(id)}");
            if (Question(id) != null || !source.Contains("Ask(")) break;
            if (attempt == 2) Problems.Add($"the question in Ask never came in three tries, so nothing after it could be tested. {Story[^1]}");
        }
        if (Problems.Count > 0) yield break;
        CheckSpeed(passed - 1, normalSpeed, "");
        if (Question(id) != null) foreach (int _ in SaveAndLoad("question")) yield return 0;

        List<string> options = Question(id) is { } open ? [.. open.options, ""] : [null];
        for (int i = 0; i < options.Count; i++)
        {
            string answer = options[i] == null ? "" : options[i] == "" ? " after no answer" : $" after the answer \"{options[i]}\"";
            if (i > 0) foreach (int _ in Load("question")) yield return 0;
            Stage("while it went on" + answer);
            if (options[i] != null) Pick(id, options[i]);
            Pace.Restart();
            int hours = 0, most = RunningEvent.MaxDays * 24 - passed + 8;
            for (int rest = 0; hours < most && rest < 6 && Clock.Elapsed.TotalMinutes < MaxMinutes; hours++)
            {
                foreach (int _ in Hour()) yield return 0;
                if (Question(id) is { } next && Rand.Chance(0.3f)) Pick(id, next.options.RandomElementWithFallback(""));
                if (Workshop.Running.Count == 0) rest++;
            }
            if (Clock.Elapsed.TotalMinutes >= MaxMinutes && (Workshop.Running.Count > 0 || i < options.Count - 1)) TooSlow();
            CheckSpeed(hours, normalSpeed, answer);
            Story.Add($"over{answer}, {hours} hours later. Enemies {enemies.Values.Sum(enemy => enemy.worth):0} points. {WhatHappened(id)}");
            Stage("when it was saved and loaded afterwards" + answer);
            foreach (int _ in SaveAndLoad("end")) yield return 0;
        }
    }

    private static void TooSlow()
    {
        Stage("slow");
        Process.GetCurrentProcess().Kill();
    }

    private static void CheckSpeed(int hours, double normal, string answer)
    {
        double speed = Pace.Elapsed.TotalMilliseconds / Math.Max(1, hours * GenDate.TicksPerHour);
        if (hours >= 6 && speed > normal * 3 + 5) Problems.Add($"the game became much slower{answer}: {speed:0.0} instead of {normal:0.0} ms per tick");
    }

    private static string WhatHappened(int id)
    {
        var letters = Find.Archive.ArchivablesListForReading.OfType<Letter>().TakeLast(5).Select(letter => Text.Clean(letter.Label.Resolve(), 50));
        var kept = (memories.TryGetValue(id, out var memory) ? memory : []).Where(pair => pair.Key.StartsWith("thing ") && pair.Value != "").Select(pair =>
        {
            var pawn = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(pawn => pawn.thingIDNumber.ToString() == pair.Value);
            string state = pawn == null ? Find.Maps.Any(map => map.listerThings.AllThings.Any(thing => thing.thingIDNumber.ToString() == pair.Value)) ? "still there" : "gone"
                : pawn.Dead ? "dead" + (pawn.health.hediffSet.hediffs.Count > 0 ? ", had " + string.Join(", ", pawn.health.hediffSet.hediffs.Where(hediff => hediff.def.isBad || hediff.Visible).Select(hediff => Text.Clean(hediff.Label, 30)).Distinct().Take(6)) : "")
                : !pawn.Spawned ? "has left the map" : pawn.Downed ? "on the map, downed" : "on the map";
            return $"\"{pair.Key[6..]}\" is {state}";
        });
        return $"Last letters: {string.Join(", ", letters)}. {string.Join(". ", kept)}";
    }

    private static ChoiceLetter_Custom Question(int id) => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>().FirstOrDefault(letter => letter.run == id);

    private static void Pick(int id, string option)
    {
        var letter = Question(id);
        if (letter == null) return;
        if (option != "") letter.Pick(option);
        else Find.LetterStack.RemoveLetter(letter);
    }

    private static IEnumerable<int> Ticks(int count)
    {
        while (count > 0)
        {
            var clock = Stopwatch.StartNew();
            while (count-- > 0 && clock.ElapsedMilliseconds < 200 && !LongEventHandler.AnyEventNowOrWaiting) Find.TickManager.DoSingleTick();
            yield return 0;
        }
    }

    private static IEnumerable<int> Hour()
    {
        foreach (int _ in Ticks(GenDate.TicksPerHour)) yield return 0;
        var wrong = new List<string>();
        if (Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>().Any(letter => Workshop.Running.All(run => run.id != letter.run)))
            wrong.Add($"{stage}, the event ended while its question was still open, so the answer would do nothing");
        if (Place is { } map)
        {
            CountEnemies();
            float worth = enemies.Values.Sum(enemy => enemy.worth), normal = StorytellerUtility.DefaultThreatPointsNow(map);
            threat |= worth > normal * 0.5f;
            if (worth > limit * 1.15f + 30) wrong.Add($"{stage}, too strong: its enemies cost {worth:0} points together, and Points is {limit:0} here: {string.Join(", ", enemies.Values.Select(enemy => $"{enemy.name} {enemy.worth:0}").Take(15))}");
            if (gifts > Steps.GiftLimit(map) * 1.2f) wrong.Add($"{stage}, too generous: it gave things worth {gifts:0} silver within an hour, the limit is {Steps.GiftLimit(map):0}");
            gifts = 0;
        }
        foreach (int _ in CheckErrors()) yield return 0;
        Problems.UnionWith(wrong); // Not before: a problem ends the rehearsal at the next pause, and the errors would be missing.
    }

    public static int NextThing => NextThingId(Find.UniqueIDsManager);
    public static bool IsOwn(Thing thing) => own.Contains(thing.thingIDNumber);

    public static void Claim(int first)
    {
        int next = NextThing;
        if (next == first) return;
        own.UnionWith(Enumerable.Range(first, next - first));
        CountEnemies(); // At once: a raid can be beaten within the hour.
    }

    private static void CountEnemies()
    {
        if (Place is not { } map) return;
        foreach (var pawn in map.mapPawns.AllPawns) if (IsOwn(pawn) && IsEnemy(pawn))
            enemies.TryAdd(pawn.thingIDNumber, ($"{pawn.kindDef.defName} of {pawn.Faction?.Name ?? "nobody"}{(pawn.InMentalState ? " in " + pawn.MentalStateDef.defName : "")}", pawn.kindDef.combatPower * (pawn.genes?.Xenotype?.combatPowerFactor ?? 1)));
    }

    private static Map Place => Find.Maps.Find(map => map.uniqueID == mapId);

    // A wild animal that hunts counts as hostile too, but no event sent it.
    private static bool IsEnemy(Pawn pawn) => pawn.HostileTo(Faction.OfPlayer) && !pawn.IsPrisonerOfColony && (pawn.Faction != null || pawn.InMentalState);

    private static float Items(Map map)
    {
        map.wealthWatcher.ForceRecount(true);
        return map.wealthWatcher.WealthItems + Find.WorldObjects.Caravans.Where(caravan => caravan.IsPlayerControlled).Sum(caravan => caravan.PawnsListForReading.Sum(WealthWatcher.GetEquipmentApparelAndInventoryWealth));
    }

    public static string Watch(RunningEvent run, Action<StoryEvent> part)
    {
        int Alive() => PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.Count;
        var map = run.Map;
        int alive = Alive();
        limit = Math.Max(limit, run.Points);
        float items = Items(map), buildings = map.wealthWatcher.WealthBuildings;
        int first = NextThing;
        var calm = map.mapPawns.AllPawnsSpawned.Where(pawn => !IsEnemy(pawn)).ToList();
        string problem = run.Call(part);
        own.UnionWith(calm.Where(IsEnemy).Select(pawn => pawn.thingIDNumber));
        Claim(first);
        CountEnemies();
        gifts += Items(map) - items;
        memories[run.id] = run.memory;
        if (problem != null) Problems.Add($"{stage}: {problem}");
        if (Alive() < alive) Problems.Add($"{stage}, it killed or removed {alive - Alive()} colonists directly");
        if (map.wealthWatcher.WealthBuildings < buildings * 0.85f) Problems.Add($"{stage}, it destroyed a large part of the colony's buildings directly");
        return problem;
    }

    private static IEnumerable<int> SaveAndLoad(string name)
    {
        Save(name);
        foreach (int _ in Load(name)) yield return 0;
        foreach (int _ in CheckErrors()) yield return 0;
    }

    private static void Save(string name)
    {
        GameDataSaveLoader.SaveGame(name);
        Saved[name] = ([.. own], new(enemies));
    }

    private static IEnumerable<int> Load(string name)
    {
        GameDataSaveLoader.LoadGame(name);
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        (own, enemies) = ([.. Saved[name].own], new(Saved[name].enemies));
    }

    // Other mods have errors of their own. So the same time is played without the event, and only what doesn't show up there is its fault.
    private static IEnumerable<int> CheckErrors()
    {
        var found = NewErrors();
        if (found.Count == 0) yield break;
        string was = stage;
        int until = Find.TickManager.TicksGame + GenDate.TicksPerDay; // Chance falls differently each time, so theirs may come later.
        Pace.Stop();
        Save("with");
        found.AddRange(NewErrors());
        Stage("before"); // The event is not to blame for a crash here.
        foreach (int _ in Load("without")) yield return 0;
        KnownErrors.ExceptWith(found.Select(Kind));
        LoggedOnce.Clear();
        foreach (int _ in Ticks(until - Find.TickManager.TicksGame)) yield return 0;
        Save("without"); // The next time goes on from here.
        NewErrors();
        Stage(was);
        found.RemoveAll(error => KnownErrors.Contains(Kind(error)));
        Problems.UnionWith(found.Take(5).Select(error => $"{stage}, the game reported an error: {Text.Clean(error, 500)}"));
        if (found.Count > 0) yield break;
        foreach (int _ in Load("with")) yield return 0;
        Pace.Start();
    }

    private static string Kind(string error) => Regex.Replace(error.Split('\n')[0], @"\d+", "#");

    private static List<string> NewErrors()
    {
        var found = Log.Messages.Where(message => message.type == LogMessageType.Error).Select(message => message.text).Where(text => KnownErrors.Add(Kind(text))).ToList();
        Log.Clear();
        Log.ResetMessageCount();
        return found;
    }
}
