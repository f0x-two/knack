using System;
using System.Collections.Generic;
using System.Linq;

namespace Knack.Tools;

/// <summary>
/// Typo-tolerant palette search: "notpad", "spotfy" or "restrat" still find Notepad, Spotify and Restart instead of
/// going straight to a web search, and "bost chrome" offers "boost chrome". Only used when the exact search finds
/// little, and those rows come after the exact ones.
/// </summary>
internal static class Typos
{
    /// <summary>The palette's modes (a word then a space), for "Did you mean".</summary>
    static readonly string[] ModeWords = { "install", "updates", "startup", "space", "boost", "dupes", "tidy", "health", "uninstall", "send" };

    /// <summary>Rows every typed word matches exactly or nearly (at least one nearly), closest first.</summary>
    public static List<Palette.Item> Close(List<Palette.Item> all, string query, int max = 6)
    {
        var words = query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words.All(w => w.Length < 4)) return new();
        var found = new List<(Palette.Item It, int Cost, int Index)>();
        for (int i = 0; i < all.Count; i++)
        {
            var it = all[i];
            if (it.Tags == Palette.InfoTag) continue;
            var nameTokens = Tokens(it.App.Length > 0 ? it.App + " " + it.Name : it.Name);
            var tagTokens = Tokens(it.Tags);
            var hintTokens = Tokens(it.Hint); // the exact search reads the hint too
            int cost = 0;
            bool ok = true, fuzzy = false;
            foreach (var w in words)
            {
                if (nameTokens.Any(t => t.StartsWith(w)) || tagTokens.Any(t => t.StartsWith(w)) || hintTokens.Any(t => t.StartsWith(w))) continue;
                int d = Best(w, nameTokens), dt = Best(w, tagTokens), dh = Best(w, hintTokens);
                if (Math.Min(d, Math.Min(dt, dh)) > Allowed(w)) { ok = false; break; }
                cost += Math.Min(d, Math.Min(dt + 1, dh + 2)); // near hits in the name rank first, then hidden words, then the hint
                fuzzy = true;
            }
            if (ok && fuzzy) found.Add((it, cost, i));
        }
        return found.OrderBy(f => f.Cost).ThenBy(f => f.Index).Take(max).Select(f => f.It).ToList();
    }

    /// <summary>"bost chrome" → "boost chrome" when the first word is a mode word with a typo.</summary>
    public static string? Mode(string query)
    {
        var t = query.TrimStart();
        int space = t.IndexOf(' ');
        if (space < 0 && t.Trim().Length >= 4 && !t.Contains(' ')) { t = t.Trim() + " "; space = t.Length - 1; } // "bost" alone → "boost "
        if (space < 4) return null;
        var w = t[..space].ToLowerInvariant();
        if (ModeWords.Contains(w)) return null;
        var m = ModeWords.Where(m => Distance(w, m) <= Allowed(w)).OrderBy(m => Distance(w, m)).FirstOrDefault();
        return m == null ? null : m + t[space..];
    }

    /// <summary>Typos allowed: none in short words, one in 4–6 letters, two in longer ones.</summary>
    static int Allowed(string w) => w.Length < 4 ? 0 : w.Length <= 6 ? 1 : 2;

    static string[] Tokens(string s) =>
        s.ToLowerInvariant().Split(new[] { ' ', '-', '_', '.', ',', ':', '(', ')', '"', '/', '\\', '·', '&' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Closest a typed word gets to any token, also as the start of a longer one (typing "spotfy" for "spotify").</summary>
    static int Best(string w, string[] tokens)
    {
        int best = 99; // no near token (kept small so adding to it never wraps round)
        foreach (var t in tokens)
        {
            if (t.Length < 3 || t.Length < w.Length - 1) continue; // "restart" isn't a typo of "start"
            best = Math.Min(best, Distance(w, t));
            if (t.Length > w.Length) // a prefix of about the same length: "notepa" vs "notpad" in "notepad++"
                for (int n = Math.Max(3, w.Length - 1); n <= Math.Min(t.Length, w.Length + 1); n++)
                    best = Math.Min(best, Distance(w, t[..n]));
            if (best == 0) break;
        }
        return best;
    }

    /// <summary>Edits between two words, counting a swap of two neighbours as one (optimal string alignment).</summary>
    internal static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }
}
