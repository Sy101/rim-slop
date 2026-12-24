using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RimSlop;

if (args is ["login", "--status"]) return Environment.GetEnvironmentVariable("RIMSLOP_SIGNED_OUT") == "1" ? 1 : 0;
if (args.Length > 0 && args[0] is "-p" or "exec" or "--input-format") return FakeProgram(args);
if (args.Length == 5 && args[0] == "ask") return await AskReal(args[1], args[2], args[3], args[4]);
return await Checks();

// dotnet run --project tests -- ask claude haiku low report.txt    One real call, to try out the rules on a saved report.
// A web service takes its key from RIMSLOP_KEY, and "local" its address from RIMSLOP_ADDRESS.
static async Task<int> AskReal(string id, string model, string effort, string report)
{
    var clock = Stopwatch.StartNew();
    var service = Service.Get(id);
    string address = service.Local ? Environment.GetEnvironmentVariable("RIMSLOP_ADDRESS") ?? Service.LocalAddress : service.Url;
    var reply = service.Program != null
        ? await Programs.Ask(service, Programs.Find(service.Program, ""), model, effort, Protocol.Rules, Protocol.Schema, File.ReadAllText(report), TimeSpan.FromSeconds(600), default)
        : await WebAi.Ask(service.Name, address, Environment.GetEnvironmentVariable("RIMSLOP_KEY") ?? "", model, effort, Protocol.Rules, Protocol.Schema, File.ReadAllText(report), TimeSpan.FromSeconds(600), default);
    Console.OutputEncoding = new UTF8Encoding(false);
    Console.WriteLine($"{clock.Elapsed.TotalSeconds:0} s\n{reply.Error}{reply.Answer}");
    return reply.Error == null ? 0 : 1;
}

