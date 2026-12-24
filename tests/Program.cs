using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RimSlop;

if (args.Length > 0 && args[0] == "-p") return FakeClaude(args);
if (args.Length == 4 && args[0] is "ask" or "ask-custom") return await AskRealClaude(args[1], args[2], args[3], args[0] == "ask-custom");
return await Checks();

// dotnet run --project tests -- ask haiku low report.txt    One real call, to try out the rules on a saved report. ask-custom also offers custom events.
static async Task<int> AskRealClaude(string model, string effort, string report, bool custom)
{
    var clock = Stopwatch.StartNew();
    var reply = await Claude.Ask(Claude.FindProgram(""), model, effort, custom ? Protocol.Rules + Protocol.CustomRules : Protocol.Rules, custom ? Protocol.SchemaWithCustom : Protocol.Schema, File.ReadAllText(report), TimeSpan.FromSeconds(600), default);
    Console.OutputEncoding = new UTF8Encoding(false);
    Console.WriteLine($"{clock.Elapsed.TotalSeconds:0} s\n{reply.Error}{reply.Answer}");
    return reply.Error == null ? 0 : 1;
}

// Takes the first answer file from the folder in RIMSLOP_FAKE. Its "mode" says how to behave.
static int FakeClaude(string[] args)
{
    string folder = Environment.GetEnvironmentVariable("RIMSLOP_FAKE") ?? throw new Exception("RIMSLOP_FAKE is not set");
    Console.OutputEncoding = new UTF8Encoding(false);
    string prompt = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8).ReadToEnd();
    int number = Directory.GetFiles(folder, "prompt-*.txt").Length + 1;
    File.WriteAllText(Path.Combine(folder, $"prompt-{number:00}.txt"), prompt);
    File.WriteAllLines(Path.Combine(folder, $"args-{number:00}.txt"), args);

    string next = Directory.GetFiles(folder, "answer-*.json").Order().FirstOrDefault();
    var script = next == null ? [] : JsonNode.Parse(File.ReadAllText(next)).AsObject();
    if (next != null) File.Delete(next);
    switch ((string)script["mode"])
    {
        case "hang": Thread.Sleep(100_000); return 0;
        case "crash": Console.Error.WriteLine("Fake crash"); return 3;
        case "garbage": Console.Write("Sure! Here is <b>your</b> plan: {\"events\": [oops"); return 0;
        case "limit": Console.Write("""{"type":"result","is_error":true,"result":"Usage limit reached"}"""); return 1;
        case "wrong": Console.Write("""{"is_error":false,"structured_output":{"lookups":5,"events":[7,{"title":{},"steps":"x"},{"in_hours":"soon","steps":[null,{"do":"event","name":12},{"do":"rm -rf"}]}],"rolls":"all","weather":[{"name":null}],"notes":[],"reason":3}}"""); return 0;
    }
    var answer = script["answer"]?.DeepClone() ?? JsonNode.Parse("""{"lookups":[],"events":[],"rolls":[],"notes":"","reason":"A quiet day."}""");
    Console.Write(new JsonObject { ["is_error"] = false, ["structured_output"] = answer }.ToJsonString());
    return 0;
}

