using System.Text.RegularExpressions;
using Verse;

namespace RimSlop;

public static class Clean
{
    private static readonly Regex Tags = new(@"<[^>]*>|\(\*\w+\)|\(/\w+\)"); // <color=..> and the game's own (*Name)..(/Name)
    private static readonly Regex Spaces = new(@"\s+");

    // Game or mod text on its way to the AI: one line, no colour tags, limited length.
    public static string Plain(string text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Spaces.Replace(Tags.Replace(text.StripTags(), ""), " ").Trim();
        return text.Length > max ? text[..max] + "..." : text;
    }

    // AI text on its way to the screen. The game treats letter text as a format string with its own markup, so defuse both.
    public static string Safe(string text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Tags.Replace(text, "").Replace('{', '(').Replace('}', ')').Replace("(*", "(").Replace("(/", "(")
            .Replace("<", "").Replace("\\n", "\n").Trim();
        return text.Length > max ? text[..max] + "..." : text;
    }
}