// Plays Claude Code, Codex or Antigravity, going by the arguments. Takes the first answer file from the folder in RIMSLOP_FAKE. Its "mode" says how to behave.
static int FakeProgram(string[] args)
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
        case "refuse": Console.Error.WriteLine("warning: x\nERROR: No such model.\nERROR: No such model."); return 1;
        case "failed": Console.Write("""{"event":"result","result":{"status":"ERROR","response":"","error":"Quota used up"}}"""); return 1;
        case "crash": Console.Error.WriteLine("Fake crash"); return 3;
        case "garbage": Console.Write("Sure! Here is <b>your</b> plan: {\"events\": [oops"); return 0;
        case "limit": Console.Write("""{"type":"result","is_error":true,"result":"Usage limit reached"}"""); return 1;
        case "wrong": Console.Write("""{"is_error":false,"structured_output":{"lookups":5,"events":[7,{"title":{},"steps":"x"},{"in_hours":"soon","steps":[null,{"do":"event","name":12},{"do":"rm -rf"}]}],"rolls":"all","weather":[{"name":null}],"notes":[],"reason":3}}"""); return 0;
    }
    var answer = script["answer"]?.DeepClone() ?? JsonNode.Parse("""{"lookups":[],"events":[],"rolls":[],"notes":"","reason":"A quiet day."}""");
    Console.Write(args[0] switch
    {
        "exec" => answer.ToJsonString() + "\n",
        "--input-format" => "{\"event\":\"init\",\"init\":{}}\n" + new JsonObject { ["event"] = "result", ["result"] = new JsonObject { ["status"] = "SUCCESS", ["response"] = $"```json\n{answer.ToJsonString()}\n```" } }.ToJsonString() + "\n",
        _ => new JsonObject { ["is_error"] = false, ["structured_output"] = answer }.ToJsonString(),
    });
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
    Task<AiReply> Ask(double seconds = 20, CancellationToken cancel = default) => AskAs("claude", "claude-haiku-5-5", "max", seconds, cancel);
    Task<AiReply> AskAs(string id, string model, string effort, double seconds = 20, CancellationToken cancel = default) => Programs.Ask(Service.Get(id), me, model, effort, Protocol.Rules, Protocol.Schema, "Héllo \"wörld\" \ud83d\ude00\nline 2", TimeSpan.FromSeconds(seconds), cancel);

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
    Check((await Ask()).Error == "Claude Code said: Usage limit reached", "Claude's own error is passed on");
    Next("hang");
    var clock = Stopwatch.StartNew();
    Check((await Ask(2)).Error.Contains("did not answer") && clock.Elapsed.TotalSeconds < 6, "a hang ends at the time limit");
    Next("hang");
    using var stop = new CancellationTokenSource(500);
    Check((await Ask(20, stop.Token)).Error == "Cancelled.", "a talk can be cancelled");
    await Task.Delay(300);
    Check(Process.GetProcessesByName("FakeClaude").Length <= 1, "no process is left running");
    Check((await Programs.Ask(Service.All[0], Path.Combine(folder, "nothing.exe"), "haiku", "low", "", "", "", TimeSpan.FromSeconds(2), default)).Error.StartsWith("Could not run"), "a missing program is reported");
    Check(Programs.Find("claude", @"C:\Windows\System32\cmd.exe") != null && Programs.Find("claude", Path.Combine(folder, "x.cmd")) == null, "scripts are refused");

    // The same with Codex and Antigravity.
    string Sent(string what) => File.ReadAllText(Directory.GetFiles(folder, what + "-*.txt").Order().Last());
    Next("answer", """{"reason":"é😀"}""");
    reply = await AskAs("codex", "gpt-6.2-sol", "max");
    sent = Sent("args").ReplaceLineEndings("\n");
    Check((string)reply.Answer?["reason"] == "é😀" && Sent("prompt") == "Héllo \"wörld\" \ud83d\ude00\nline 2", "Codex: report and answer arrive intact " + reply.Error);
    Check(sent.Contains("--model\ngpt-6.2-sol\n") && sent.Contains("model_reasoning_effort=\"max\"") && sent.Contains("features.shell_tool=false") && sent.EndsWith("-\n"), "Codex: model, reasoning level and no tools");
    Check(File.ReadAllText(Path.Combine(Path.GetTempPath(), "RimSlop-rules.md")) is { } file && file.Contains(Protocol.Rules) && file.Contains(Protocol.Schema), "Codex: rules and schema are in the file it is told to read");
    Next("refuse");
    Check((await AskAs("codex", "x", "low")).Error == "Codex said: No such model.", "Codex: its own error is passed on");
    Next("crash");
    Check((await AskAs("codex", "x", "low")).Error is { } stopped && stopped.Contains("code 3") && stopped.Contains("Fake crash"), "Codex: a crash is reported");
    Next("answer", """{"reason":"é😀"}""");
    reply = await AskAs("antigravity", "gemini-helium", "max");
    Check((string)reply.Answer?["reason"] == "é😀" && Sent("args").Contains("gemini-helium-high"), "Antigravity: the answer arrives, and the level goes into the model name " + reply.Error);
    Check(Sent("prompt").TrimEnd() is { } line && !line.Contains('\n') && (string)JsonNode.Parse(line)["message"]["content"] is { } told && told.StartsWith(Protocol.Rules) && told.EndsWith("Héllo \"wörld\" \ud83d\ude00\nline 2"), "Antigravity: rules and report are one line");
    int prompts = Directory.GetFiles(folder, "prompt-*.txt").Length;
    Environment.SetEnvironmentVariable("RIMSLOP_SIGNED_OUT", "1");
    Check((await AskAs("antigravity", "x", "low")).Error.Contains("not signed in") && Directory.GetFiles(folder, "prompt-*.txt").Length == prompts, "Antigravity: signed out, nothing is asked and the player is told");
    Environment.SetEnvironmentVariable("RIMSLOP_SIGNED_OUT", null);
    Next("answer", """{"reason":"x"}""");
    Check((await AskAs("antigravity", "gemini-4-neon-low", "low")).Error == null && Sent("args").ReplaceLineEndings("\n").Contains("\ngemini-4-neon-low\n"), "Antigravity: an exact model name stays as it is");
    Next("failed");
    Check((await AskAs("antigravity", "x", "low")).Error == "Antigravity said: Quota used up", "Antigravity: its own error is passed on");

    // The web services, played by a small server of our own.
    const string Key = "sk-secret-0123456789";
    using var server = new HttpListener();
    string address = "http://localhost:47831/v1";
    server.Prefixes.Add(address + "/");
    server.Start();
    async Task<(AiReply reply, JsonObject[] sent, string auth)> Web(string effort, string key, double seconds, params (int code, string body)[] answers)
    {
        var asking = WebAi.Ask("Testco", address + "/", key, "some/model:1", effort, "RULES", """{"type":"object"}""", "Héllo", TimeSpan.FromSeconds(seconds), default);
        var sent = new JsonObject[answers.Length];
        string auth = null;
        for (int i = 0; i < answers.Length; i++)
        {
            var context = await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            auth = context.Request.Url.AbsolutePath + " " + context.Request.Headers["Authorization"];
            sent[i] = JsonNode.Parse(await new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEndAsync()).AsObject();
            if (answers[i].code == 0) { await asking; context.Response.Abort(); continue; }
            context.Response.StatusCode = answers[i].code;
            context.Response.Close(Encoding.UTF8.GetBytes(answers[i].body), false);
        }
        return (await asking, sent, auth);
    }
    string Says(JsonNode content) => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = content } }) }.ToJsonString();

    var web = await Web("low", Key, 20, (200, Says("""{"reason":"é😀"}""")));
    Check((string)web.reply.Answer?["reason"] == "é😀" && web.auth == "/v1/chat/completions Bearer " + Key, "a web service is asked with the key, and its answer arrives");
    Check((string)web.sent[0]["model"] == "some/model:1" && (string)web.sent[0]["reasoning_effort"] == "low" && (string)web.sent[0]["response_format"]["type"] == "json_object"
        && (string)web.sent[0]["messages"][0]["content"] is { } system && system.StartsWith("RULES") && system.Contains("""{"type":"object"}""") && (string)web.sent[0]["messages"][1]["content"] == "Héllo", "model, reasoning level, rules, schema and report are sent");
    const string Refusal = """{"error":{"message":"unsupported"}}""";
    web = await Web("max", "", 20, (400, Refusal), (422, Refusal), (400, Refusal), (200, Says("<think>{hm}</think>Sure:\n```json\n{\"reason\":\"ok\"}\n```")));
    Check((string)web.reply.Answer?["reason"] == "ok" && web.sent.Select(each => (string)each["reasoning_effort"]).SequenceEqual(["max", "high", null, null]) && web.sent[2]["response_format"] != null && web.sent[3]["response_format"] == null && web.auth.EndsWith("completions "), "settings the model refuses are left out, step by step, and no key means none is sent");
    web = await Web("low", Key, 20, (200, Says(JsonNode.Parse("""[{"type":"thinking","thinking":[{"type":"text","text":"{no}"}]},{"type":"text","text":"{\"reason\":\"parts\"}"}]"""))));
    Check((string)web.reply.Answer?["reason"] == "parts", "an answer in parts is put together, without the thoughts");
    web = await Web("low", Key, 20, (401, """{"error":{"message":"Wrong \"key\" KEY","code":1}}""".Replace("KEY", Key)));
    Check(web.reply.Error == "Testco said (401): Wrong \"key\" (key)", "an error is passed on once, without the key: " + web.reply.Error);
    string[] shapes = ["""[{"error":{"code":400,"message":"why"}}]""", """{"detail":"why"}""", """{"code":"x","error":"why"}"""];
    foreach (string shape in shapes) Check((await Web("low", Key, 20, (429, shape))).reply.Error == "Testco said (429): why", "error text is found in " + shape);
    foreach (string bad in (string[])["<html>", "[]", "{}", Says("no plan today"), Says("{oops}"), Says(null), Says("[1]"), Says("""{"a":1,"a":2}""")])
        Check((await Web("low", Key, 20, (200, bad))).reply is { Answer: null, Error: { } none } && none.StartsWith("Testco gave no usable answer.") && none.Contains("context length"), "no usable answer: " + bad);
    Check((await Web("low", Key, 20, (404, "404 page not found"))).reply.Error == "Testco said (404): Not Found", "an error without a text still says something");
    Check((await Web("low", Key, 20, (200, """{"error":"Unexpected endpoint"}"""))).reply.Error == "Testco gave no usable answer. Unexpected endpoint", "the context length is not blamed for other errors");
    Check((await Web("low", Key, 1, (0, ""))).reply.Error == "Testco did not answer within 1 seconds.", "a silent service ends at the time limit");
    web = await Web("low", Key, 20, (200, """{"usage":{"prompt_tokens":3},"choices":[{"message":{"content":"{}"}}]}"""));
    Check(web.reply.Error.Contains("only part of the report"), "a report that was cut off is noticed");
    var listing = WebAi.Models(address, "");
    var asked = await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
    asked.Response.Close(Encoding.UTF8.GetBytes("""{"data":[{"id":"qwen3:8b"},{"id":5},{"id":"mistral"}]}"""), false);
    Check(asked.Request.Url.AbsolutePath == "/v1/models" && (await listing).SequenceEqual(["mistral", "qwen3:8b"]), "the models of a local server are listed");
    server.Stop();
    Check((await WebAi.Models(address, "")).Count == 0, "no server, no models");
    Check((await Web("low", Key, 20)).reply.Error.StartsWith("Could not reach Testco"), "a service that is not there is reported");
    Check(Service.All.All(each => each.Models.Length == 0 || each.Models.Any(model => model.id == each.DefaultModel)) && Service.All.Select(each => each.Id).Distinct().Count() == Service.All.Length, "every default model is in its list");

    Console.WriteLine(failed == 0 ? "PASS" : $"FAIL {failed}");
    return failed;
}
