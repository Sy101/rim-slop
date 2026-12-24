using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RimSlop;

public sealed record AiReply(JsonObject Answer, string Error);

// Starts the player's own Claude Code as "text in, JSON out" with all its tools off. Knows nothing about the game or about logins.
public static class Claude
{
    private static readonly HashSet<Process> Running = [];

    static Claude() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        lock (Running)
            foreach (var process in Running) Kill(process);
    };

    // Only real programs: Windows runs .cmd files through a shell, which is not safe for our arguments.
    public static string FindProgram(string chosen)
    {
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            chosen = chosen.Trim().Trim('"');
            return File.Exists(chosen) && !IsScript(chosen) ? chosen : null;
        }
        string file = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var folders = new List<string> { Path.Combine(home, ".local", "bin") };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        folders.Add(Path.Combine(roaming, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin"));
        folders.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
        return folders.Select(folder => Path.Combine(folder.Trim('"'), file)).FirstOrDefault(File.Exists);
    }

    private static bool IsScript(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".cmd" or ".bat" or ".ps1" or ".js";

    // Never throws: every problem comes back as AiReply.Error.
    public static async Task<AiReply> Ask(string program, string model, string effort, string rules, string schema, string message, TimeSpan timeout, CancellationToken cancel)
    {
        try
        {
            // An empty folder, so Claude Code has no project to look at.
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
            foreach (string argument in (string[])
            [
                "-p", "--model", model, "--effort", effort, "--safe-mode", "--tools", "", "--strict-mcp-config",
                "--disable-slash-commands", "--no-session-persistence", "--system-prompt", rules,
                "--output-format", "json", "--json-schema", schema,
            ]) start.ArgumentList.Add(argument);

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
                    await process.StandardInput.WriteAsync(message.AsMemory(), limit.Token);
                    process.StandardInput.Close();
                }
                catch (IOException) { } // It stopped before reading everything. Its output says why.
                await process.WaitForExitAsync(limit.Token);
                return Read(await output, await errors, process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                return new AiReply(null, cancel.IsCancellationRequested ? "Cancelled." : $"Claude did not answer within {timeout.TotalSeconds:0} seconds.");
            }
            finally
            {
                Kill(process);
                lock (Running) Running.Remove(process);
            }
        }
        catch (Exception e)
        {
            return new AiReply(null, "Could not run Claude Code: " + e.Message);
        }
    }

    public static AiReply Read(string output, string errors, int exitCode)
    {
        JsonObject root = null;
        try { root = JsonNode.Parse(output) as JsonObject; }
        catch (JsonException) { }
        if (root == null)
        {
            string detail = string.IsNullOrWhiteSpace(errors) ? output : errors;
            return new AiReply(null, $"Claude Code stopped with code {exitCode}: {Text.Clean(detail, 200)}");
        }
        if (root["structured_output"] is JsonObject answer && !Json.Bool(root, "is_error")) return new AiReply(answer, null);
        string said = Text.Clean(Json.Str(root, "result"), 200);
        return new AiReply(null, said == "" ? "Claude gave no usable answer." : "Claude said: " + said);
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception) { } // Already gone.
    }
}
