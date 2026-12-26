using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Unwritten;

if (args is ["--setting-sources", "", "auth", "status"] or ["auth", "status"] or ["login", "status" or "--status"]) return FakeSignIn(args[^1] == "--status" ? "antigravity" : args[0] == "login" ? "codex" : "claude");
if (args is ["app-server", ..] || args.Contains("--verbose") && !args.Contains("--json-schema")) return FakeLimits(args[0] == "app-server", args);
if (args.Length > 0 && args[0] is "--setting-sources" or "-p" or "exec" or "--input-format") return FakeProgram(args);
if (args.Length == 5 && args[0] is "ask" or "ask-custom") return await AskReal(args[1], args[2], args[3], args[4], args[0] == "ask-custom");
return await Checks();

// dotnet run --project tests -- ask claude haiku low report.txt    One real call, to try out the rules on a saved report. ask-custom also offers custom events, as with the add-on.
// UNWRITTEN_PERSONALITY=Unwritten_Martha asks as one of the storytellers in Storyteller.xml.
// A web service takes its key from UNWRITTEN_KEY, and "local" its address from UNWRITTEN_ADDRESS.
static async Task<int> AskReal(string id, string model, string effort, string report, bool custom)
{
    var clock = Stopwatch.StartNew();
    var service = Service.Get(id);
    string address = service.Local ? Environment.GetEnvironmentVariable("UNWRITTEN_ADDRESS") ?? Service.LocalAddress : service.Url;
    string text = File.ReadAllText(report);
    bool written = text.Contains("\nThe player writes to you: «"), prayed = !written && text.Contains("\n=== SPOKEN TO YOU ===\n");
    string rules = Protocol.RulesFor(Environment.GetEnvironmentVariable("UNWRITTEN_PERSONALITY") is { Length: > 0 } name ? Personalities()[name] : Protocol.Balanced) + (custom ? EventProtocol.CustomRules : "") + (prayed || written ? Protocol.AnswerRulesFor(prayed, written) : ""); // A wrong name stops here.
    string schema = custom ? EventProtocol.WithCustom(Protocol.Schema) : Protocol.Schema;
    if (prayed || written) schema = Protocol.WithAnswer(schema);
    var reply = service.Program != null
        ? await Programs.Ask(service, Programs.Find(service.Program, ""), model, effort, rules, schema, TalkIn(text), TimeSpan.FromSeconds(600), default)
        : await WebAi.Ask(service.Name, address, Environment.GetEnvironmentVariable("UNWRITTEN_KEY") ?? "", model, effort, rules, schema, text, TimeSpan.FromSeconds(600), default);
    Console.OutputEncoding = new UTF8Encoding(false);
    Console.WriteLine($"{clock.Elapsed.TotalSeconds:0} s\n{reply.Error}{reply.Answer}");
    return reply.Error == null ? 0 : 1;
}

// A saved request that is a lookup or a correction goes out in the parts it was sent in.
static string[] TalkIn(string text) => Regex.Split(text, @"(?=\n\n=== (?:YOU ASKED|YOUR PLAN))");

// The storytellers with a personality of their own, by their names in Storyteller.xml.
static Dictionary<string, string> Personalities()
{
    var defs = new XmlDocument();
    defs.Load(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "mod", "Defs", "Storyteller.xml"));
    return defs.SelectNodes("//StorytellerDef[modExtensions/li/text]").Cast<XmlNode>().ToDictionary(def => def["defName"].InnerText, def => def.SelectSingleNode("modExtensions/li/text").InnerText.Trim());
}

