using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Knack.Tools;

/// <summary>
/// File search from the palette: "f report" finds files and folders by name through the Windows Search index (the
/// same one the Start menu uses), so results come back in a blink. "f " with nothing after it lists the files you
/// use most and opened lately. Enter opens the file; Ctrl+Enter shows it in its folder.
///
/// Results are ranked by how likely they're the one you want: how well the name matches, whether you opened it lately
/// (anywhere in Windows, or from Knack, and how often), where it lives (your own folders beat app data, caches and
/// build output) and how fresh it is. Files you opened lately are found even outside the index (other drives,
/// network shares).
/// </summary>
internal static class FileSearch
{
    public const string Prefix = "f";
    const int MaxResults = 30;

    public sealed record Hit(string Path, bool Folder, DateTime Modified);

    public static readonly Palette.Source Source = new(QueryOf,
        q => q.Length == 0 ? "Recent files…" : $"Looking for files called \"{q}\"…",
        (q, push, cancel) => push(Items(q, cancel)), PauseMs: 120);

    /// <summary>"f report" → "report"; "f " → "" (recent files); anything else → null (not a file search).</summary>
    public static string? QueryOf(string text)
    {
        var t = text.TrimStart();
        if (t.Length < 2 || !t.StartsWith(Prefix + " ", StringComparison.OrdinalIgnoreCase)) return null;
        return t[2..].Trim();
    }

    /// <summary>The palette rows for a file search (runs on a background thread: Windows Search can take a moment).</summary>
    public static List<Palette.Item> Items(string query, CancellationToken cancel = default)
    {
        var hits = query.Length == 0 ? Recent() : Find(query, cancel);
        var list = hits.Take(MaxResults).Select(ItemFor).ToList();
        if (list.Count == 0)
            list.Add(new Palette.Item(query.Length == 0 ? "No recent files" : $"No files called \"{query}\"",
                query.Length == 0 ? "Files you open show up here" : "File search covers the folders Windows indexes · see \"Choose which folders file search covers\"",
                "", () => { }, Id: Palette.NoPin));
        return list;
    }

