using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RimSlop;

// Starts the player's own Claude Code as "text in, JSON out". Runs entirely off the game thread
// and never touches game objects or login details.
public static class Claude
{
    public record Reply(JsonObject Answer, string Error);

    public static int TimeoutSeconds = 120;
#if DEBUG
    // Tests answer instead of Claude: (prompt) => the answer as JSON text.
    public static Func<string, string> Fake;
#endif
    private static Process running;

    static Claude() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();

    public static void Stop()
    {
        try { running?.Kill(true); } catch { /* it had already ended */ }
    }

    public static Task<Reply> Ask(string path, string model, string system, string prompt, string schema) => Task.Run(async () =>
    {
        try
        {
#if DEBUG
            if (Fake != null) return new Reply((JsonObject)JsonNode.Parse(Fake(prompt)), null);
#endif
            return Read(await Run(path, model, system, prompt, schema));
        }
        catch (OperationCanceledException) { return new Reply(null, $"Claude did not answer within {TimeoutSeconds} seconds."); }
        catch (JsonException) { return new Reply(null, "Claude's answer could not be read."); }
        catch (Exception e) { return new Reply(null, e.Message); }
    });

    private static async Task<string> Run(string path, string model, string system, string prompt, string schema)
    {
        // An empty folder of our own, so no project files are picked up.
        string folder = Path.Combine(Path.GetTempPath(), "RimSlop");
        Directory.CreateDirectory(folder);
        var info = new ProcessStartInfo(FindProgram(path))
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in new[]
        {
            "-p", "--model", model, "--effort", "low", "--safe-mode", "--tools", "", "--strict-mcp-config",
            "--no-session-persistence", "--system-prompt", system, "--output-format", "json", "--json-schema", schema,
        }) info.ArgumentList.Add(arg);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
        using var process = Process.Start(info);
        running = process;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(prompt.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            string text = await output;
            if (text.Trim().Length > 0) return text;
            string problem = (await errors).Trim();
            throw new Exception(problem.Length > 0 ? Words.Clean(problem, 200) : $"Claude Code stopped with code {process.ExitCode}.");
        }
        finally
        {
            running = null;
            if (!process.HasExited) process.Kill(true);
        }
    }

    private static Reply Read(string output)
    {
        var json = (JsonObject)JsonNode.Parse(output);
        if (json["structured_output"] is JsonObject answer) return new Reply(answer, null);
        string message = json["result"]?.ToString();
        return new Reply(null, string.IsNullOrWhiteSpace(message) ? "Claude gave no answer." : Words.Clean(message, 200));
    }

    private static string FindProgram(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            return File.Exists(path) ? path : throw new Exception("Claude Code was not found at the path in the settings.");

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        string name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        // On Windows only .exe files: a .cmd launcher would let the shell reinterpret the arguments.
        var folders = new[]
        {
            Path.Combine(home, ".local", "bin"),
            Path.Combine(npm, "node_modules", "@anthropic-ai", "claude-code", "bin"),
            "/opt/homebrew/bin", "/usr/local/bin",
        }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        return folders.Where(folder => Path.IsPathRooted(folder)).Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists)
            ?? throw new Exception("Claude Code was not found on this computer. Install it, or set its path in the settings.");
    }
}
