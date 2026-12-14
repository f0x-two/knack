using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Knack.Tools;

/// <summary>
/// Space finder: "space" lists your drives and how full they are; Enter on one measures its folders, biggest first,
/// filling in as it goes. Enter on a folder goes into it, Ctrl+Enter opens it in File Explorer. Inside a folder, a
/// row moves it to the Recycle Bin (Enter twice; Windows' own folders, drives and your main folders are never
/// offered). Sizes are remembered for a few minutes, so going in and out is instant.
/// </summary>
internal static class SpaceFinder
{
    public static readonly Palette.Source Source = new(QueryOf, q => q.Length == 0 ? "Reading your drives…" : $"Measuring {q}…",
        (q, push, cancel) => Fill(q, push, cancel));

    /// <summary>"space " → drives; "space C:\Games" → that folder. "space engineers" isn't ours (it's a game's name).</summary>
    static string? QueryOf(string text)
    {
        var rest = Palette.After(text, "space");
        if (rest == null) return null;
        if (rest.Length == 0) return "";
        if (rest.Length >= 2 && char.IsLetter(rest[0]) && rest[1] == ':') return rest.Length == 2 ? rest + "\\" : rest;
        return rest.StartsWith(@"\\") ? rest : null;
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.0} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    // ---- measuring ----

