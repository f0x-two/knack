using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Knack.Tools;

/// <summary>
/// "uninstall": installed apps, biggest first, with a size bar. Enter twice runs the app's own uninstaller (the same
/// one Windows Settings runs). When the app is gone, Knack looks for the folders it left behind (in AppData,
/// ProgramData, Program Files…) and offers them at the top of the list, to the Recycle Bin. "uninstall steam" filters.
/// </summary>
internal static class Uninstaller
{
    public static readonly Palette.Source Source = new(t => Palette.After(t, "uninstall"), q => q.Length == 0 ? "Reading your installed apps…" : $"Looking for \"{q}\"…",
        Fill, PauseMs: 120);

    internal sealed record App(string Key, string Name, string Publisher, string Version, long Bytes, string Location, string Command, DateTime? Installed);

    // ---- reading ----

    static readonly (RegistryHive Hive, RegistryView View)[] Hives =
        { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) };
    const string Root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>What Settings → Installed apps lists for desktop apps: named, with an uninstaller, not a system part or an update.</summary>
    internal static List<App> Load()
    {
        var list = new List<App>();
        foreach (var (hive, view) in Hives)
        {
            try
            {
                using var bk = RegistryKey.OpenBaseKey(hive, view);
                using var root = bk.OpenSubKey(Root);
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        if (k == null) continue;
                        var name = (k.GetValue("DisplayName") as string ?? "").Trim();
                        var cmd = (k.GetValue("UninstallString") as string ?? "").Trim();
                        if (name.Length == 0 || cmd.Length == 0) continue;
                        if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        if (k.GetValue("ParentKeyName") != null || k.GetValue("ReleaseType") is string rt && rt.Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;
                        long bytes = k.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0;
                        DateTime? when = DateTime.TryParseExact(k.GetValue("InstallDate") as string ?? "", "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
                        var loc = (k.GetValue("InstallLocation") as string ?? "").Trim().Trim('"').TrimEnd('\\');
                        list.Add(new App($"{hive}:{view}:{sub}", name, (k.GetValue("Publisher") as string ?? "").Trim(), (k.GetValue("DisplayVersion") as string ?? "").Trim(),
                            bytes, loc, cmd, when));
                    }
                    catch { }
                }
            }
            catch { }
        }
        // 32- and 64-bit views can show the same app twice.
        return list.GroupBy(a => a.Name + "|" + a.Version, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(a => a.Bytes).First()).ToList();
    }

    static readonly Dictionary<string, long> measured = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Apps that don't say their size: measure the install folder (cached; capped so the list stays quick).</summary>
    static List<App> WithSizes(List<App> apps, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        return apps.Select(a =>
        {
            if (a.Bytes > 0 || a.Location.Length < 4 || !Directory.Exists(a.Location)) return a;
            if (!measured.TryGetValue(a.Location, out var b))
            {
                if (sw.Elapsed > TimeSpan.FromSeconds(8)) return a;
                try { b = SpaceFinder.Measure(a.Location, cancel); } catch (OperationCanceledException) { throw; } catch { b = 0; }
                measured[a.Location] = b;
            }
            return a with { Bytes = b };
        }).ToList();
    }

    // ---- rows ----

    static void Fill(string q, Action<List<Palette.Item>> push, CancellationToken cancel)
    {
        var apps = SettingsStore.Demo ? DemoApps() : Load();
        push(Rows(apps, q));
        if (SettingsStore.Demo) return;
        try { var sized = WithSizes(apps, cancel); if (!cancel.IsCancellationRequested) push(Rows(sized, q)); }
        catch (OperationCanceledException) { }
    }

    static List<Palette.Item> Rows(List<App> apps, string q)
    {
        var words = q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = apps.Where(a => words.All(w => (a.Name + " " + a.Publisher).ToLowerInvariant().Contains(w)))
                        .OrderByDescending(a => a.Bytes).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        long max = Math.Max(1, shown.Count > 0 ? shown.Max(a => a.Bytes) : 1);
        var rows = new List<Palette.Item>();
        lock (leftovers)
            foreach (var l in leftovers.ToList())
            {
                var left = l;
                rows.Add(new Palette.Item($"Clear what {l.App} left behind · {SpaceFinder.Size(l.Bytes)}",
                    $"{l.Folders.Count} folder{(l.Folders.Count == 1 ? "" : "s")}: {string.Join(", ", l.Folders.Select(Short))} · to the Recycle Bin", "", () =>
                    {
                        foreach (var f in left.Folders) SpaceFinder.Recycle(f);
                        lock (leftovers) leftovers.Remove(left);
                    }, Id: Palette.NoPin, Stay: true, Alt: () => FileSearch.ShowInFolder(left.Folders[0]),
                    Confirm: $"Press Enter again to move {left.Folders.Count} leftover folder{(left.Folders.Count == 1 ? "" : "s")} of {left.App} to the Recycle Bin"));
            }
        rows.Insert(0, Palette.Info(shown.Count == 0 ? $"No installed app called \"{q}\"" : $"{shown.Count} app{(shown.Count == 1 ? "" : "s")} · {SpaceFinder.Size(shown.Sum(a => a.Bytes))}",
            "Biggest first · Enter twice runs the app's own uninstaller · Ctrl+Enter opens its folder"));
        foreach (var a in shown.Take(60))
        {
            var app = a;
            var bits = new List<string> { a.Bytes > 0 ? SpaceFinder.Size(a.Bytes) : "size unknown" };
            if (a.Publisher.Length > 0) bits.Add(a.Publisher);
            if (a.Version.Length > 0) bits.Add("v" + a.Version);
            if (a.Installed is { } d) bits.Add("installed " + FileSearch.Ago(d));
            rows.Add(new Palette.Item(a.Name, string.Join(" · ", bits), "", () => Uninstall(app), "uninstall " + a.Publisher, Id: Palette.NoPin,
                Alt: a.Location.Length > 3 && Directory.Exists(a.Location) ? () => FileSearch.Open(app.Location) : null,
                Share: a.Bytes > 0 ? (double)a.Bytes / max : -1,
                Confirm: $"Press Enter again to uninstall {a.Name} (its own uninstaller opens; Knack then offers to clear what it leaves behind)"));
        }
        rows.Add(new Palette.Item("Store apps and the rest: Windows' Installed apps", "Apps from the Microsoft Store are removed from Settings", "",
            () => Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }), Id: Palette.NoPin));
        return rows;
    }

    static string Short(string path)
    {
        foreach (var (name, dir) in new[] { ("AppData", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
                                            ("Local AppData", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                                            ("ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)) })
            if (dir.Length > 0 && path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return name + path[dir.Length..];
        return path;
    }

    // ---- uninstalling ----

    /// <summary>The app's uninstaller command split into program and arguments; MSI "repair" (/I) becomes remove (/X).</summary>
    internal static (string Exe, string Args) Split(string command)
    {
        var c = command.Trim();
        string exe, args;
        if (c.StartsWith('"')) { int end = c.IndexOf('"', 1); exe = end > 0 ? c[1..end] : c.Trim('"'); args = end > 0 ? c[(end + 1)..].Trim() : ""; }
        else
        {
            int i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0) { exe = c[..(i + 4)]; args = c[(i + 4)..].Trim(); }
            else { int sp = c.IndexOf(' '); exe = sp > 0 ? c[..sp] : c; args = sp > 0 ? c[(sp + 1)..].Trim() : ""; }
        }
        if (Path.GetFileName(exe).Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("MsiExec", StringComparison.OrdinalIgnoreCase))
            args = Regex.Replace(args, @"(^|\s)/I(?=\{)", "$1/X", RegexOptions.IgnoreCase);
        return (exe, args);
    }

    static void Uninstall(App app)
    {
        if (SettingsStore.Demo) return;
        var (exe, args) = Split(app.Command);
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); }
        catch (Exception e)
        {
            Palette.Tell($"{app.Name}'s uninstaller didn't start", e.Message.Length > 0 ? e.Message + " · try Windows' Installed apps" : "Try Windows' Installed apps");
            return;
        }
        // Many uninstallers hand over to a copy of themselves and exit at once, so watch the app's entry instead.
        new Thread(() =>
        {
            var until = DateTime.Now.AddMinutes(20);
            while (DateTime.Now < until)
            {
                Thread.Sleep(4000);
                List<App> now;
                try { now = Load(); } catch { continue; }
                if (now.Any(a => a.Key == app.Key)) continue;
                var found = Leftovers(app, now, DefaultRoots());
                if (found.Count == 0) { Palette.Tell($"{app.Name} is uninstalled", "Nothing left behind"); return; }
                long size = found.Sum(f => { try { return SpaceFinder.Measure(f, CancellationToken.None); } catch { return 0L; } });
                lock (leftovers) leftovers.Add(new Leftover(app.Name, found, size));
                Palette.Tell($"{app.Name} is uninstalled", $"It left {SpaceFinder.Size(size)} behind · type uninstall in Knack to clear it");
                return;
            }
        }) { IsBackground = true, Name = "Knack uninstall watch" }.Start();
    }

    // ---- leftovers ----

    internal sealed record Leftover(string App, List<string> Folders, long Bytes);
    static readonly List<Leftover> leftovers = new();

    internal static string[] DefaultRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), local, Path.Combine(local, "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        }.Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>"Notepad++ (64-bit x64)" → "Notepad++"; "7-Zip 24.08 (x64)" → "7-Zip"; "VLC media player" stays.</summary>
    internal static string CleanName(string name)
    {
        var n = Regex.Replace(name, @"\s*\((?:x64|x86|64-bit|32-bit|64-bit x64|remove only|[^)]*\bbit\b[^)]*)\)", "", RegexOptions.IgnoreCase);
        n = Regex.Replace(n, @"\s+v?\d+(\.\d+)+.*$", "", RegexOptions.IgnoreCase); // a version and anything after it
        n = Regex.Replace(n, @"\s+(x64|x86|64-bit|32-bit)$", "", RegexOptions.IgnoreCase);
        return n.Trim();
    }

    /// <summary>Folders named after a removed app (or its old install folder) that are still there. Never a folder
    /// that belongs to an app still installed, never Windows' own, only exact name matches.</summary>
    internal static List<string> Leftovers(App gone, List<App> stillInstalled, string[] roots)
    {
        var clean = CleanName(gone.Name);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { clean, clean.Replace(" ", "") };
        if (gone.Location.Length > 3) names.Add(Path.GetFileName(gone.Location));
        names.RemoveWhere(n => n.Length < 3);
        var others = new HashSet<string>(stillInstalled.Select(a => CleanName(a.Name)), StringComparer.OrdinalIgnoreCase);
        var otherDirs = stillInstalled.Select(a => a.Location).Where(l => l.Length > 3).ToList();
        var found = new List<string>();
        void Consider(string dir)
        {
            if (!Directory.Exists(dir) || found.Contains(dir, StringComparer.OrdinalIgnoreCase)) return;
            if (others.Contains(Path.GetFileName(dir))) return;
            if (otherDirs.Any(o => o.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) || o.Equals(dir, StringComparison.OrdinalIgnoreCase) ||
                                   dir.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase))) return;
            if (roots.Any(r => r.Equals(dir, StringComparison.OrdinalIgnoreCase))) return;
            if (!SpaceFinder.CanRecycle(dir)) return;
            found.Add(dir);
        }
        if (gone.Location.Length > 3 && roots.Any(r => gone.Location.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))) Consider(gone.Location);
        foreach (var root in roots)
            foreach (var n in names)
            {
                Consider(Path.Combine(root, n));
                if (gone.Publisher.Length > 2) Consider(Path.Combine(root, gone.Publisher, n));
            }
        return found;
    }

    // ---- demo ----

    static List<App> DemoApps() => new()
    {
        new("d1", "Steam", "Valve Corporation", "2.10.91.91", 0L, "", "", DateTime.Now.AddDays(-400)),
        new("d2", "Call of Duty", "Activision", "1.0", 214L << 30, "", "", DateTime.Now.AddDays(-30)),
        new("d3", "Adobe Photoshop 2025", "Adobe", "26.1", 5L << 30, "", "", DateTime.Now.AddDays(-90)),
        new("d4", "Microsoft Visual Studio Code", "Microsoft Corporation", "1.96.0", 410L << 20, "", "", DateTime.Now.AddDays(-12)),
        new("d5", "Notepad++ (64-bit x64)", "Notepad++ Team", "8.7.4", 15L << 20, "", "", DateTime.Now.AddDays(-1)),
        new("d6", "VLC media player", "VideoLAN", "3.0.21", 160L << 20, "", "", DateTime.Now.AddDays(-200)),
        new("d7", "7-Zip 24.08 (x64)", "Igor Pavlov", "24.08", 6L << 20, "", "", DateTime.Now.AddDays(-150)),
        new("d8", "Discord", "Discord Inc.", "1.0.9175", 0L, "", "", DateTime.Now.AddDays(-300)),
    };
}
