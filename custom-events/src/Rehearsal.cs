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

// Starts a second, hidden copy of the game with a copy of the colony, and waits for its verdict on one custom event.
public sealed class RehearsalRun : IDisposable
{
    private const string Prefix = "Unwritten-rehearsal-";
    private static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(30);
    private static readonly HashSet<Process> Processes = [];

    private readonly string folder = Path.Combine(Path.GetTempPath(), Prefix + Environment.ProcessId);
    private readonly string source, title;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Process process;
    private bool disposed;
    private Task starting;

    public string Broken { get; private set; } // The rehearsal itself did not work. Says nothing about the event.
    public List<string> Problems { get; private set; } = [];
    public bool Threat { get; private set; }

    static RehearsalRun() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        lock (Processes) foreach (var process in Processes) Kill(process);
    };

    public RehearsalRun(string source, string title) => (this.source, this.title) = (source, title);

    // Without its graphics, the copy needs about half of what this game uses.
    public static bool EnoughMemory(out string why)
    {
        GC.Collect(0); // So that the numbers are fresh.
        var memory = GC.GetGCMemoryInfo(GCKind.Any);
        long free = memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes, needed = (long)(Environment.WorkingSet * 0.6);
        why = $"a rehearsal needs {needed >> 20} MB of free memory, and there are {free >> 20}";
        return free > needed;
    }

    public bool Poll()
    {
        if (starting == null)
        {
            if (LongEventHandler.AnyEventNowOrWaiting || GameDataSaveLoader.SavingIsTemporarilyDisabled || Colony.Home == null) return false;
            Save();
            if (Broken != null) return true;
            starting = Task.Run(Launch);
        }
        if (!starting.IsCompleted) return false;
        if (starting.IsFaulted) { Broken = "the hidden copy of the game did not start: " + Text.Clean(starting.Exception.GetBaseException().Message, 150); return true; }
        bool late = clock.Elapsed > MaxTime;
        if (!process.HasExited && !late) return false;
        Read(late);
        return true;
    }

    // Like the game's own saving, but it doesn't count as the player's save.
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

    // Folders of games that were closed in the middle of a rehearsal. In the background, when the mod loads.
    public static void DeleteOld()
    {
        foreach (string old in Directory.GetDirectories(Path.GetTempPath(), Prefix + "*"))
        {
            if (!int.TryParse(Path.GetFileName(old)[Prefix.Length..], out int id)) continue;
            try { Process.GetProcessById(id).Dispose(); }
            catch (ArgumentException) // That game is gone.
            {
                try { Directory.Delete(old, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Next time.
            }
        }
    }

    // Mods that use a paid service, ours too, keep the player's key for it in their settings, and nothing shows reliably which part that is.
    // So the settings of every mod that could go online stay behind, and so does every file of which we don't know whose it is. In the copy those mods have their defaults.
    private static IEnumerable<string> SettingsFiles() => ((string[])["Prefs.xml", "KeyPrefs.xml", "ModsConfig.xml", "Knowledge.xml"])
        .Concat(LoadedModManager.ModHandles.Where(mod => !CanGoOnline(mod.Content)).Select(mod => GenText.SanitizeFilename($"Mod_{mod.Content.FolderName}_{mod.GetType().Name}.xml"))); // The game's own name for it.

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
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException) { return true; } // Not .NET, so nobody knows.
    });

    private void Launch()
    {
        File.WriteAllText(Path.Combine(folder, "event.cs"), source);
        File.WriteAllText(Path.Combine(folder, "title.txt"), title);
        // The same mods as in the player's game, with their settings.
        string config = Path.Combine(folder, "Config"), own = GenFilePaths.ConfigFolderPath;
        Directory.CreateDirectory(config);
        foreach (var file in SettingsFiles().Select(name => new FileInfo(Path.Combine(own, name))).Where(file => file.Exists && file.Length < 5_000_000)) file.CopyTo(Path.Combine(config, file.Name), true);
        // With this the game loads "autostart" by itself.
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
            catch (Exception) { } // The folder is already being cleaned up.
        }
        process.OutputDataReceived += Write;
        process.ErrorDataReceived += Write;
        process.Exited += (_, _) => { lock (log) log.Dispose(); };
        process.EnableRaisingEvents = true;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } // The player's own game comes first.
        catch (Exception) { } // Not allowed, or already gone.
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
        try { if (!Prefs.DevMode) Directory.Delete(folder, true); } // Developers can look at what happened.
        catch (Exception) { } // Something still holds a file. The next rehearsal cleans up.
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception) { } // Already gone.
    }
}

