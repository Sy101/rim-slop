using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Unwritten;

// Unsent: it failed before anything was asked, so it cost no request.
// Used: what it cost, also when the answer was no good. Null if the service didn't say.
public sealed record AiReply(JsonObject Answer, string Error, bool Unsent = false, Used Used = null);

// One limit of the player's plan. Model: the only one it counts for, or null for all.
public sealed record PlanLimit(string Name, int Percent, DateTimeOffset? Resets, string Model = null);

// Starts the player's own AI program (Claude Code, Codex or Antigravity) as "text in, JSON out" with its tools off, so it runs on their plan.
// Knows nothing about the game, and never reads a login itself.
public static class Programs
{
    private static readonly HashSet<Process> Running = [];

    static Programs() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        lock (Running)
            foreach (var process in Running) Kill(process);
    };

    // Only real programs: Windows runs .cmd files through a shell, which is not safe for our arguments.
    public static string Find(string name, string chosen)
    {
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            chosen = chosen.Trim().Trim('"');
            return File.Exists(chosen) && !IsScript(chosen) ? chosen : null;
        }
        string file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules");
        var folders = new List<string> { Path.Combine(home, ".local", "bin") };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        folders.Add(Path.Combine(npm, "@anthropic-ai", "claude-code", "bin"));
        // npm puts only a script on the PATH. The real Codex is deep inside its package.
        var (package, target) = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? ("codex-win32-arm64", "aarch64-pc-windows-msvc") : ("codex-win32-x64", "x86_64-pc-windows-msvc");
        folders.Add(Path.Combine(npm, "@openai", "codex", "node_modules", "@openai", package, "vendor", target, "bin"));
        folders.Add(Path.Combine(local, "Programs", "OpenAI", "Codex", "bin"));
        folders.Add(Path.Combine(local, "agy", "bin"));
        folders.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
        return folders.Select(folder => Path.Combine(folder.Trim('"'), file)).FirstOrDefault(File.Exists);
    }

    private static bool IsScript(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".cmd" or ".bat" or ".ps1" or ".js";

    // Never throws: every problem comes back as AiReply.Error. "heard" gets what came back, word for word.
    // "talk" is the report and what was added to it since, each part as it was sent before: Claude then reads the earlier ones from its cache, which costs much less.
    public static async Task<AiReply> Ask(Service service, string program, string model, string effort, string rules, string schema, IReadOnlyList<string> talk, TimeSpan timeout, CancellationToken cancel, Action<string> heard = null)
    {
        try
        {
            if (await SignInProblem(service, program, cancel) is { } problem) return new AiReply(null, problem + " See the settings.", Unsent: true);
            string[] arguments = service.Id switch
            {
                "codex" => CodexArguments(model, effort, Protocol.InText(rules, schema)),
                "antigravity" => AntigravityArguments(service, model, effort),
                _ =>
                [
                    .. NoSettings(service), "-p", "--model", model, "--effort", effort, "--safe-mode", "--tools", "", "--strict-mcp-config",
                    "--disable-slash-commands", "--no-session-persistence", "--system-prompt", rules,
                    "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--json-schema", schema,
                ],
            };
            string message = string.Concat(talk);
            // Antigravity has no place for rules, and reads one JSON message per line.
            if (service.Id == "antigravity")
                message = new JsonObject { ["event"] = "user", ["message"] = new JsonObject { ["content"] = $"{Protocol.InText(rules, schema)}\n\n=== THE REPORT ===\n{message}" } }.ToJsonString() + "\n";
            else if (service.Program == "claude")
                message = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray([.. talk.Select(part => new JsonObject { ["type"] = "text", ["text"] = part })]) } }.ToJsonString() + "\n";

            var (output, errors, exitCode) = await Run(service, program, arguments, message, timeout, cancel);
            if (service.Program == "claude") output = LastWord(output);
            heard?.Invoke($"(code {exitCode}) {output}\n{errors}");
            return service.Id switch
            {
                "codex" => ReadCodex(service.Name, output, errors, exitCode),
                "antigravity" => ReadAntigravity(service.Name, output, errors, exitCode),
                _ => ReadClaude(service.Name, output, errors, exitCode),
            };
        }
        catch (Exception e)
        {
            return new AiReply(null, Broke(service, e, timeout, cancel));
        }
    }

    private static string Broke(Service service, Exception e, TimeSpan timeout, CancellationToken cancel) =>
        e is not OperationCanceledException ? $"Could not run {service.Name}: {e.Message}"
        : cancel.IsCancellationRequested ? "Cancelled." : $"{service.Name} did not answer within {timeout.TotalSeconds:0} seconds.";

    // Runs the program to its end, or only to the first line that contains "until". Throws when it can't start, takes too long or is cancelled.
    private static async Task<(string output, string errors, int exitCode)> Run(Service service, string program, string[] arguments, string input, TimeSpan timeout, CancellationToken cancel, string until = null)
    {
        // An empty folder, so the program has no project to look at.
        string folder = Path.Combine(Path.GetTempPath(), "Unwritten-empty");
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // These come before the plan's login: a key or cloud service would cost extra, and another address would get the login.
        // CLAUDE_CODE_OAUTH_TOKEN and CODEX_ACCESS_TOKEN stay, because they are plan logins.
        string[] notThePlan = service.Id switch { "claude" => ["ANTHROPIC_", "CLAUDE_CODE_USE_"], "codex" => ["CODEX_API_KEY", "OPENAI_"], _ => [] };
        foreach (string name in start.Environment.Keys.Where(name => notThePlan.Any(each => name.StartsWith(each, StringComparison.OrdinalIgnoreCase))).ToList()) start.Environment.Remove(name);
        // Says openly who is asking, as T3 Code does. Each program reads only its own.
        start.Environment["CLAUDE_CODE_ENTRYPOINT"] = "unwritten";
        start.Environment["CODEX_INTERNAL_ORIGINATOR_OVERRIDE"] = "Unwritten";
        // Claude Code would send the whole report a second time, to a small model, only to name the session.
        start.Environment["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"] = "1";
        // On a plan it pays 2 times the price to keep a report for an hour, and 1.25 times for 5 minutes. The next report is a new one, and mostly comes sooner than that.
        start.Environment["CLAUDE_CODE_PROMPT_CACHE_TTL"] = "5m";

        using var process = Process.Start(start);
        lock (Running) Running.Add(process);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            var output = until == null ? process.StandardOutput.ReadToEndAsync(limit.Token) : LineWith(process.StandardOutput, until, limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                // The colony text goes through stdin: it is too long, and too untrusted, for a command line.
                await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
                if (until == null) process.StandardInput.Close();
                else await process.StandardInput.FlushAsync(limit.Token); // Codex gives no answer once its input is closed.
            }
            catch (IOException) { } // It stopped before reading everything. Its output says why.
            if (until != null) return (await output, "", 0);
            await process.WaitForExitAsync(limit.Token);
            return (await output, await errors, process.ExitCode);
        }
        finally
        {
            Kill(process);
            lock (Running) Running.Remove(process);
        }
    }

    private static async Task<string> LineWith(StreamReader from, string text, CancellationToken cancel)
    {
        while (await from.ReadLineAsync(cancel) is { } line)
            if (line.Contains(text)) return line;
        return "";
    }

    // The player's settings files can also hold a key or another address, and "auth status" doesn't show the address.
    private static string[] NoSettings(Service service) => service.Id == "claude" ? ["--setting-sources", ""] : [];

    public static string NotSignedIn(Service service) => $"{service.Name} is not signed in with a {service.Uses}.";

    // For PowerShell on Windows, or any other terminal. With the whole path, because the short name is often not known right after installing.
    public static string SignInCommand(Service service, string program) =>
        (OperatingSystem.IsWindows() ? $"& '{program.Replace("'", "''")}'" : $"'{program.Replace("'", @"'\''")}'")
        + service.Id switch { "codex" or "antigravity" => " login", "claude-key" => " auth login --console", _ => " auth login" };

    // Why the program can't run on the player's plan, or on their key if they chose that, or null. Costs no request and never throws.
    public static async Task<string> SignInProblem(Service service, string program, CancellationToken cancel)
    {
        var timeout = TimeSpan.FromSeconds(30);
        try
        {
            string[] arguments = service.Id switch
            {
                "codex" => ["login", "status"],
                "antigravity" => ["login", "--status"], // Signed out, it would open the browser at every try.
                _ => [.. NoSettings(service), "auth", "status"],
            };
            var (output, errors, exitCode) = await Run(service, program, arguments, "", timeout, cancel);
            bool known = exitCode is 0 or 1, plan = exitCode == 0;
            if (service.Id == "codex")
            {
                // The access tokens belong to a ChatGPT workspace.
                plan &= Regex.IsMatch(output + errors, "Logged in using (ChatGPT|(personal )?access token)");
                known = exitCode == 0 || (output + errors).Contains("Not logged in");
            }
            else if (service.Program == "claude")
            {
                string method = "";
                try { method = Json.Str(JsonNode.Parse(output) as JsonObject ?? [], "authMethod"); }
                catch (JsonException) { }
                // A token that is not from here comes from an administrator's settings, and may be for another service.
                // The token of a company's gateway is called the same, but is no plan.
                bool token = method == "oauth_token", planToken = Has("CLAUDE_CODE_OAUTH_TOKEN");
                plan &= service.Id == "claude-key" ? method is not ("" or "claude.ai") && (!token || !planToken && Has("ANTHROPIC_AUTH_TOKEN"))
                    : method == "claude.ai" || token && planToken;

                static bool Has(string name) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name));
                known = method != "";
            }
            return plan ? null : !known ? Stopped(service.Name, output, errors, exitCode).Error : NotSignedIn(service);
        }
        catch (Exception e)
        {
            return Broke(service, e, timeout, cancel);
        }
    }

    // How much of the player's plan is used, or null if the program doesn't say. Costs no request and never throws.
    public static async Task<List<PlanLimit>> PlanLimits(Service service, string program, CancellationToken cancel)
    {
        var timeout = TimeSpan.FromSeconds(30);
        try
        {
            List<PlanLimit> limits;
            if (service.Id == "codex")
            {
                const string Questions = """
                    {"id":1,"method":"initialize","params":{"clientInfo":{"name":"unwritten","version":"1.0"}}}
                    {"method":"initialized"}
                    {"id":2,"method":"account/rateLimits/read"}

                    """;
                // It can't ignore the player's settings file as "exec" does, and another address or provider in there would get the login.
                string[] arguments = ["app-server", "-c", "model_provider=\"openai\"", "-c", "chatgpt_base_url=\"https://chatgpt.com/backend-api/\"", "-c", "openai_base_url=\"https://chatgpt.com/backend-api/codex\"", "-c", "features.plugins=false"];
                var (output, _, _) = await Run(service, program, arguments, Questions, timeout, cancel, until: "\"id\":2"); // In an error, the id comes last.
                var root = JsonNode.Parse(output)["result"]["rateLimits"];
                limits = new[] { root["primary"], root["secondary"] }.OfType<JsonObject>().Select(each => new PlanLimit(
                    Json.Num(each, "windowDurationMins") switch { 300 => FiveHours, 10080 => Weekly, { } minutes => $"{minutes / 1440:0.#}-day limit", _ => "Plan limit" },
                    (int)each["usedPercent"], (long?)each["resetsAt"] is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null)).ToList();
            }
            else if (service.Id == "claude")
            {
                string[] arguments = [.. NoSettings(service), "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--safe-mode", "--tools", "", "--strict-mcp-config", "--disable-slash-commands", "--no-session-persistence"];
                // Not "/usage": a version that doesn't know this refuses it, where a text could be sent to the model.
                const string Question = """{"type":"control_request","request_id":"1","request":{"subtype":"get_usage"}}""" + "\n";
                var (output, _, _) = await Run(service, program, arguments, Question, timeout, cancel, until: "\"control_response\"");
                limits = [];
                foreach (var each in Json.List((JsonObject)JsonNode.Parse(output)["response"]["response"]["rate_limits"], "limits"))
                {
                    string model = (string)each["scope"]?["model"]?["display_name"];
                    string name = Json.Str(each, "kind") switch { "session" => FiveHours, "weekly_all" => Weekly, "weekly_scoped" when model != null => $"{Weekly} for {model}", _ => null };
                    if (name != null && Json.Num(each, "percent") is { } percent) limits.Add(new PlanLimit(name, (int)percent, (DateTimeOffset?)each["resets_at"], model));
                }
            }
            else return null; // shortcut: Antigravity's "agy usage --json" is not documented field by field, add it once its output has been seen.
            return limits.Count > 0 ? limits : null;
        }
        catch (Exception) { return null; }
    }

    public const string FiveHours = "Five-hour limit", Weekly = "Weekly limit";

    private static string[] CodexArguments(string model, string effort, string rules)
    {
        // The rules replace Codex's own, which are about programming. It only takes them from a file.
        // A file for each set of rules, because an add-on can ask for something of its own while a plan is made.
        string file = Path.Combine(Path.GetTempPath(), $"Unwritten-rules-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rules)))[..12]}.md");
        File.WriteAllText(file, rules);
        // Codex stops at a switch it doesn't know, but keeps knowing old ones. All of these exist in 0.180.
        string[] off = ["shell_tool", "unified_exec", "code_mode_host", "apps", "plugins", "hooks", "view_image", "image_generation", "browser_use", "computer_use", "memories", "goals", "sleep_tool"];
        string[] settings = [$"model_reasoning_effort=\"{effort}\"", $"model_instructions_file={JsonSerializer.Serialize(file)}", "approval_policy=\"never\"", "web_search=\"disabled\"", .. off.Select(each => $"features.{each}=false")];
        return ["exec", "--model", model, "--ephemeral", "--ignore-user-config", "--ignore-rules", "--no-subagents", "--skip-git-repo-check", "--sandbox", "read-only", "--color", "never", .. settings.SelectMany(each => new[] { "-c", each }), "-"];
    }

    private static string[] AntigravityArguments(Service service, string model, string effort)
    {
        // The level is part of the model name there, and "high" is the most that every one of ours has. A name the player typed is left as it is.
        if (service.Models.Any(each => each.id == model)) model += "-" + (effort is "xhigh" or "max" ? "high" : effort);
        const string NoTools = """{"toolPermission":"strict","permissions":{"allow":[],"deny":["command(*)","read_file(*)","write_file(*)","read_url(*)","execute_url(*)","download_url(*)","mcp(*)"]}}""";
        return ["--input-format", "stream-json", "--output-format", "stream-json", "--disable-slash-commands", "--no-server", "--model", model, "--settings", NoTools];
    }

    // Claude Code tells in one JSON line each what it does. Only the result counts, or what is no such line if it never got that far.
    private static string LastWord(string output)
    {
        var lines = output.Split('\n');
        return lines.LastOrDefault(line => line.Contains("\"type\":\"result\"")) ?? string.Join('\n', lines.Where(line => !line.StartsWith('{')));
    }

    public static AiReply ReadClaude(string name, string output, string errors, int exitCode)
    {
        JsonObject root = null;
        try { root = JsonNode.Parse(output) as JsonObject; }
        catch (JsonException) { }
        if (root == null) return Stopped(name, output, errors, exitCode);
        if (root["structured_output"] is JsonObject answer && !Json.Bool(root, "is_error")) return new AiReply(answer, null, Used: Costs.OfClaude(root));
        return Said(name, Json.Str(root, "result")) with { Used = Costs.OfClaude(root) };
    }

    // Codex prints only the answer. Everything else goes to the error output.
    private static AiReply ReadCodex(string name, string output, string errors, int exitCode)
    {
        if (exitCode == 0) return Json.Inside(output) is { } answer ? new AiReply(answer, null) : Said(name, output);
        var said = Regex.Matches(errors, @"^ERROR: (.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase).LastOrDefault();
        return said != null ? Said(name, said.Groups[1].Value) : Stopped(name, output, errors, exitCode);
    }

    // One JSON event per line. The last one holds the answer.
    private static AiReply ReadAntigravity(string name, string output, string errors, int exitCode)
    {
        foreach (string line in output.Split('\n').Reverse())
        {
            JsonObject result;
            try { result = (JsonNode.Parse(line) as JsonObject)?["result"] as JsonObject; }
            catch (JsonException) { continue; }
            if (result == null) continue;
            return Json.Inside(Json.Str(result, "response")) is { } answer && Json.Str(result, "error") == "" ? new AiReply(answer, null)
                : Said(name, Json.Str(result, "error") is { Length: > 0 } error ? error : Json.Str(result, "response"));
        }
        return Stopped(name, output, errors, exitCode);
    }

    private static AiReply Said(string name, string said)
    {
        said = Text.Clean(said, 200);
        return new AiReply(null, said == "" ? $"{name} gave no usable answer." : $"{name} said: {said}");
    }

    private static AiReply Stopped(string name, string output, string errors, int exitCode) =>
        new(null, $"{name} stopped with code {exitCode}: {Text.Clean(string.IsNullOrWhiteSpace(errors) ? output : errors, 200)}");

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception) { } // Already gone.
    }
}
