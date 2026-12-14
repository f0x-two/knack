using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Knack.Tools;

/// <summary>`--test-tools out.txt`: net, dupes, tidy and feedback on this PC, read-only except for throwaway files
/// it makes (and recycles) in a temp folder.</summary>
internal static class ToolsTest
{
    public static void Run(string outFile)
    {
        var lines = new List<string>();
        int fails = 0;
        void Check(string name, bool ok, string detail = "") { if (!ok) fails++; lines.Add($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " · " + detail : "")}"); }

        // net
        var net = NetWatch.TestLines();
        lines.AddRange(net.Select(l => "     " + l));
        Check("net: reads connections", net.Any(l => l.StartsWith("connections=")) && !net.Any(l => l.Contains("connections=0 ")));

        // dupes: three copies of one file, a different file of the same size, and a small file
        var tmp = Path.Combine(Path.GetTempPath(), "knack-dupes-test");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(Path.Combine(tmp, "b"));
        Directory.CreateDirectory(Path.Combine(tmp, "node_modules"));
        var data = new byte[3 << 20]; new Random(1).NextBytes(data);
        var other = (byte[])data.Clone(); other[(2 << 20) + 5] ^= 0xFF; // same size, same start and end, one byte differs in the middle
        File.WriteAllBytes(Path.Combine(tmp, "a.bin"), data);
        File.WriteAllBytes(Path.Combine(tmp, "b", "a copy.bin"), data);
        File.WriteAllBytes(Path.Combine(tmp, "b", "third.dat"), data);
        File.WriteAllBytes(Path.Combine(tmp, "near-miss.bin"), other);
        File.WriteAllBytes(Path.Combine(tmp, "node_modules", "skipped.bin"), data);
        File.WriteAllBytes(Path.Combine(tmp, "small.txt"), new byte[100]);
        var sets = Dupes.Find(new[] { tmp }, default);
        Check("dupes: finds one set of three", sets.Count == 1 && sets[0].Files.Count == 3, string.Join(" | ", sets.Select(s => string.Join(", ", s.Files.Select(f => f.Name)))));
        Check("dupes: a file differing by one byte isn't a copy", sets.All(s => s.Files.All(f => f.Name != "near-miss.bin")));
        Check("dupes: skips app folders", sets.All(s => s.Files.All(f => !f.FullName.Contains("node_modules"))));
        Check("dupes: wasted = size × extra copies", sets.Count == 1 && sets[0].Wasted == 2L * (3 << 20));
        int recycled = SpaceFinder.RecycleFiles(sets[0].Files.Skip(1).Select(f => f.FullName));
        Check("dupes: extra copies go to the Recycle Bin", recycled == 2 && File.Exists(Path.Combine(tmp, "a.bin")), $"{recycled} recycled");
        Check("recycle refuses Windows' files", SpaceFinder.RecycleFiles(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe") }) == 0);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var roots = Dupes.DefaultFolders();
        var real = Dupes.Find(roots, default);
        lines.Add($"     your folders ({roots.Count}): {real.Count} sets, {SpaceFinder.Size(real.Sum(s => s.Wasted))} wasted, {sw.ElapsedMilliseconds} ms");
        Directory.Delete(tmp, true);

        // tidy
        var dl = Tidy.DownloadsFolder();
        Check("tidy: finds Downloads", Directory.Exists(dl));
        sw.Restart();
        var entries = Tidy.Read(dl, default);
        lines.Add($"     Downloads: {entries.Count} items, {SpaceFinder.Size(entries.Sum(e => e.Bytes))}, {sw.ElapsedMilliseconds} ms · " +
                  string.Join(", ", Tidy.Kinds.Select(k => (k.Name, n: entries.Count(e => e.Kind == k))).Where(x => x.n > 0).Select(x => $"{x.Name} {x.n}")));
        Check("tidy: kinds by extension", Tidy.KindOf("x.MSI").Key == "installers" && Tidy.KindOf("a.tar.gz").Key == "archives" && Tidy.KindOf("v.mkv").Key == "videos" && Tidy.KindOf("q.weird").Key == "other");
        var fake = new List<Tidy.Entry>
        {
            new("x\\pack.zip", "pack.zip", 1, DateTime.Now, Tidy.KindOf("pack.zip"), false),
            new("x\\pack", "pack", 1, DateTime.Now, Tidy.Kinds.First(k => k.Key == "folders"), true),
            new("x\\lone.zip", "lone.zip", 1, DateTime.Now, Tidy.KindOf("lone.zip"), false),
        };
        Check("tidy: zip with a folder of its name counts as unpacked", Tidy.Unpacked(fake[0], fake) && !Tidy.Unpacked(fake[2], fake));
        Check("tidy: ages read naturally", Tidy.Age(DateTime.Now.AddDays(-3)) == "3 days old" && Tidy.Age(DateTime.Now.AddDays(-70)) == "2 months old");

        // feedback
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var scrubbed = Feedback.Scrub($"at {home}\\x.cs on {Environment.MachineName} by {Environment.UserName} from 192.168.1.20");
        Check("feedback: names and addresses taken out", !scrubbed.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) &&
              !scrubbed.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase) && !scrubbed.Contains("192.168"), scrubbed);
        var info = Feedback.SystemInfo();
        Check("feedback: system info has no names", !info.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) && info.StartsWith("Knack "), info.Split('\n')[0]);

