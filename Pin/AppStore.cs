using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Knack.Tools;

/// <summary>
/// App store in the palette, through winget (Windows' own package manager): "install vlc" finds apps and Enter twice
/// installs one; "updates" lists apps with a newer version, one at a time or all at once. Installs run in the
/// background with a notification when they finish; the full output goes to %APPDATA%\Knack\winget.log.
/// </summary>
internal static class AppStore
{
    public sealed record Package(string Name, string Id, string Version, string Available);

    public static readonly Palette.Source Search = new(
        t => Palette.After(t, "install"),
        q => q.Length == 0 ? "Type an app's name: install vlc" : $"Looking for \"{q}\" in the app store…",
        (q, push, cancel) => push(SearchItems(q, cancel)), PauseMs: 400);

    public static readonly Palette.Source Updates = new(
        t => Palette.After(t, "updates") is "" ? "" : null,
        _ => "Checking your apps for updates… (takes a few seconds)",
        (_, push, cancel) => push(UpdateItems(cancel)));

    // ---- palette rows ----

    static List<Palette.Item> SearchItems(string q, CancellationToken cancel)
    {
        if (q.Length == 0)
            return new() { Palette.Info("Type an app's name after install", "e.g. install vlc · install discord · install 7zip · apps come from winget, Windows' own app store") };
        List<Package> found;
        try { found = SettingsStore.Demo ? DemoSearch(q) : Parse(Run($"search \"{q.Replace("\"", "")}\" --source winget", cancel), false); }
        catch (Win32Exception) { return NoWinget(); }
        catch (OperationCanceledException) { return new(); }
        if (found.Count == 0) return new() { Palette.Info($"No apps called \"{q}\"", "Try another name, or the company's name") };
        return found.Take(30).Select(p => new Palette.Item(p.Name, $"{p.Id} · {p.Version} · " + (StateOf(p.Id) ?? "Enter twice installs it"), "", () => Install(p, false),
            "app install", Id: Palette.NoPin, Confirm: $"Press Enter again to install {p.Name}")).ToList();
    }

    static List<Palette.Item> UpdateItems(CancellationToken cancel)
    {
        List<Package> list;
        try { list = SettingsStore.Demo ? DemoUpdates() : Parse(Run("upgrade", cancel), true); }
        catch (Win32Exception) { return NoWinget(); }
        catch (OperationCanceledException) { return new(); }
        if (list.Count == 0) return new() { Palette.Info("All your apps are up to date", "Only apps winget knows about are checked") };
        var rows = new List<Palette.Item>
        {
            new($"Update all {list.Count} apps", string.Join(", ", list.Take(4).Select(p => p.Name)) + (list.Count > 4 ? "…" : "") + " · Enter twice",
                "", UpdateAll, Id: Palette.NoPin, Stay: true, Confirm: $"Press Enter again to update all {list.Count} apps"),
        };
        rows.AddRange(list.Select(p => new Palette.Item(p.Name, $"{p.Version} → {p.Available} · " + (StateOf(p.Id) ?? StateOf(AllId) ?? "Enter twice updates it"), "", () => Install(p, true),
            Id: Palette.NoPin, Stay: true, Confirm: $"Press Enter again to update {p.Name} to {p.Available}")));
        return rows;
    }

    /// <summary>For the health check: how many apps have a newer version (-1 when winget isn't there).</summary>
    internal static int UpdateCount(CancellationToken cancel)
    {
        try { return Parse(Run("upgrade", cancel), true).Count; }
        catch (Win32Exception) { return -1; }
    }

    static List<Palette.Item> NoWinget() => new()
    {
        new("winget isn't on this PC", "Enter opens Microsoft Store's App Installer, which adds it", "",
            () => Process.Start(new ProcessStartInfo("ms-windows-store://pdp/?productid=9NBLGGH4NNS1") { UseShellExecute = true }), Id: Palette.NoPin),
    };

    // ---- installing ----

    // One winget at a time (it can't run two installs at once), so picks wait in a queue and run in order.
    sealed record Job(string Id, string Args, string Doing, string Done, string Failed);
    static readonly object gate = new();
    static readonly Queue<Job> queue = new();
    static readonly Dictionary<string, string> states = new(StringComparer.OrdinalIgnoreCase);
    static bool pumping;
    const string AllId = "*all*";

    /// <summary>"In the queue" or "Installing now…" for an app Knack is busy with, else null.</summary>
    static string? StateOf(string id) { lock (gate) return states.TryGetValue(id, out var s) ? s : null; }

    static void Install(Package p, bool update) =>
        Start(p.Id, update ? $"upgrade --id \"{p.Id}\" -e" : $"install --id \"{p.Id}\" -e", update ? $"Updating {p.Name}" : $"Installing {p.Name}",
            update ? $"{p.Name} is updated" : $"{p.Name} is installed", update ? $"{p.Name} didn't update" : $"{p.Name} didn't install");

    static void UpdateAll() => Start(AllId, "upgrade --all", "Updating your apps", "Your apps are updated", "Some apps didn't update");

    static void Start(string id, string args, string doing, string done, string failed)
    {
        if (SettingsStore.Demo) return;
        int ahead;
        lock (gate)
        {
            if (states.ContainsKey(id)) { Palette.Tell("Already on Knack's list", doing + " is queued or running"); return; }
            queue.Enqueue(new Job(id, args, doing, done, failed));
            states[id] = "In the queue";
            ahead = queue.Count - 1 + (pumping ? 1 : 0);
            if (!pumping) { pumping = true; System.Threading.Tasks.Task.Run(Pump); }
        }
        if (ahead > 0) Palette.Tell(doing + " next", $"Queued · {ahead} ahead of it · Knack tells you as each one finishes");
    }

    static void Pump()
    {
        while (true)
        {
            Job job;
            lock (gate)
            {
                if (queue.Count == 0) { pumping = false; return; }
                job = queue.Dequeue();
                states[job.Id] = job.Doing + " now…";
            }
            Palette.Tell(job.Doing + "…", "Knack tells you when it's done · some apps ask for permission");
            try
            {
                var (code, output) = RunFull(job.Args + " --accept-package-agreements", CancellationToken.None, TimeSpan.FromMinutes(30));
                Log(job.Args, output);
                var last = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 3 && !l.All(c => "-\\|/ ".Contains(c))) ?? "";
                Palette.Tell(code == 0 ? job.Done : job.Failed, code == 0 ? "Done" : last);
            }
            catch (Exception e) { Palette.Tell(job.Failed, e.Message); }
            finally { lock (gate) states.Remove(job.Id); WindowSearch.AppsMayHaveChanged(); } // the new app in the palette now
        }
    }

    static void Log(string args, string output)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            File.AppendAllText(Path.Combine(SettingsStore.Folder, "winget.log"), $"\n==== {DateTime.Now:g} winget {args}\n{output}\n");
        }
        catch { }
    }

    // ---- running winget ----

    static string Run(string args, CancellationToken cancel) => RunFull(args, cancel, TimeSpan.FromSeconds(90)).Output;

    static (int Code, string Output) RunFull(string args, CancellationToken cancel, TimeSpan limit)
    {
        var psi = new ProcessStartInfo("winget", args + " --accept-source-agreements --disable-interactivity")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var outTask = p.StandardOutput.ReadToEndAsync();
        var sw = Stopwatch.StartNew();
        while (!p.WaitForExit(200))
        {
            if (cancel.IsCancellationRequested || sw.Elapsed > limit)
            {
                try { p.Kill(true); } catch { }
                throw new OperationCanceledException();
            }
        }
        return (p.ExitCode, outTask.Result + err.Result);
    }

    /// <summary>Reads winget's table (search or upgrade): the header gives each column's start, so it works in any
    /// language. Progress spinners before the header and notes after the table are skipped.</summary>
    internal static List<Package> Parse(string output, bool upgrade)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l).ToList();
        int dash = lines.FindIndex(l => l.Length > 20 && l.Trim().All(c => c == '-'));
        if (dash < 1) return new();
        var header = lines[dash - 1];
        var starts = new List<int>();
        for (int i = 0; i < header.Length; i++)
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) starts.Add(i);
        if (starts.Count < 3) return new();
        string Col(string l, int c)
        {
            int a = starts[c], b = c + 1 < starts.Count ? starts[c + 1] : l.Length;
            return a >= l.Length ? "" : l[a..Math.Min(b, l.Length)].Trim();
        }
        var list = new List<Package>();
        foreach (var l in lines.Skip(dash + 1))
        {
            if (l.Trim().Length == 0 || l.Length < starts[2]) break; // end of the table ("3 upgrades available.")
            var id = Col(l, 1);
            if (id.Length == 0 || id.Contains(' ')) break;
            if (id.EndsWith('…')) continue; // cut short by winget: can't be installed by that id
            list.Add(new Package(Col(l, 0), id, Col(l, 2), upgrade ? Col(l, 3) : ""));
        }
        return list;
    }

    // ---- demo ----

    static List<Package> DemoSearch(string q) => new()
    {
        new("VLC media player", "VideoLAN.VLC", "3.0.21", ""),
        new("VLC media player (Nightly)", "VideoLAN.VLC.Nightly", "4.0.0", ""),
        new("Streamlink", "Streamlink.Streamlink", "7.1.2", ""),
    };

    static List<Package> DemoUpdates() => new()
    {
        new("Obsidian", "Obsidian.Obsidian", "1.7.4", "1.7.7"),
        new("OBS Studio", "OBSProject.OBSStudio", "31.0.0", "31.0.1"),
        new("7-Zip", "7zip.7zip", "24.08", "24.09"),
    };
}