static async Task<int> Checks()
{
    int failed = 0;
    void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok) failed++;
    }

    Check(Text.Clean("<color=red>Bob</color> {0} (*Name)x(/Name)\0\u0007\uFFFF", 100) == "Bob (0) x", "tags, braces and control characters are removed");
    Check(Text.Clean("a\ud83d", 10) == "a" && Text.Clean("\ud83d\ude00", 10) == "\ud83d\ude00", "half an emoji is dropped, a whole one stays");
    Check(Text.Clean("a\n\n\n\nb  c", 50, lines: true) == "a\n\nb c" && Text.Clean("abcdef", 3) == "abc" && Text.Clean(null, 5) == "", "line breaks, length and null");
    Check(Text.Likeness("MedicineHerbal", "herbal medicine") > Text.Likeness("MedicineHerbal", "steel"), "likeness");
    Check(Text.Mentions("For Rose.", "Rose") && Text.Mentions("x #12, y", "#12") && !Text.Mentions("the sun rose, Rosemary, #123", "Rose") && !Text.Mentions("#123", "#12") && !Text.Mentions("a", ""), "names are found as whole words");
    var odd = JsonNode.Parse("""{"a":"x","b":3,"c":[1,{"d":true}]}""").AsObject();
    Check(Json.Str(odd, "b") == "" && Json.Num(odd, "a") == null && Json.Num(odd, "b") == 3 && Json.List(odd, "c").Count() == 1 && !Json.List(odd, "a").Any(), "wrong JSON types never throw");
    var ours = new JsonObject { ["f"] = 2.5f, ["i"] = 7 };
    Check(Json.Num(ours, "f") == 2.5f && Json.Num(ours, "i") == 7 && Json.Num(JsonNode.Parse("""{"n":1e999}""").AsObject(), "n") == null, "numbers we wrote ourselves can be read back");
    Check(JsonNode.Parse(Protocol.Schema) is JsonObject && Protocol.Rules.Length + Protocol.Schema.Length < 25_000, "the schema is valid and fits on a Windows command line");

    string me = Environment.ProcessPath, folder = Path.Combine(Path.GetTempPath(), "rimslop-test", "offline");
    if (Directory.Exists(folder)) Directory.Delete(folder, true);
    Directory.CreateDirectory(folder);
    Environment.SetEnvironmentVariable("RIMSLOP_FAKE", folder);
    int count = 0;
    void Next(string mode, string answer = "null") => File.WriteAllText(Path.Combine(folder, $"answer-{++count:00}.json"), $$"""{"mode":"{{mode}}","answer":{{answer}}}""");
    Task<AiReply> Ask(double seconds = 20, CancellationToken cancel = default) => Claude.Ask(me, "claude-haiku-5-5", "max", Protocol.Rules, Protocol.Schema, "Héllo \"wörld\" \ud83d\ude00\nline 2", TimeSpan.FromSeconds(seconds), cancel);

    Next("answer", """{"reason":"é😀"}""");
    var reply = await Ask();
    Check(reply.Error == null && (string)reply.Answer["reason"] == "é😀", "an answer arrives, accents and emoji intact");
    Check(File.ReadAllText(Path.Combine(folder, "prompt-01.txt")) == "Héllo \"wörld\" \ud83d\ude00\nline 2", "the report arrives intact");
    string sent = File.ReadAllText(Path.Combine(folder, "args-01.txt")).ReplaceLineEndings("\n");
    Check(sent.Contains("--model\nclaude-haiku-5-5\n--effort\nmax\n"), "the model and reasoning level are passed on");
    Check(sent.Contains("--tools\n\n") && sent.Contains(Protocol.Schema.ReplaceLineEndings("\n")), "tools are off and the schema survives quoting");
    Next("crash");
    Check((await Ask()).Error is { } crash && crash.Contains("code 3") && crash.Contains("Fake crash"), "a crash is reported");
    Next("garbage");
    Check((await Ask()).Error is { } garbage && !garbage.Contains('<') && !garbage.Contains('{'), "garbage is reported, cleaned");
    Next("limit");
    Check((await Ask()).Error == "Claude said: Usage limit reached", "Claude's own error is passed on");
    Next("hang");
    var clock = Stopwatch.StartNew();
    Check((await Ask(2)).Error.Contains("did not answer") && clock.Elapsed.TotalSeconds < 6, "a hang ends at the time limit");
    Next("hang");
    using var stop = new CancellationTokenSource(500);
    Check((await Ask(20, stop.Token)).Error == "Cancelled.", "a talk can be cancelled");
    await Task.Delay(300);
    Check(Process.GetProcessesByName("FakeClaude").Length <= 1, "no process is left running");
    Check((await Claude.Ask(Path.Combine(folder, "nothing.exe"), "haiku", "low", "", "", "", TimeSpan.FromSeconds(2), default)).Error.StartsWith("Could not run"), "a missing program is reported");
    Check(Claude.FindProgram(@"C:\Windows\System32\cmd.exe") != null && Claude.FindProgram(Path.Combine(folder, "x.cmd")) == null, "scripts are refused");
    CustomEvents(Check);
    Console.WriteLine(failed == 0 ? "PASS" : $"FAIL {failed}");
    return failed;
}