// Says how it is signed in: as in UNWRITTEN_LOGIN, in Claude Code's words, or else with the plan. A key in the environment comes first, as with the real one.
static int FakeSignIn(string id)
{
    string login = Environment.GetEnvironmentVariable("UNWRITTEN_LOGIN") ?? (id == "claude" && Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") != null ? "api_key" : "claude.ai");
    if (login == "crash") { Console.Error.WriteLine("Fake crash"); return 3; }
    if (id == "claude") Console.Write(new JsonObject { ["loggedIn"] = login != "none", ["authMethod"] = login }.ToJsonString());
    if (id == "codex") Console.Error.WriteLine(login switch { "none" => "Not logged in", "api_key" => "API key configured - sk-fake-***67890", _ => "Logged in using ChatGPT" });
    return login == "none" ? 1 : 0;
}

// Says how much of the plan is used, in the words of the real programs. Like the real Codex, it then waits for more.
static int FakeLimits(bool codex, string[] args)
{
    string asked = Console.ReadLine() + (codex ? Console.ReadLine() + Console.ReadLine() : "");
    bool signedOut = Environment.GetEnvironmentVariable("UNWRITTEN_LOGIN") == "none" || codex && !new[] { "model_provider=\"openai\"", "chatgpt_base_url=\"https://chatgpt.com/backend-api/\"", "openai_base_url=\"https://chatgpt.com/backend-api/codex\"", "features.plugins=false" }.All(args.Contains);
    if (codex && asked.Contains("account/rateLimits/read")) Console.WriteLine("""{"id":1,"result":{}}""" + "\n" + (signedOut ? """{"error":{"code":-32600,"message":"authentication required"},"id":2}"""
        : """{"id":2,"result":{"rateLimits":{"primary":{"usedPercent":0,"windowDurationMins":300,"resetsAt":1798223397},"secondary":{"usedPercent":100,"windowDurationMins":10080,"resetsAt":null}}}}"""));
    if (!codex && asked.Contains("get_usage")) Console.WriteLine("""{"type":"control_response","response":{"subtype":"success","request_id":"1","response":{"rate_limits":""" + (signedOut ? "null" : """
        {"limits":[{"kind":"session","percent":42,"resets_at":"2026-12-25T15:10:00+00:00","scope":null},{"kind":"weekly_all","percent":87,"resets_at":"2026-12-27T10:00:00+00:00","scope":null},{"kind":"weekly_scoped","percent":12,"resets_at":null,"scope":{"model":{"display_name":"Fable"}}},{"kind":"weekly_all","percent":null},{"kind":"new"}]}
        """.Trim()) + "}}}");
    Thread.Sleep(100_000);
    return 0;
}

// Plays Claude Code, Codex or Antigravity, going by the arguments. Takes the first answer file from the folder in UNWRITTEN_FAKE. Its "mode" says how to behave.
static int FakeProgram(string[] args)
{
    string folder = Environment.GetEnvironmentVariable("UNWRITTEN_FAKE") ?? throw new Exception("UNWRITTEN_FAKE is not set");
    Console.OutputEncoding = new UTF8Encoding(false);
    string prompt = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8).ReadToEnd();
    bool claude = args[0] is "--setting-sources" or "-p";
    var parts = claude ? JsonNode.Parse(prompt)["message"]["content"].AsArray().Select(part => (string)part["text"]).ToList() : [];
    if (claude)
    {
        prompt = string.Concat(parts);
        Console.Write("""{"type":"system","subtype":"init","tools":["StructuredOutput"]}""" + "\n");
    }
    int number = Directory.GetFiles(folder, "prompt-*.txt").Length + 1;
    File.WriteAllText(Path.Combine(folder, $"prompt-{number:00}.txt"), prompt);
    File.WriteAllText(Path.Combine(folder, $"parts-{number:00}.txt"), parts.Count.ToString());
    File.WriteAllLines(Path.Combine(folder, $"args-{number:00}.txt"), args);
    File.WriteAllLines(Path.Combine(folder, $"env-{number:00}.txt"), Environment.GetEnvironmentVariables().Keys.Cast<string>().Append("TTL=" + Environment.GetEnvironmentVariable("CLAUDE_CODE_PROMPT_CACHE_TTL")));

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
        case "wrong": Console.Write("""{"type":"result","is_error":false,"structured_output":{"lookups":5,"events":[7,{"title":{},"steps":"x"},{"in_hours":"soon","steps":[null,{"do":"event","name":12},{"do":"rm -rf"}]}],"rolls":"all","weather":[{"name":null}],"notes":[],"reason":3}}"""); return 0;
    }
    var answer = script["answer"]?.DeepClone() ?? JsonNode.Parse("""{"lookups":[],"events":[],"rolls":[],"notes":"","reason":"A quiet day."}""");
    Console.Write(args[0] switch
    {
        "exec" => answer.ToJsonString() + "\n",
        "--input-format" => "{\"event\":\"init\",\"init\":{}}\n" + new JsonObject { ["event"] = "result", ["result"] = new JsonObject { ["status"] = "SUCCESS", ["response"] = $"```json\n{answer.ToJsonString()}\n```" } }.ToJsonString() + "\n",
        _ => new JsonObject { ["type"] = "result", ["is_error"] = false, ["structured_output"] = answer, ["modelUsage"] = script["modelUsage"]?.DeepClone() ?? JsonNode.Parse("""{"claude-sonnet-5-6":{"inputTokens":2000,"outputTokens":800,"cacheReadInputTokens":9000,"cacheCreationInputTokens":1000,"costUSD":0.032,"costBasis":"list"}}""") }.ToJsonString(),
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
    Check(Text.Likeness("Tranca", "tranca!") == 1 && Text.Likeness("Green Tranca", "Tranca") == 0.9f && Text.Likeness("a", "b") == 0, "the same name is more alike than one it is a part of");
    Check(Text.Likeness("abab-x", "ABA c") == 2f * 2 / 7 && Text.Likeness("Steel!", "st eel") == 1 && Text.Likeness(null, "?") == 1 && Text.Likeness("a", "ab") == 0 && Text.Likeness(new string('a', 300) + "b", "abc") == 2f * 1 / 302,
        "a repeated pair of letters counts once, but its length counts in full");
    Check(Text.IsPlain("Herbal-Medicine", "herbalmedicine") && Text.IsPlain(null, "") && !Text.IsPlain("herbal", "herbalmedicine") && !Text.IsPlain("herbal medicines", "herbalmedicine"), "names are compared by their letters and digits only");
    Check(Text.Mentions("For Rose.", "Rose") && Text.Mentions("x #12, y", "#12") && !Text.Mentions("the sun rose, Rosemary, #123", "Rose") && !Text.Mentions("#123", "#12") && !Text.Mentions("a", ""), "names are found as whole words");
    Check(Text.Mentions("昨晚Rose死了", "Rose") && Text.Mentions("小明死了", "小明") && Text.Mentions("로즈가 죽었다", "로즈") && Text.Mentions("Rose#12死了", "#12") && Text.Mentions("Rose #12s Bett", "#12") && !Text.Mentions("#123死了", "#12"), "also next to letters of a language without spaces");
    Check(Text.ForPlayer("Rose #12は眠る。#7さん, Rose #12s Bett") == "Roseは眠る。さん, Roses Bett", "and so are the numbers of people");
    Check(Text.EndsWithName("昨晚Rose", "Rose") && Text.EndsWithName("昨晚小明", "小明") && Text.EndsWithName("кровать Розы", "Роза") && Text.EndsWithName("Das Bett Roses", "Rose") && !Text.EndsWithName("a primrose", "Rose") && !Text.EndsWithName("Rose und", "Rose") && Text.EndsWithName("ask rose", "Rose") && !Text.EndsWithName("A meal for", "Ford") && !Text.EndsWithName("Sie spricht mit", "Mita") && !Text.EndsWithName("Dann", "Dan") && !Text.EndsWithName("x", ""), "a name before a number is known with another ending too");
    var odd = JsonNode.Parse("""{"a":"x","b":3,"c":[1,{"d":true}]}""").AsObject();
    Check(Json.Str(odd, "b") == "" && Json.Num(odd, "a") == null && Json.Num(odd, "b") == 3 && Json.List(odd, "c").Count() == 1 && !Json.List(odd, "a").Any(), "wrong JSON types never throw");
    // The game's own way to write and read a text in a save, on Windows.
    static string SaveAndLoad(string text)
    {
        var file = new MemoryStream();
        using (var writer = XmlWriter.Create(file, new XmlWriterSettings { Indent = true, NewLineChars = "\r\n" })) writer.WriteElementString("steps", text);
        file.Position = 0;
        var document = new XmlDocument();
        document.Load(new XmlTextReader(new StreamReader(file)));
        return document.DocumentElement.InnerText.Replace("\\n", "\n");
    }
    var saved = new JsonArray("a\nb", "c\\name");
    string loaded = saved.ToJsonString();
    for (int round = 1; round <= 3; round++)
    {
        loaded = SaveAndLoad(loaded);
        Check(Json.Array(loaded).ToJsonString() == saved.ToJsonString(), $"line breaks survive saving and loading, round {round}");
    }
    var ours = new JsonObject { ["f"] = 2.5f, ["i"] = 7 };
    Check(Json.Num(ours, "f") == 2.5f && Json.Num(ours, "i") == 7 && Json.Num(JsonNode.Parse("""{"n":1e999}""").AsObject(), "n") == null, "numbers we wrote ourselves can be read back");
    var personalities = Personalities();
    Check(personalities.Count == 5 && personalities.Values.All(text => text.Length is > 300 and <= 1500 && Protocol.RulesFor(text) is var rules && rules.Contains(text) && !rules.Contains("[PERSONALITY]")),
        "five storytellers have a personality, and it is in the rules");
    string whole = Protocol.WithAnswer(EventProtocol.WithCustom(Protocol.Schema));
    Check(JsonNode.Parse(Protocol.Schema) is JsonObject && JsonNode.Parse(Protocol.ChapterSchema) is JsonObject && Protocol.ChapterRules.Contains("[PERSONALITY]") && JsonNode.Parse(whole)["properties"] is JsonObject parts && parts["answer"] != null && parts["custom"] != null && (Protocol.RulesFor(new string('x', 1500)) + EventProtocol.CustomRules + Protocol.AnswerRulesFor(true, true) + whole).Length < 25_000 && EventProtocol.WriterRules.Length + string.Join(" ", Allowed.GameTypes).Length < 25_000, "the schema is valid and fits on a Windows command line");

    // What a problem report must never hold, in every way a program may write it.
    const string Private = "sk-live-abcdef123456", Plain = "Zq8/x+Yw=0pLm";
    string Hide(string text) => Text.WithoutPrivate(text, [Private, Plain, "", "x", null], ["Jörg O'Neil", "jo", "", null]);
    foreach (string leak in (string[])[
        @"Could not find C:\Users\Jörg O'Neil\AppData\x.exe", @"{""path"":""C:\\Users\\Jörg O'Neil\\x""}", new JsonObject { ["path"] = @"C:\Users\Jörg O'Neil\x", ["who"] = "'Jörg O'Neil'" }.ToJsonString(), "file:///C:/Users/J%C3%B6rg%20O%27Neil/x",
        @"D:\profiles\JÖRG O'NEIL\x", "/home/Jörg O'Neil", "hi Jörg O'Neil!", @"projects\C--Users-Jörg-O-Neil-x", @"a\nJörg O'Neil\n", @"C:\Users\JRGO'N~1\Temp", @"C:\Users\someone else", "/Users/someone/else", "mail someone.else@example.com now", "someone@почта.рф", "someone@xn--p1ai.xn--p1ai",
        "key " + Private, "KEY:" + Plain, new JsonObject { ["k"] = Plain }.ToJsonString(), "?key=" + Uri.EscapeDataString(Plain), "wrong key sk-old-***wxyz", "Authorization: Bearer 0a1b2c3d4e5f", @"token\neyJhbGciOi.eyJzdWIi.abc", "http://me:hunter2@localhost:11434/v1"])
        Check(Hide(leak) is var hidden && !Regex.IsMatch(hidden, @"rg\W*(O|%20O|\\)|neil|JRGO'N~1|someone|sk-|abcdef|Zq8|0pLm|wxyz|0a1b2c|eyJ|hunter2", RegexOptions.IgnoreCase) && (hidden.Contains("(user)") || hidden.Contains("(key)") || hidden.Contains("(mail)")), $"private: {leak} -> {hidden}");
    const string Harmless = "- #12 Jo, 34, at home: task-oriented, Bearer authentication required. x https://example.com/a?b=1 {\"do\":\"event\",\"target\":\"home\"}";
    Check(Hide(Harmless) == Harmless, "the rest of a report stays as it is: " + Hide(Harmless));
    Check(Text.WithoutPrivate("昨晚小明死了, 昨晚Rose死了, Rosemary", [], ["小明", "Rose"]) == "昨晚(user)死了, 昨晚(user)死了, Rosemary", "private: a user name in a language without spaces");
    Check(Text.WithoutPrivate("пират Ира", [], ["Ира"]) == "пират (user)", "private: a user name is not looked for inside other words");
    Check(Text.WithoutPrivate(@"C:\Users\Felix Smith\a C:\Users\felix.ACME\b C:\Users\Felix Old\c, no C:\Users\Felix here, Felix Smith", [], ["Felix", "Felix Smith"]) == @"C:\Users\(user)\a C:\Users\(user)\b C:\Users\(user)\c, no C:\Users\(user) here, (user)", "private: a folder that is called more than the user");
    string tokens = Text.WithoutPrivate("abcdef-123456 AIzaSyA1b2C3 ya29.a0Ab12 AQ.Ab8RN6 org-ZyXwVuTs12345678 claude-code@2.1.0", ["abcdef", "abcdef-123456"], []);
    Check(tokens == "(key) (key) (key) (key) (key) claude-code@2.1.0", "private: the longest key first, Google's keys and OpenAI's accounts, but no version numbers: " + tokens);
    var quick = Stopwatch.StartNew();
    foreach (char c in " x\\/.@") Hide(new string(c, 200_000));
    Check(quick.Elapsed.TotalSeconds < 5, $"even 200,000 times the same character is quick: {quick.ElapsedMilliseconds} ms");

    string me = Environment.ProcessPath, folder = Path.Combine(AppContext.BaseDirectory, "offline"); // Not shared with other checkouts.
    if (Directory.Exists(folder)) Directory.Delete(folder, true);
    Directory.CreateDirectory(folder);
    Environment.SetEnvironmentVariable("UNWRITTEN_FAKE", folder);
    int count = 0;
    int Running() => Process.GetProcessesByName("FakeClaude").Count(each => // Those of other tests don't count.
    {
        try { return each.MainModule.FileName == me; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; } // Just ended.
    });
    void Next(string mode, string answer = "null") => File.WriteAllText(Path.Combine(folder, $"answer-{++count:00}.json"), $$"""{"mode":"{{mode}}","answer":{{answer}}}""");
    string heard = null;
    Task<AiReply> Ask(double seconds = 20, CancellationToken cancel = default) => AskAs("claude", "claude-haiku-5-5", "max", seconds, cancel);
    Task<AiReply> AskAs(string id, string model, string effort, double seconds = 20, CancellationToken cancel = default) => Programs.Ask(Service.Get(id), me, model, effort, Protocol.Rules, Protocol.Schema, ["Héllo \"wörld\" ", "\ud83d\ude00\nline 2"], TimeSpan.FromSeconds(seconds), cancel, text => heard = text);

    Next("answer", """{"reason":"é😀"}""");
    var reply = await Ask();
    Check(reply.Error == null && (string)reply.Answer["reason"] == "é😀", "an answer arrives, accents and emoji intact");
    Check(File.ReadAllText(Path.Combine(folder, "prompt-01.txt")) == "Héllo \"wörld\" \ud83d\ude00\nline 2", "the report arrives intact");
    Check(File.ReadAllText(Path.Combine(folder, "parts-01.txt")) == "2", "what was added to it later is a part of its own, so that Claude reads the rest from its cache");
    string sent = File.ReadAllText(Path.Combine(folder, "args-01.txt")).ReplaceLineEndings("\n");
    Check(sent.Contains("--model\nclaude-haiku-5-5\n--effort\nmax\n"), "the model and reasoning level are passed on");
    Check(sent.Contains("--tools\n\n") && sent.Contains(Protocol.Schema.ReplaceLineEndings("\n")), "tools are off and the schema survives quoting");
    Next("crash");
    Check((await Ask()).Error is { } crash && crash.Contains("code 3") && crash.Contains("Fake crash"), "a crash is reported");
    Next("garbage");
    Check((await Ask()).Error is { } garbage && !garbage.Contains('<') && !garbage.Contains('{'), "garbage is reported, cleaned");
    Check(heard.Contains("Here is <b>your</b> plan: {\"events\": [oops"), "and kept word for word for a problem report");
    Next("limit");
    Check((await Ask()).Error == "Claude Code said: Usage limit reached", "Claude's own error is passed on");
    Next("hang");
    var clock = Stopwatch.StartNew();
    Check((await Ask(2)).Error.Contains("did not answer") && clock.Elapsed.TotalSeconds < 6, "a hang ends at the time limit");
    Next("hang");
    using var stop = new CancellationTokenSource(500);
    Check((await Ask(20, stop.Token)).Error == "Cancelled.", "a talk can be cancelled");
    await Task.Delay(300);
    Check(Running() <= 1, "no process is left running");
    Check((await Programs.Ask(Service.All[0], Path.Combine(folder, "nothing.exe"), "haiku", "low", "", "", [], TimeSpan.FromSeconds(2), default)).Error.StartsWith("Could not run"), "a missing program is reported");
    Check(Programs.Find("claude", @"C:\Windows\System32\cmd.exe") != null && Programs.Find("claude", Path.Combine(folder, "x.cmd")) == null, "scripts are refused");

    // The same with Codex and Antigravity.
    string Sent(string what) => File.ReadAllText(Directory.GetFiles(folder, what + "-*.txt").Order().Last());
    Next("answer", """{"reason":"é😀"}""");
    reply = await AskAs("codex", "gpt-6.2-sol", "max");
    sent = Sent("args").ReplaceLineEndings("\n");
    Check((string)reply.Answer?["reason"] == "é😀" && Sent("prompt") == "Héllo \"wörld\" \ud83d\ude00\nline 2", "Codex: report and answer arrive intact " + reply.Error);
    Check(sent.Contains("--model\ngpt-6.2-sol\n") && sent.Contains("model_reasoning_effort=\"max\"") && sent.Contains("features.shell_tool=false") && sent.EndsWith("-\n"), "Codex: model, reasoning level and no tools");
    Check(File.ReadAllText(JsonSerializer.Deserialize<string>(Regex.Match(sent, "model_instructions_file=(\".*\")").Groups[1].Value)) is { } file && file.Contains(Protocol.Rules) && file.Contains(Protocol.Schema), "Codex: rules and schema are in the file it is told to read");
    Next("refuse");
    Check((await AskAs("codex", "x", "low")).Error == "Codex said: No such model.", "Codex: its own error is passed on");
    Next("crash");
    Check((await AskAs("codex", "x", "low")).Error is { } stopped && stopped.Contains("code 3") && stopped.Contains("Fake crash"), "Codex: a crash is reported");
    Next("answer", """{"reason":"é😀"}""");
    reply = await AskAs("antigravity", "gemini-helium", "max");
    Check((string)reply.Answer?["reason"] == "é😀" && Sent("args").Contains("gemini-helium-high"), "Antigravity: the answer arrives, and the level goes into the model name " + reply.Error);
    Check(Sent("prompt").TrimEnd() is { } line && !line.Contains('\n') && (string)JsonNode.Parse(line)["message"]["content"] is { } told && told.StartsWith(Protocol.Rules) && told.EndsWith("Héllo \"wörld\" \ud83d\ude00\nline 2"), "Antigravity: rules and report are one line");
    Next("answer", """{"reason":"x"}""");
    Check((await AskAs("antigravity", "gemini-4-neon-low", "low")).Error == null && Sent("args").ReplaceLineEndings("\n").Contains("\ngemini-4-neon-low\n"), "Antigravity: an exact model name stays as it is");
    Next("failed");
    Check((await AskAs("antigravity", "x", "low")).Error == "Antigravity said: Quota used up", "Antigravity: its own error is passed on");

    // Only ever on the player's plan, unless they chose to pay with a key.
    string[] costly = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CODEX_API_KEY", "OPENAI_API_KEY", "OPENAI_BASE_URL"], plan = ["CLAUDE_CODE_OAUTH_TOKEN", "CODEX_ACCESS_TOKEN"];
    foreach (string name in (string[])[.. costly, .. plan]) Environment.SetEnvironmentVariable(name, "x");
    foreach (var (id, starts) in new[] { ("claude", new[] { "ANTHROPIC_", "CLAUDE_CODE_USE_" }), ("codex", ["OPENAI_", "CODEX_API_KEY"]) })
    {
        Next("answer", """{"reason":"x"}""");
        reply = await AskAs(id, "x", "low");
        var passed = Sent("env").ReplaceLineEndings("\n").Split('\n');
        Check(reply.Error == null && !passed.Any(name => starts.Any(name.StartsWith)) && plan.All(passed.Contains), $"{id}: keys, cloud services and other addresses are not passed on, plan logins are {reply.Error}");
        Check(passed.Contains("CLAUDE_CODE_ENTRYPOINT") && passed.Contains("CODEX_INTERNAL_ORIGINATOR_OVERRIDE"), $"{id}: is told who asks");
        Check(passed.Contains("CLAUDE_CODE_DISABLE_TERMINAL_TITLE") && passed.Contains("TTL=5m"), $"{id}: is told not to name the session, and how long to keep the report");
    }
    Next("answer", """{"reason":"x"}""");
    reply = await AskAs("claude-key", "x", "low");
    Check(reply.Error == null && costly.All(Sent("env").ReplaceLineEndings("\n").Split('\n').Contains) && !Sent("args").Contains("--setting-sources"), "Claude Code with a key: keys, cloud services and its settings files count " + reply.Error);
    File.WriteAllText(Path.Combine(folder, $"answer-{++count:00}.json"), """{"answer":{"reason":"x"},"modelUsage":{"claude-sonnet-5-6":{"inputTokens":10,"outputTokens":7,"costUSD":0.02,"costBasis":"list"}}}""");
    Check((await AskAs("claude-key", "sonnet", "low")).Used is { Read: 10, Written: 7, Dollars: > 0.0199 and < 0.0201 }, "Claude Code with a key: what a request cost arrives");
    Check(Programs.ReadClaude("x", """{"is_error":true,"result":"no","modelUsage":{"a":{"inputTokens":10,"outputTokens":7,"costUSD":0.5,"costBasis":"list"}}}""", "", 1) is { Error: "x said: no", Used.Dollars: 0.5 }, "and also when the answer is an error");
    async Task<bool> Refused(string id, string login, string because = "is not signed in with a ")
    {
        int prompts = Directory.GetFiles(folder, "prompt-*.txt").Length;
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", login);
        var refusal = await AskAs(id, "x", "low");
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", null);
        return refusal.Unsent && refusal.Error.Contains(because) && Directory.GetFiles(folder, "prompt-*.txt").Length == prompts;
    }
    foreach (string login in (string[])["none", "api_key", "api_key_helper", "third_party", "something_new"]) Check(await Refused("claude", login), $"Claude Code: with the login \"{login}\" nothing is asked and the player is told");
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "oauth_token");
    Check(await Programs.SignInProblem(Service.Get("claude"), me, default) == null, "Claude Code: a plan token is fine");
    Check(await Refused("claude-key", "claude.ai") && await Refused("claude-key", "oauth_token") && await Refused("claude-key", "none") && await Refused("claude-key", "", ""), "Claude Code with a key: on a plan, signed out or with an unreadable answer, nothing is asked");
    foreach (string name in (string[])[.. costly, .. plan]) Environment.SetEnvironmentVariable(name, null);
    Check(await Refused("claude", "oauth_token"), "Claude Code: a token from somewhere else is not");
    Check(await Refused("claude-key", "oauth_token"), "Claude Code with a key: a token from its settings files is no key either");
    Environment.SetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN", "x");
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "oauth_token");
    Check(await Programs.SignInProblem(Service.Get("claude-key"), me, default) == null && await Programs.SignInProblem(Service.Get("claude"), me, default) != null, "Claude Code with a key: the token of a gateway is fine, but never on the plan");
    Environment.SetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN", null);
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", null);
    Check(await Refused("codex", "none") && await Refused("codex", "api_key") && await Refused("antigravity", "none"), "Codex and Antigravity: signed out or with a key, nothing is asked");
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "none");
    Check(Service.All.Where(each => each.Program != null).All(each => Programs.SignInProblem(each, me, default).Result == Programs.NotSignedIn(each)), "signed out is told apart from every other problem, so the settings can show how to sign in");
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", null);
    if (OperatingSystem.IsWindows())
    {
        // The command is pasted into PowerShell, so that has to understand it. This program answers "login --status" as Antigravity would.
        string strange = Directory.CreateDirectory(Path.Combine(folder, "O'Brien $x (1)")).FullName;
        File.WriteAllText(Path.Combine(strange, "say.cmd"), "@echo said %*");
        using var shell = Process.Start(new ProcessStartInfo("powershell", ["-NoProfile", "-Command", Programs.SignInCommand(Service.Get("claude-key"), Path.Combine(strange, "say.cmd"))]) { RedirectStandardOutput = true });
        string said = shell.StandardOutput.ReadToEnd().Trim();
        Check(said == "said auth login --console", "the command to sign in works in PowerShell, whatever the folder is called: " + said);
    }
    Check(await Refused("claude", "crash", "Fake crash") && await Refused("codex", "crash", "Fake crash"), "a crash of the sign-in check is reported as one");
    Check(Service.All.Where(each => each.Program != null && each.Id != "claude-key").All(each => Programs.SignInProblem(each, me, default).Result == null), "signed in with the plan, nothing is wrong");

    // How much of the plan is used.
    int before = Directory.GetFiles(folder, "prompt-*.txt").Length;
    var limits = await Programs.PlanLimits(Service.Get("claude"), me, default);
    Check(limits is [{ Name: Programs.FiveHours, Percent: 42, Model: null, Resets: { } reset }, { Name: Programs.Weekly, Percent: 87 }, { Percent: 12, Model: "Fable", Resets: null }] && reset.ToUnixTimeSeconds() == 1798211400, "Claude Code: the limits of the plan are read");
    limits = await Programs.PlanLimits(Service.Get("codex"), me, default);
    Check(limits is [{ Name: Programs.FiveHours, Percent: 0, Resets: { } next }, { Name: Programs.Weekly, Percent: 100, Resets: null }] && next.ToUnixTimeSeconds() == 1798223397, "Codex: the limits of the plan are read");
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "none");
    clock.Restart();
    Check(await Programs.PlanLimits(Service.Get("claude"), me, default) == null && await Programs.PlanLimits(Service.Get("codex"), me, default) == null && await Programs.PlanLimits(Service.Get("claude"), Path.Combine(folder, "nothing.exe"), default) == null && clock.Elapsed.TotalSeconds < 15, "signed out or missing, there are none, and that is known at once");
    Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", null);
    Check(Directory.GetFiles(folder, "prompt-*.txt").Length == before && Running() <= 1, "reading them asks nothing and leaves no process running");

    // The web services, played by a small server of our own.
    const string Key = "sk-secret-0123456789";
    using var server = new HttpListener();
    int port;
    using (var any = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) { any.Start(); port = ((IPEndPoint)any.LocalEndpoint).Port; }
    string address = $"http://localhost:{port}/v1";
    server.Prefixes.Add(address + "/");
    server.Start();
    async Task<(AiReply reply, JsonObject[] sent, string auth)> Web(string effort, string key, double seconds, params (int code, string body)[] answers)
    {
        var asking = WebAi.Ask("Testco", address + "/", key, "some/model:1", effort, "RULES", """{"type":"object"}""", "Héllo", TimeSpan.FromSeconds(seconds), default, text => heard = text);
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
    Check(heard.StartsWith("(401) {") && heard.Contains("(key)") && !heard.Contains(Key), "what the service sent is kept for a problem report, without the key: " + heard);
    string[] shapes = ["""[{"error":{"code":400,"message":"why"}}]""", """{"detail":"why"}""", """{"code":"x","error":"why"}"""];
    foreach (string shape in shapes) Check((await Web("low", Key, 20, (429, shape))).reply.Error == "Testco said (429): why", "error text is found in " + shape);
    foreach (string bad in (string[])["<html>", "[]", "{}", Says("no plan today"), Says("{oops}"), Says(null), Says("[1]"), Says("""{"a":1,"a":2}""")])
        Check((await Web("low", Key, 20, (200, bad))).reply is { Answer: null, Error: { } none } && none.StartsWith("Testco gave no usable answer.") && none.Contains("context length"), "no usable answer: " + bad);
    Check((await Web("low", Key, 20, (404, "404 page not found"))).reply.Error == "Testco said (404): Not Found", "an error without a text still says something");
    Check((await Web("low", Key, 20, (200, """{"error":"Unexpected endpoint"}"""))).reply.Error == "Testco gave no usable answer. Unexpected endpoint", "the context length is not blamed for other errors");
    Check((await Web("low", Key, 1, (0, ""))).reply.Error == "Testco did not answer within 1 seconds.", "a silent service ends at the time limit");
    web = await Web("low", Key, 20, (200, """{"usage":{"prompt_tokens":3},"choices":[{"message":{"content":"{}"}}]}"""));
    Check(web.reply.Error.Contains("only part of the report"), "a report that was cut off is noticed");
    Check(web.reply.Used is { Read: 3, Dollars: null }, "and it still counts");
    web = await Web("low", Key, 20, (400, Refusal), (200, """{"usage":{"prompt_tokens":30,"completion_tokens":4,"cost":0.5},"choices":[]}"""));
    Check(web.reply is { Answer: null, Used: { Read: 30, Written: 4, Dollars: 0.5 } }, "an answer that is no good still costs, one that was refused doesn't");
    var listing = WebAi.Models(address, "");
    var asked = await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
    asked.Response.Close(Encoding.UTF8.GetBytes("""{"data":[{"id":"qwen3:8b"},{"id":5},{"id":"mistral"}]}"""), false);
    Check(asked.Request.Url.AbsolutePath == "/v1/models" && (await listing).SequenceEqual(["mistral", "qwen3:8b"]), "the models of a local server are listed");
    // What is on this computer: only what "has" says is installed, and our server as the local one.
    async Task<Found> Look(string has, string models = null, bool onlyLocal = false, params string[] first)
    {
        var looking = Service.OnThisComputer(onlyLocal, name => has.Split(' ').Contains(name) ? name : null, [.. first, address]);
        if (models != null) (await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10))).Response.Close(Encoding.UTF8.GetBytes(models), false);
        return await looking;
    }
    const string One = """{"data":[{"id":"nomic-embed-text"},{"id":"gpt-oss:120b-cloud"},{"id":"glm-4.6:cloud"},{"id":"qwen3:8b"}]}""", Two = """{"data":[{"id":"qwen3:8b"},{"id":"mistral"}]}""", None = """{"data":[]}""";
    Check((await Look("agy codex claude")).Service.Id == "claude" && await Look("agy codex") is { Service.Id: "codex", Model: "gpt-6.2-sol" }, "the best tested program on this computer comes first");
    Check(await Look("agy", One) == new Found(Service.Get("local"), address, "qwen3:8b") && await Look("", Two, false, "http://127.0.0.1:47833/v1") == new Found(Service.Get("local"), address, ""), "a local model is found at the second address too, and only chosen if there is just one");
    Check((await Look("agy", None)).Service.Id == "antigravity" && await Look("", None) == null, "Antigravity comes last, and without anything there is nothing");
    Check(await Look("", """{"data":[{"id":"glm-4.6:cloud"}]}""") == null, "a model on Ollama's own servers is never taken for a local one");
    Check(await Look("claude agy", None, onlyLocal: true) == null, "whoever chose a local model gets nothing else");
    server.Stop();
    Check((await WebAi.Models(address, "")).Count == 0, "no server, no models");
    Check(Service.All.All(each => Uri.TryCreate(each.Page, UriKind.Absolute, out var page) && page.Scheme == "https"), "every service has a page to get it from");
    Check((await Web("low", Key, 20)).reply.Error.StartsWith("Could not reach Testco"), "a service that is not there is reported");
    Check(Service.All.All(each => each.Models.Length == 0 || each.Models.Any(model => model.id == each.DefaultModel)) && Service.All.Select(each => each.Id).Distinct().Count() == Service.All.Length, "every default model is in its list");

    CostsAddUp(Check);
    CustomEvents(Check);
    NothingInTheBase(Check);
    NoPrivatePaths(Check);
    Console.WriteLine(failed == 0 ? "PASS" : $"FAIL {failed}");
    return failed;
}

