using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Verse;

namespace RimSlop;

public static class Words
{
    // Colony names, mod text and AI output are all untrusted. This removes everything the game's text system or our prompt
    // would treat as markup ({format} arguments, <rich text>, "(*Colour)" tags, control characters) and limits the length.
    public static string Clean(string text, int max, bool keepLines = false)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Regex.Replace(text, @"\(\*\w+[^)]*\)|\(/\w+\)|</?[a-zA-Z][^<>]*>", "");
        text = text.Replace('{', '(').Replace('}', ')').Replace('<', '‹').Replace('>', '›').Replace("(*", "( *");
        text = keepLines ? Regex.Replace(text, @"[^\S\n]+", " ") : Regex.Replace(text, @"\s+", " ");
        text = new string(text.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();
        return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
    }

    public static string Clean(TaggedString text, int max) => Clean(text.RawText?.StripTags(), max);

    // The names most like the one the AI wrote, for a useful error message.
    public static string Closest(string wrong, IEnumerable<string> names)
    {
        wrong = (wrong ?? "").ToLowerInvariant();
        var best = names.OrderBy(name => Distance(wrong, name.ToLowerInvariant())).Take(4).ToList();
        return best.Count == 0 ? "nothing is available" : "closest: " + string.Join(", ", best);
    }

    private static int Distance(string a, string b)
    {
        if (a.Length > 0 && b.Contains(a)) return 0;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }
}