// Back in the main menu, nobody waits for the verdict any more.
[HarmonyPatch(typeof(GenScene), nameof(GenScene.GoToMainMenu))]
public static class LeavingTheGame
{
    public static void Prefix() => Workshop.Current?.Stop();
}

// The other side: this runs inside the hidden copy. Plays the event through and writes down everything that goes wrong.
public static class Rehearsal
{
    private const int WarmUpTicks = 6 * GenDate.TicksPerHour;
    private const double MaxMinutes = 20;

    public static readonly bool On = GenCommandLine.CommandLineArgPassed("unwrittenrehearse");

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly HashSet<string> KnownErrors = [];
    private static readonly HashSet<string> Problems = [];
    private static readonly List<string> Story = []; // What happened, for the log.
    private static IEnumerator<int> script;
    private static string stage = "";
    private static bool threat;

    private static int mapId;
    private static HashSet<int> strangers; // Everyone who was already here.
    private static readonly Dictionary<int, float> Enemies = []; // What each enemy that came since is worth.
    private static readonly Dictionary<int, string> EnemyNames = [];
    private static float items;
    private static float limit; // The most that Points has been. It falls as soon as the enemies hurt someone, which doesn't make them too strong afterwards.
    private static readonly Dictionary<int, Dictionary<string, string>> memories = []; // Still there after an event has ended.

    private static string InFolder(string name) => Path.Combine(GenFilePaths.SaveDataFolderPath, name);
    private static Workshop Workshop => Workshop.Current;