// Answers as in the services' documentation, and the amounts by hand from their price lists.
static void CostsAddUp(Action<bool, string> check)
{
    static JsonObject Object(string json) => JsonNode.Parse(json).AsObject();
    DateTime quiet = new(2026, 12, 25, 12, 0, 0), peak = new(2026, 12, 25, 9, 59, 0), weekend = new(2026, 12, 26, 9, 0, 0);
    void Web(string what, string model, string usage, long read, long written, double? dollars, DateTime? when = null)
    {
        var used = Costs.OfWeb(Object($$"""{"usage":{{usage}}}"""), model, when ?? quiet);
        check(used != null && (used.Read, used.Written) == (read, written) && (dollars == null ? used.Dollars == null : Math.Abs(used.Dollars.Value - dollars.Value) < 1e-6 * Math.Max(0.1, dollars.Value)), $"cost: {what}: {used}");
    }
    Web("OpenAI, thinking is part of what was written", "gpt-6.2-sol", """{"prompt_tokens":10000,"completion_tokens":2000,"total_tokens":12000,"completion_tokens_details":{"reasoning_tokens":1500}}""", 10000, 2000, 0.04);
    Web("OpenAI, 1,000 new, 4,000 from the cache and 7,000 into it", "gpt-6.2-sol", """{"prompt_tokens":12000,"completion_tokens":0,"total_tokens":12000,"prompt_tokens_details":{"cached_tokens":4000,"cache_write_tokens":7000}}""", 12000, 0, 0.0199);
    Web("Google, thinking is only in the total", "gemini-helium", """{"prompt_tokens":10000,"completion_tokens":500,"total_tokens":12500}""", 10000, 2500, 0.03375);
    const string Deep = """{"prompt_tokens":10000,"completion_tokens":1000,"total_tokens":11000,"prompt_cache_hit_tokens":4000,"prompt_cache_miss_tokens":6000,"prompt_tokens_details":{"cached_tokens":4000}}""";
    Web("DeepSeek", "deepseek-flash", Deep, 10000, 1000, 0.001512);
    Web("DeepSeek at its peak hours", "deepseek-flash", Deep, 10000, 1000, 0.003024, peak);
    Web("DeepSeek at the weekend", "deepseek-flash", Deep, 10000, 1000, 0.001512, weekend);
    Web("Mistral", "mistral-large-4-0", """{"prompt_tokens":77,"completion_tokens":1114,"total_tokens":1191}""", 77, 1114, 0.0023933);
    Web("Qwen, from the cache", "qwen3.7-plus", """{"prompt_tokens":3019,"completion_tokens":104,"total_tokens":3123,"prompt_tokens_details":{"cached_tokens":2048}}""", 3019, 104, 0.00071864);
    Web("OpenRouter says it itself", "~openai/gpt-sol-latest", """{"prompt_tokens":194,"completion_tokens":2,"total_tokens":196,"cost":0.95,"cost_details":{"upstream_inference_cost":19},"is_byok":false}""", 194, 2, 0.95);
    Web("OpenRouter with the player's own key", "x/y", """{"prompt_tokens":194,"completion_tokens":2,"total_tokens":196,"cost":0.95,"cost_details":{"upstream_inference_cost":19},"is_byok":true}""", 194, 2, 19.95);
    Web("a free model costs nothing", "x/y:free", """{"prompt_tokens":194,"completion_tokens":2,"cost":0}""", 194, 2, 0);
    Web("a model without a known price", "gpt-7", """{"prompt_tokens":10000,"completion_tokens":2000}""", 10000, 2000, null);
    Web("numbers that can't be", "gpt-6-luna", """{"prompt_tokens":100,"completion_tokens":-5,"total_tokens":"x","prompt_tokens_details":{"cached_tokens":900}}""", 100, 0, 0.000001);
    foreach (string none in (string[])["{}", """{"usage":null}""", """{"usage":[]}""", """{"usage":{"prompt_tokens":"many"}}"""]) check(Costs.OfWeb(Object(none), "gpt-6.2-sol", quiet) == null, "cost: no tokens, no amount: " + none);
    check(Costs.OfWeb(null, "gpt-6.2-sol", quiet) == null, "cost: an answer that is no object has none");

    // Recorded from a real session of Claude Code, whose amount fits Anthropic's price list. costBasis is from the documentation.
    const string Real = """{"inputTokens":1036,"outputTokens":2975,"thinkingTokens":793,"cacheReadInputTokens":713941,"cacheCreationInputTokens":64616,"webSearchRequests":0,"costUSD":0.7233602,"costBasis":"BASIS"}""";
    Used Claude(string basis, string more = "") => Costs.OfClaude(Object("""{"total_cost_usd":9,"modelUsage":{"claude-opus-5-5":REAL}}""".Replace("REAL", Real.Replace("BASIS", basis) + more)));
    check(Claude("list") is { Read: 779593, Written: 2975, Dollars: { } opus } && Math.Abs(opus - 0.7233602) < 1e-6 && Math.Abs((1036 * 4 + 2975 * 20 + 713941 * 0.2 + 64616 * 8) / 1e6 - 0.7233602) < 1e-9, "cost: Claude Code says it itself, and the cache counts as read");
    check(Claude("managed", ""","claude-haiku-5-5":{"inputTokens":10,"outputTokens":5,"costUSD":0.5,"costBasis":"list"}""") is { Read: 779603, Written: 2980, Dollars: > 1.22 and < 1.23 }, "cost: every model Claude Code used counts");
    check(Claude("unknown") is { Read: 779593, Dollars: null } && Claude("") is { Dollars: null }, "cost: a price Claude Code only guessed is not shown");
    check(Costs.OfClaude([]) == null && Costs.OfClaude(Object("""{"modelUsage":{"x":5}}""")) == null, "cost: without tokens there is none");

    string[] own = ["claude", "claude-key", "codex", "antigravity", "local", "openrouter"]; // These say it themselves, or cost nothing.
    check(Service.All.Where(each => !own.Contains(each.Id)).SelectMany(each => each.Models).Where(model => !Costs.Knows(model.id)).Select(model => model.id).ToList() is { Count: 0 }, "cost: every model to choose from has a price");
    check(string.Join(" ", Service.All.Where(each => each.Paid).Select(each => each.Id)) == "claude-key openai gemini qwen mistral deepseek openrouter", "cost: plans and local models have none");
}

