using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Knack.Tools;

/// <summary>
/// Downloads tidy: "tidy" shows what's in your Downloads folder by kind (installers, zips, videos…) and by age, with
/// bars, and one-Enter clean-ups: old installers, zips you've already unpacked (a folder with the same name sits next to
/// them), and unfinished downloads. Enter on a kind lists its files, biggest first; Enter twice recycles one, Ctrl+Enter
/// shows it. Everything goes to the Recycle Bin, never deleted outright.
/// </summary>
internal static class Tidy
{
    public static readonly Palette.Source Source = new(QueryOf, _ => "Looking through Downloads…", Fill);

    static string? QueryOf(string text) => Palette.After(text, "tidy") is { } rest ? rest : null;

    internal sealed record Kind(string Key, string Name, string[] Ext);

    internal static readonly Kind[] Kinds =
    {
        new("installers", "Installers", new[] { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" }),
        new("archives", "Zips and archives", new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".bz2" }),
        new("images", "Disk images", new[] { ".iso", ".img", ".vhd", ".vhdx", ".dmg" }),
        new("videos", "Videos", new[] { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".m4v" }),
        new("music", "Music and audio", new[] { ".mp3", ".flac", ".wav", ".m4a", ".ogg", ".aac" }),
        new("pictures", "Pictures", new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp", ".svg", ".tif", ".tiff" }),
        new("documents", "Documents", new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".md", ".rtf", ".odt", ".epub" }),
        new("partial", "Unfinished downloads", new[] { ".crdownload", ".part", ".partial", ".download", ".tmp" }),
        new("folders", "Folders", Array.Empty<string>()),
        new("other", "Everything else", Array.Empty<string>()),
    };

    internal static Kind KindOf(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return Kinds.FirstOrDefault(k => k.Ext.Contains(ext)) ?? Kinds[^1];
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>Downloads wherever it really is (people move it to another drive).</summary>
    internal static string DownloadsFolder()
    {
        try
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
            {
                var s = Marshal.PtrToStringUni(p) ?? "";
                Marshal.FreeCoTaskMem(p);
                if (s.Length > 0) return s;
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    internal sealed record Entry(string Path, string Name, long Bytes, DateTime Modified, Kind Kind, bool Folder);

    internal static List<Entry> Read(string dir, CancellationToken cancel)
    {
        var list = new List<Entry>();
        var info = new DirectoryInfo(dir);
        foreach (var f in info.EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System }))
            list.Add(new Entry(f.FullName, f.Name, f.Length, f.LastWriteTime, KindOf(f.Name), false));
        foreach (var d in info.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint }))
        {
            cancel.ThrowIfCancellationRequested();
            long size = 0;
            try { size = SpaceFinder.Measure(d.FullName, cancel); } catch (OperationCanceledException) { throw; } catch { }
            list.Add(new Entry(d.FullName, d.Name, size, d.LastWriteTime, Kinds.First(k => k.Key == "folders"), true));
        }
        return list;
    }

    /// <summary>An archive is "already unpacked" when a folder with its name (minus the extension) sits beside it.</summary>
    internal static bool Unpacked(Entry e, IEnumerable<Entry> all)
    {
        if (e.Kind.Key != "archives") return false;
        var stem = Path.GetFileNameWithoutExtension(e.Name);
        if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        return all.Any(o => o.Folder && o.Name.Equals(stem, StringComparison.OrdinalIgnoreCase));
    }

