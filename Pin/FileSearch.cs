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
/// same one the Start menu uses), so results come back in a blink. "f " with nothing after it lists recent files.
/// Enter opens the file; Ctrl+Enter shows it in its folder.
/// </summary>
internal static class FileSearch
{
    public const string Prefix = "f";
    const int MaxResults = 9;

    public sealed record Hit(string Path, bool Folder, DateTime Modified);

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
        var name = Path.GetFileName(h.Path.TrimEnd('\\'));
        if (name.Length == 0) name = h.Path;
        var dir = Path.GetDirectoryName(h.Path.TrimEnd('\\')) ?? "";
        var hint = (h.Folder ? "Folder · " : "") + Shorten(dir) + (h.Modified > DateTime.MinValue ? " · " + Ago(h.Modified) : "");
        return new Palette.Item(name, hint, "", () => Open(h.Path), "file " + h.Path, Alt: () => ShowInFolder(h.Path),
            Saved: new Favourite { Key = "file:" + h.Path.ToLowerInvariant(), Name = name, Kind = "file", Value = h.Path });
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
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { (System.Windows.Application.Current as App)?.Notify("Knack couldn't open that", path); }
    }

    public static void ShowInFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }); } catch { }
    }

    /// <summary>Opens Windows' "Indexing Options", where people add drives and folders to the search index.</summary>
    public static void OpenIndexingOptions()
    {
        try { Process.Start(new ProcessStartInfo("control.exe", "srchadmin.dll") { UseShellExecute = true }); } catch { }
    }

    // ---- search ----

    /// <summary>Files and folders whose names contain every word, best first: names starting with the first word,
    /// then a word in the name starting with it, then newest.</summary>
    public static List<Hit> Find(string query, CancellationToken cancel = default)
    {
        if (SettingsStore.Demo) return DemoHits(query);
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(c => c is not ('\'' or '%' or '_' or '[' or ']' or '"')).ToArray()))
            .Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return new();
        List<Hit> hits;
        try { hits = FromIndex(words); }
        catch { hits = FromFolders(words, cancel); } // Windows Search turned off: look through the usual folders instead
        return Rank(hits, words);
    }

    static List<Hit> Rank(List<Hit> hits, string[] words) => hits
        .GroupBy(h => h.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
        .OrderBy(h =>
        {
            var n = Path.GetFileName(h.Path.TrimEnd('\\')).ToLowerInvariant();
            return n.StartsWith(words[0]) ? 0 : n.Split(' ', '-', '_', '.', '(').Any(p => p.StartsWith(words[0])) ? 1 : 2;
        })
        .ThenByDescending(h => h.Modified)
        .ToList();

    static List<Hit> FromIndex(string[] words)
    {
        var where = string.Join(" AND ", words.Select(w => $"System.FileName LIKE '%{w}%'"));
        var sql = $"SELECT TOP 60 System.ItemPathDisplay, System.ItemType, System.DateModified FROM SystemIndex " +
                  $"WHERE SCOPE='file:' AND {where} ORDER BY System.DateModified DESC";
        var list = new List<Hit>();
        using var conn = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
        conn.Open();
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
        return list;
    }

    /// <summary>Fallback without the index: walk the user's main folders for up to half a second.</summary>
    static List<Hit> FromFolders(string[] words, CancellationToken cancel)
    {
        var list = new List<Hit>();
        var sw = Stopwatch.StartNew();
        var roots = new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic }
            .Select(Environment.GetFolderPath).Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"))
            .Where(Directory.Exists).Distinct();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var root in roots)
        {
            try
            {
                foreach (var p in Directory.EnumerateFileSystemEntries(root, "*", opts))
                {
                    if (cancel.IsCancellationRequested || sw.ElapsedMilliseconds > 500 || list.Count >= 60) return list;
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

    /// <summary>Files and folders opened lately (Windows keeps a shortcut to each in the Recent folder), newest first.</summary>
    public static List<Hit> Recent()
    {
        if (SettingsStore.Demo) return DemoHits("");
        var list = new List<Hit>();
        try
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            foreach (var lnk in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(40))
            {
                var target = ShortcutTarget(lnk.FullName);
                if (string.IsNullOrEmpty(target)) continue;
                bool folder = Directory.Exists(target);
                if (!folder && !File.Exists(target)) continue; // deleted or on a drive that isn't plugged in
                list.Add(new Hit(target, folder, lnk.LastWriteTime));
                if (list.Count >= MaxResults) break;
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

    // ---- public screenshots ----

    static List<Hit> DemoHits(string query)
    {
        var docs = @"C:\Users\you\Documents";
        var all = new List<Hit>
        {
            new(docs + @"\Budget 2027.xlsx", false, DateTime.Now.AddHours(-3)),
            new(docs + @"\Budget notes.txt", false, DateTime.Now.AddDays(-2)),
            new(@"C:\Users\you\Downloads\budget-template.xlsx", false, DateTime.Now.AddDays(-9)),
            new(docs + @"\Trip photos", true, DateTime.Now.AddDays(-1)),
            new(@"C:\Users\you\Pictures\Screenshots\Screenshot 2026-12-14.png", false, DateTime.Now.AddMinutes(-20)),
            new(docs + @"\Recipes\Chilli.docx", false, DateTime.Now.AddDays(-4)),
        };
        if (query.Length == 0) return all.OrderByDescending(h => h.Modified).ToList();
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Rank(all.Where(h => words.All(Path.GetFileName(h.Path).ToLowerInvariant().Contains)).ToList(), words);
    }
}