// The compiler and its strict check, against the installed game's libraries.
static void CustomEvents(Action<bool, string> check)
{
    string game = Environment.GetEnvironmentVariable("RIMWORLD_DIR") ?? @"C:\Program Files (x86)\Steam\steamapps\common\RimWorld", mod = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "custom-events", "mod", "Assemblies", "Unwritten.CustomEvents.dll"));
    if (!File.Exists(mod) || !Directory.Exists(game)) { check(false, "custom events: build the add-on first, and set RIMWORLD_DIR if the game is somewhere else"); return; }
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

    var example = Build(EventProtocol.WriterExample);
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
    var copies = Build(Start("""
        var around = GenAdj.CardinalDirections.ToList(); around.Shuffle(); around[0] = IntVec3.North; Array.Sort(new[] { 2, 1 }); int[] mine = { 1, 2 }; Array.Reverse(mine); GenCollection.SortBy(around, c => c.x);
        foreach (var side in GenAdj.CardinalDirections.Reverse()) { var cell = Map.Center + side; cell.x++; } var first = GenAdj.CardinalDirections[0]; first.x = 5; var spot = IntVec3.Invalid; spot = Map.Center; spot.z = 1;
        var sides = GenAdj.DiagonalDirections; sides = GenAdj.CardinalDirections; int count = sides.Length; count++; bool allowed = Thing.allowDestroyNonDestroyable; allowed = true; var def = ThingDefOf.Steel; def = ThingDefOf.WoodLog;
        var parts = ThingDefOf.Human.race.body.AllParts.ToList(); parts.Clear(); var label = def.label; label = label.Remove(1); string name = def.LabelCap; name += "x"; var wanted = new List<ThingDef>(); wanted.Add(ThingDefOf.Steel); wanted.Remove(def);
        var weather = Find.CurrentMap.weatherManager; weather.curWeatherAge = 0; Find.TickManager.CurTimeSpeed = TimeSpeed.Normal; Map.weatherManager.curWeatherAge++;
        foreach (var pawn in Colonists) { var health = pawn.health; health.hediffSet.hediffs.RemoveAll(h => h.def.isBad); pawn.needs.mood.CurLevel = 1; } End();
        """));
    check(copies.Image != null, "copies, the event's own lists and the state of this game may be changed: " + copies.Problems);

    // Each of these must be refused by the check of the finished library or by a rule about the source.
    foreach (var (what, body, more) in new[]
    {
        ("files", """System.IO.File.WriteAllText("x", "y");""", ""), ("programs", """System.Diagnostics.Process.Start("calc");""", ""),
        ("the internet", "new System.Net.Http.HttpClient();", ""), ("types at run time", """Memory["x"] = typeof(string).FullName;""", ""), ("GetType", "var a = this.GetType().Assembly;", ""),
        ("GetType on a thing", "var a = Map.GetType();", ""), ("reflection by the game", """GenTypes.GetTypeInAnyAssembly("System.IO.File");""", ""), ("dynamic", "dynamic d = Map; d.Dispose();", ""),
        ("our own AI runner", """Programs.Find("claude", "");""", ""), ("our own web access", """WebAi.Models("", "");""", ""), ("the API key", """Memory["x"] = Settings.Current.Key;""", ""), ("our settings", "Settings.Current.aiOn = false;", ""), ("the game's folders", "Memory[\"x\"] = GenFilePaths.ConfigFolderPath;", ""),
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
        ("changing a definition's list in a variable", "var stats = ThingDefOf.Steel.statBases; stats.Clear();", ""),
        ("shuffling the game's own list", "GenAdj.CardinalDirections.Shuffle();", ""), ("changing the game's own array", "GenRadial.RadialPattern[0] = IntVec3.Zero;", ""), ("one part of a value in it", "GenRadial.RadialPattern[0].x++;", ""), ("a switch of the game", "Thing.allowDestroyNonDestroyable = true;", ""),
        ("a definition through a method of the game", "ThingDefOf.Steel.SetStatBaseValue(StatDefOf.MarketValue, 100);", ""), ("a definition's shortcut", "ThingDefOf.Steel = ThingDefOf.WoodLog;", ""), ("the game's own array by ref", "ref var cell = ref GenAdj.CardinalDirections[0]; cell = IntVec3.Zero;", ""),
        ("sorting it with Array", "Array.Sort(GenRadial.RadialPatternRadii);", ""), ("turning it around with Array", "System.Array.Reverse(GenAdj.CardinalDirections);", ""), ("filling it", "Array.Fill(GenAdj.CardinalDirections, IntVec3.Zero);", ""),
        ("shuffling it without the dot", "GenList.Shuffle(GenAdj.CardinalDirections);", ""), ("shuffling it in a variable", "var d = GenAdj.CardinalDirections; d.Shuffle();", ""), ("over two variables", "var d = GenAdj.CardinalDirections; IList<IntVec3> e = d; GenList.Shuffle(e);", ""),
        ("changing it in a variable", "var d = GenAdj.CardinalDirections; d[0] = IntVec3.Zero;", ""),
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

    var (nothing, all, wanted) = EventCompiler.Build(Start("int x = Colonists.Cont; Def<ThingDef>(\"Steeel\");", "private int days;"), references, Allowed.Names);
    check(nothing == null && all.Any(problem => problem.Contains("no fields")) && all.Any(problem => problem.Contains("CS1061")) && wanted.Contains(("Verse.ThingDef", "Steeel")), "different kinds of mistakes are told at once: " + string.Join(" | ", all));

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

// Unwritten itself can't compile or load code, starts no hidden game and tells the AI nothing of custom events. Only the add-on does.
static void NothingInTheBase(Action<bool, string> check)
{
    string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")), mod = Path.Combine(root, "mod"), compiler = Path.Combine(root, "custom-events", "mod", "Compiler");
    if (!File.Exists(Path.Combine(mod, "Assemblies", "Unwritten.dll"))) { check(false, "the base: build the mod first"); return; }
    var libraries = Directory.GetFiles(mod, "*.dll", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(mod, file)).ToList();
    check(libraries is [var only] && only == Path.Combine("Assemblies", "Unwritten.dll"), "the base has one library, its own. A mod/Compiler from before the add-on can be deleted: " + string.Join(", ", libraries));
    byte[] image = File.ReadAllBytes(Path.Combine(mod, "Assemblies", "Unwritten.dll"));
    using var library = new PEReader(new MemoryStream(image));
    var reader = library.GetMetadataReader();
    // What it uses from outside. Only reading types and code is fine: Harmony needs that.
    var uses = reader.TypeReferences.Select(handle => reader.GetString(reader.GetTypeReference(handle).Name)).Concat(reader.MemberReferences.Select(handle => reader.GetMemberReference(handle)).Where(member => member.Parent.Kind == HandleKind.TypeReference)
        .Select(member => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)member.Parent).Name) + "." + reader.GetString(member.Name)));
    var found = uses.Where(name => name.StartsWith("Assembly.Load") || name is "AssemblyLoadContext" or "AssemblyBuilder" or "DynamicMethod" or "CSharpCompilation" or "AppDomain.Load" or "Environment.get_ProcessPath").Distinct()
        .Concat(new[] { "-headless", "custom event", "customEvents", "CodeAnalysis" }.Where(word => new[] { Encoding.UTF8, Encoding.Unicode }.Any(encoding => image.AsSpan().IndexOf(encoding.GetBytes(word)) >= 0))).ToList();
    check(found.Count == 0, "and it can't load code or start the game, and has no custom events: " + string.Join(", ", found));
    check(!(Protocol.Rules + Protocol.AnswerRulesFor(true, true) + Protocol.WithAnswer(Protocol.Schema) + Protocol.ChapterRules + Protocol.ChapterSchema).Contains("custom", StringComparison.OrdinalIgnoreCase), "the AI hears nothing of them");
    check(File.Exists(Path.Combine(compiler, "Roslyn-ThirdPartyNotices.rtf")) && File.ReadAllText(Path.Combine(compiler, "Roslyn-LICENSE.txt")).Contains("Permission is hereby granted"), "the compiler comes with its licence texts");
}

