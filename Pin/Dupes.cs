using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace Knack.Tools;

/// <summary>
/// Duplicate finder: "dupes" looks through your own folders (Desktop, Documents, Downloads, Pictures, Videos, Music)
/// for files that are exactly the same, even with different names; "dupes D:\Stuff" looks in a folder or drive
/// instead. Only files of 1 MB or more, and app, game and Windows folders are skipped (their copies are on purpose).
/// Files count as the same only when every byte matches. Each set shows the space its extra copies waste; Enter opens
/// a set, where Enter twice keeps that copy and moves the others to the Recycle Bin. "Recycle all extra copies" keeps
/// the oldest of every set.
/// </summary>
internal static class Dupes
{
    public static readonly Palette.Source Source = new(QueryOf, q => q.StartsWith('#') ? "Opening that set…" : $"Looking for duplicates in {Where(q)}…", Fill);

    static string? QueryOf(string text) => Palette.After(text, "dupes") ?? Palette.After(text, "duplicates");

    const long MinSize = 1L << 20;

    static string Where(string q) => q.Length == 0 || q.StartsWith('#') ? "your folders" : q;

    internal sealed record Set(long Size, List<FileInfo> Files)
    {
        public long Wasted => Size * (Files.Count - 1);
    }

    static (string Scope, List<Set> Sets, DateTime When)? last;

