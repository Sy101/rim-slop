using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RimSlop;

// Everything the AI can do is a list of steps, from one plain raid to a recipe with choices.
// So there is one checker, one runner and one saved format (this, as JSON text).
public class Step
{
    public string @do, name, title, text, tone, target, other;
    public float? amount, hours;
    public List<Choice> choices;
}

public class Choice
{
    public string label, costItem;
    public float? costCount;
    public List<Step> steps;
}

public class PlanEntry
{
    public float hours;
    public string why;
    public List<Step> steps;
}

public class HeldAnswer
{
    public int id;
    public string decision;
    public float hours;
    public List<Step> steps;
}

public class Lookup
{
    public string kind, query;
}

public class Plan
{
    public List<Lookup> lookups;
    public List<PlanEntry> schedule;
    public List<int> cancel;
    public List<HeldAnswer> held;
    public string chronicle, notes, comment;

    public static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write(List<Step> steps) => JsonSerializer.Serialize(steps, Json);
    public static List<Step> ReadSteps(string json) => JsonSerializer.Deserialize<List<Step>>(json, Json);
    public static Plan Read(JsonObject json)
    {
        var plan = json.Deserialize<Plan>(Json);
        plan.lookups = Listed(plan.lookups);
        plan.schedule = Listed(plan.schedule);
        plan.cancel ??= [];
        plan.held = Listed(plan.held);
        return plan;
    }

    private static List<T> Listed<T>(List<T> list) where T : class => list?.Where(item => item != null).ToList() ?? [];

    public static readonly string[] Blocks =
    [
        "event", "quest", "letter", "items", "illness", "relations", "weather", "mood", "wait", "mental_break",
        "inspiration", "gathering", "social_fight", "prison_break", "slave_rebellion", "breakdown",
    ];

    public static string Schema(bool allowLookups)
    {
        var properties = new JsonObject
        {
            ["schedule"] = List(Object(new()
            {
                ["hours"] = Type("number"), ["why"] = Type("string"), ["steps"] = Steps(2),
            }, "hours", "why", "steps")),
            ["cancel"] = List(Type("integer")),
            ["held"] = List(Object(new()
            {
                ["id"] = Type("integer"), ["decision"] = Options("release", "delay", "change", "drop"),
                ["hours"] = Type("number"), ["steps"] = Steps(0),
            }, "id", "decision")),
            ["chronicle"] = Type("string"), ["notes"] = Type("string"), ["comment"] = Type("string"),
        };
        string[] required = ["schedule", "chronicle", "notes", "comment"];
        if (allowLookups)
        {
            properties["lookups"] = List(Object(new()
            {
                ["kind"] = Options("colonist", "faction", "events", "items", "log"), ["query"] = Type("string"),
            }, "kind", "query"));
            required = [];
        }
        return Object(properties, required).ToJsonString();
    }

    // Written out level by level instead of with $ref, because structured output may not support recursive schemas.
    private static JsonObject Steps(int choiceLevels)
    {
        var properties = new JsonObject { ["do"] = Options(Blocks) };
        foreach (string field in new[] { "name", "title", "text", "target", "other" }) properties[field] = Type("string");
        properties["tone"] = Options("good", "neutral", "bad", "threat");
        properties["amount"] = Type("number");
        properties["hours"] = Type("number");
        if (choiceLevels > 0) properties["choices"] = List(Object(new()
        {
            ["label"] = Type("string"), ["costItem"] = Type("string"), ["costCount"] = Type("number"), ["steps"] = Steps(choiceLevels - 1),
        }, "label", "steps"));
        return List(Object(properties, "do"));
    }

    private static JsonObject Type(string type) => new() { ["type"] = type };
    private static JsonObject List(JsonObject items) => new() { ["type"] = "array", ["items"] = items };
    private static JsonObject Options(params string[] options) =>
        new() { ["type"] = "string", ["enum"] = new JsonArray(options.Select(option => (JsonNode)option).ToArray()) };
    private static JsonObject Object(JsonObject properties, params string[] required) => new()
    {
        ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false,
        ["required"] = new JsonArray(required.Select(name => (JsonNode)name).ToArray()),
    };
}
