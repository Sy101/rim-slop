using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Unwritten;

public static class Text
{
    private static readonly Regex Tags = new(@"</?[A-Za-z][\w-]*(?:(?: [^<>\n=]{0,60})?=[^<>\n]{0,60})? */?>|<#[0-9A-Fa-f]{3,8}>|\(\*[^()\n]{0,60}\)|\(/[^()\n]{0,60}\)", RegexOptions.Compiled);

    // For everything from the AI, mods and players: a save can't hold some characters, and the game's text formatter reacts to { }.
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

    public static string WithoutPrivate(string text, IEnumerable<string> keys, IEnumerable<string> names)
    {
        const string Letter = @"[^\W_-[\p{IsThai}\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}\p{IsHangulSyllables}]]"; // As below, but a name can stand next to an underscore.
        // Where a word starts, also after an escaped character of JSON or an address on the web, as in "\nBob".
        const string Start = $@"(?:(?<!{Letter})|(?<=\\[nrt]|\\u[0-9A-Fa-f]{{4}}|%[0-9A-Fa-f]{{2}}))";
        foreach (string key in keys.Where(key => key?.Trim().Length >= 6).OrderByDescending(key => key.Length)) text = Regex.Replace(text, Escaped(key.Trim()), "(key)", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, Start + @"(?:sk-|gsk_|xai-|hf_|AIza|AQ\.|ya29\.|eyJ)[\w*.+/=-]{6,}|" + Start + @"(?:user|org)[-_]\w{16,}|(?<=[Bb]earer\s{1,3})(?=\S*\d)[\w*.+/=~-]{6,}|(?<=://)[^/\s@""]+(?=@)", "(key)");
        text = Regex.Replace(text, @"[\w.+-]+@[\w-]+(?:\.[\w-]+)*\.[^\W\d_][\w-]+", "(mail)");
        // One of one or two Latin letters would be found all over the text. Paths are safe without it.
        foreach (string name in names.Where(name => name?.Length >= 3 || name?.Length == 2 && !name.All(char.IsAscii)).Distinct().OrderByDescending(name => name.Length)) text = Regex.Replace(text, Start + Escaped(name) + $"(?!{Letter})", "(user)", RegexOptions.IgnoreCase);
        // Windows also shortens long names, to FELIXH~1. After a name found above, only what still belongs to the folder.
        return Regex.Replace(text, @"([\\/](?:Users|home|Documents and Settings)[\\/]+)(?!\(user\)(?![^\\/""<>|:*?\r\n]*[\\/]))[^\\/""<>|:*?\r\n]+", "$1(user)", RegexOptions.IgnoreCase);

        // Also as JSON or an address on the web writes it, or a folder name made from it.
        static string Escaped(string plain) => string.Concat(plain.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString()
            : $@"(?:{(char.IsLetterOrDigit(c) ? c.ToString() : @"\\*[\W_]")}|\\+u{(int)c:x4}|{Regex.Escape(Uri.EscapeDataString(c.ToString()))})"));
    }

    public static string ForPlayer(string text) => Regex.Replace(text, @" ?#\d+", "");

    // Not the letters of languages that write without spaces or hang endings on foreign names: a name can stand right next to those.
    private const string Letter = @"[\w-[\p{IsThai}\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}\p{IsHangulSyllables}]]";

    public static bool Mentions(string text, string word) => word != "" && Regex.IsMatch(text, word[0] == '#' ? Regex.Escape(word) + @"(?!\d)" : $"(?<!{Letter}){Regex.Escape(word)}(?!{Letter})");

    // Many languages change the ending ("Roses", "Розы" for "Роза"), but keep the capitals, so that "a meal for" is not about Ford.
    public static bool EndsWithName(string text, string name) => name != ""
        && Regex.IsMatch(text, $@"(?<!{Letter})(?:(?i:{Regex.Escape(name)}){(name.Length > 3 ? $"|{Regex.Escape(name[..^1])}{Letter}{{0,4}}" : "")})\z");

    public static string Plain(string text) => Plain(text, new char[text?.Length ?? 0]).ToString();

    // Not Plain(text) == plain, because it runs for every def and must not make a copy.
    public static bool IsPlain(string text, string plain)
    {
        int at = 0;
        foreach (char c in text ?? "")
            if (char.IsLetterOrDigit(c) && (at == plain.Length || char.ToLowerInvariant(c) != plain[at++])) return false;
        return at == plain.Length;
    }

    // Makes no garbage, because it runs for every def there is.
    public static float Likeness(string a, string b)
    {
        int most = (a?.Length ?? 0) + (b?.Length ?? 0);
        Span<char> room = most <= 256 ? stackalloc char[256] : new char[most];
        var one = Plain(a, room);
        var two = Plain(b, room[one.Length..]);
        if (one.SequenceEqual(two)) return 1;
        if (one.Length < 2 || two.Length < 2) return 0;
        if (one.IndexOf(two) >= 0 || two.IndexOf(one) >= 0) return 0.9f;
        int shared = 0;
        for (int i = 0; i < two.Length - 1; i++)
        {
            var pair = two.Slice(i, 2);
            if (one.IndexOf(pair) >= 0 && two.IndexOf(pair) == i) shared++;
        }
        return 2f * shared / (one.Length + two.Length - 2);
    }

    private static ReadOnlySpan<char> Plain(string text, Span<char> room)
    {
        int length = 0;
        foreach (char c in text ?? "")
            if (char.IsLetterOrDigit(c)) room[length++] = char.ToLowerInvariant(c);
        return room[..length];
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Str(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue(out string s) ? s : "";

    public static bool Bool(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    // Through text, because a number we put in ourselves only comes out as the exact type it went in with.
    // Some models write "24" for 24.
    public static float? Num(JsonNode node) =>
        node is JsonValue v && double.TryParse(v.TryGetValue(out string s) ? s : v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? (float)Math.Clamp(d, -1e6, 1e6) : null;

    public static float? Num(JsonObject obj, string key) => Num(obj[key]);

    public static IEnumerable<JsonObject> List(JsonObject obj, string key) =>
        obj[key] is JsonArray array ? array.OfType<JsonObject>() : [];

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
        // In a save, the game turns every \n inside a text into a real line break, which JSON does not allow. After the next save it is \r\n.
        try { return JsonNode.Parse((json ?? "").Replace("\r", "").Replace("\n", "\\n")) as JsonArray ?? []; }
        catch (JsonException) { return []; }
    }
}