    // Called once, when the mod loads. Never outlives the player's game, not even if this copy hangs.
    public static void Watchdog()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("UNWRITTEN_PARENT"), out int parent)) return;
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

    // Every frame.
    public static void Update()
    {
        LongEventHandler.SetCurrentEventText(""); // Work with a text, such as the daily autosave, waits until the text was drawn. Without a window that is never.
        if (LongEventHandler.AnyEventNowOrWaiting || Find.CurrentMap == null) return;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; // The script moves time itself.
        script ??= Script().GetEnumerator();
        bool more = false;
        try { more = script.MoveNext(); }
        catch (Exception e) { Problems.Add($"{stage}: {Text.Clean(e.ToString(), 400)}"); }
        if (more && Problems.Count == 0) return;
        Stage("done");
        Process.GetCurrentProcess().Kill(); // Nothing here is worth saving, and mods may ask questions on the way out.
    }

    private static void Stage(string now)
    {
        stage = now;
        File.WriteAllText(InFolder("report.json"), new JsonObject { ["stage"] = now, ["threat"] = threat, ["story"] = string.Join("\n", Story), ["problems"] = new JsonArray([.. Problems.Select(problem => (JsonNode)problem)]) }.ToJsonString());
    }

    private static IEnumerable<int> Script()
    {
        Stage("before");
        DebugSettings.enableStoryteller = false; // Raids and allies that come by themselves would count as the event's.
        // Nor may the man in black, who comes through the queue. Also out of the def, because every load builds the storyteller anew.
        Find.Storyteller.storytellerComps.RemoveAll(comp => comp is StorytellerComp_Triggered);
        Find.Storyteller.def.comps.RemoveAll(comp => comp is StorytellerCompProperties_Triggered);
        string source = File.ReadAllText(InFolder("event.cs")), code = EventBuilder.Fingerprint(source), title = File.ReadAllText(InFolder("title.txt"));
        var built = EventBuilder.Build(source).Result;
        Problems.UnionWith(built.Problems);
        if (built.Broken != null) Problems.Add(built.Broken);
        if (Problems.Count > 0) yield break;
        Workshop.Clear();
        // Mods have errors of their own. What shows up without the event is not its fault.
        var clock = Stopwatch.StartNew();
        foreach (int _ in Ticks(WarmUpTicks)) yield return 0;
        double normalSpeed = clock.Elapsed.TotalMilliseconds / WarmUpTicks;
        NewErrors();

        Stage("when it began");
        var map = Colony.Home;
        strangers = map.mapPawns.AllPawnsSpawned.Select(pawn => pawn.thingIDNumber).ToHashSet();
        mapId = map.uniqueID;
        items = Items(map);
        int id = Workshop.Start(code, title, map).id;
        foreach (int _ in Hour()) yield return 0;

        Stage("when it was saved and loaded while it was going on");
        foreach (int _ in SaveAndLoad("middle")) yield return 0;
        Stage("while it went on");
        int passed = 1;
        clock.Restart();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            // A question can depend on chance, so it gets more than one try to come up.
            if (attempt > 0)
            {
                foreach (int _ in Load("middle")) yield return 0;
                Enemies.Clear();
                passed = 1;
                clock.Restart();
            }
            for (; Question(id) == null && Workshop.Running.Count > 0 && Clock.Elapsed.TotalMinutes < MaxMinutes; passed++) foreach (int _ in Hour()) yield return 0;
            Story.Add($"try {attempt + 1}: {(Question(id) is { } asked ? "asked \"" + asked.title + "\"" : "ended")} after {passed} hours. {WhatHappened(id)}");
            if (Question(id) != null || !source.Contains("Ask(")) break;
            if (attempt == 2) Problems.Add($"the question in Ask never came in three tries, so nothing after it could be tested. {Story[^1]}");
        }
        if (Problems.Count > 0) yield break;
        CheckSpeed(clock, passed - 1, normalSpeed, "");
        var before = Enemies.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (Question(id) != null) foreach (int _ in SaveAndLoad("question")) yield return 0;

        // Every option of an open question gets its own try, and so does not answering.
        List<string> options = Question(id) is { } open ? [.. open.options, ""] : [null];
        for (int i = 0; i < options.Count; i++)
        {
            string answer = options[i] == null ? "" : options[i] == "" ? " after no answer" : $" after the answer \"{options[i]}\"";
            if (i > 0)
            {
                foreach (int _ in Load("question")) yield return 0;
                Enemies.Clear();
                foreach (var pair in before) Enemies.Add(pair.Key, pair.Value);
            }
            Stage("while it went on" + answer);
            if (options[i] != null) Pick(id, options[i]);
            clock.Restart();
            int hours = 0, most = RunningEvent.MaxDays * 24 - passed + 8;
            for (int rest = 0; hours < most && rest < 6 && Clock.Elapsed.TotalMinutes < MaxMinutes; hours++)
            {
                foreach (int _ in Hour()) yield return 0;
                // Later questions get a random answer.
                if (Question(id) is { } next && Rand.Chance(0.3f)) Pick(id, next.options.RandomElementWithFallback(""));
                if (Workshop.Running.Count == 0) rest++;
            }
            if (Clock.Elapsed.TotalMinutes >= MaxMinutes && (Workshop.Running.Count > 0 || i < options.Count - 1)) { Stage("slow"); Process.GetCurrentProcess().Kill(); }
            CheckSpeed(clock, hours, normalSpeed, answer);
            Story.Add($"over{answer}, {hours} hours later. Enemies {Enemies.Values.Sum():0} points. {WhatHappened(id)}");
            Stage("when it was saved and loaded afterwards" + answer);
            foreach (int _ in SaveAndLoad("end")) yield return 0;
        }
    }

    private static void CheckSpeed(Stopwatch clock, int hours, double normal, string answer)
    {
        double speed = clock.Elapsed.TotalMilliseconds / Math.Max(1, hours * GenDate.TicksPerHour);
        if (hours >= 6 && speed > normal * 3 + 5) Problems.Add($"the game became much slower{answer}: {speed:0.0} instead of {normal:0.0} ms per tick");
    }

    // For the log and for the one who has to fix the code: the last letters, and what became of those the event keeps an eye on.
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
        foreach (string error in NewErrors()) Problems.Add($"{stage}, the game reported an error: {error}");
        if (Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Custom>().Any(letter => Workshop.Running.All(run => run.id != letter.run)))
            Problems.Add($"{stage}, the event ended while its question was still open, so the answer would do nothing");
        if (Place is not { } map) yield break;

        foreach (var pawn in map.mapPawns.AllPawnsSpawned) if (IsEnemy(pawn) && !strangers.Contains(pawn.thingIDNumber))
        {
            EnemyNames[pawn.thingIDNumber] = $"{pawn.kindDef.defName} of {pawn.Faction?.Name ?? "nobody"}{(pawn.InMentalState ? " in " + pawn.MentalStateDef.defName : "")}";
            Enemies.TryAdd(pawn.thingIDNumber, pawn.kindDef.combatPower * (pawn.genes?.Xenotype?.combatPowerFactor ?? 1));
        }
        float enemies = Enemies.Values.Sum(), normal = StorytellerUtility.DefaultThreatPointsNow(map);
        threat |= enemies > normal * 0.5f;
        if (enemies > limit * 1.15f + 30) Problems.Add($"{stage}, too strong: its enemies cost {enemies:0} points together, and Points is {limit:0} here: {string.Join(", ", EnemyNames.Where(pair => Enemies.ContainsKey(pair.Key)).Select(pair => $"{pair.Value} {Enemies[pair.Key]:0}").Take(15))}");

        float now = Items(map);
        if (now - items > Steps.GiftLimit(map) * 1.2f) Problems.Add($"{stage}, too generous: things worth {now - items:0} silver appeared within an hour, the limit is {Steps.GiftLimit(map):0}");
        items = now;
    }

    private static Map Place => Find.Maps.Find(map => map.uniqueID == mapId);

    // A wild animal that hunts counts as hostile too, but no event sent it.
    private static bool IsEnemy(Pawn pawn) => pawn.HostileTo(Faction.OfPlayer) && !pawn.IsPrisonerOfColony && (pawn.Faction != null || pawn.InMentalState);

    private static float Items(Map map)
    {
        map.wealthWatcher.ForceRecount(true);
        // With what the caravans carry, so that one coming home is no gift.
        return map.wealthWatcher.WealthItems + Find.WorldObjects.Caravans.Where(caravan => caravan.IsPlayerControlled).Sum(caravan => caravan.PawnsListForReading.Sum(WealthWatcher.GetEquipmentApparelAndInventoryWealth));
    }

    // Runs one part of the event and sees to it that it does no direct harm.
    public static string Watch(RunningEvent run, Action<StoryEvent> part)
    {
        int Alive() => PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.Count;
        var map = run.Map;
        int alive = Alive();
        limit = Math.Max(limit, run.Points);
        float buildings = map.wealthWatcher.WealthBuildings;
        var calm = map.mapPawns.AllPawnsSpawned.Where(pawn => !IsEnemy(pawn)).ToList();
        string problem = run.Call(part);
        strangers.ExceptWith(calm.Where(IsEnemy).Select(pawn => pawn.thingIDNumber)); // Those it turned against the colony itself do count.
        memories[run.id] = run.memory;
        if (problem != null) Problems.Add($"{stage}: {problem}");
        if (Alive() < alive) Problems.Add($"{stage}, it killed or removed {alive - Alive()} colonists directly");
        map.wealthWatcher.ForceRecount(true);
        if (map.wealthWatcher.WealthBuildings < buildings * 0.85f) Problems.Add($"{stage}, it destroyed a large part of the colony's buildings directly");
        return problem;
    }

    private static IEnumerable<int> SaveAndLoad(string name)
    {
        GameDataSaveLoader.SaveGame(name);
        foreach (int _ in Load(name)) yield return 0;
    }

    private static IEnumerable<int> Load(string name)
    {
        GameDataSaveLoader.LoadGame(name);
        yield return 0;
        while (LongEventHandler.AnyEventNowOrWaiting) yield return 0;
        foreach (string error in NewErrors()) Problems.Add($"{stage}, the game reported an error: {error}");
        if (Place is { } map) items = Items(map);
    }

    private static List<string> NewErrors()
    {
        var found = Log.Messages.Where(message => message.type == LogMessageType.Error)
            .Where(message => KnownErrors.Add(Regex.Replace(message.text.Split('\n')[0], @"\d+", "#"))).Select(message => Text.Clean(message.text, 500)).Take(5).ToList();
        Log.Clear();
        Log.ResetMessageCount();
        return found;
    }
}
