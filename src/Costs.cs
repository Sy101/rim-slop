using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Unwritten;

// What one request used, as the service counted it. Dollars is null when nobody knows the model's price.
public sealed record Used(long Read, long Written, double? Dollars);

// Turns the tokens a service reports into an estimated amount. Knows nothing about the game.
public static class Costs
{
    public const string PricesOf = "25 December 2026";

    // Dollars for a million tokens: read, read again from the service's cache, and written, thinking included. Looked up on the day above:
    //   OpenAI    https://developers.openai.com/api/docs/pricing
    //   Google    https://aistudio.google.com/docs/pricing
    //   Qwen      https://www.alibabacloud.com/help/en/model-studio/model-pricing (Singapore, "International", without the discount that has no end date)
    //   Mistral   https://docs.mistral.ai/inference/pricing
    //   DeepSeek  https://api-docs.deepseek.com/quick_start/pricing (off-peak)
    // Claude Code and OpenRouter say themselves what a request cost.
    // shortcut: without the higher prices of OpenAI above 272,000 and Qwen 3.7 Plus above 256,000 tokens. A report has about 10,000. Add them if one ever gets that long.
    // shortcut: from 12 January 2027 Google takes 1.25 times the price for what it puts in its cache. Counted only if it reports that, so look at a real answer then.
    private static readonly Dictionary<string, (double read, double cached, double written)> Prices = new()
    {
        ["gpt-6-luna"] = (0.10, 0.01, 0.50), ["gpt-6.1-terra"] = (1, 0.05, 5), ["gpt-6.2-sol"] = (2, 0.10, 10), ["gpt-6.3-astra"] = (8, 0.40, 40),
        ["gemini-3.5-flash-lite"] = (0.30, 0.03, 2.50), ["gemini-helium"] = (1.50, 0.075, 7.50), ["gemini-4-hydrogen"] = (1.50, 0.075, 7.50), ["gemini-4-neon"] = (3, 0.15, 15), ["gemini-4-carbon"] = (4, 0.20, 20),
        // What Flash and Max take for cached tokens is only shown after signing in, so they count in full.
        ["qwen3.8-flash"] = (0.15, 0.15, 0.47), ["qwen3.7-plus"] = (0.40, 0.08, 1.60), ["qwen4-max"] = (1.50, 1.50, 4.50),
        ["mistral-5-nano"] = (0.105, 0.0125, 0.30), ["mistral-small-latest"] = (0.15, 0.15, 0.60), ["mistral-large-4-0"] = (0.70, 0.07, 2.10),
        ["deepseek-flash"] = (0.15, 0.003, 0.60), ["deepseek-v4-pro"] = (0.66, 0.022, 1.98),
    };
    private const double ToCache = 1.25; // Times the normal price, at every service that takes extra for it.

    public static bool Knows(string model) => Prices.ContainsKey(model);

    // From an answer in OpenAI's format, or null if it doesn't say.
    public static Used OfWeb(JsonObject answer, string model, DateTime utc)
    {
        if (answer?["usage"] is not JsonObject usage || Count(usage, "prompt_tokens") + Count(usage, "completion_tokens") == 0) return null;
        // Google counts the thinking only in the total.
        long read = Count(usage, "prompt_tokens"), written = Math.Max(Count(usage, "completion_tokens"), Count(usage, "total_tokens") - read);
        // OpenRouter. With the player's own key for a company, that company's price comes on top.
        if (Json.Num(usage, "cost") is { } cost)
            return new Used(read, written, cost + (Json.Bool(usage, "is_byok") && usage["cost_details"] is JsonObject more ? Json.Num(more, "upstream_inference_cost") ?? 0 : 0));
        if (!Prices.TryGetValue(model, out var price)) return new Used(read, written, null);
        var details = usage["prompt_tokens_details"] as JsonObject ?? [];
        long cached = Math.Min(Count(details, "cached_tokens"), read), stored = Math.Min(Count(details, "cache_write_tokens"), read - cached);
        double dollars = ((read - cached - stored + ToCache * stored) * price.read + cached * price.cached + written * price.written) / 1e6;
        return new Used(read, written, model.StartsWith("deepseek-") && Peak(utc) ? 2 * dollars : dollars);
    }

    // DeepSeek takes double then. Chinese holidays are not, but we don't know those.
    private static bool Peak(DateTime utc) => utc.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && utc.Hour is >= 1 and < 4 or >= 6 and < 10;

    // Claude Code lists every model it used, with its own estimate. It leaves the cache out of "inputTokens", and says when it doesn't know a price.
    public static Used OfClaude(JsonObject answer)
    {
        var models = (answer["modelUsage"] as JsonObject ?? []).Select(each => each.Value).OfType<JsonObject>().ToList();
        long read = models.Sum(each => Count(each, "inputTokens") + Count(each, "cacheReadInputTokens") + Count(each, "cacheCreationInputTokens")), written = models.Sum(each => Count(each, "outputTokens"));
        if (read + written == 0) return null;
        bool known = models.All(each => Json.Str(each, "costBasis") is "list" or "managed" && Json.Num(each, "costUSD") != null);
        return new Used(read, written, known ? models.Sum(each => (double)Json.Num(each, "costUSD")) : null);
    }

    private static long Count(JsonObject from, string key) => (long)Math.Max(0, Json.Num(from, key) ?? 0);
}
