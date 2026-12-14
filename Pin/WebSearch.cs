using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Knack.Tools;

/// <summary>
/// Web search from the palette. "g cats" searches the web, "yt cats" YouTube, and so on (see <see cref="Sites"/>).
/// Anything else typed also gets a "Search the web for …" row as the last visible result.
/// </summary>
internal static class WebSearch
{
    public sealed record Site(string Prefix, string Name, string Url);

    /// <summary>Search engines for "g" and the catch-all row. {0} is the escaped query.</summary>
    public static readonly (string Id, string Name, string Url)[] Engines =
    {
        ("google", "Google", "https://www.google.com/search?q={0}"),
        ("bing", "Bing", "https://www.bing.com/search?q={0}"),
        ("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q={0}"),
        ("brave", "Brave", "https://search.brave.com/search?q={0}"),
    };

    public static (string Id, string Name, string Url) Engine =>
        Engines.FirstOrDefault(e => e.Id == SettingsStore.Current.SearchEngine) is { Id: not null } e ? e : Engines[0];

    /// <summary>Type the prefix, a space, then what to search for.</summary>
    public static IReadOnlyList<Site> Sites => new List<Site>
    {
        new("g", Engine.Name, Engine.Url),
        new("yt", "YouTube", "https://www.youtube.com/results?search_query={0}"),
        new("w", "Wikipedia", "https://en.wikipedia.org/w/index.php?search={0}"),
        new("r", "Reddit", "https://www.reddit.com/search/?q={0}"),
        new("a", "Amazon", "https://www.amazon.com/s?k={0}"),
        new("m", "Google Maps", "https://www.google.com/maps/search/{0}"),
        new("gh", "GitHub", "https://github.com/search?q={0}"),
        new("img", "Google Images", "https://www.google.com/search?tbm=isch&q={0}"),
    };

    static string UrlFor(string template, string query) => string.Format(template, Uri.EscapeDataString(query.Trim()));

    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    /// <summary>"yt lofi" → the YouTube row; null if the query doesn't start with a known prefix and some text.</summary>
    public static Palette.Item? PrefixItem(string query)
    {
        var q = query.TrimStart();
        int space = q.IndexOf(' ');
        if (space <= 0) return null;
        var prefix = q[..space].ToLowerInvariant();
        var rest = q[(space + 1)..].Trim();
        if (rest.Length == 0) return null;
        var site = Sites.FirstOrDefault(s => s.Prefix == prefix);
        if (site == null) return null;
        var url = UrlFor(site.Url, rest);
        return new Palette.Item($"Search {site.Name} for \"{rest}\"", "Opens in your browser", "", () => Open(url), Id: Palette.NoPin);
    }

    /// <summary>The catch-all row for any text: search the chosen engine for exactly what was typed.</summary>
    public static Palette.Item? AnyItem(string query)
    {
        var q = query.Trim();
        if (q.Length < 2) return null;
        var url = UrlFor(Engine.Url, q);
        return new Palette.Item($"Search {Engine.Name} for \"{q}\"",
            "Tip: start with yt, w, r, a, m, gh or img and a space for other sites", "", () => Open(url), Id: Palette.NoPin);
    }

    /// <summary>For the palette's empty state: one row per site explaining its prefix (search "search" to see them).</summary>
    public static IEnumerable<Palette.Item> HelpItems() =>
        Sites.Select(s => new Palette.Item($"Search {s.Name}", $"Or type \"{s.Prefix} \" then what to look for", "", () => { },
            "web search internet browser look up find online", Fill: s.Prefix + " "));
}
