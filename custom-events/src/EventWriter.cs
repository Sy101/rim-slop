using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RimWorld;
using Verse;

namespace Unwritten;

// Has one custom event written: idea -> code -> compile and check -> rehearse in a hidden copy of the game. Mistakes go back to the AI until it works.
public sealed class EventWriter
{
    private const int MaxLookups = 5, MaxFixes = 6;

    private readonly List<string> talk = []; // As in Conversation.
    private readonly CancellationTokenSource cancel = new();
    private readonly Service service = Settings.Current.Service;
    private readonly string missing = Settings.Current.Missing, program = Settings.Current.ProgramPath, address = Settings.Current.Address, key = Settings.Current.Key, rules = EventProtocol.WriterRules.Replace("[TYPES]", EventReference.TypeList);
    private readonly (string model, string effort, TimeSpan timeout) writing = CustomEventsSettings.Current.Writing, repairing = CustomEventsSettings.Current.Repairing;
    private readonly Draft draft;
    private readonly string title;
    private Task<AiReply> asking;
    private Exchange asked;
    private Task<Built> building;
    private RehearsalRun rehearsal;
    private int lookups, fixes, failures;
    private bool counted, clicked;
    private Action next; // What to do once waitUntil is reached. Everything written so far is kept meanwhile.
    private int waitUntil;
    private string waitWhy;

    public string Source { get; private set; } = "";
    public bool Threat { get; private set; }
    public string Problem
    {
        get;
        private set
        {
            field = value;
            if (asked != null) asked.Problem = value;
        }
    }
    public bool AwaitsClick { get; private set; } // As in Conversation.
    public bool Outdated => AwaitsClick && service != Settings.Current.Service; // The player's click is not meant for that one.
    public string Status => AwaitsClick ? "waiting for you to send a request" : next != null ? "waiting: " + waitWhy : rehearsal != null ? "in rehearsal" : fixes > 0 ? "being corrected" : "being written";

    public EventWriter(Draft draft, Map map)
    {
        this.draft = draft;
        title = draft.title;
        talk.Add($"=== IDEA ===\n{draft.title}: {draft.idea}\n\n=== WHO TELLS THE STORY (only for the voice of the letters) ===\n{GameMaster.Current.Personality}\n\n{Report(map)}\n=== YOUR TURN ===\nLook things up or send the code. {Briefing.Language}");
        (next, waitWhy) = (Begin, "about to start");
    }

    // What the one who writes it should know.
    private static string Report(Map map)
    {
        int factions = Settings.Current.factionsListed;
        var text = new StringBuilder();
        Briefing.Colonies(text, map);
        text.Append(Briefing.Safely("THREATS", () => Briefing.HowHard(map))).Append('\n');
        Briefing.People(text);
        Briefing.Part(text, "FACTIONS (goodwill from -100 to 100, and what they could come for now)", Briefing.Factions(map), Math.Max(2000, 100 * factions), count: factions);
        return text.ToString();
    }

    // Without the memory for a rehearsal there is no point in writing anything.
    private void Begin()
    {
        if (RehearsalRun.EnoughMemory(out string memory)) Send();
        else Wait(memory, Begin);
    }

    private void Rehearse()
    {
        if (RehearsalRun.EnoughMemory(out string memory)) rehearsal = new RehearsalRun(Source, title);
        else Wait(memory, Rehearse);
    }

    private void Wait(string why, Action then)
    {
        (next, waitWhy, waitUntil) = (then, why, Find.TickManager.TicksGame + 6 * GenDate.TicksPerHour);
        Log.Message($"[Unwritten] The custom event \"{title}\" waits: {why}");
    }

    public void Click() => clicked = true;

    public void Cancel()
    {
        cancel.Cancel();
        rehearsal?.Dispose();
    }

    // Called every frame. True when it is over: then Problem is set, or Source is ready to use.
    public bool Poll()
    {
        if (Problem != null) return true;
        try { return Step(); }
        catch (Exception e)
        {
            Log.Warning("[Unwritten] Preparing a custom event failed. " + e);
            Cancel();
            Problem = "something went wrong while preparing it";
            return true;
        }
    }