    // ---- rows ----

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        var dir = DownloadsFolder();
        List<Entry> all;
        if (SettingsStore.Demo) all = Demo(dir);
        else
        {
            if (!Directory.Exists(dir)) { push(new() { Palette.Info("Knack can't find your Downloads folder") }); return; }
            try { all = Read(dir, cancel); } catch (OperationCanceledException) { return; } catch { push(new() { Palette.Info("Knack can't look inside Downloads") }); return; }
        }
        var kind = Kinds.FirstOrDefault(k => k.Key.Equals(q, StringComparison.OrdinalIgnoreCase));
        push(kind != null ? KindRows(dir, kind, all) : Overview(dir, all));
    }

    static readonly (string Name, int Days)[] Ages = { ("this week", 7), ("this month", 30), ("1–6 months", 182), ("6–12 months", 365), ("older", int.MaxValue) };

    static List<Palette.Item> Overview(string dir, List<Entry> all)
    {
        long total = all.Sum(e => e.Bytes);
        var now = DateTime.Now;
        int AgeIndex(Entry e) { var days = (now - e.Modified).TotalDays; for (int i = 0; i < Ages.Length; i++) if (days < Ages[i].Days) return i; return Ages.Length - 1; }
        var byAge = Ages.Select((a, i) => all.Where(e => AgeIndex(e) == i).Sum(e => e.Bytes)).ToArray();
        var rows = new List<Palette.Item>
        {
            Palette.Info($"Downloads · {Count(all.Count(e => !e.Folder), "file")}, {Count(all.Count(e => e.Folder), "folder")} · {SpaceFinder.Size(total)}", "How old it is, by size:")
                with { Extra = () => AgeBar(byAge, total) },
        };
        var old = DateTime.Now.AddDays(-30);
        var oldInstallers = all.Where(e => e.Kind.Key == "installers" && e.Modified < old).ToList();
        var unpacked = all.Where(e => Unpacked(e, all)).ToList();
        var partial = all.Where(e => e.Kind.Key == "partial" && e.Modified < DateTime.Now.AddDays(-1)).ToList();
        void Cleanup(string what, List<Entry> list, string hint)
        {
            if (list.Count == 0) return;
            long size = list.Sum(e => e.Bytes);
            rows.Add(new Palette.Item($"{what} · frees {SpaceFinder.Size(size)}", $"{list.Count} file{(list.Count == 1 ? "" : "s")} · {hint} · to the Recycle Bin", "", () =>
            {
                int n = SpaceFinder.RecycleFiles(list.Select(e => e.Path));
                Palette.Tell($"Moved {n} files to the Recycle Bin", SpaceFinder.Size(size) + " freed");
            }, Id: Palette.NoPin, Stay: true, Confirm: $"Press Enter again to recycle {list.Count} file{(list.Count == 1 ? "" : "s")}"));
        }
        Cleanup("Recycle installers older than a month", oldInstallers, "apps you've already installed");
        Cleanup("Recycle zips you've already unpacked", unpacked, "a folder with the same name is next to each");
        Cleanup("Recycle unfinished downloads", partial, "left over from downloads that stopped");
        long max = Math.Max(1, Kinds.Select(k => all.Where(e => e.Kind == k).Sum(e => e.Bytes)).Max());
        foreach (var k in Kinds.OrderByDescending(k => all.Where(e => e.Kind == k).Sum(e => e.Bytes)))
        {
            var items = all.Where(e => e.Kind == k).ToList();
            if (items.Count == 0) continue;
            long size = items.Sum(e => e.Bytes);
            int olds = items.Count(e => e.Modified < old);
            rows.Add(new Palette.Item(k.Name, $"{items.Count} · {SpaceFinder.Size(size)}{(total > 0 ? $" · {100.0 * size / total:0}%" : "")}{(olds > 0 ? $" · {olds} older than a month" : "")}",
                "", () => { }, Fill: "tidy " + k.Key, Id: Palette.NoPin, Share: (double)size / max));
        }
        rows.Add(new Palette.Item("Open Downloads", dir, "", () => { if (!SettingsStore.Demo) Start(dir); }, Id: Palette.NoPin));
        return rows;
    }

    static List<Palette.Item> KindRows(string dir, Kind kind, List<Entry> all)
    {
        var items = all.Where(e => e.Kind == kind).OrderByDescending(e => e.Bytes).ToList();
        var rows = new List<Palette.Item>
        {
            Palette.Info($"{kind.Name} in Downloads · {items.Count} · {SpaceFinder.Size(items.Sum(e => e.Bytes))}", "Enter twice moves one to the Recycle Bin · Ctrl+Enter shows it"),
            new("↑ Back to Downloads", "", "", () => { }, Fill: "tidy ", Id: Palette.NoPin),
        };
        long max = Math.Max(1, items.Select(e => e.Bytes).DefaultIfEmpty(0).Max());
        foreach (var e in items.Take(70))
        {
            var entry = e;
            string age = Age(e.Modified);
            string extra = Unpacked(e, all) ? " · already unpacked" : "";
            rows.Add(new Palette.Item(e.Name, $"{SpaceFinder.Size(e.Bytes)} · {age}{extra}", "", () =>
            {
                bool ok = entry.Folder ? SpaceFinder.Recycle(entry.Path) : SpaceFinder.RecycleFiles(new[] { entry.Path }) == 1;
                if (!entry.Folder) Palette.Tell(ok ? "Moved to the Recycle Bin" : "Knack couldn't move it", entry.Name);
            }, Id: Palette.NoPin, Stay: true, Share: (double)e.Bytes / max,
                Alt: () => { if (entry.Folder) Start(entry.Path); else FileSearch.ShowInFolder(entry.Path); },
                Confirm: $"Press Enter again to move {e.Name} to the Recycle Bin"));
        }
        return rows;
    }

    static string Count(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    internal static string Age(DateTime when)
    {
        var d = (DateTime.Now - when).TotalDays;
        return d < 1 ? "today" : d < 2 ? "yesterday" : d < 30 ? $"{(int)d} days old" : d < 365 ? $"{(int)(d / 30)} month{((int)(d / 30) == 1 ? "" : "s")} old" : $"{d / 365:0.#} years old";
    }

    /// <summary>One bar split by age, newest first, with a key underneath.</summary>
    static FrameworkElement AgeBar(long[] byAge, long total)
    {
        var colours = new[] { Charts.Series[6], Charts.Series[2], Charts.Series[1], Charts.Series[3], Charts.Series[4] };
        var bar = new Grid { Height = 10, Margin = new Thickness(0, 6, 0, 4) };
        var keys = new WrapPanel();
        for (int i = 0; i < byAge.Length; i++)
        {
            if (byAge[i] <= 0) continue;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.004, (double)byAge[i] / Math.Max(1, total)), GridUnitType.Star) });
            var cell = new Border { Background = Charts.Brush(colours[i]), Margin = new Thickness(0, 0, 1, 0) };
            Grid.SetColumn(cell, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(cell);
            keys.Children.Add(Charts.Key($"{Ages[i].Name} {SpaceFinder.Size(byAge[i])}", colours[i]));
        }
        return new StackPanel { Children = { new Border { CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = bar }, keys } };
    }

    static void Start(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false }); } catch { }
    }

    static List<Entry> Demo(string dir)
    {
        var now = DateTime.Now;
        Entry E(string name, long mb, int days, bool folder = false) =>
            new(Path.Combine(dir, name), name, mb << 20, now.AddDays(-days), folder ? Kinds.First(k => k.Key == "folders") : KindOf(name), folder);
        return new()
        {
            E("game-mod-pack.zip", 8200, 90), E("game-mod-pack", 9100, 90, true), E("ChromeSetup.exe", 1, 200), E("VLC-setup.exe", 42, 400),
            E("driver-installer.exe", 650, 60), E("holiday-video.mp4", 4100, 12), E("linux.iso", 5800, 500), E("taxes-2025.pdf", 2, 40),
            E("photo-export.zip", 1200, 3), E("song.flac", 38, 25), E("big-file.crdownload", 900, 9), E("notes.txt", 0, 2), E("wallpaper.png", 6, 1),
        };
    }
}
