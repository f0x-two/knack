using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Knack.Tools;

/// <summary>Tests only (--test-ranking out.txt): checks the palette and file search put the likeliest row first.
/// Runs in demo mode on made-up files and rows: nothing is opened, nothing is saved.</summary>
internal static class RankingTest
{
    public static void Run(string outPath)
    {
        SettingsStore.UseDemoDefaults();
        var lines = new List<string>();
        int fails = 0;
        void Check(string name, bool ok, string detail)
        {
            if (!ok) fails++;
            lines.Add($"{(ok ? "ok  " : "FAIL")} {name} · {detail}");
        }
        string Names(IEnumerable<FileSearch.Hit> hits) => string.Join(" | ", hits.Select(h => Path.GetFileName(h.Path)));
        var now = DateTime.Now;
        var none = new List<FileSearch.Link>();

        // ---- files ----
        SearchHistory.ResetForTest();
        var budget = FileSearch.Find("budget");
        Check("f budget: the one opened an hour ago first, app-data junk last",
            budget.Count > 0 && budget[0].Path.EndsWith("Budget 2027.xlsx") && budget[^1].Path.EndsWith("budget.dat"), Names(budget));

        var report = FileSearch.RankForTest(new()
        {
            new(@"C:\Users\you\Documents\Report draft 3.docx", false, now),
            new(@"C:\Users\you\Documents\Report.docx", false, now.AddDays(-60)),
            new(@"C:\Users\you\Documents\Old\Quarterly report.docx", false, now.AddDays(-1)),
        }, "report", none);
        Check("exact name beats a newer longer name", report[0].Path.EndsWith(@"\Report.docx"), Names(report));

        var readme = FileSearch.RankForTest(new()
        {
            new(@"C:\Users\you\AppData\Local\Tool\readme.md", false, now),
            new(@"C:\Users\you\.cache\pkg\README.md", false, now),
            new(@"C:\Users\you\Documents\Projects\Garden\README.md", false, now.AddDays(-40)),
        }, "readme", none);
        Check("your own folders beat app data and hidden caches", readme[0].Path.Contains(@"\Garden\"), string.Join(" | ", readme.Select(h => h.Path)));

        var logs = FileSearch.RankForTest(new()
        {
            new(@"C:\Users\you\Documents\Notes\notes.log", false, now),
            new(@"C:\Users\you\Documents\Notes\notes.txt", false, now.AddDays(-5)),
        }, "notes", none);
        Check("documents beat log files", logs[0].Path.EndsWith("notes.txt"), Names(logs));

        var twins = new List<FileSearch.Hit>
        {
            new(@"C:\Users\you\Documents\Invoice March.pdf", false, now.AddDays(-2)),
            new(@"C:\Users\you\Documents\Invoice April.pdf", false, now.AddDays(-3)),
        };
        var before = FileSearch.RankForTest(twins, "invoice", none);
        for (int i = 0; i < 3; i++) SearchHistory.RecordFile(@"C:\Users\you\Documents\Invoice April.pdf");
        var after = FileSearch.RankForTest(twins, "invoice", none);
        Check("a file you open often from Knack moves up", before[0].Path.EndsWith("March.pdf") && after[0].Path.EndsWith("April.pdf"),
            $"before: {Names(before)} · after: {Names(after)}");

        var outside = FileSearch.RankForTest(new() { new(@"C:\Users\you\Documents\Knack notes.txt", false, now.AddDays(-1)) }, "knack",
            new() { new(@"F:\Code\Knack\Pin\Palette.cs", false, now.AddHours(-2)) });
        Check("a folder you work in is found even outside the index", outside.Any(h => h.Path.Equals(@"F:\Code\Knack", StringComparison.OrdinalIgnoreCase)),
            Names(outside));

        var budget2 = FileSearch.RankForTest(new()
        {
            new(@"C:\Users\you\Projects\Browser\Default\BudgetDatabase", true, now.AddDays(-6)),
            new(@"C:\Users\you\Documents\Notes\Budget home server.md", false, now.AddDays(-34)),
        }, "budget", none);
        Check("whole word beats a folder that only starts with it", budget2[0].Path.EndsWith(".md"), Names(budget2));
        var png = FileSearch.RankForTest(new()
        {
            new(@"C:\Users\you\Pictures\old.png", false, now.AddDays(-90)),
            new(@"C:\Users\you\Pictures\Screenshot 1.png", false, now.AddHours(-1)),
            new(@"C:\Users\you\Documents\png notes.txt", false, now.AddDays(-30)),
        }, "png", none);
        Check("a file type alone: a name with the word first, then the newest of that type",
            png[0].Path.EndsWith("png notes.txt") && png[1].Path.EndsWith("Screenshot 1.png"), Names(png));

        SearchHistory.ResetForTest();
        var recent = FileSearch.Recent();
        Check("f alone: the file, not the folder Windows added with it", recent.Count > 0 && recent[0].Path.EndsWith("Budget 2027.xlsx") &&
            !recent.Any(h => h.Path == @"C:\Users\you\Documents"), Names(recent));
        for (int i = 0; i < 4; i++) SearchHistory.RecordFile(@"C:\Users\you\Documents\Recipes\Chilli.docx");
        recent = FileSearch.Recent();
        Check("f alone: a file opened often from Knack comes first", recent.Count > 0 && recent[0].Path.EndsWith("Chilli.docx"), Names(recent));

        // ---- palette rows ----
        SearchHistory.ResetForTest();
        var spot = new Palette.Item("Turn Spotlight on", "Dim everything but the active window", "", () => { }, Id: "spotlight");
        var media = new Palette.Item("Show media controls", "What's playing, skip, volume", "", () => { });
        var scene = new Palette.Item("Set up the \"Study\" scene", "3 apps", "", () => { });
        var steam = new Palette.Item("Steam", "Open this app", "", () => { }, "app open launch start run program");
        var chrome = new Palette.Item("Docs - Google Chrome", "Switch to this window · chrome", "", () => { }, "window switch", (IntPtr)1, "chrome");
        var all = new List<Palette.Item> { scene, media, spot, steam, chrome };
        string Top(string q) => Palette.Filter(all, q).FirstOrDefault()?.Name ?? "(none)";

        var s0 = Top("s");
        SearchHistory.RecordPick(spot, "spot");
        SearchHistory.RecordPick(spot, "spot");
        Check("picked Spotlight for \"spot\" → typing \"s\" puts it first", s0 != spot.Name && Top("s") == spot.Name, $"before: {s0} · after: {Top("s")}");
        Check("…but \"st\" (Steam) isn't taken over", Top("st") == steam.Name, Top("st"));
        var o0 = Top("o");
        SearchHistory.RecordPick(chrome with { Name = "Mail - Google Chrome" }, "o");
        Check("open windows learn per app (titles change)", o0 != chrome.Name && Top("o") == chrome.Name, $"before: {o0} · after: {Top("o")}");

        SearchHistory.ResetForTest();
        SearchHistory.RecordPick(media, "");
        SearchHistory.RecordPick(media, "");
        var empty = Palette.Search(all, "");
        Check("empty palette: rows used most come first", empty[0] == media, string.Join(" | ", empty.Take(3).Select(i => i.Name)));
        SearchHistory.RecordPick(steam, "");
        empty = Palette.Search(all, "");
        Check("…but not after one use", empty[1] != steam, string.Join(" | ", empty.Take(3).Select(i => i.Name)));

        // ---- typos ----
        SearchHistory.ResetForTest();
        var acts = Palette.Actions(IntPtr.Zero);
        acts.Add(new Palette.Item("Notepad++", "Open this app", "", () => { }, Palette.AppTags));
        acts.Add(new Palette.Item("Spotify", "Open this app", "", () => { }, Palette.AppTags));
        string First(string q) { var r = Palette.Search(acts, q); return r.Count == 0 ? "(none)" : r[Palette.FirstUseful(r)].Name; }
        string All(string q) => string.Join(" | ", Palette.Search(acts, q).Take(5).Select(i => i.Name));
        foreach (var (typo, want) in new[] { ("restrat", "Restart"), ("notpad", "Notepad++"), ("spotfy", "Spotify"), ("shut dwon", "Shut down"),
                                             ("emtpy bin", "Empty the Recycle Bin"), ("bost ", "Did you mean \"boost\"?"), ("tdiy ", "Did you mean \"tidy\"?"),
                                             ("instal vlc", "Did you mean \"install vlc\"?"), ("bost", "Did you mean \"boost\"?"), ("setings", "") })
            Check($"typo \"{typo}\" → {want}", First(typo).StartsWith(want), All(typo));
        Check("a real word isn't \"corrected\": restart", First("restart").StartsWith("Restart") && !Palette.Search(acts, "restart").Any(i => i.Name.StartsWith("No exact")), All("restart"));
        Check("a real word near a mode word isn't \"corrected\": boot", !First("boot").StartsWith("Did you mean"), All("boot"));
        Check("nonsense still goes to the web", First("qzxv blorp").StartsWith("Search"), All("qzxv blorp"));
        Check("distance counts a swap as one", Typos.Distance("restrat", "restart") == 1 && Typos.Distance("bost", "boost") == 1, "");

        lines.Insert(0, fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        File.WriteAllLines(outPath, lines);
    }
}