    private bool Step()
    {
        if (AwaitsClick)
        {
            if (clicked || !Settings.Current.askFirst) Send();
        }
        else if (next != null)
        {
            if (Find.TickManager.TicksGame < waitUntil) return false;
            var now = next;
            next = null;
            now();
        }
        else if (asking is { IsCompleted: true })
        {
            var reply = asking.Result;
            asked.Problem = reply.Error;
            asking = null;
            Settings.Current.Answered(service, reply);
            if (reply.Answer != null) { failures = 0; Handle(reply.Answer); }
            else if (!reply.Unsent && ++failures > 2) Problem = reply.Error;
            else Wait(reply.Error, Send); // Perhaps only the internet was gone for a moment.
        }
        else if (building is { IsCompleted: true })
        {
            var built = building.Result;
            building = null;
            List<string> problems = [.. built.Problems, .. EventBuilder.Missing(built)]; // All at once, because each round is a request.
            if (built.Broken != null) Problem = built.Broken;
            else if (problems.Count > 0) SendBack("DOES NOT WORK YET", problems);
            else Rehearse();
        }
        else if (rehearsal != null && rehearsal.Poll())
        {
            var done = rehearsal;
            rehearsal = null;
            done.Dispose();
            if (done.Broken != null) Problem = done.Broken;
            else if (done.Problems.Count > 0) SendBack("PROBLEMS IN THE REHEARSAL", done.Problems);
            else
            {
                Threat = done.Threat;
                return true;
            }
        }
        return Problem != null;
    }

    private void Send()
    {
        AwaitsClick = false;
        if (missing != null) { Problem = missing.TrimEnd('.'); return; }
        // The other half is for planning the days, which can't wait.
        bool room = Settings.Current.CallsUsed * 2 < Settings.Current.callLimit;
        if (room && Settings.Current.askFirst && !clicked) { AwaitsClick = true; return; }
        clicked = false;
        if (!room || !Settings.Current.TryUseCall()) { Wait("half of the request limit is used", Send); return; }
        if (!counted) draft.tries++; // Only now, because waiting costs nothing and may go on over many saves and loads.
        counted = true;
        string[] parts = [.. talk];
        string text = string.Concat(parts);
        var (model, effort, timeout) = fixes > 0 ? repairing : writing;
        var sent = asked = ProblemReport.Sent(fixes > 0 ? "Correcting a custom event" : "Writing a custom event", service, program, model, effort, text);
        asking = sent.Reply = Task.Run(() => service.Program != null
            ? Programs.Ask(service, program, model, effort, rules, EventProtocol.WriterSchema, parts, timeout, cancel.Token, sent.Hear)
            : WebAi.Ask(service.Name, address, key, model, effort, rules, EventProtocol.WriterSchema, text, timeout, cancel.Token, sent.Hear));
    }

    private void Handle(JsonObject answer)
    {
        string code = Json.Str(answer, "code").Trim();
        var wanted = (answer["look_up"] as JsonArray ?? []).OfType<JsonValue>().Select(value => value.TryGetValue(out string text) ? text : "").Where(text => text != "").Take(10).ToList();
        if (code == "" && wanted.Count > 0 && lookups++ < MaxLookups)
        {
            talk.Add("\n\n=== YOU LOOKED UP ===\n" + string.Join("\n", wanted.Select(query => EventReference.Look(query)))
                + (lookups == MaxLookups ? "\n\nNo more lookups now. Send the code." : $"\n\nSend the code, or look up more. You can do that {MaxLookups - lookups} more times."));
            Send();
        }
        else if (code == "") Problem = "the AI sent no code";
        else
        {
            Source = Regex.Replace(code, @"^```\w*\s*|\s*```$|^using [\w.]+;\s*$", "", RegexOptions.Multiline).Trim();
            building = EventBuilder.Build(Source);
        }
    }

    private void SendBack(string what, List<string> problems)
    {
        Log.Message($"[Unwritten] Custom event \"{title}\": {what.ToLowerInvariant()}: {string.Join(" | ", problems.Take(6))}");
        if (fixes++ >= MaxFixes) { Problem = "it never got through the checks"; return; }
        string text = $"\n\n=== YOUR CODE ===\n{Source}\n\n=== {what} ===\n- {string.Join("\n- ", problems.Take(20))}";
        // Most mistakes are about something that this version of the game calls differently, so show that right away.
        var types = problems.SelectMany(problem => Regex.Matches(problem, @"'(\w+)[.'(]").Select(match => match.Groups[1].Value)).Distinct().Where(name => Allowed.GameTypes.Any(full => full.EndsWith("." + name))).Take(3).ToList();
        if (types.Count > 0) text += "\n\n=== WHAT THE GAME OFFERS ===\n" + string.Join("\n", types.Select(name => EventReference.Look(name)));
        talk.Add(text + "\n\nSend the whole class again with this fixed.");
        Send();
    }
}
