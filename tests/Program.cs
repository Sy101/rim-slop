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
if (args.Length == 4 && args[0] == "ask") return await AskRealClaude(args[1], args[2], args[3]);
return await Checks();

// dotnet run --project tests -- ask haiku low report.txt    One real call, to try out the rules on a saved report.
static async Task<int> AskRealClaude(string model, string effort, string report)
{
    var clock = Stopwatch.StartNew();
    var reply = await Claude.Ask(Claude.FindProgram(""), model, effort, Protocol.Rules, Protocol.Schema, File.ReadAllText(report), TimeSpan.FromSeconds(600), default);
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
    var saved = new JsonArray("a\nb", "c\\name");
    Check(Json.Array(saved.ToJsonString().Replace("\\n", "\n")).ToJsonString() == saved.ToJsonString(), "line breaks survive what the game does to them in a save");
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
    Console.WriteLine(failed == 0 ? "PASS" : $"FAIL {failed}");
    return failed;
}