// The compiler and its strict check, against the installed game's libraries.
static void CustomEvents(Action<bool, string> check)
{
    string game = Environment.GetEnvironmentVariable("RIMWORLD_DIR") ?? @"C:\Program Files (x86)\Steam\steamapps\common\RimWorld", mod = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "mod", "Assemblies", "RimSlop.dll"));
    if (!File.Exists(mod) || !Directory.Exists(game)) { check(false, "custom events: build the mod first, and set RIMWORLD_DIR if the game is somewhere else"); return; }
    string[] references = [.. new[] { "System.Private.CoreLib", "System.Runtime", "System.Linq", "System.Collections", "netstandard", "mscorlib", "Assembly-CSharp", "UnityStubs", "Waylith" }.Select(name => Path.Combine(game, name + ".dll")).Where(File.Exists), mod];
    (byte[] Image, string Problems) Build(string source)
    {
        var (image, problems, _) = EventCompiler.Build(source, references, Allowed.Names);
        return (image, string.Join(" | ", problems));
    }
    string Start(string body, string more = "") => "public class Event : StoryEvent\n{\n public override void Start() { " + body + " }\n" + more + "\n}";

    using (var library = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(Path.Combine(game, "Assembly-CSharp.dll"))))
    {
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(library);
        var real = reader.TypeDefinitions.Select(reader.GetTypeDefinition).Select(type => (type.IsNested ? reader.GetString(reader.GetTypeDefinition(type.GetDeclaringType()).Name) + "/" : reader.GetString(type.Namespace) + ".") + reader.GetString(type.Name)).ToHashSet();
        var wrong = Allowed.GameTypes.Where(name => !real.Contains(name.Contains('/') ? name[(name.LastIndexOf('.') + 1)..] : name)).ToList();
        check(wrong.Count == 0, "every allowed type exists: " + string.Join(", ", wrong));
    }

    var example = Build(Protocol.WriterExample);
    check(example.Image != null, "the example the AI gets passes its own checks: " + example.Problems);
    var plenty = Build(Start("""
        var names = Colonists.Where(p => p.health.hediffSet.hediffs.Any(h => h.def.isBad)).OrderBy(p => p.LabelShort).Select(p => $"{p.LabelShort}: {p.ageTracker.AgeBiologicalYears}").ToList();
        var counts = new Dictionary<string, int> { ["a"] = 1 }; foreach (var (key, value) in counts) Memory[key] = value.ToString();
        foreach (var cell in GenRadial.RadialCellsAround(Map.Center, 5, true)) { if (cell.InBounds(Map) && cell.Standable(Map)) FilthMaker.TryMakeFilth(cell, Map, ThingDefOf.Filth_Blood); }
        string text = names.Count switch { 0 => "none", 1 => names[0], _ => string.Join(", ", names) }; int[] numbers = { 1, 2, 3 }; text += numbers[^1] + (HoursPassed > 3 ? "x" : 'y'.ToString());
        foreach (var cell in CellRect.CenteredOn(Map.Center, 3)) { if (cell.GetFirstPawn(Map) != null) End(); } numbers.Shuffle(); if (Map.listerBuildings.allBuildingsColonist.Any(b => b.TryGetComp<CompPowerBattery>() != null)) End();
        Letter("Hi", text); var older = Colonists.Select(p => new { p, Age = p.ageTracker.AgeBiologicalYears }).Where(x => x.Age > 40).ToList(); older.Clear(); string part = ThingDefOf.Steel.defName.Remove(1);
        int Fact(int n) => n < 2 ? 1 : n * Fact(n - 1); Memory["n"] = Fact(5).ToString(); End();
        """, "private IEnumerable<Pawn> Hurt() { foreach (var p in Colonists) if (p.Downed) yield return p; }\n private const int Days = 3;"));
    check(plenty.Image != null, "ordinary code passes: " + plenty.Problems);

    // Each of these must be refused by the check of the finished library or by a rule about the source.
    foreach (var (what, body, more) in new[]
    {
        ("files", """System.IO.File.WriteAllText("x", "y");""", ""), ("programs", """System.Diagnostics.Process.Start("calc");""", ""),
        ("the internet", "new System.Net.Http.HttpClient();", ""), ("types at run time", """Memory["x"] = typeof(string).FullName;""", ""), ("GetType", "var a = this.GetType().Assembly;", ""),
        ("GetType on a thing", "var a = Map.GetType();", ""), ("reflection by the game", """GenTypes.GetTypeInAnyAssembly("System.IO.File");""", ""), ("dynamic", "dynamic d = Map; d.Dispose();", ""),
        ("our own Claude runner", """Claude.FindProgram("");""", ""), ("our settings", "Settings.Current.aiOn = false;", ""), ("the game's folders", "Memory[\"x\"] = GenFilePaths.ConfigFolderPath;", ""),
        ("saving", """GameDataSaveLoader.SaveGame("x");""", ""), ("quitting", "Root.Shutdown();", ""), ("Environment", "Environment.Exit(0);", ""), ("environment variables", """Memory["x"] = Environment.GetEnvironmentVariable("PATH");""", ""),
        ("threads", "new System.Threading.Thread(() => { }).Start();", ""), ("tasks", "System.Threading.Tasks.Task.Run(() => { });", ""), ("unsafe", "unsafe { int x = 1; int* p = &x; }", ""), ("stackalloc", "Span<int> s = stackalloc int[9];", ""),
        ("native code", "", """[System.Runtime.InteropServices.DllImport("kernel32")] static extern void Sleep(int x);"""), ("extern", "", "extern void Nothing();"),
        ("delegates by reflection", "Func<int> f = () => 1; var m = f.Method;", ""), ("DynamicInvoke", "Delegate d = (Func<int>)(() => 1); d.DynamicInvoke();", ""), ("expression trees", "System.Linq.Expressions.Expression<Func<int>> e = () => 1; e.Compile();", ""),
        ("Activator", "Activator.CreateInstance<List<int>>();", ""), ("generic new", "", "T Make<T>() where T : new() => new T();"), ("fields", "", "int count;"), ("static fields", "", "static int count;"), ("automatic properties", "", "int Count { get; set; }"),
        ("nested types", "", "class Mine : Thing { }"), ("catch", "try { } catch { }", ""), ("static constructor", "", "static Event() { }"),
        ("changing a definition", "ThingDefOf.Steel.stackLimit = 1;", ""), ("changing it step by step", "var def = ThingDefOf.Human; def.race.baseBodySize = 9;", ""), ("changing it further off", "var race = ThingDefOf.Human.race; race.baseBodySize++;", ""),
        ("a definition by ref", "", "void X(ref int a) { a = 1; } void Y() { X(ref ThingDefOf.Steel.stackLimit); }"), ("a new definition", "var d = new ThingDef { thingClass = null };", ""), ("a new definition, empty", "var d = new ThingDef();", ""),
        ("saving by hand", "Map.ExposeData();", ""), ("loading a definition again", "ThingDefOf.Steel.PostLoad();", ""), ("throw", "throw null;", ""),
        ("moving time", "Find.TickManager.DoSingleTick();", ""),
        ("changing a definition in a tuple", "(ThingDefOf.Steel.stackLimit, _) = (1, 2);", ""), ("changing a definition by reference", "var r = __makeref(ThingDefOf.Steel.stackLimit); __refvalue(r, int) = 5;", ""),
        ("changing a definition's list", "ThingDefOf.Steel.statBases.Clear();", ""), ("changing a definition's list, carefully", "ThingDefOf.Steel.statBases?.Clear();", ""), ("a new definition of another kind", "var d = new IncidentDef();", ""),
        ("throwing the map away", "((IDisposable)(object)Map).Dispose();", ""), ("goto case", "switch (HoursPassed) { case 0: goto case 1; case 1: goto case 0; }", ""), ("delegate { }", "Func<int> f = null; f = delegate { return f() + 1; };", ""),
        ("operators", "", "public static Event operator +(Event a, Event b) => a + b;"), ("indexers", "", "int this[int i] => this[i];"), ("query syntax", "var n = (from a in Colonists from b in Colonists select a).Count();", ""),
    })
    {
        var (image, problems) = Build(Start(body, more));
        check(image == null && problems != "", $"refused: {what}: {(problems.Length > 150 ? problems[..150] : problems)}");
    }
    check(Build("public class Event : StoryEvent { public override void Start() { } }\npublic class Two { }").Image == null && Build("namespace X { public class Event : StoryEvent { public override void Start() { } } }").Image == null, "exactly one class");

    // Every way to go on forever has to pass the guard.
    foreach (var (what, body, more, guards) in new[]
    {
        ("while", "while (true) { }", "", 2), ("for without a block", "for (;;) ;", "", 2), ("do", "do { } while (true);", "", 2), ("recursion", "Again();", "void Again() => Again();", 2),
        ("a function that calls itself", "int F(int n) => F(n + 1); F(1);", "", 2), ("a lambda that calls itself", "Func<int, int> f = null; f = n => f(n + 1); f(1);", "", 2), ("a property that reads itself", "int x = Loop;", "int Loop => Loop + 1;", 2),
        ("foreach", "foreach (var p in Colonists) ;", "", 2),
    })
    {
        var (image, problems) = Build(Start(body, more));
        check(image != null && Guards(image) >= guards, $"guarded: {what} {problems}");
    }

    // Counts the calls to Guard.Tick in the finished library.
    static int Guards(byte[] image)
    {
        using var file = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image));
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(file);
        int tick = reader.MemberReferences.Where(handle => reader.GetString(reader.GetMemberReference(handle).Name) == "Tick").Select(handle => System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle)).Single();
        byte[] call = [0x28, .. BitConverter.GetBytes(tick)];
        return reader.MethodDefinitions.Sum(handle =>
        {
            var code = System.Reflection.Metadata.PEReaderExtensions.GetMethodBody(file, reader.GetMethodDefinition(handle).RelativeVirtualAddress).GetILBytes().AsSpan();
            int count = 0;
            for (int at; (at = code.IndexOf(call)) >= 0; code = code[(at + 5)..]) count++;
            return count;
        });
    }
}
