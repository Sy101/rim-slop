using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimWorld;
using Verse;

namespace RimSlop;

// One request to the AI and what came back.
public sealed class Exchange(string about, string program, string request)
{
    public readonly string About = about, Program = program, Request = request;
    public Task<AiReply> Reply;
    // Why nothing came of it, or null.
    public string Problem
    {
        get;
        set
        {
            field = value;
            if (value != null) ProblemReport.failed = this;
        }
    }
    private volatile string heard; // Word for word. Comes from another thread.

    public string Heard => heard;
    public void Hear(string text) => heard = text;
}

// What the player pastes into a bug report. Only the last requests are kept, until the game is closed, and nothing is ever sent from here.
public static class ProblemReport
{
    private const int Max = 60_000; // GitHub takes 65,536 characters in one issue.
    public const string Warning = "It contains your colony and what the AI has planned for it, so there are spoilers in it. API keys and the user name of your computer are left out. Read it before you post it in public.";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static Exchange last;
    internal static Exchange failed; // The next try begins by itself, and must not push out the one that went wrong.

    public static Exchange Sent(string what, Service service, string program, string model, string effort, string request) =>
        last = new Exchange($"{what}, at {DateTime.Now:HH:mm}, with {service.Label}, model {model}, reasoning level {effort}", program, request);

    public static string Write()
    {
        // A lookup or a correction repeats all that was said before, so one request holds the whole talk.
        var exchanges = new[] { last, failed }.Where(each => each != null).Distinct().ToList();
        var text = new StringBuilder("Rim Slop problem report\n``````\n"); // As code, or GitHub would turn every #12 into a link.
        Part("STATE", State, 4000);
        Part("AI DECISIONS, newest first", () => string.Join("\n", GameMaster.Current.Decisions.Reverse().Take(10).Select(line => $"- {(Find.TickManager.TicksGame - line.tick) / GenDate.TicksPerHour} hours ago: {line.text}")), 5000);
        Part("LOG OF THE MOD, newest last", () => string.Join("\n", Log.Messages.Where(line => line.text.Contains("Rim Slop") || line.text.Contains("RimSlop")).TakeLast(20).Select(line => $"- {line.type}: {Middle(WithoutPrivate(line.text), 1000)}")), 8000);
        foreach (var each in exchanges) Part("ANSWER TO: " + each.About, () => Answer(each), 12_000 / exchanges.Count);
        // The shorter one first, so the other gets the room it leaves. 300 are for the title and the line about what is left out.
        int left = exchanges.Count;
        foreach (var each in exchanges.OrderBy(each => each.Request.Length)) Part("REQUEST: " + each.About, () => each.Request, (Max - text.Length) / left-- - 300);
        return text.Append("``````\n").ToString();

        void Part(string title, Func<string> write, int max)
        {
            string part;
            try { part = write(); }
            catch (Exception e) { part = "This part could not be written: " + e; }
            // Cut only afterwards, or half a key could be left.
            text.Append($"##### {WithoutPrivate(title)}\n{Middle(WithoutPrivate(string.IsNullOrWhiteSpace(part) ? "Nothing." : part.Trim()), max)}\n\n");
        }
    }

    private static string State()
    {
        var (master, settings) = (GameMaster.Current, Settings.Current);
        return $"""
            Rim Slop {typeof(ProblemReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}, RimWorld {VersionControl.CurrentVersionStringWithRev}, {RuntimeInformation.OSDescription}
            Storyteller {Find.Storyteller.def.LabelCap}, backup {master.Backup.LabelCap}, difficulty {Find.Storyteller.difficultyDef.LabelCap}, day {GenDate.DaysPassed}
            AI {(settings.aiOn ? "on" : "off")}, {(master.AiInCharge ? "in charge" : "not in charge")}. {settings.Service.Label}, model {settings.Model}. {settings.Usage}
            Problem: {(settings.Missing ?? master.Problem) switch { "" => "none", var problem => problem }}
            """;
    }

    private static string Answer(Exchange each)
    {
        string program = each.Program == null ? "" : $"Program: {each.Program}\n";
        if (!each.Reply.IsCompleted) return program + "Still waiting for it.";
        var reply = each.Reply.Result;
        return program + $"Problem: {each.Problem ?? reply.Error ?? "none"}\n" + (reply.Answer?.ToJsonString(Readable) ?? "Word for word: " + (each.Heard ?? "nothing came back."));
    }

    // The start and the end say the most: the colony and what went wrong last.
    internal static string Middle(string text, int max) =>
        text.Length <= max ? text : $"{text[..(max / 2)]}\n[... {text.Length - max / 2 * 2:N0} characters left out ...]\n{text[^(max / 2)..]}";

    private static string WithoutPrivate(string text)
    {
        // Claude Code can also get its key from the environment.
        var environment = Environment.GetEnvironmentVariables();
        var keys = environment.Keys.Cast<string>().Where(name => Regex.IsMatch(name, "(KEY|TOKEN|SECRET|PASSWORD)(_|$)", RegexOptions.IgnoreCase)).Select(name => (string)environment[name]);
        // The folder can have another name than the user.
        return Text.WithoutPrivate(text, [.. Settings.Current.keys.Values, .. keys], [Environment.UserName, System.IO.Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))]);
    }
}