    sealed record Measured(long Bytes, DateTime When);
    static readonly ConcurrentDictionary<string, Measured> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
    };

    /// <summary>Total size of a folder, and (remembered too) of each folder directly inside it, so going in is instant.</summary>
    internal static long Measure(string dir, CancellationToken cancel)
    {
        if (cache.TryGetValue(dir, out var m) && DateTime.Now - m.When < Fresh) return m.Bytes;
        var children = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        int baseLen = dir.TrimEnd('\\').Length + 1;
        var files = new FileSystemEnumerable<(string Dir, long Len)>(dir,
            (ref FileSystemEntry e) => (e.Directory.ToString(), e.Length), Deep) { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory };
        foreach (var (d, len) in files)
        {
            cancel.ThrowIfCancellationRequested();
            total += len;
            if (d.Length > baseLen)
            {
                int slash = d.IndexOf('\\', baseLen);
                var child = slash < 0 ? d : d[..slash];
                children[child] = children.GetValueOrDefault(child) + len;
            }
        }
        var now = DateTime.Now;
        foreach (var (c, len) in children) cache[c] = new Measured(len, now);
        try { foreach (var c in Directory.EnumerateDirectories(dir)) cache.TryAdd(c, new Measured(0, now)); } catch { } // empty ones
        cache[dir] = new Measured(total, now);
        return total;
    }

    /// <summary>A size measured elsewhere (the Space map), so the palette shows it at once.</summary>
    internal static void Remember(string dir, long bytes) => cache[dir] = new Measured(bytes, DateTime.Now);

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        if (q.Length == 0) { push(Drives()); return; }
        if (SettingsStore.Demo) { push(DemoFolder(q)); return; }
        var dir = q.TrimEnd('\\');
        if (dir.Length == 2) dir += "\\";
        if (!Directory.Exists(dir)) { push(new() { Palette.Info($"There's no folder {q}", "Type space and a space to pick a drive") }); return; }

        List<string> subs;
        List<FileInfo> files;
        try
        {
            subs = new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Select(d => d.FullName).ToList();
            files = new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true }).ToList();
        }
        catch { push(new() { Palette.Info($"Knack can't look inside {q}", "Windows doesn't let it in there") }); return; }

        var sizes = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in subs) if (cache.TryGetValue(s, out var m) && DateTime.Now - m.When < Fresh) sizes[s] = m.Bytes;
        long lastPush = 0;
        void Show(bool done)
        {
            var now = Environment.TickCount64;
            if (!done && now - Interlocked.Read(ref lastPush) < 400) return; // don't flicker
            Interlocked.Exchange(ref lastPush, now);
            push(Rows(dir, subs, files, sizes, done));
        }
        bool known = subs.All(sizes.ContainsKey);
        Show(known);
        if (known) return;
        try
        {
            Parallel.ForEach(subs.Where(s => !sizes.ContainsKey(s)), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, s =>
            {
                try { sizes[s] = Measure(s, cancel); } catch (OperationCanceledException) { throw; } catch { sizes[s] = 0; }
                Show(false);
            });
        }
        catch (OperationCanceledException) { return; }
        cache[dir] = new Measured(sizes.Values.Sum() + files.Sum(f => f.Length), DateTime.Now);
        Show(true);
    }

    static List<Palette.Item> Rows(string dir, List<string> subs, List<FileInfo> files, IReadOnlyDictionary<string, long> sizes, bool done)
    {
        long total = sizes.Values.Sum() + files.Sum(f => f.Length);
        int measured = subs.Count(sizes.ContainsKey);
        var rows = new List<Palette.Item>
        {
            Palette.Info(done ? $"{dir} · {Size(total)}" : $"{dir} · measuring {measured} of {subs.Count} folders… {Size(total)} so far",
                "Enter goes into a folder · Ctrl+Enter opens it in File Explorer"),
            new Palette.Item("Show it as a map", "Like WinDirStat: every folder a box, sized by what it holds", "", () => SpaceMap.Open(dir), Id: Palette.NoPin),
        };
        var parent = Path.GetDirectoryName(dir.TrimEnd('\\'));
        if (dir.TrimEnd('\\').Length > 2)
            rows.Add(new Palette.Item("↑ Up to " + (parent ?? "drives"), "", "", () => { }, Fill: "space " + (parent ?? ""), Id: Palette.NoPin));
        var entries = subs.Select(s => (Path: s, Folder: true, Bytes: sizes.TryGetValue(s, out var b) ? b : -1L))
            .Concat(files.Select(f => (Path: f.FullName, Folder: false, Bytes: f.Length)))
            .OrderByDescending(x => x.Bytes).ToList();
        foreach (var x in entries.Take(80))
        {
            string pct = total > 0 && x.Bytes > 0 ? $" · {100.0 * x.Bytes / total:0}%" : "";
            string size = x.Bytes < 0 ? "measuring…" : Size(x.Bytes);
            double share = total > 0 && x.Bytes > 0 ? (double)x.Bytes / total : 0;
            var path = x.Path;
            rows.Add(x.Folder
                ? new Palette.Item(Path.GetFileName(path), $"Folder · {size}{pct}", "", () => { }, Fill: "space " + path, Alt: () => OpenFolder(path), Id: Palette.NoPin, Share: share)
                : new Palette.Item(Path.GetFileName(path), $"File · {size}{pct} · Enter shows it", "", () => FileSearch.ShowInFolder(path), Id: Palette.NoPin, Share: share));
        }
        if (CanRecycle(dir))
            rows.Add(new Palette.Item($"Move {Path.GetFileName(dir.TrimEnd('\\'))} to the Recycle Bin", $"{Size(total)} · {dir} · Enter twice", "", () => RecycleInBackground(dir),
                Id: Palette.NoPin, Stay: true, Fill: "space " + (Path.GetDirectoryName(dir.TrimEnd('\\')) ?? ""), Confirm: $"Press Enter again to move {dir} to the Recycle Bin"));
        rows.Add(new Palette.Item("Run Disk Cleanup", "Windows' own cleaner: temp files, old updates, thumbnails", "",
            () => Start("cleanmgr.exe"), Id: Palette.NoPin));
        return rows;
    }

    static List<Palette.Item> Drives()
    {
        var rows = new List<Palette.Item>();
        IEnumerable<(string Name, string Label, long Size, long Free)> drives = SettingsStore.Demo
            ? new[] { ("C:\\", "Windows", 1000L << 30, 412L << 30), ("D:\\", "Games", 2000L << 30, 180L << 30) }
            : DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
                .Select(d => (d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace)).ToList();
        foreach (var d in drives)
        {
            long used = d.Size - d.Free;
            int pct = d.Size > 0 ? (int)(100 * used / d.Size) : 0;
            var label = d.Label.Length > 0 ? d.Label : "Local disk";
            rows.Add(new Palette.Item($"{d.Name.TrimEnd('\\')} {label}", $"{Size(d.Free)} free of {Size(d.Size)} · {pct}% full{(pct >= 90 ? " · nearly full" : "")} · Enter measures it",
                "", () => { }, Fill: "space " + d.Name, Alt: () => OpenFolder(d.Name), Id: Palette.NoPin, Share: d.Size > 0 ? (double)used / d.Size : 0));
        }
        rows.Add(new Palette.Item("Space map: a drive as boxes", "Like WinDirStat · click a box to go in, right-click opens it in File Explorer", "", () => SpaceMap.Open(null), Id: Palette.NoPin));
        rows.Add(new Palette.Item("Run Disk Cleanup", "Windows' own cleaner: temp files, old updates, thumbnails", "", () => Start("cleanmgr.exe"), Id: Palette.NoPin));
        rows.Add(new Palette.Item("Storage settings", "Storage Sense and what Windows thinks is using space", "", () => Start("ms-settings:storagesense"), Id: Palette.NoPin));
        return rows;
    }

    // ---- recycling ----

    /// <summary>Never offered: drives, Windows' own folders, the Users folder, your user folder and its main folders.</summary>
    internal static bool CanRecycle(string dir)
    {
        var d = dir.TrimEnd('\\');
        if (d.Length <= 2 || d.StartsWith(@"\\")) return false;
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\');
        var never = new[]
        {
            F(Environment.SpecialFolder.Windows), F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.CommonApplicationData), Path.GetDirectoryName(F(Environment.SpecialFolder.UserProfile)) ?? "",
            F(Environment.SpecialFolder.UserProfile), F(Environment.SpecialFolder.ApplicationData), F(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(F(Environment.SpecialFolder.UserProfile), "AppData"), F(Environment.SpecialFolder.Desktop), F(Environment.SpecialFolder.MyDocuments),
            F(Environment.SpecialFolder.MyPictures), F(Environment.SpecialFolder.MyVideos), F(Environment.SpecialFolder.MyMusic),
            Path.Combine(F(Environment.SpecialFolder.UserProfile), "Downloads"), Path.Combine(F(Environment.SpecialFolder.UserProfile), "OneDrive"),
            Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "", SettingsStore.Folder,
        }.Concat(new[] { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "OneDrive", "Favorites", "Contacts", "Links",
                "Saved Games", "Searches", "3D Objects", "AppData" }.Select(n => Path.Combine(F(Environment.SpecialFolder.UserProfile), n)))
         .Where(p => p.Length > 0);
        if (never.Any(p => d.Equals(p, StringComparison.OrdinalIgnoreCase))) return false;
        var win = F(Environment.SpecialFolder.Windows);
        if (d.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        if (d.Equals(Path.GetPathRoot(d) + "$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Recycling a big folder takes a while: Windows shows its own progress window, Knack stays responsive.</summary>
    static void RecycleInBackground(string dir)
    {
        var t = new Thread(() => Recycle(dir)) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>To the Recycle Bin, never deleted outright: if it's too big for the bin, Windows asks first.</summary>
    internal static bool Recycle(string dir)
    {
        if (SettingsStore.Demo || !CanRecycle(dir)) return false;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = dir.TrimEnd('\\') + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x4000, // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING
        };
        int r = SHFileOperation(ref op);
        bool ok = r == 0 && !op.fAnyOperationsAborted && !Directory.Exists(dir);
        foreach (var k in cache.Keys.Where(k => dir.StartsWith(k, StringComparison.OrdinalIgnoreCase) || k.StartsWith(dir, StringComparison.OrdinalIgnoreCase)).ToList())
            cache.TryRemove(k, out _);
        if (!SettingsStore.Demo && System.Windows.Application.Current != null)
            Palette.Tell(ok ? "Moved to the Recycle Bin" : "Knack couldn't move it", dir);
        return ok;
    }

    /// <summary>Files to the Recycle Bin in one go (never deleted outright). Files inside Windows' own folders and
    /// Program Files are skipped. Returns how many are gone afterwards.</summary>
    internal static int RecycleFiles(IEnumerable<string> paths)
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\');
        var never = new[] { F(Environment.SpecialFolder.Windows), F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
                            F(Environment.SpecialFolder.CommonApplicationData) }.Where(p => p.Length > 0).Select(p => p + "\\").ToArray();
        var list = paths.Where(p => File.Exists(p) && !never.Any(n => p.StartsWith(n, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0 || SettingsStore.Demo) return 0;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = string.Join("\0", list) + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x4000 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING | NOERRORUI
        };
        SHFileOperation(ref op);
        return list.Count(p => !File.Exists(p));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    static void OpenFolder(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false }); } catch { }
    }

    static void Start(string what)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(what) { UseShellExecute = true }); } catch { }
    }

    static List<Palette.Item> DemoFolder(string q)
    {
        var dir = q.TrimEnd('\\');
        if (dir.Length == 2) dir += "\\";
        var subs = new[] { "Games", "Users", "Windows", "Program Files", "Program Files (x86)", "ProgramData" }.Select(n => Path.Combine(dir, n)).ToList();
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            [subs[0]] = 312L << 30, [subs[1]] = 96L << 30, [subs[2]] = 31L << 30, [subs[3]] = 24L << 30, [subs[4]] = 9L << 30, [subs[5]] = 6L << 30,
        };
        return Rows(dir, subs, new List<FileInfo>(), sizes, true);
    }
}
