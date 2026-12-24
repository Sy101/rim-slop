using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace RimSlop;

public record AiReply(JsonObject Answer, string Error, double Seconds);

// Starts the player's own Claude Code once per question: text in, JSON out, all of its tools off.
// Runs off the game thread and must not touch game state. It never reads login details; Claude Code handles those itself.
public static class ClaudeCli
{
    public static int TimeoutSeconds = 150;
    private const int MaxOutputChars = 2_000_000;
    private static readonly object Lock = new();
    private static Process running;

    static ClaudeCli() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Cancel();

    public static Task<AiReply> Ask(string path, string model, string system, string schema, string prompt) =>
        Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            try
            {
                return new AiReply(Run(Find(path), model, system, schema, prompt), null, clock.Elapsed.TotalSeconds);
            }
            catch (Exception e)
            {
                string message = e is Win32Exception or FileNotFoundException
                    ? "Claude Code was not found. Install it, or set its path in the mod settings."
                    : e.Message;
                return new AiReply(null, message, clock.Elapsed.TotalSeconds);
            }
        });

    // Called when another colony loads or the game closes, so no old call keeps using the player's plan.
    public static void Cancel()
    {
        lock (Lock)
        {
            try { running?.Kill(entireProcessTree: true); }
            catch (Exception) { } // it ended by itself
            running = null;
        }
    }

    private static JsonObject Run(string exe, string model, string system, string schema, string prompt)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath(),
        };
        // Colony text only ever goes through stdin, never the command line.
        foreach (string arg in new[]
        {
            "-p", "--model", model, "--effort", "low", "--safe-mode", "--tools", "", "--strict-mcp-config",
            "--no-session-persistence", "--system-prompt", system, "--output-format", "json", "--json-schema", schema,
        }) start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        lock (Lock)
        {
            process.Start();
            running = process;
        }
        try
        {
            var output = ReadLimited(process.StandardOutput);
            var errors = ReadLimited(process.StandardError);
            var input = Task.Run(() =>
            {
                try { using var stdin = process.StandardInput; stdin.Write(prompt); }
                catch (IOException) { } // it closed early; its output says why
            });
            if (!process.WaitForExit(TimeoutSeconds * 1000) || !Task.WaitAll([output, errors, input], 5000))
                throw new TimeoutException($"Claude did not answer within {TimeoutSeconds} seconds.");
            return Parse(output.Result, errors.Result);
        }
        finally
        {
            lock (Lock)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception) { } // it ended by itself
                if (running == process) running = null;
            }
        }
    }

    private static Task<string> ReadLimited(StreamReader reader) => Task.Run(() =>
    {
        var text = new StringBuilder();
        var buffer = new char[8192];
        for (int read; (read = reader.Read(buffer, 0, buffer.Length)) > 0;)
            if (text.Length < MaxOutputChars) text.Append(buffer, 0, read); // keep draining so the process can end
        return text.ToString();
    });

    private static JsonObject Parse(string output, string errors)
    {
        JsonObject result;
        try { result = JsonNode.Parse(output) as JsonObject; }
        catch (JsonException) { result = null; }
        if (result == null) throw new InvalidDataException("Claude gave no readable answer. " + Short(errors + output));

        if (result["structured_output"] is JsonObject answer) return answer;
        string text = Str(result["result"]);
        if (result["is_error"] is JsonValue flag && flag.TryGetValue(out bool isError) && isError)
            throw new InvalidDataException("Claude: " + Short(text));
        throw new InvalidDataException("Claude's answer was not in the agreed form. " + Short(text));
    }

    private static string Str(JsonNode node) => node is JsonValue value && value.TryGetValue(out string text) ? text : "";

    private static string Short(string text)
    {
        text = text.Trim();
        return text.Length > 200 ? text[..200] + "..." : text;
    }

    private static string Find(string path)
    {
        if (!string.IsNullOrWhiteSpace(path)) return path.Trim().Trim('"');
        string name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = new List<string> { Path.Combine(home, ".local", "bin") };
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (folder.Length == 0) continue;
            folders.Add(folder);
            // npm puts only a script on the PATH; the real program sits next to it.
            folders.Add(Path.Combine(folder, "node_modules", "@anthropic-ai", "claude-code", "bin"));
        }
        return folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(name);
    }
}