    static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "node_modules", ".git", "$Recycle.Bin", "System Volume Information", "Windows", "Program Files", "Program Files (x86)", "ProgramData",
        "WindowsApps", "steamapps", "SteamLibrary", "Epic Games", "XboxGames", "obj", "bin", ".vs", ".nuget", ".gradle", "packages", "venv", ".venv", "__pycache__",
    };

    internal static List<string> DefaultFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Tidy.DownloadsFolder(), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        }.Where(p => p.Length > 0 && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase)
         // Folders inside another one in the list would be counted twice.
         .ToList() is var list ? list.Where(p => !list.Any(o => o != p && p.StartsWith(o.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))).ToList() : new();
    }

    /// <summary>Every byte compared in the end: same size → same first and last 64 KB → same SHA-256 of the whole file.</summary>
    internal static List<Set> Find(IEnumerable<string> roots, CancellationToken cancel, Action<string>? progress = null)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var bySize = new Dictionary<long, List<FileInfo>>();
        int seen = 0;
        foreach (var root in roots)
        {
            var e = new System.IO.Enumeration.FileSystemEnumerable<FileInfo>(root, (ref System.IO.Enumeration.FileSystemEntry x) => (FileInfo)x.ToFileSystemInfo(), opts)
            {
                ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry x) => !x.IsDirectory && x.Length >= MinSize,
                ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry x) => !SkipNames.Contains(x.FileName.ToString()),
            };
            foreach (var f in e)
            {
                cancel.ThrowIfCancellationRequested();
                if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new();
                l.Add(f);
                if (++seen % 2000 == 0) progress?.Invoke($"Looked at {seen} files…");
            }
        }
        var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
        var sets = new List<Set>();
        int done = 0;
        foreach (var group in candidates.OrderByDescending(g => g[0].Length))
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke($"Comparing {++done} of {candidates.Count} possible matches…");
            foreach (var quick in group.GroupBy(f => Hash(f, quickOnly: true, cancel)).Where(g => g.Key != null && g.Count() > 1))
                foreach (var full in quick.GroupBy(f => Hash(f, quickOnly: false, cancel)).Where(g => g.Key != null && g.Count() > 1))
                    sets.Add(new Set(group[0].Length, full.OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.FullName.Length).ToList()));
        }
        return sets.OrderByDescending(s => s.Wasted).ToList();
    }

    static string? Hash(FileInfo f, bool quickOnly, CancellationToken cancel)
    {
        try
        {
            using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            if (quickOnly)
            {
                int n = s.Read(buf, 0, buf.Length); h.AppendData(buf, 0, n);
                if (s.Length > buf.Length * 2) { s.Seek(-buf.Length, SeekOrigin.End); n = s.Read(buf, 0, buf.Length); h.AppendData(buf, 0, n); }
            }
            else
            {
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) { cancel.ThrowIfCancellationRequested(); h.AppendData(buf, 0, n); }
            }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    // ---- rows ----

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        if (q.StartsWith('#') && last is { } l && int.TryParse(q[1..], out int n) && n >= 0 && n < l.Sets.Count) { push(SetRows(l.Scope, n, l.Sets[n])); return; }
        if (q.StartsWith('#')) q = last?.Scope ?? "";
        List<Set> sets;
        if (SettingsStore.Demo) sets = Demo();
        else if (last is { } prev && prev.Scope.Equals(q, StringComparison.OrdinalIgnoreCase) && DateTime.Now - prev.When < TimeSpan.FromMinutes(10))
            sets = prev.Sets;
        else
        {
            var roots = q.Length == 0 ? DefaultFolders() : new List<string> { q.Length == 2 ? q + "\\" : q };
            if (roots.Count == 0 || !roots.All(Directory.Exists)) { push(new() { Palette.Info($"There's no folder {q}", "Type dupes on its own for your folders, or dupes and a folder") }); return; }
            long lastPush = 0;
            try
            {
                sets = Find(roots, cancel, msg =>
                {
                    if (Environment.TickCount64 - lastPush < 300) return;
                    lastPush = Environment.TickCount64;
                    push(new() { Palette.Info(msg, $"In {Where(q)} · files of 1 MB or more · every byte is compared") });
                });
            }
            catch (OperationCanceledException) { return; }
        }
        // Copies recycled since: drop them, and sets with only one copy left.
        if (!SettingsStore.Demo) sets = sets.Select(s => s with { Files = s.Files.Where(f => File.Exists(f.FullName)).ToList() }).Where(s => s.Files.Count > 1).ToList();
        last = (q, sets, last is { } p2 && p2.Scope == q ? p2.When : DateTime.Now);
        push(Rows(q, sets));
    }

    static List<Palette.Item> Rows(string scope, List<Set> sets)
    {
        long wasted = sets.Sum(s => s.Wasted);
        var rows = new List<Palette.Item>
        {
            Palette.Info(sets.Count == 0 ? $"No duplicates in {Where(scope)}" : $"{sets.Count} sets of duplicates · {SpaceFinder.Size(wasted)} could be freed",
                $"In {Where(scope)} · files of 1 MB or more · Enter opens a set · dupes D:\\ looks somewhere else"),
        };
        if (sets.Count == 0) return rows;
        rows.Add(new Palette.Item($"Recycle all extra copies · frees {SpaceFinder.Size(wasted)}", "Keeps the oldest copy of every set · to the Recycle Bin, so you can undo", "", () =>
        {
            int n = SpaceFinder.RecycleFiles(sets.SelectMany(s => s.Files.Skip(1)).Select(f => f.FullName));
            Palette.Tell($"Moved {n} extra copies to the Recycle Bin", SpaceFinder.Size(wasted) + " freed");
        }, Id: Palette.NoPin, Stay: true, Confirm: $"Press Enter again to recycle {sets.Sum(s => s.Files.Count - 1)} extra copies"));
        long max = Math.Max(1, sets[0].Wasted);
        for (int i = 0; i < sets.Count && i < 70; i++)
        {
            var s = sets[i];
            var folders = string.Join(", ", s.Files.Select(f => ShortDir(f.DirectoryName ?? "")).Distinct().Take(3));
            rows.Add(new Palette.Item($"{s.Files[0].Name}  ×{s.Files.Count}", $"{SpaceFinder.Size(s.Size)} each · {SpaceFinder.Size(s.Wasted)} wasted · {folders}", "", () => { },
                Fill: "dupes #" + i, Id: Palette.NoPin, Share: (double)s.Wasted / max));
        }
        return rows;
    }

    static List<Palette.Item> SetRows(string scope, int index, Set s)
    {
        var rows = new List<Palette.Item>
        {
            Palette.Info($"{s.Files[0].Name} · {s.Files.Count} copies of {SpaceFinder.Size(s.Size)}", "Enter twice keeps that copy and recycles the others · Ctrl+Enter shows it in its folder"),
            new("↑ Back to all sets", "", "", () => { }, Fill: "dupes " + scope, Id: Palette.NoPin),
        };
        foreach (var f in s.Files)
        {
            var keep = f;
            rows.Add(new Palette.Item(f.FullName, $"{(f == s.Files[0] ? "Oldest · " : "")}{(f.Exists ? $"changed {f.LastWriteTime:d MMM yyyy}" : "a copy")}", "", () =>
            {
                int n = SpaceFinder.RecycleFiles(s.Files.Where(o => o != keep).Select(o => o.FullName));
                Palette.Tell($"Kept {keep.Name}", $"Moved {n} other copies to the Recycle Bin");
            }, Id: Palette.NoPin, Stay: true, Alt: () => FileSearch.ShowInFolder(keep.FullName), Confirm: "Press Enter again to keep only this one (the others go to the Recycle Bin)"));
        }
        return rows;
    }

    static string ShortDir(string dir)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return dir.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + dir[home.Length..] : dir;
    }

    static List<Set> Demo()
    {
        FileInfo F(string p) => new(p);
        return new()
        {
            new(4L << 30, new() { F(@"C:\Users\Demo\Downloads\holiday-video.mp4"), F(@"C:\Users\Demo\Videos\holiday-video (1).mp4") }),
            new(700L << 20, new() { F(@"C:\Users\Demo\Downloads\setup-tool.iso"), F(@"C:\Users\Demo\Desktop\setup-tool.iso"), F(@"C:\Users\Demo\Documents\old\setup-tool.iso") }),
            new(12L << 20, new() { F(@"C:\Users\Demo\Pictures\IMG_2041.jpg"), F(@"C:\Users\Demo\Pictures\Phone backup\IMG_2041.jpg") }),
        };
    }
}
