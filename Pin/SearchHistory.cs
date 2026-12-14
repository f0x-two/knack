using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Knack.Tools;

/// <summary>
/// What the palette learns from use, so the likeliest row comes first: which row was picked for what was typed
/// ("sp" → Spotlight), how often and how lately each row is used, and which files were opened from file search.
/// Kept only on this PC in %APPDATA%\Knack\history.json; "Forget what search has learned" clears it.
/// </summary>
internal static class SearchHistory
{
    public sealed class Use
    {
        public int Count { get; set; }
        public DateTime Last { get; set; }
        /// <summary>Files: whether it's a folder, and the path as written (the key is lower case).</summary>
        public bool Folder { get; set; }
        public string Path { get; set; } = "";
        /// <summary>Rows: what was typed when it was picked → how many times.</summary>
        public Dictionary<string, int> Queries { get; set; } = new();
    }

    sealed class Data
    {
        public Dictionary<string, Use> Picks { get; set; } = new();
        public Dictionary<string, Use> Files { get; set; } = new();
    }

    const int MaxEntries = 300, MaxQueries = 20;
    static readonly object gate = new();
    static Data? data;
    static string FilePath => Path.Combine(SettingsStore.Folder, "history.json");

    static Data D
    {
        get
        {
            if (data != null) return data;
            data = new Data();
            if (SettingsStore.Demo) return data; // demo snapshots and tests: nothing from this PC, nothing saved
            try { if (File.Exists(FilePath)) data = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new Data(); }
            catch { data = new Data(); }
            return data;
        }
    }

    static void Save()
    {
        if (SettingsStore.Demo) return;
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(D));
        }
        catch { /* best effort */ }
    }

    /// <summary>The steady name of a row for learning. Open windows count per app (their titles keep changing).</summary>
    public static string KeyOf(Palette.Item i) => i.SwitchTo != IntPtr.Zero ? "window:" + i.App.ToLowerInvariant() : Favourites.KeyOf(i);

    static string Norm(string query) => string.Join(" ", query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A row was run with this text in the search box.</summary>
    public static void RecordPick(Palette.Item item, string query)
    {
        if (item.Id == Palette.NoPin) return;
        lock (gate)
        {
            var use = Bump(D.Picks, KeyOf(item));
            var q = Norm(query);
            if (q.Length > 0 && q.Length <= 40)
            {
                use.Queries[q] = use.Queries.GetValueOrDefault(q) + 1;
                if (use.Queries.Count > MaxQueries) use.Queries.Remove(use.Queries.MinBy(kv => kv.Value).Key);
            }
            Save();
        }
    }

    /// <summary>A file or folder was opened (or shown in its folder) from Knack.</summary>
    public static void RecordFile(string path)
    {
        lock (gate)
        {
            var use = Bump(D.Files, path.ToLowerInvariant());
            use.Path = path;
            try { use.Folder = Directory.Exists(path); } catch { }
            Save();
        }
    }

    static Use Bump(Dictionary<string, Use> map, string key)
    {
        if (!map.TryGetValue(key, out var use))
        {
            if (map.Count >= MaxEntries) map.Remove(map.MinBy(kv => Frecency(kv.Value)).Key);
            map[key] = use = new Use();
        }
        use.Count++;
        use.Last = DateTime.Now;
        return use;
    }

    /// <summary>1 for today, fading to 0.1 after three months.</summary>
    public static double RecencyWeight(DateTime t)
    {
        var days = (DateTime.Now - t).TotalDays;
        return days < 1 ? 1 : days < 7 ? 0.7 : days < 30 ? 0.4 : days < 90 ? 0.2 : 0.1;
    }

    /// <summary>How often and how lately: one use today = 1, ten uses today ≈ 3.4.</summary>
    public static double Frecency(Use u) => (1 + Math.Log(Math.Max(1, u.Count))) * RecencyWeight(u.Last);

    /// <summary>How used each row is (key → frecency).</summary>
    public static Dictionary<string, double> RowUse()
    {
        lock (gate) return D.Picks.ToDictionary(kv => kv.Key, kv => Frecency(kv.Value));
    }

    /// <summary>Rows picked before for this text or for longer text starting with it (key → weight). Typing "s" after
    /// picking Spotlight for "spot" a few times puts Spotlight first.</summary>
    public static Dictionary<string, double> Learned(string query)
    {
        var q = Norm(query);
        var result = new Dictionary<string, double>();
        if (q.Length == 0) return result;
        lock (gate)
        {
            foreach (var (key, use) in D.Picks)
            {
                double w = 0;
                foreach (var (pq, n) in use.Queries)
                    if (pq.StartsWith(q, StringComparison.Ordinal)) w += pq == q ? n * 2 : n;
                if (w > 0) result[key] = w * RecencyWeight(use.Last);
            }
        }
        return result;
    }

    /// <summary>The rows used most (at least twice), for the empty palette.</summary>
    public static List<string> Frequent(int max)
    {
        lock (gate)
            return D.Picks.Where(kv => kv.Value.Count >= 2 && RecencyWeight(kv.Value.Last) >= 0.4)
                .OrderByDescending(kv => Frecency(kv.Value)).Take(max).Select(kv => kv.Key).ToList();
    }

    /// <summary>Files opened from Knack: (lower-case key, path as written, use).</summary>
    public static List<(string Key, string Path, Use Use)> Files()
    {
        lock (gate) return D.Files.Select(kv => (kv.Key, kv.Value.Path.Length > 0 ? kv.Value.Path : kv.Key, kv.Value)).ToList();
    }

    public static void Clear()
    {
        lock (gate)
        {
            data = new Data();
            Save();
        }
        (System.Windows.Application.Current as App)?.Notify("Knack forgot what search learned", "The palette starts fresh");
    }

    /// <summary>Tests only: start from nothing (never saved in demo mode).</summary>
    internal static void ResetForTest() { lock (gate) data = new Data(); }

    /// <summary>Tests only: a use from some days ago.</summary>
    internal static void BackdateForTest(string fileOrKey, double days)
    {
        lock (gate)
        {
            if (D.Picks.TryGetValue(fileOrKey, out var p)) p.Last = DateTime.Now.AddDays(-days);
            if (D.Files.TryGetValue(fileOrKey.ToLowerInvariant(), out var f)) f.Last = DateTime.Now.AddDays(-days);
        }
    }
}
