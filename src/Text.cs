using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RimSlop;

// Everything that comes from the AI, from mods or from player-chosen names passes through Clean first.
public static class Text
{
    private static readonly Regex Tags = new(@"<[^<>\n]{0,60}>|\(\*[^()\n]{0,60}\)|\(/[^()\n]{0,60}\)", RegexOptions.Compiled);

    // Removes colour and size tags, characters a save file can't hold, and the { } that the game's text formatter reacts to.
    public static string Clean(string text, int max, bool lines = false)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Tags.Replace(text, "");
        var result = new StringBuilder(Math.Min(text.Length, max + 1));
        bool space = false;
        for (int i = 0; i < text.Length && result.Length < max; i++)
        {
            char c = text[i];
            if (lines && c == '\n')
            {
                if (result.Length > 0 && !(result.Length > 1 && result[^1] == '\n' && result[^2] == '\n')) result.Append('\n');
                space = false;
                continue;
            }
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = true; continue; }
            bool pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (char.IsSurrogate(c) && !pair || c >= '\uFFFE') continue;
            if (space && result.Length > 0 && result[^1] != '\n') result.Append(' ');
            space = false;
            result.Append(c switch { '{' => '(', '}' => ')', '<' or '>' => ' ', _ => c });
            if (pair) result.Append(text[++i]);
        }
        return result.ToString().Trim();
    }

    // The AI tells people apart by #number. The player doesn't need those.
    public static string ForPlayer(string text) => Regex.Replace(text, @" ?#\d+\b", "");

    // Whether this word is in there, not just as part of a longer one.
    public static bool Mentions(string text, string word) => word != "" && Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(word)}(?!\w)");

    public static string Plain(string text) =>
        new((text ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // 0 = nothing in common, 1 = same letters. Used for "did you mean".
    public static float Likeness(string a, string b)
    {
        a = Plain(a);
        b = Plain(b);
        if (a.Length < 2 || b.Length < 2) return a == b ? 1 : 0;
        if (a.Contains(b) || b.Contains(a)) return 0.9f;
        var pairs = Enumerable.Range(0, a.Length - 1).Select(i => a.Substring(i, 2)).ToHashSet();
        int shared = Enumerable.Range(0, b.Length - 1).Select(i => b.Substring(i, 2)).Distinct().Count(pairs.Contains);
        return 2f * shared / (a.Length + b.Length - 2);
    }
}

// Reads AI answers without ever throwing on a wrong type.
public static class Json
{
    public static string Str(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue(out string s) ? s : "";

    public static bool Bool(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    // Through text, because a number we put in ourselves only comes out as the exact type it went in with.
    public static float? Num(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? (float)Math.Clamp(d, -1e6, 1e6) : null;

    public static IEnumerable<JsonObject> List(JsonObject obj, string key) =>
        obj[key] is JsonArray array ? array.OfType<JsonObject>() : [];

    // The object in an answer written as text, or null. Some models put their thoughts or a code fence around it.
    public static JsonObject Inside(string text)
    {
        int thoughts = text.LastIndexOf("</think>", StringComparison.Ordinal);
        if (thoughts >= 0) text = text[thoughts..];
        int from = text.IndexOf('{'), to = text.LastIndexOf('}');
        // A repeated field would otherwise only break when it is read.
        try { return from < 0 || to < from ? null : JsonNode.Parse(text[from..(to + 1)], null, new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public static JsonArray Array(string json)
    {
        // In a save, the game turns every \n inside a text into a real line break, which JSON does not allow. After the next save it comes back as \r\n.
        try { return JsonNode.Parse((json ?? "").Replace("\r", "").Replace("\n", "\\n")) as JsonArray ?? []; }
        catch (JsonException) { return []; }
    }
}
