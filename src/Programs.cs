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

namespace RimSlop;

// Unsent: it failed before anything was asked, so it cost no request.
public sealed record AiReply(JsonObject Answer, string Error, bool Unsent = false);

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

    // Never throws: every problem comes back as AiReply.Error.
    public static async Task<AiReply> Ask(Service service, string program, string model, string effort, string rules, string schema, string message, TimeSpan timeout, CancellationToken cancel)
    {
        try
        {
            if (await SignInProblem(service, program, cancel) is { } problem) return new AiReply(null, problem, Unsent: true);
            string[] arguments = service.Id switch
            {
                "codex" => CodexArguments(model, effort, Protocol.InText(rules, schema)),
                "antigravity" => AntigravityArguments(service, model, effort),
                _ =>
                [
                    .. NoSettings, "-p", "--model", model, "--effort", effort, "--safe-mode", "--tools", "", "--strict-mcp-config",
                    "--disable-slash-commands", "--no-session-persistence", "--system-prompt", rules,
                    "--output-format", "json", "--json-schema", schema,
                ],
            };
            // Antigravity has no place for rules, and reads one JSON message per line.
            if (service.Id == "antigravity")
                message = new JsonObject { ["event"] = "user", ["message"] = new JsonObject { ["content"] = $"{Protocol.InText(rules, schema)}\n\n=== THE REPORT ===\n{message}" } }.ToJsonString() + "\n";

            var (output, errors, exitCode) = await Run(service, program, arguments, message, timeout, cancel);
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

    // Runs the program to its end. Throws when it can't start, takes too long or is cancelled.
    private static async Task<(string output, string errors, int exitCode)> Run(Service service, string program, string[] arguments, string input, TimeSpan timeout, CancellationToken cancel)
    {
        // An empty folder, so the program has no project to look at.
        string folder = Path.Combine(Path.GetTempPath(), "RimSlop-empty");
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

        using var process = Process.Start(start);
        lock (Running) Running.Add(process);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                // The colony text goes through stdin: it is too long, and too untrusted, for a command line.
                await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
                process.StandardInput.Close();
            }
            catch (IOException) { } // It stopped before reading everything. Its output says why.
            await process.WaitForExitAsync(limit.Token);
            return (await output, await errors, process.ExitCode);
        }
        finally
        {
            Kill(process);
            lock (Running) Running.Remove(process);
        }
    }

    // The player's settings files can also hold a key or another address, and "auth status" doesn't show the address.
    private static readonly string[] NoSettings = ["--setting-sources", ""];

    // Why the program can't run on the player's plan, or null. Costs no request and never throws.
    public static async Task<string> SignInProblem(Service service, string program, CancellationToken cancel)
    {
        var timeout = TimeSpan.FromSeconds(30);
        try
        {
            var (command, arguments) = service.Id switch
            {
                "codex" => ("codex login", new[] { "login", "status" }),
                "antigravity" => ("agy", ["login", "--status"]), // Signed out, it would open the browser at every try.
                _ => ("claude auth login", [.. NoSettings, "auth", "status"]),
            };
            var (output, errors, exitCode) = await Run(service, program, arguments, "", timeout, cancel);
            bool known = exitCode is 0 or 1, plan = exitCode == 0;
            if (service.Id == "codex")
            {
                // The access tokens belong to a ChatGPT workspace.
                plan &= Regex.IsMatch(output + errors, "Logged in using (ChatGPT|(personal )?access token)");
                known = exitCode == 0 || (output + errors).Contains("Not logged in");
            }
            else if (service.Id == "claude")
            {
                string method = "";
                try { method = Json.Str(JsonNode.Parse(output) as JsonObject ?? [], "authMethod"); }
                catch (JsonException) { }
                // A token that is not from here comes from an administrator's settings, and may be for another service.
                plan &= method == "claude.ai" || (method == "oauth_token" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN")));
                known = method != "";
            }
            return plan ? null : !known ? Stopped(service.Name, output, errors, exitCode).Error
                : $"{service.Name} is not signed in with a {service.Uses}. Run \"{command}\" in a terminal and sign in there.{(service.Id == "antigravity" ? "" : " An API key or cloud service set up on this computer is not used, because it would cost extra.")} To pay with a key instead, choose a service with an API key in the settings.";
        }
        catch (Exception e)
        {
            return Broke(service, e, timeout, cancel);
        }
    }

    private static string[] CodexArguments(string model, string effort, string rules)
    {
        // The rules replace Codex's own, which are about programming. It only takes them from a file.
        // A file for each set of rules, because a plan and a custom event can be written at the same time.
        string file = Path.Combine(Path.GetTempPath(), $"RimSlop-rules-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rules)))[..12]}.md");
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

    public static AiReply ReadClaude(string name, string output, string errors, int exitCode)
    {
        JsonObject root = null;
        try { root = JsonNode.Parse(output) as JsonObject; }
        catch (JsonException) { }
        if (root == null) return Stopped(name, output, errors, exitCode);
        if (root["structured_output"] is JsonObject answer && !Json.Bool(root, "is_error")) return new AiReply(answer, null);
        return Said(name, Json.Str(root, "result"));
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
