using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Unwritten;

// Asks any service that speaks OpenAI's "chat completions", which nearly all do. Knows nothing about the game.
public static class WebAi
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan }; // Each call has its own time limit.

    // Never throws: every problem comes back as AiReply.Error, without the key, because errors end up in the save file. "heard" gets what came back, word for word.
    public static async Task<AiReply> Ask(string name, string address, string key, string model, string effort, string rules, string schema, string message, TimeSpan timeout, CancellationToken cancel, Action<string> heard = null)
    {
        string Problem(string text) => Text.Clean(key == "" ? text : text.Replace(key, "(key)"), 250);
        // Ollama lets a model read only 4,000 tokens on most computers, and what comes back then is often nonsense or an error.
        string hint = Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback ? " (Set its context length to 32,000 tokens or more.)" : "";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            // Not every model knows every reasoning level or JSON mode, and some refuse what they don't know. So ask again with less.
            var attempts = new List<(string effort, bool json)> { (effort, true), (null, true), (null, false) };
            if (effort is "xhigh" or "max") attempts.Insert(1, ("high", true));
            string refused = "";
            foreach (var attempt in attempts)
            {
                var body = new JsonObject
                {
                    ["model"] = model,
                    ["messages"] = new JsonArray(
                        new JsonObject { ["role"] = "system", ["content"] = Protocol.InText(rules, schema) },
                        new JsonObject { ["role"] = "user", ["content"] = message }),
                };
                if (attempt.effort != null) body["reasoning_effort"] = attempt.effort;
                if (attempt.json) body["response_format"] = new JsonObject { ["type"] = "json_object" };
                using var request = new HttpRequestMessage(HttpMethod.Post, address.TrimEnd('/') + "/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
                if (key != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await Http.SendAsync(request, limit.Token);
                string text = await response.Content.ReadAsStringAsync(limit.Token);
                heard?.Invoke($"({(int)response.StatusCode}) {(key == "" ? text : text.Replace(key, "(key)"))}");
                if (response.IsSuccessStatusCode)
                {
                    var used = UsedIn(text, model);
                    // Ollama silently drops the start of a report that is too long for the model, rules included. A token is 3 to 5 characters, so with more than 7 something is missing.
                    if (used?.Read > 0 && rules.Length + schema.Length + message.Length > 7 * used.Read) return new AiReply(null, $"{name} read only part of the report.{hint}", Used: used);
                    return Read(text) is { } answer ? new AiReply(answer, null, Used: used) : new AiReply(null, Problem($"{name} gave no usable answer.{(ErrorIn(text) is { Length: > 0 } error ? " " + error : hint)}"), Used: used);
                }
                refused = $"{name} said ({(int)response.StatusCode}): {(ErrorIn(text) is { Length: > 0 } why ? why : response.ReasonPhrase)}{(response.StatusCode == HttpStatusCode.InternalServerError ? hint : "")}";
                if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)) break;
            }
            return new AiReply(null, Problem(refused));
        }
        catch (OperationCanceledException)
        {
            return new AiReply(null, cancel.IsCancellationRequested ? "Cancelled." : $"{name} did not answer within {timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception e)
        {
            return new AiReply(null, Problem($"Could not reach {name}: {e.Message}"));
        }
    }

    // The plan inside the reply, or null.
    public static JsonObject Read(string output)
    {
        try
        {
            if (JsonNode.Parse(output) is not JsonObject root || Json.List(root, "choices").FirstOrDefault()?["message"] is not JsonObject message) return null;
            // Mistral sends a list of parts when it has been reasoning.
            return Json.Inside(message["content"] is JsonArray ? string.Concat(Json.List(message, "content").Select(part => Json.Str(part, "text"))) : Json.Str(message, "content"));
        }
        catch (JsonException) { return null; }
    }

    private static Used UsedIn(string output, string model)
    {
        try { return Costs.OfWeb(JsonNode.Parse(output) as JsonObject, model, DateTime.UtcNow); }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; } // Or a field that is there twice.
    }

    // The models a server offers, or none if it can't be reached.
    public static async Task<List<string>> Models(string address, string key)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, address.TrimEnd('/') + "/models");
            if (key != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Http.SendAsync(request, limit.Token);
            var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(limit.Token)) as JsonObject ?? [];
            return Json.List(root, "data").Select(each => Json.Str(each, "id")).Where(id => id != "").Order().Take(100).ToList();
        }
        catch (Exception) { return []; }
    }

    // Each service wraps its error text differently, but always under one of these names.
    private static string ErrorIn(string output)
    {
        var found = Regex.Match(output, @"""(?:message|detail|error)""\s*:\s*(""(?:[^""\\]|\\.)*"")");
        try { return found.Success ? (string)JsonNode.Parse(found.Groups[1].Value) : ""; }
        catch (JsonException) { return ""; }
    }
}
