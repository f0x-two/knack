using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Knack.Tools;

/// <summary>
/// Pinned favourites: Ctrl+P (or a right-click) on a palette row pins it, and pinned rows come first, with a ★, when
/// the palette opens. Ctrl+↑/↓ reorders them. Anything can be pinned except open windows: actions, apps, bookmarks,
/// scenes, and even files and emoji from a search (those are saved with what they need to come back).
/// </summary>
internal static class Favourites
{
    static List<Favourite> List => SettingsStore.Current.Favourites;

    public static string KeyOf(Palette.Item i) => i.Saved?.Key ?? (i.Id.Length > 0 ? i.Id : i.Name);

    public static bool CanPin(Palette.Item i) => i.SwitchTo == IntPtr.Zero && i.Id != Palette.NoPin;

    public static bool IsPinned(Palette.Item i) => CanPin(i) && List.Any(f => f.Key == KeyOf(i));

    public static void Toggle(Palette.Item i)
    {
        if (!CanPin(i)) return;
        var key = KeyOf(i);
        var existing = List.FirstOrDefault(f => f.Key == key);
        if (existing != null) List.Remove(existing);
        else List.Add(i.Saved ?? new Favourite { Key = key, Name = i.Name });
        SettingsStore.Save();
    }

    /// <summary>Move a pinned row up (-1) or down (+1). Returns false if it isn't pinned or can't move.</summary>
    public static bool Move(Palette.Item i, int d)
    {
        int at = List.FindIndex(f => f.Key == KeyOf(i));
        int to = at + d;
        if (at < 0 || to < 0 || to >= List.Count) return false;
        (List[at], List[to]) = (List[to], List[at]);
        SettingsStore.Save();
        return true;
    }

    /// <summary>The empty palette: pinned rows first (in the user's order), then the rows used most
    /// (<paramref name="frequent"/>, keys from <see cref="SearchHistory.KeyOf"/>), then everything else as before.</summary>
    public static List<Palette.Item> Arrange(List<Palette.Item> all, List<string>? frequent = null)
    {
        if (frequent is { Count: > 0 })
        {
            var used = new List<Palette.Item>();
            foreach (var key in frequent)
                if (all.FirstOrDefault(i => SearchHistory.KeyOf(i) == key && !IsPinned(i)) is { } item) used.Add(item);
            all = used.Concat(all.Where(i => !used.Contains(i))).ToList();
        }
        if (List.Count == 0) return all;
        var pinned = new List<Palette.Item>();
        foreach (var f in List)
        {
            var item = all.FirstOrDefault(i => CanPin(i) && KeyOf(i) == f.Key) ?? Rebuild(f);
            if (item != null) pinned.Add(item);
        }
        var keys = new HashSet<string>(pinned.Select(KeyOf));
        return pinned.Concat(all.Where(i => !keys.Contains(KeyOf(i)))).ToList();
    }

    /// <summary>Pinned files and emoji aren't among the palette's usual rows: add them so typing finds them too.</summary>
    public static IEnumerable<Palette.Item> Extras() => List.Where(f => f.Kind != "").Select(Rebuild).OfType<Palette.Item>();

    static Palette.Item? Rebuild(Favourite f) => f.Kind switch
    {
        "file" when File.Exists(f.Value) || Directory.Exists(f.Value) => FileSearch.ItemForPath(f.Value),
        "emoji" => Emoji.ItemFor(f.Value, f.Name),
        _ => null, // an app that was uninstalled, or an action that only shows with a window (shown again when it's back)
    };
}