    /// <summary>A row for one file or folder (used for pinned files).</summary>
    public static Palette.Item ItemForPath(string path)
    {
        bool folder = Directory.Exists(path);
        DateTime mod = DateTime.MinValue;
        try { mod = folder ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path); } catch { }
        return ItemFor(new Hit(path, folder, mod));
    }

    static Palette.Item ItemFor(Hit h)
    {
        var name = NameOf(h.Path);
        var dir = Path.GetDirectoryName(h.Path.TrimEnd('\\')) ?? "";
        var hint = (h.Folder ? "Folder · " : "") + Shorten(dir) + (h.Modified > DateTime.MinValue ? " · " + Ago(h.Modified) : "");
        return new Palette.Item(name, hint, "", () => Open(h.Path), "file " + h.Path, Alt: () => ShowInFolder(h.Path),
            Saved: new Favourite { Key = "file:" + h.Path.ToLowerInvariant(), Name = name, Kind = "file", Value = h.Path });
    }

    static string NameOf(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return name.Length == 0 ? path : name;
    }

    static string Shorten(string dir)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && dir.StartsWith(home, StringComparison.OrdinalIgnoreCase)) dir = "~" + dir[home.Length..];
        return dir.Length > 70 ? "…" + dir[^69..] : dir;
    }

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 30) return $"{(int)d.TotalDays} days ago";
        return t.ToString("d MMM yyyy");
    }

    public static void Open(string path)
    {
        SearchHistory.RecordFile(path);
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { (System.Windows.Application.Current as App)?.Notify("Knack couldn't open that", path); }
    }

    public static void ShowInFolder(string path)
    {
        SearchHistory.RecordFile(path);
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }); } catch { }
    }

    /// <summary>Opens Windows' "Indexing Options", where people add drives and folders to the search index.</summary>
    public static void OpenIndexingOptions()
    {
        try { Process.Start(new ProcessStartInfo("control.exe", "srchadmin.dll") { UseShellExecute = true }); } catch { }
    }

    // ---- ranking ----

    /// <summary>Folders full of files nobody looks for by hand.</summary>
    static readonly string[] JunkDirs =
    {
        @"\appdata\", @"\node_modules\", @"\.git\", @"\$recycle.bin\", @"\windows\", @"\program files", @"\programdata\",
        @"\temp\", @"\tmp\", @"\cache\", @"\caches\", @"\__pycache__\", @"\obj\", @"\bin\debug\", @"\bin\release\",
        @"\site-packages\", @"\.venv\", @"\venv\", @"\steamapps\", @"\my games\",
    };

    static readonly HashSet<string> JunkExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".log", ".dat", ".bak", ".dll", ".pdb", ".cache", ".db", ".lock", ".ini", ".etl", ".obj", ".pyc", ".sys",
        ".blf", ".regtrans-ms", ".old", ".manifest", ".mui", ".cat", ".idx", ".pak",
    };

    static readonly char[] Seps = { ' ', '-', '_', '.', '(', ')', '[', ']', ',', '+' };

    static string[]? libraries;
    /// <summary>The user's own folders (Desktop, Documents, Downloads…), wherever they live (OneDrive moves them).</summary>
    static string[] Libraries => libraries ??= new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic }
        .Select(Environment.GetFolderPath)
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"))
        .Where(p => p.Length > 0).Select(p => p.TrimEnd('\\').ToLowerInvariant() + "\\").Distinct().ToArray();

    static string Key(string path) => path.TrimEnd('\\').ToLowerInvariant();

    /// <summary>A file or folder used lately, and how much that counts for it.</summary>
    internal sealed record Used(Hit Hit, double Boost);

    /// <summary>How well the name matches: the whole name (without its extension) = 100; starts with what was typed =
    /// 65–75; every word starts a word in the name = 55; …; only the extension matched = 15.</summary>
    static double NameScore(Hit h, string[] words)
    {
        var name = NameOf(h.Path).ToLowerInvariant();
        var stem = h.Folder ? name : Path.GetFileNameWithoutExtension(name);
        if (stem.Length == 0) stem = name;
        var tokens = stem.Split(Seps, StringSplitOptions.RemoveEmptyEntries);
        var joined = string.Join(" ", words);
        if (string.Join(" ", tokens) == joined || name == joined) return 100;
        double whole = tokens.Contains(words[0]) ? 5 : 0; // "budget notes" beats "BudgetDatabase" for "budget"
        bool rest = words.Skip(1).All(w => tokens.Any(t => t.StartsWith(w)));
        if (stem.StartsWith(words[0])) return (rest ? 75 : 65) + whole;
        if (words.All(w => tokens.Any(t => t.StartsWith(w)))) return 55 + whole;
        if (tokens.Any(t => t.StartsWith(words[0]))) return 45 + whole;
        if (words.All(stem.Contains)) return 30;
        // "png", "pdf": a file type on its own lists those files (newest and most used first).
        var ext = h.Folder ? "" : Path.GetExtension(name).TrimStart('.');
        if (ext.Length > 0 && words.Any(w => w == ext) && words.All(w => w == ext || stem.Contains(w))) return 50;
        return 15;
    }

    /// <summary>Where it lives: your own folders +8; app data, caches, build output −35; hidden dev folders −20; deep
    /// down −2 a level; log/temp/system file types −20.</summary>
    static double Place(string path)
    {
        var p = path.ToLowerInvariant();
        double s = 0;
        if (JunkDirs.Any(p.Contains)) s -= 35;
        else if (p.Split('\\').Any(seg => seg.Length > 1 && seg[0] == '.')) s -= 20;
        if (Libraries.Any(l => p.StartsWith(l))) s += 8;
        int depth = p.Count(c => c == '\\');
        s -= Math.Min(12, Math.Max(0, depth - 4) * 2);
        if (JunkExt.Contains(Path.GetExtension(p))) s -= 20;
        return s;
    }

    /// <summary>Changed today ≈ +15, fading over a few weeks.</summary>
    static double Freshness(DateTime modified) =>
        modified == DateTime.MinValue ? 0 : 15 * Math.Exp(-Math.Max(0, (DateTime.Now - modified).TotalDays) / 21);

    // A folder's modified date moves whenever an app writes in it, so it counts half.
    internal static double Score(Hit h, string[] words, IReadOnlyDictionary<string, Used> used) =>
        NameScore(h, words) + Place(h.Path) + Freshness(h.Modified) * (h.Folder ? 0.5 : 1) +
        (used.TryGetValue(Key(h.Path), out var u) ? u.Boost : 0);

    internal static List<Hit> Rank(IEnumerable<Hit> hits, string[] words, IReadOnlyDictionary<string, Used> used) => hits
        .GroupBy(h => Key(h.Path)).Select(g => g.OrderByDescending(h => h.Modified).First())
        .Select(h => (h, s: Score(h, words, used)))
        .OrderByDescending(x => x.s).ThenByDescending(x => x.h.Modified)
        .Select(x => x.h).ToList();

    static bool Matches(Hit h, string[] words)
    {
        var n = NameOf(h.Path).ToLowerInvariant();
        return words.All(n.Contains);
    }

    static bool IsUnc(string p) => p.StartsWith(@"\\");

    /// <summary>Still there? Network paths aren't checked (an offline share can take seconds to answer).</summary>
    static bool Exists(Hit h)
    {
        if (SettingsStore.Demo || IsUnc(h.Path)) return true;
        try { return h.Folder ? Directory.Exists(h.Path) : File.Exists(h.Path); } catch { return false; }
    }

    /// <summary>Everything used lately: Windows' recent items (and the folders they sit in) plus files opened from Knack.</summary>
    internal static Dictionary<string, Used> Usage(IEnumerable<Link> links)
    {
        var map = new Dictionary<string, Used>();
        void Add(Hit h, double boost)
        {
            var k = Key(h.Path);
            if (!map.TryGetValue(k, out var old) || old.Boost < boost) map[k] = new Used(h, boost);
        }
        foreach (var l in links)
        {
            double b = 35 * SearchHistory.RecencyWeight(l.When);
            Add(new Hit(l.Target, l.Folder, l.When), b);
            if (!IsUnc(l.Target))
                foreach (var dir in Ancestors(l.Target)) Add(new Hit(dir, true, l.When), b * 0.4);
        }
        foreach (var (key, path, use) in SearchHistory.Files())
        {
            double b = Math.Min(60, 40 * SearchHistory.Frecency(use));
            if (map.TryGetValue(key, out var old)) map[key] = old with { Boost = old.Boost + b };
            else map[key] = new Used(new Hit(path, use.Folder, use.Last), b);
        }
        return map;
    }

    /// <summary>The folders above a file, up to (not including) the drive and the user folder.</summary>
    static IEnumerable<string> Ancestors(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        var dir = Path.GetDirectoryName(path.TrimEnd('\\'));
        for (int i = 0; i < 4 && dir != null && dir.Length > 3 && !dir.Equals(home, StringComparison.OrdinalIgnoreCase); i++)
        {
            yield return dir;
            dir = Path.GetDirectoryName(dir);
        }
    }

    // ---- search ----

    static string[] Words(string query) => query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(w => new string(w.Where(c => c is not ('\'' or '%' or '_' or '[' or ']' or '"')).ToArray()))
        .Where(w => w.Length > 0).ToArray();

    /// <summary>Files and folders whose names contain every word, likeliest first (see the class summary).</summary>
    public static List<Hit> Find(string query, CancellationToken cancel = default)
    {
        var words = Words(query);
        if (words.Length == 0) return new();
        var used = Usage(SettingsStore.Demo ? DemoLinks() : RecentLinks());
        List<Hit> hits;
        if (SettingsStore.Demo) hits = DemoFiles().Where(h => Matches(h, words)).ToList();
        else
        {
            try { hits = FromIndex(words); }
            catch { hits = FromFolders(words, cancel); } // Windows Search turned off: look through the usual folders instead
        }
        // Things used lately count even when the index doesn't cover them (other drives, network shares).
        hits.AddRange(used.Values.Select(u => u.Hit).Where(h => Matches(h, words) && Exists(h)));
        return Rank(hits, words, used);
    }

    /// <summary>Leaves out app data, node_modules and .git inside the index query, so they don't crowd out real files.</summary>
    const string NotJunk = @" AND NOT System.ItemPathDisplay LIKE '%\AppData\%' AND NOT System.ItemPathDisplay LIKE '%\node_modules\%'" +
                           @" AND NOT System.ItemPathDisplay LIKE '%\.git\%'";
    static bool notJunkWorks = true;

    static List<Hit> FromIndex(string[] words)
    {
        var contains = string.Join(" AND ", words.Select(w => $"System.FileName LIKE '%{w}%'"));
        var prefix = string.Join(" AND ", words.Select((w, i) => i == 0 ? $"System.FileName LIKE '{w}%'" : $"System.FileName LIKE '%{w}%'"));
        var list = new List<Hit>();
        using var conn = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
        conn.Open();
        // Two asks: names starting with the first word (the likeliest), then any name containing the words. Each is
        // newest first, so a pile of recent matches can't push an older exact name out of the running.
        Query(conn, prefix, 100, list);
        Query(conn, contains, 150, list);
        return list;
    }

    static void Query(OleDbConnection conn, string where, int top, List<Hit> list)
    {
        try { Read(conn, where + (notJunkWorks ? NotJunk : ""), top, list); }
        catch when (notJunkWorks) { notJunkWorks = false; Read(conn, where, top, list); }
    }

    static void Read(OleDbConnection conn, string where, int top, List<Hit> list)
    {
        var sql = $"SELECT TOP {top} System.ItemPathDisplay, System.ItemType, System.DateModified FROM SystemIndex " +
                  $"WHERE SCOPE='file:' AND {where} ORDER BY System.DateModified DESC";
        using var cmd = new OleDbCommand(sql, conn);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            var path = r.GetString(0);
            bool folder = !r.IsDBNull(1) && string.Equals(r.GetValue(1)?.ToString(), "Directory", StringComparison.OrdinalIgnoreCase);
            var mod = !r.IsDBNull(2) && r.GetValue(2) is DateTime d ? d.ToLocalTime() : DateTime.MinValue;
            list.Add(new Hit(path, folder, mod));
        }
    }

    /// <summary>Fallback without the index: walk the user's main folders for up to half a second.</summary>
    static List<Hit> FromFolders(string[] words, CancellationToken cancel)
    {
        var list = new List<Hit>();
        var sw = Stopwatch.StartNew();
        var roots = Libraries.Select(l => l.TrimEnd('\\')).Where(Directory.Exists);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var root in roots)
        {
            try
            {
                foreach (var p in Directory.EnumerateFileSystemEntries(root, "*", opts))
                {
                    if (cancel.IsCancellationRequested || sw.ElapsedMilliseconds > 500 || list.Count >= 150) return list;
                    var n = Path.GetFileName(p).ToLowerInvariant();
                    if (!words.All(n.Contains)) continue;
                    bool folder = Directory.Exists(p);
                    list.Add(new Hit(p, folder, folder ? Directory.GetLastWriteTime(p) : File.GetLastWriteTime(p)));
                }
            }
            catch { }
        }
        return list;
    }

    // ---- recent files ----

    /// <summary>"f" on its own: the files you're likeliest to want, from what Windows saw you open lately and what you
    /// open often from Knack.</summary>
    public static List<Hit> Recent() => RankRecent(SettingsStore.Demo ? DemoLinks() : RecentLinks(150));

    internal static List<Hit> RankRecent(List<Link> links)
    {
        // Windows adds the folder too whenever a file in it is opened; the file is what was wanted.
        bool AutoAdded(Link l) => l.Folder && links.Any(f => !f.Folder &&
            string.Equals(Path.GetDirectoryName(f.Target), l.Target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
            Math.Abs((f.When - l.When).TotalSeconds) < 10);
        var best = new Dictionary<string, (Hit Hit, double Score)>();
        void Add(Hit h, double s)
        {
            var k = Key(h.Path);
            if (best.TryGetValue(k, out var old)) best[k] = (old.Hit.Modified >= h.Modified ? old.Hit : h, old.Score + s);
            else best[k] = (h, s);
        }
        foreach (var l in links.Where(l => !AutoAdded(l)))
            Add(new Hit(l.Target, l.Folder, l.When), 35 * SearchHistory.RecencyWeight(l.When));
        foreach (var (_, path, use) in SearchHistory.Files())
            Add(new Hit(path, use.Folder, use.Last), Math.Min(60, 40 * SearchHistory.Frecency(use)));
        return best.Values
            .Select(x => (x.Hit, s: x.Score + Place(x.Hit.Path) + Freshness(x.Hit.Modified)))
            .OrderByDescending(x => x.s).ThenByDescending(x => x.Hit.Modified)
            .Select(x => x.Hit).Where(Exists).Take(MaxResults).ToList();
    }

    /// <summary>One item from Windows' Recent folder: what it points to and when it was opened.</summary>
    internal sealed record Link(string Target, bool Folder, DateTime When);

    static readonly Dictionary<string, (DateTime Stamp, Link? Link)> linkCache = new();
    static readonly object linkGate = new();

    /// <summary>Resolve the Recent folder's shortcuts now (in the background), so the first "f" is quick.</summary>
    public static void Warm() { if (!SettingsStore.Demo) System.Threading.Tasks.Task.Run(() => RecentLinks()); }

    /// <summary>Windows keeps a shortcut to each file and folder you open in the Recent folder: newest first.</summary>
    static List<Link> RecentLinks(int max = 400)
    {
        var list = new List<Link>();
        try
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(max))
            {
                Link? link;
                lock (linkGate)
                {
                    if (linkCache.TryGetValue(f.FullName, out var c) && c.Stamp == f.LastWriteTime) link = c.Link;
                    else
                    {
                        var target = ShortcutTarget(f.FullName);
                        link = string.IsNullOrEmpty(target) ? null : new Link(target, IsUnc(target) ? !Path.HasExtension(target) : Directory.Exists(target), f.LastWriteTime);
                        linkCache[f.FullName] = (f.LastWriteTime, link);
                    }
                }
                if (link != null) list.Add(link);
            }
        }
        catch { }
        return list;
    }

    static string? ShortcutTarget(string lnk)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            Marshal.FinalReleaseComObject(link);
            return sb.ToString();
        }
        catch { return null; }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
        // (the other IShellLinkW methods aren't needed and come after this one in the vtable)
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010B-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
    }

    // ---- public screenshots and tests ----

    const string DemoDocs = @"C:\Users\you\Documents";

    static List<Hit> DemoFiles() => new()
    {
        new(DemoDocs + @"\Budget 2027.xlsx", false, DateTime.Now.AddHours(-3)),
        new(DemoDocs + @"\Budget notes.txt", false, DateTime.Now.AddDays(-2)),
        new(@"C:\Users\you\Downloads\budget-template.xlsx", false, DateTime.Now.AddDays(-9)),
        new(@"C:\Users\you\AppData\Local\SomeApp\cache\budget.dat", false, DateTime.Now.AddMinutes(-5)),
        new(DemoDocs + @"\Trip photos", true, DateTime.Now.AddDays(-1)),
        new(@"C:\Users\you\Pictures\Screenshots\Screenshot 2026-12-14.png", false, DateTime.Now.AddMinutes(-20)),
        new(DemoDocs + @"\Recipes\Chilli.docx", false, DateTime.Now.AddDays(-4)),
        new(DemoDocs + @"\Recipes", true, DateTime.Now.AddDays(-4)),
    };

    /// <summary>Demo "recently opened": the budget opened an hour ago (Windows also added its folder), the recipe yesterday.</summary>
    static List<Link> DemoLinks() => new()
    {
        new(DemoDocs + @"\Budget 2027.xlsx", false, DateTime.Now.AddHours(-1)),
        new(DemoDocs, true, DateTime.Now.AddHours(-1)),
        new(DemoDocs + @"\Recipes\Chilli.docx", false, DateTime.Now.AddDays(-1)),
        new(DemoDocs + @"\Trip photos", true, DateTime.Now.AddDays(-3)),
    };

    /// <summary>Tests only: rank these hits for a query with these recent items.</summary>
    internal static List<Hit> RankForTest(List<Hit> hits, string query, List<Link> links)
    {
        var words = Words(query);
        var used = Usage(links);
        return Rank(hits.Concat(used.Values.Select(u => u.Hit).Where(h => Matches(h, words))), words, used);
    }
}
