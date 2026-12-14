using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Knack.Tools;

/// <summary>Tests only (--test-pccare out.txt): the app store, startup cleaner, space finder, Boost and settings jumps
/// on this PC's real data, read-only. Nothing is installed, no real startup entry is changed, nothing real is closed
/// or recycled: toggling uses a throwaway registry key, recycling a throwaway temp folder.</summary>
internal static class PcCareTest
{
    public static void Run(string outPath)
    {
        var lines = new List<string>();
        int fails = 0;
        void Check(string name, bool ok, string detail)
        {
            if (!ok) fails++;
            lines.Add($"{(ok ? "ok  " : "FAIL")} {name} · {detail}");
        }
        string Rows(List<Palette.Item> rows) => string.Join(" | ", rows.Take(10).Select(r => r.Name + (r.Hint.Length > 0 ? " (" + r.Hint + ")" : "")));
        var sw = Stopwatch.StartNew();

        // ---- settings jumps ----
        var all = Palette.Actions(IntPtr.Zero);
        foreach (var q in new[] { "bluetooth", "display", "default apps", "env", "mic", "device manager" })
            lines.Add($"     palette '{q}': " + string.Join(" | ", Palette.Search(all, q).Take(3).Select(i => i.Name)));
        Check("settings jumps listed", SettingsJumps.Count > 90, $"{SettingsJumps.Count} pages");

        // ---- app store (read-only winget) ----
        sw.Restart();
        var search = Palette.Search(all, "install vlc", now: true);
        Check("install vlc finds VLC", search.Any(r => r.Name == "VLC media player" && r.Hint.Contains("VideoLAN.VLC")), $"{sw.ElapsedMilliseconds} ms · {Rows(search)}");
        Check("…and installing needs Enter twice", search.All(r => r.Confirm != null), "");
        Check("…and the palette closes after an install (Todd's call)", search.All(r => !r.Stay), "");
        sw.Restart();
        var upd = Palette.Search(all, "updates ", now: true);
        Check("updates stay open after each pick", upd.Where(r => r.Confirm != null).All(r => r.Stay), "");
        var boostStay = Palette.Search(all, "boost ", now: true);
        Check("boost changes stay open", boostStay.Where(r => r.Confirm != null || r.Alt != null).All(r => r.Stay), Rows(boostStay.Where(r => !r.Stay).ToList()));
        Check("updates lists apps with versions", upd.Count > 0 && (upd[0].Name.StartsWith("Update all") || upd[0].Name.Contains("up to date")), $"{sw.ElapsedMilliseconds} ms · {Rows(upd)}");
        string Line(string a, string b, string c, string d, string e) => $"{a,-9}{b,-14}{c,-9}{d,-10}{e}\r\n";
        var sample = "\r  -\r  \\\r\n" + Line("Name", "Id", "Version", "Available", "Source") + new string('-', 48) + "\r\n" +
                     Line("Foo Bar", "Foo.Bar", "< 1.2", "1.3", "winget") + Line("Baz", "Baz.Baz…", "2.0", "2.1", "winget") + "2 upgrades available.\r\n";
        var parsed = AppStore.Parse(sample, true);
        Check("winget table parsing (spinner, '< 1.2', cut-short id, footer)", parsed.Count == 1 && parsed[0].Id == "Foo.Bar" && parsed[0].Version == "< 1.2" && parsed[0].Available == "1.3",
            string.Join(", ", parsed.Select(p => $"{p.Name}/{p.Id}/{p.Version}/{p.Available}")));

        // ---- startup cleaner ----
        var real = StartupApps.Load();
        lines.Add($"     startup on this PC: {real.Count(e => e.Enabled)} on of {real.Count} · " + string.Join(", ", real.Take(12).Select(e => e.Name + (e.Enabled ? "" : " (off)"))));
        Check("startup list read", real.Count > 0, $"{real.Count} entries");
        const string testRoot = @"Software\Knack\TestStartup";
        try
        {
            using (var run = Registry.CurrentUser.CreateSubKey(testRoot + @"\Run")) run.SetValue("Fake App", "\"C:\\Fake\\fake.exe\" --tray");
            StartupApps.Places = () => new[] { new StartupApps.Place(Registry.CurrentUser, testRoot + @"\Run", null, testRoot + @"\Approved", "you") };
            var e1 = StartupApps.Load().Single();
            bool off = StartupApps.Set(e1, false);
            var e2 = StartupApps.Load().Single();
            bool on = StartupApps.Set(e2, true);
            var e3 = StartupApps.Load().Single();
            Check("toggle off and on (throwaway key)", e1.Enabled && off && !e2.Enabled && on && e3.Enabled, $"{e1.Enabled} → {e2.Enabled} → {e3.Enabled}");
            Check("flag bytes", StartupApps.IsOn(null) && StartupApps.IsOn(new byte[] { 2 }) && StartupApps.IsOn(new byte[] { 6 }) && !StartupApps.IsOn(new byte[] { 3 }) && !StartupApps.IsOn(new byte[] { 7 }), "");
            var hklm = new StartupApps.Entry("Nope", "x", new StartupApps.Place(Registry.LocalMachine, "x", null, testRoot + @"\Approved", "all users"), true);
            Check("all-users entry without admin says so (no write)", !StartupApps.Set(hklm, false), "");
        }
        finally
        {
            StartupApps.Places = () => Array.Empty<StartupApps.Place>();
            Registry.CurrentUser.DeleteSubKeyTree(testRoot, false);
        }

        // ---- space finder ----
        var tmp = Path.Combine(Path.GetTempPath(), "knack-space-test");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(Path.Combine(tmp, "big", "inner"));
        Directory.CreateDirectory(Path.Combine(tmp, "small"));
        Directory.CreateDirectory(Path.Combine(tmp, "empty"));
        File.WriteAllBytes(Path.Combine(tmp, "big", "a.bin"), new byte[300_000]);
        File.WriteAllBytes(Path.Combine(tmp, "big", "inner", "b.bin"), new byte[200_000]);
        File.WriteAllBytes(Path.Combine(tmp, "small", "c.bin"), new byte[10_000]);
        File.WriteAllBytes(Path.Combine(tmp, "loose.bin"), new byte[50_000]);
        var space = Palette.Search(all, "space " + tmp, now: true);
        var names = space.Select(r => r.Name).ToList();
        Check("space: biggest first, sizes right", names.IndexOf("big") >= 0 && names.IndexOf("big") < names.IndexOf("loose.bin") && names.IndexOf("loose.bin") < names.IndexOf("small")
            && space.First(r => r.Name == "big").Hint.Contains("488 KB") && space[0].Name.Contains("547 KB"), Rows(space));
        Check("space: going in is instant (remembered)", SpaceFinder.Measure(Path.Combine(tmp, "big"), default) == 500_000, "");
        Check("space engineers isn't a drive", Palette.SourceFor("space engineers", out _) == null, "");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var refuse = new[] { @"C:\", @"C:\Windows", @"C:\Windows\System32", @"C:\Program Files", @"C:\Users", home, Path.Combine(home, "Documents"),
            Path.Combine(home, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            @"\\server\share\x", @"C:\$Recycle.Bin" };
        Check("never offers to recycle Windows, drives, user folders", refuse.All(p => !SpaceFinder.CanRecycle(p)) && SpaceFinder.CanRecycle(tmp),
            string.Join(", ", refuse.Where(SpaceFinder.CanRecycle)));
        bool recycled = SpaceFinder.Recycle(Path.Combine(tmp, "small"));
        Check("recycle a throwaway folder", recycled && !Directory.Exists(Path.Combine(tmp, "small")), "");
        Directory.Delete(tmp, true);
        sw.Restart();
        var dl = Palette.Search(all, "space " + Path.Combine(home, "Downloads"), now: true);
        lines.Add($"     space Downloads ({sw.ElapsedMilliseconds} ms): {Rows(dl)}");
        var drives = Palette.Search(all, "space ", now: true);
        lines.Add($"     space drives: {Rows(drives)}");

        // ---- boost (read-only) ----
        var boostRows = Palette.Search(all, "boost ", now: true);
        Check("boost: summary, apps, power plan", boostRows.Count > 3 && boostRows[0].Name.StartsWith("CPU") && boostRows.Any(r => r.Name.StartsWith("Power plan") || r.Name.StartsWith("Turn Boost")),
            Rows(boostRows));
        Check("boost never lists Windows itself", !boostRows.Any(r => r.Name is "svchost" or "csrss" or "dwm" or "explorer" or "Knack"), "");
        var plans = Boost.ParsePlans("Power Scheme GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (Balanced)\r\nPower Scheme GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (High performance) *\r\n");
        Check("power plan parsing", plans.Count == 2 && plans[1].Active && plans[1].Name == "High performance" && !plans[0].Active, "");

        lines.Insert(0, fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        File.WriteAllLines(outPath, lines);
    }
}