        // health (read-only on this PC; levels on made-up numbers)
        var hsw = System.Diagnostics.Stopwatch.StartNew();
        var quick = Health.QuickChecks();
        lines.Add("     health on this PC: " + string.Join(" | ", quick.Select(c => $"{c.Name}: {c.Level} ({c.Detail})")));
        Check("health: quick checks read drives, memory, startup, bin, restart", quick.Any(c => c.Key.StartsWith("drive:")) &&
              new[] { "memory", "startup", "bin", "restart" }.All(k => quick.Any(c => c.Key == k)), $"{hsw.ElapsedMilliseconds} ms");
        Check("health: drive levels", Health.Drive(@"C:\", "", 1000L << 30, 20L << 30).Level == Health.Level.Fix &&
              Health.Drive(@"C:\", "", 1000L << 30, 120L << 30).Level == Health.Level.Look && Health.Drive(@"C:\", "", 1000L << 30, 500L << 30).Level == Health.Level.Good &&
              Health.Drive(@"E:\", "", 100L << 30, 8L << 30).Level == Health.Level.Fix);
        Check("health: startup, updates, bin, downloads, restart levels",
              Health.StartupLevel(5).Level == Health.Level.Good && Health.StartupLevel(12).Level == Health.Level.Look && Health.StartupLevel(22).Level == Health.Level.Fix &&
              Health.UpdatesLevel(0).Level == Health.Level.Good && Health.UpdatesLevel(3).Level == Health.Level.Look && Health.UpdatesLevel(12).Level == Health.Level.Fix &&
              Health.BinLevel(0, 0).Run == null && Health.BinLevel(25L << 30, 9).Level == Health.Level.Fix && Health.BinLevel(25L << 30, 9).Confirm != null &&
              Health.DownloadsLevel(4L << 30, 0).Level == Health.Level.Good && Health.DownloadsLevel(4L << 30, 2L << 30).Level == Health.Level.Look &&
              Health.RestartLevel(true, TimeSpan.FromHours(5)).Level == Health.Level.Look && Health.RestartLevel(false, TimeSpan.FromDays(20)).Level == Health.Level.Look &&
              Health.RestartLevel(false, TimeSpan.FromDays(2)).Level == Health.Level.Good);
        var hrows = Health.Rows(quick);
        Check("health: worst first, summary on top, fixes go to the right tool", hrows[0].Tags == Palette.InfoTag &&
              hrows.Skip(1).Where(r => r.Tags.StartsWith("health drive:")).All(r => r.Fill?.StartsWith("space ") == true) &&
              hrows.Where(r => r.Tags == "health startup").All(r => r.Fill == "startup "), hrows[0].Name);
        Check("health: emptying the bin asks first", hrows.Where(r => r.Tags == "health bin" && r.Hint != "Empty").All(r => r.Confirm != null));
        Check("health: in the palette", Palette.Search(Palette.Actions(IntPtr.Zero), "checkup").FirstOrDefault()?.Fill == "health ");

        // themes (never saved: only reads and colour maths)
        var trows = Themes.Rows();
        Check("theme: every look and accent listed, all stay-open", trows.Count == 1 + Themes.Looks.Length + Themes.Tints.Length && trows.Skip(1).All(r => r.Stay));
        Check("theme: readable text on accents", Themes.OnAccent(Themes.TintFor("orange")) == System.Windows.Media.Colors.Black &&
              Themes.OnAccent(System.Windows.Media.Color.FromRgb(0x20, 0x30, 0x90)) == System.Windows.Media.Colors.White);
        Check("theme: unknown ids fall back to Black + orange", Themes.LookFor("nope").Id == "black" && Themes.TintFor("nope") == Themes.Tints[0].Color);
        Check("theme: in the palette", Palette.Search(Palette.Actions(IntPtr.Zero), "theme").FirstOrDefault()?.Fill == "theme " &&
              true,
              string.Join(" | ", new[] { "theme" }.Select(q => q + ": " + Palette.Search(Palette.Actions(IntPtr.Zero), q).FirstOrDefault()?.Name)));

        // uninstaller (reads the real list; the cleanup runs on throwaway folders)
        var apps = Uninstaller.Load();
        Check("uninstall: reads installed apps", apps.Count > 5, $"{apps.Count} apps · biggest: " + string.Join(", ", apps.OrderByDescending(a => a.Bytes).Take(3).Select(a => $"{a.Name} {SpaceFinder.Size(a.Bytes)}")));
        Check("uninstall: MSI repair becomes remove", Uninstaller.Split("MsiExec.exe /I{12345678-AAAA-BBBB-CCCC-123456789012}") == ("MsiExec.exe", "/X{12345678-AAAA-BBBB-CCCC-123456789012}"));
        Check("uninstall: quoted and unquoted commands", Uninstaller.Split("\"C:\\Program Files\\Foo\\unins000.exe\" /SILENT") == (@"C:\Program Files\Foo\unins000.exe", "/SILENT") &&
              Uninstaller.Split(@"C:\Program Files\Bar App\uninstall.exe /S") == (@"C:\Program Files\Bar App\uninstall.exe", "/S"));
        Check("uninstall: names without versions", Uninstaller.CleanName("Notepad++ (64-bit x64)") == "Notepad++" && Uninstaller.CleanName("7-Zip 24.08 (x64)") == "7-Zip" &&
              Uninstaller.CleanName("VLC media player") == "VLC media player" && Uninstaller.CleanName("Python 3.12.1 (64-bit)") == "Python",
              $"{Uninstaller.CleanName("Notepad++ (64-bit x64)")} | {Uninstaller.CleanName("7-Zip 24.08 (x64)")} | {Uninstaller.CleanName("Python 3.12.1 (64-bit)")}");
        var ut = Path.Combine(Path.GetTempPath(), "knack-uninstall-test-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            var r1 = Directory.CreateDirectory(Path.Combine(ut, "Roaming")).FullName;
            var r2 = Directory.CreateDirectory(Path.Combine(ut, "Programs")).FullName;
            Directory.CreateDirectory(Path.Combine(r1, "Notepad++"));
            Directory.CreateDirectory(Path.Combine(r2, "Notepad++"));
            Directory.CreateDirectory(Path.Combine(r1, "Python"));
            Directory.CreateDirectory(Path.Combine(r2, "Python", "Python311"));
            Directory.CreateDirectory(Path.Combine(r1, "Unrelated"));
            var gone = new Uninstaller.App("k", "Notepad++ (64-bit x64)", "Notepad++ Team", "8.7", 0, Path.Combine(r2, "Notepad++"), "", null);
            var still = new List<Uninstaller.App> { new("k2", "Python 3.11.4 (64-bit)", "Python", "3.11", 0, Path.Combine(r2, "Python", "Python311"), "", null) };
            var left = Uninstaller.Leftovers(gone, still, new[] { r1, r2 });
            Check("uninstall: finds the folders a removed app left", left.Count == 2 && left.All(l => l.EndsWith("Notepad++")), string.Join(", ", left.Select(l => l[ut.Length..])));
            var py = Uninstaller.Leftovers(gone with { Name = "Python 3.12.1 (64-bit)", Location = "" }, still, new[] { r1, r2 });
            Check("uninstall: never a folder another installed app still uses", py.Count == 0, string.Join(", ", py));
        }
        finally { try { Directory.Delete(ut, true); } catch { } }

        // send to phone (a loopback server: nothing reaches the network, no firewall prompt)
        var lan = PhoneSend.LanAddress();
        Check("send: finds this PC's home network address", lan != null, lan?.ToString().Split('.')[0] + ".x.x.x");
        var st = Path.Combine(Path.GetTempPath(), "knack-send-test-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(st);
        try
        {
            var f1 = Path.Combine(st, "hello wörld.bin");
            var payload = new byte[3_000_000]; new Random(4).NextBytes(payload);
            File.WriteAllBytes(f1, payload);
            using var srv = new PhoneSend.Server(new List<string> { f1 }, System.Net.IPAddress.Loopback, bind: System.Net.IPAddress.Loopback);
            bool finished = false;
            srv.Progress += (_, _, _, f) => { if (f) finished = true; };
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var got = http.GetByteArrayAsync(srv.Url).GetAwaiter().GetResult();
            Check("send: the phone gets the exact file", got.AsSpan().SequenceEqual(payload) && finished, $"{got.Length:N0} bytes · {srv.Url.Replace(srv.Token, "<secret>")}");
            var wrong = http.GetAsync(srv.Url.Replace(srv.Token, "0000")).GetAwaiter().GetResult();
            Check("send: a wrong address gets nothing", (int)wrong.StatusCode == 404);
            var sneaky = http.GetAsync(srv.Url[..srv.Url.LastIndexOf('/')] + "/..%5C..%5Cwindows%5Cwin.ini").GetAwaiter().GetResult();
            Check("send: only the picked files", (int)sneaky.StatusCode == 404);
            var cd = http.GetAsync(srv.Url).GetAwaiter().GetResult().Content.Headers.ContentDisposition;
            Check("send: the phone saves it under its own name", cd?.FileNameStar == "hello wörld.bin", cd?.ToString() ?? "");
        }
        finally { try { Directory.Delete(st, true); } catch { } }
        Check("send: \"send feedback\" stays a normal search", PhoneSend.QueryOf("send feedback") == null && PhoneSend.QueryOf("send budget") == "budget");

        // new apps reach the palette: a throwaway Start menu shortcut appears in the apps list on its own, then goes again
        const string fakeName = "Knack Test App Zq";
        var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), fakeName + ".lnk");
        bool Listed() => WindowSearch.Apps.Any(a => a.Name == fakeName);
        bool WaitFor(Func<bool> ok) { for (int i = 0; i < 90 && !ok(); i++) System.Threading.Thread.Sleep(500); return ok(); }
        int changes = 0;
        Action counted = () => changes++;
        WindowSearch.AppsChanged += counted;
        try
        {
            WindowSearch.AppsMayHaveChanged();
            WaitFor(() => WindowSearch.Apps.Count > 0);
            WindowSearch.WatchStartMenu();
            var appClock = System.Diagnostics.Stopwatch.StartNew();
            Installer.CreateShortcut(lnk, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"), "Knack test");
            Check("new app: shows up without reopening anything", WaitFor(Listed), $"{appClock.ElapsedMilliseconds} ms · {changes} change(s) seen");
            File.Delete(lnk);
            appClock.Restart();
            Check("removed app: leaves the list too", WaitFor(() => !Listed()), $"{appClock.ElapsedMilliseconds} ms");
            Check("palette rows use the new list", Palette.AppItems().Any(i => i.Name == WindowSearch.Apps[0].Name));
        }
        finally { WindowSearch.AppsChanged -= counted; try { File.Delete(lnk); } catch { } }

        lines.Insert(0, fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        File.WriteAllLines(outFile, lines);
    }
}