// The debug data in our libraries gives the player's error logs line numbers. It must not tell who built them and where.
static void NoPrivatePaths(Action<bool, string> check)
{
    string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")).TrimEnd('\\', '/');
    string[] secrets = [.. new[] { root, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }.SelectMany(path => new[] { path, path.Replace('\\', '/'), path.Replace("\\", "\\\\") }).Distinct()]; // Also as in JSON.
    foreach (string file in new[] { Path.Combine(root, "mod", "Assemblies", "Unwritten.dll"), Path.Combine(root, "custom-events", "mod", "Assemblies", "Unwritten.CustomEvents.dll"), Path.Combine(root, "custom-events", "mod", "Compiler", "Unwritten.Compiler.dll") })
    {
        if (!File.Exists(file)) { check(false, "no private paths: build the mod first: " + file); continue; }
        byte[] image = File.ReadAllBytes(file);
        var found = new List<string>();
        // Latin1 keeps every byte, so text in any encoding can be found in it.
        void Look(string where, byte[] bytes)
        {
            string text = Encoding.Latin1.GetString(bytes);
            if (secrets.Any(secret => new[] { Encoding.UTF8, Encoding.Unicode }.Any(encoding => text.Contains(Encoding.Latin1.GetString(encoding.GetBytes(secret)), StringComparison.OrdinalIgnoreCase)))) found.Add(where);
        }
        Look("the library", image);
        using var library = new PEReader(new MemoryStream(image));
        var embedded = library.ReadDebugDirectory().Single(entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
        using var raw = new MemoryStream();
        using (var packed = new DeflateStream(new MemoryStream(image, embedded.DataPointer + 8, embedded.DataSize - 8), CompressionMode.Decompress)) packed.CopyTo(raw); // After "MPDB" and the size.
        Look("the debug data", raw.ToArray()); // With every blob in it, such as Source Link.
        using var symbols = library.ReadEmbeddedPortablePdbDebugDirectoryData(embedded);
        var reader = symbols.GetMetadataReader();
        // Names of files are stored in parts, so they are not found above.
        var documents = reader.Documents.Select(handle => reader.GetString(reader.GetDocument(handle).Name)).ToList();
        foreach (string name in documents) Look("document " + name, Encoding.UTF8.GetBytes(name));
        int lines = reader.MethodDebugInformation.Sum(handle => reader.GetMethodDebugInformation(handle).GetSequencePoints().Count());
        check(found.Count == 0 && documents.Count > 0 && lines > 0, $"no private paths in {Path.GetFileName(file)}, but {lines} line numbers in {documents.Count} files like {documents.FirstOrDefault()}: {string.Join(", ", found)}");
    }
}
