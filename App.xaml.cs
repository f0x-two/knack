using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Knack.Zones;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Knack;

public partial class App : Application
{
    const string MutexName = "Knack.SingleInstance.v1";
    const string ShowEventName = "Knack.ShowWindow.v1";
    const string SceneEventName = "Knack.RunScene.v1";
    const string SendEventName = "Knack.SendToPhone.v1";
    static string SendRequestFile => System.IO.Path.Combine(SettingsStore.Folder, "send-request.txt");
    static string SceneRequestFile => System.IO.Path.Combine(SettingsStore.Folder, "scene-request.txt");

    Mutex? mutex;
    EventWaitHandle? showEvent;
    Forms.NotifyIcon? tray;
    MainWindow? window;

    internal static ZoneEngine? Engine { get; private set; }
    internal static AppHomes? Homes { get; private set; }
    internal static Tools.PinTool? Pin { get; private set; }
    internal static Scenes? SceneKeys { get; private set; }
    internal static Tools.Spotlight? Spot { get; private set; }
    internal static Tools.Palette? Palette { get; private set; }
    internal static Tools.MediaPlayer? Media { get; private set; }
    internal static Tools.MiniViews? Mini { get; private set; }
    internal static Tools.WinKey? WinKey { get; private set; }
    public bool Quitting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A bug in one tool (a pop-up, a button) shouldn't take the whole tray app down: log it and carry on.
        DispatcherUnhandledException += (_, ex) =>
        {
            try
            {
                var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Knack");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "errors.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex.Exception}\n\n");
            }
            catch { }
            ex.Handled = true;
        };

        int snap = Array.FindIndex(e.Args, a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase));
        int otest = Array.FindIndex(e.Args, a => a.Equals("--overlay-test", StringComparison.OrdinalIgnoreCase));
        if (otest >= 0 && otest + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            Snapshot.OverlayTest(e.Args[otest + 1]);
            return;
        }
        int tmedia = Array.FindIndex(e.Args, a => a.Equals("--test-media", StringComparison.OrdinalIgnoreCase));
        if (tmedia >= 0 && tmedia + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            Tools.MediaPlayer.RunTest(e.Args[tmedia + 1]);
            return;
        }
        // Tests only: what window search and the app launcher would find (switches and opens nothing).
        int twin = Array.FindIndex(e.Args, a => a.Equals("--test-windows", StringComparison.OrdinalIgnoreCase));
        if (twin >= 0 && twin + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            var wins = Tools.WindowSearch.OpenWindows();
            var apps = Tools.WindowSearch.ReadAppsNow();
            var lines = new System.Collections.Generic.List<string> { $"windows={wins.Count} apps={apps.Count}" };
            lines.AddRange(wins.Select(w => $"  win: {w.App} | {w.Title}"));
            lines.AddRange(apps.Take(400).Select(a => $"  app: {a.Name} | {a.Id}"));
            var items = Tools.Palette.Actions(IntPtr.Zero);
            items.AddRange(apps.Select(a => new Tools.Palette.Item(a.Name, "Open this app", "", () => { }, "app open launch start run program")));
            foreach (var q in new[] { "note", "chrome", "disc", "spot", "explorer", "settings", "calc" })
                lines.Add($"{q}: " + string.Join(" | ", Tools.Palette.Filter(items, q).Take(6).Select(i => i.Name + (i.SwitchTo != IntPtr.Zero ? " [window]" : ""))));
            System.IO.File.WriteAllLines(e.Args[twin + 1], lines);
            Shutdown();
            return;
        }
        int tmini = Array.FindIndex(e.Args, a => a.Equals("--test-miniview", StringComparison.OrdinalIgnoreCase));
        if (tmini >= 0 && tmini + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            Tools.MiniViews.RunTest(e.Args[tmini + 1]);
            return;
        }
        int tfq = Array.FindIndex(e.Args, a => a.Equals("--test-forcequit", StringComparison.OrdinalIgnoreCase));
        if (tfq >= 0 && tfq + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            Tools.ForceQuit.RunTest(e.Args[tfq + 1]);
            return;
        }
        int ttarget = Array.FindIndex(e.Args, a => a.Equals("--test-target", StringComparison.OrdinalIgnoreCase));
        if (ttarget >= 0) { Tools.ForceQuit.ShowTestTarget(ttarget + 1 < e.Args.Length ? e.Args[ttarget + 1] : ""); return; }
        // Tests only: real file searches and recent files on this PC, written to a file (opens nothing).
        // Tests only: palette and file search ranking on made-up data (demo mode: nothing opened or saved).
        int trank = Array.FindIndex(e.Args, a => a.Equals("--test-ranking", StringComparison.OrdinalIgnoreCase));
        if (trank >= 0 && trank + 1 < e.Args.Length)
        {
            Tools.RankingTest.Run(e.Args[trank + 1]);
            Shutdown();
            return;
        }
        // Tests only: app store, startup cleaner, space finder, Boost on this PC's data, read-only (see PcCareTest).
        int tcare = Array.FindIndex(e.Args, a => a.Equals("--test-pccare", StringComparison.OrdinalIgnoreCase));
        if (tcare >= 0 && tcare + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            try { Tools.PcCareTest.Run(e.Args[tcare + 1]); }
            catch (Exception x) { System.IO.File.WriteAllText(e.Args[tcare + 1], "CRASHED " + x); }
            Shutdown();
            return;
        }
        // Tests only: the Space map's scan of a real folder (reads sizes, changes nothing) and the box layout maths.
        int tmap = Array.FindIndex(e.Args, a => a.Equals("--test-spacemap", StringComparison.OrdinalIgnoreCase));
        if (tmap >= 0 && tmap + 2 < e.Args.Length)
        {
            try { Tools.SpaceMapTest.Run(e.Args[tmap + 1], e.Args[tmap + 2]); }
            catch (Exception x) { System.IO.File.WriteAllText(e.Args[tmap + 1], "CRASHED " + x); }
            Shutdown();
            return;
        }
        int ttools = Array.FindIndex(e.Args, a => a.Equals("--test-tools", StringComparison.OrdinalIgnoreCase));
        if (ttools >= 0 && ttools + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            try { Tools.ToolsTest.Run(e.Args[ttools + 1]); }
            catch (Exception x) { System.IO.File.WriteAllText(e.Args[ttools + 1], "CRASHED " + x); }
            Shutdown();
            return;
        }
        int tfiles = Array.FindIndex(e.Args, a => a.Equals("--test-files", StringComparison.OrdinalIgnoreCase));
        if (tfiles >= 0 && tfiles + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            var lines = new System.Collections.Generic.List<string>();
            var queries = tfiles + 2 < e.Args.Length ? e.Args[tfiles + 2].Split(',') : new[] { "", "knack", "readme", "png", "zzzqqq" };
            foreach (var q in queries)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var hits = q.Length == 0 ? Tools.FileSearch.Recent() : Tools.FileSearch.Find(q);
                lines.Add($"'{q}': {hits.Count} in {sw.ElapsedMilliseconds} ms");
                lines.AddRange(hits.Take(5).Select(h => $"   {(h.Folder ? "[dir] " : "")}{h.Path} | {h.Modified:g}"));
            }
            System.IO.File.WriteAllLines(e.Args[tfiles + 1], lines);
            Shutdown();
            return;
        }
        // Tests only: the lone-Windows-key-tap logic, fed fake key events (no keys are pressed or sent).
        int twk = Array.FindIndex(e.Args, a => a.Equals("--test-winkey", StringComparison.OrdinalIgnoreCase));
        if (twk >= 0 && twk + 1 < e.Args.Length)
        {
            var lines = new System.Collections.Generic.List<string>();
            (string Name, (uint vk, bool down, bool inj, bool mods)[] Keys, bool Expect)[] cases =
            {
                ("lone tap", new[] { (0x5Bu, true, false, false), (0x5Bu, false, false, false) }, true),
                ("right Win tap", new[] { (0x5Cu, true, false, false), (0x5Cu, false, false, false) }, true),
                ("held with autorepeat", new[] { (0x5Bu, true, false, false), (0x5Bu, true, false, false), (0x5Bu, true, false, false), (0x5Bu, false, false, false) }, true),
                ("Win+E", new[] { (0x5Bu, true, false, false), (0x45u, true, false, false), (0x45u, false, false, false), (0x5Bu, false, false, false) }, false),
                ("Win+Shift+S", new[] { (0x5Bu, true, false, false), (0xA0u, true, false, true), (0x53u, true, false, true), (0x53u, false, false, true), (0xA0u, false, false, true), (0x5Bu, false, false, false) }, false),
                ("Ctrl held then Win", new[] { (0x5Bu, true, false, true), (0x5Bu, false, false, true) }, false),
                ("Ctrl+Win+Alt+Space", new[] { (0xA2u, true, false, true), (0x5Bu, true, false, true), (0x20u, true, false, true), (0x20u, false, false, true), (0x5Bu, false, false, true) }, false),
                ("injected tap", new[] { (0x5Bu, true, true, false), (0x5Bu, false, true, false) }, false),
                ("tap after a combo", new[] { (0x5Bu, true, false, false), (0x44u, true, false, false), (0x5Bu, false, false, false), (0x5Bu, true, false, false), (0x5Bu, false, false, false) }, true),
            };
            foreach (var c in cases)
            {
                var logic = new Tools.WinTap();
                bool last = false;
                foreach (var k in c.Keys) last = logic.Feed(k.vk, k.down, k.inj, k.mods, false);
                lines.Add($"{(last == c.Expect ? "ok  " : "FAIL")} {c.Name}: opens palette={last}");
            }
            System.IO.File.WriteAllLines(e.Args[twk + 1], lines);
            Shutdown();
            return;
        }
        int tspot = Array.FindIndex(e.Args, a => a.Equals("--test-spotlight", StringComparison.OrdinalIgnoreCase));
        if (tspot >= 0 && tspot + 1 < e.Args.Length)
        {
            SettingsStore.Load();
            Tools.Spotlight.RunTest(e.Args[tspot + 1]);
            return;
        }
        // --test-close "Scene" out.txt AppToReallyClose: lists what the scene would close; only closes that one app.
        int tclose = Array.FindIndex(e.Args, a => a.Equals("--test-close", StringComparison.OrdinalIgnoreCase));
        if (tclose >= 0 && tclose + 3 < e.Args.Length)
        {
            SettingsStore.Load();
            var sc = SettingsStore.Current.Scenes.FirstOrDefault(s => s.Name.Equals(e.Args[tclose + 1], StringComparison.OrdinalIgnoreCase));
            var names = sc == null ? new System.Collections.Generic.List<string> { "(no such scene)" } : Scenes.CloseOthers(sc, test: true, onlyApp: e.Args[tclose + 3]);
            System.IO.File.WriteAllLines(e.Args[tclose + 2], names);
            Shutdown();
            return;
        }
        int aumid = Array.FindIndex(e.Args, a => a.Equals("--test-aumid", StringComparison.OrdinalIgnoreCase));
        if (aumid >= 0 && aumid + 2 < e.Args.Length)
        {
            System.IO.File.WriteAllText(e.Args[aumid + 2], Scenes.StoreAppId(e.Args[aumid + 1]) ?? "(none)");
            Shutdown();
            return;
        }
        if (snap >= 0 && snap + 1 < e.Args.Length)
        {
            if (e.Args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase))) SettingsStore.UseDemoDefaults();
            else SettingsStore.Load();
            // Snapshots of other looks: --theme light --accent blue (never saved).
            int th = Array.FindIndex(e.Args, a => a.Equals("--theme", StringComparison.OrdinalIgnoreCase));
            int ac = Array.FindIndex(e.Args, a => a.Equals("--accent", StringComparison.OrdinalIgnoreCase));
            if (th >= 0 && th + 1 < e.Args.Length) SettingsStore.Current.Theme = e.Args[th + 1];
            if (ac >= 0 && ac + 1 < e.Args.Length) SettingsStore.Current.Accent = e.Args[ac + 1];
            if (th >= 0 || ac >= 0) Themes.Apply();
            Snapshot.Run(e.Args[snap + 1]);
            Shutdown();
            return;
        }
        // Tests only: install / uninstall into a throwaway folder under a throwaway name (tools\install-test.ps1).
        int itest = Array.FindIndex(e.Args, a => a.Equals("--install-test", StringComparison.OrdinalIgnoreCase));
        if (itest >= 0 && itest + 2 < e.Args.Length) { Installer.Install(e.Args[itest + 1], e.Args[itest + 2]); Shutdown(); return; }
        int utest = Array.FindIndex(e.Args, a => a.Equals("--uninstall-test", StringComparison.OrdinalIgnoreCase));
        if (utest >= 0 && utest + 2 < e.Args.Length)
        {
            Installer.Uninstall(e.Args[utest + 1], e.Args[utest + 2], deleteSettings: false, closeRunning: false);
            Shutdown();
            return;
        }
        bool Has(string flag) => e.Args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        if (Has("--uninstall")) { RunUninstall(quiet: Has("--quiet")); return; }

        // One copy at a time: a second launch just brings the first one's window up.
        mutex = new Mutex(true, MutexName, out bool first);
        int updated = Array.FindIndex(e.Args, a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase));
        if (!first && updated >= 0)
        {
            // Started by the updater: the old version is still closing, so wait for it to let go.
            try { first = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { first = true; }
        }
        // `Knack.exe --scene "Name"` sets up a scene (e.g. from a desktop shortcut), via the copy already running.
        int sceneArg = Array.FindIndex(e.Args, a => a.Equals("--scene", StringComparison.OrdinalIgnoreCase));
        string? sceneName = sceneArg >= 0 && sceneArg + 1 < e.Args.Length ? e.Args[sceneArg + 1] : null;
        // `Knack.exe --send file1 file2…` (Explorer's Send to → Phone) shows the QR for those files.
        int sendArg = Array.FindIndex(e.Args, a => a.Equals("--send", StringComparison.OrdinalIgnoreCase));
        string[]? sendFiles = sendArg >= 0 ? e.Args.Skip(sendArg + 1).Where(a => !a.StartsWith("--")).ToArray() : null;
        // First run from Downloads (or anywhere): install for this user and hand over to the installed copy.
        if (first && !Has("--portable") && !Has("--updated") && !Installer.IsInstalledCopy(Environment.ProcessPath))
        {
            try
            {
                var (exe, fresh) = Installer.Install(Installer.DefaultDir);
                ReleaseSingleInstance();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, fresh ? "--welcome" : Has("--tray") ? "--tray" : "") { UseShellExecute = false });
                Shutdown();
                return;
            }
            catch { /* can't install: just run from here */ }
        }
        if (!first)
        {
            try
            {
                if (sendFiles != null)
                {
                    System.IO.Directory.CreateDirectory(SettingsStore.Folder);
                    System.IO.File.WriteAllLines(SendRequestFile, sendFiles);
                    EventWaitHandle.OpenExisting(SendEventName).Set();
                }
                else if (sceneName != null)
                {
                    System.IO.File.WriteAllText(SceneRequestFile, sceneName);
                    EventWaitHandle.OpenExisting(SceneEventName).Set();
                }
                else EventWaitHandle.OpenExisting(ShowEventName).Set();
            }
            catch { }
            Shutdown();
            return;
        }
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            while (showEvent.WaitOne())
                Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "Knack show listener" }.Start();

        var sceneEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SceneEventName);
        new Thread(() =>
        {
            while (sceneEvent.WaitOne())
            {
                string name;
                try { name = System.IO.File.ReadAllText(SceneRequestFile).Trim(); System.IO.File.Delete(SceneRequestFile); }
                catch { continue; }
                Dispatcher.BeginInvoke(() => RunSceneNamed(name));
            }
        }) { IsBackground = true, Name = "Knack scene listener" }.Start();

        var sendEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SendEventName);
        new Thread(() =>
        {
            while (sendEvent.WaitOne())
            {
                string[] files;
                try { files = System.IO.File.ReadAllLines(SendRequestFile).Where(l => l.Trim().Length > 0).ToArray(); System.IO.File.Delete(SendRequestFile); }
                catch { continue; }
                Dispatcher.BeginInvoke(() => Tools.PhoneSend.Open(files));
            }
        }) { IsBackground = true, Name = "Knack send listener" }.Start();
        if (sendFiles is { Length: > 0 }) Dispatcher.BeginInvoke(() => Tools.PhoneSend.Open(sendFiles), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // The uninstaller asks the running copy to quit properly (so pinned and faded windows go back to normal).
        var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.QuitEventName);
        new Thread(() =>
        {
            if (quitEvent.WaitOne()) Dispatcher.BeginInvoke(Quit);
        }) { IsBackground = true, Name = "Knack quit listener" }.Start();

        // Keep the Start menu shortcut and the Settings → Apps entry (with its version) up to date.
        if (Installer.IsInstalledCopy(Environment.ProcessPath))
            System.Threading.Tasks.Task.Run(() => Installer.Register(Environment.ProcessPath!));

        SettingsStore.Load();
        Engine = new ZoneEngine();
        Homes = new AppHomes();
        Pin = new Tools.PinTool();
        Mini = new Tools.MiniViews();
        SceneKeys = new Scenes();
        Spot = new Tools.Spotlight();
        Palette = new Tools.Palette();
        WinKey = new Tools.WinKey();
        Tools.WindowSearch.RefreshAppsIfStale(); // installed apps for the palette, read in the background
        Tools.WindowSearch.WatchStartMenu(); // …and again whenever an app is installed or removed
        Media = new Tools.MediaPlayer();
        SetUpTray();
        Updater.Start();
        Tools.Health.StartNudges(); // weekly quiet check, speaks up only when something is red

        if (updated >= 0 && tray != null)
            tray.ShowBalloonTip(4000, $"Knack updated to {Updater.Current.ToString(3)}",
                "The new version is running. Open Knack from the tray to see what's new.", Forms.ToolTipIcon.None);

        if (Has("--welcome") && tray != null)
            tray.ShowBalloonTip(8000, "Knack is installed",
                $"It lives here in the tray and starts with Windows. Press {Shortcuts.Label(Shortcuts.Get("palette"))} any time to search everything it can do.",
                Forms.ToolTipIcon.None);

        bool quiet = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        if (sceneName != null) { quiet = true; RunSceneNamed(sceneName); }
        // Updated while the window was open: bring it back on Settings, where the new version number shows.
        if (Has("--open-settings")) OpenPage("settings");
        else if (!quiet) ShowWindow();
    }

    /// <summary>`Knack.exe --uninstall`: from Settings → Apps, or the Uninstall button in Knack's own settings.</summary>
    void RunUninstall(bool quiet)
    {
        bool deleteSettings = false;
        if (!quiet)
        {
            var sure = MessageBox.Show("Remove Knack from this PC?\n\nAny pinned or faded windows go back to normal.",
                "Uninstall Knack", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (sure != MessageBoxResult.OK) { Shutdown(); return; }
            deleteSettings = MessageBox.Show("Also delete your layouts, app homes, scenes and settings?\n\nChoose No to keep them in case you install Knack again.",
                "Uninstall Knack", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }
        var exe = Environment.ProcessPath;
        var dir = exe != null && Installer.IsInstalledCopy(exe) ? System.IO.Path.GetDirectoryName(exe)! : Installer.DefaultDir;
        Installer.Uninstall(dir, deleteSettings: deleteSettings);
        if (!quiet) MessageBox.Show("Knack has been removed.", "Uninstall Knack", MessageBoxButton.OK, MessageBoxImage.Information);
        Shutdown();
    }

    static void RunSceneNamed(string name)
    {
        var scene = SettingsStore.Current.Scenes.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (scene != null) Scenes.Run(scene);
    }

    public bool WindowOpen => window is { IsVisible: true, WindowState: not WindowState.Minimized };

    /// <summary>Let go of the one-copy lock so the updated exe can take over.</summary>
    public void ReleaseSingleInstance()
    {
        try { mutex?.ReleaseMutex(); } catch { }
        mutex?.Dispose();
        mutex = null;
    }

    /// <summary>Open the Knack window on a page: zones, homes, pin, spotlight, scenes or settings.</summary>
    public void OpenPage(string page)
    {
        ShowWindow();
        window?.GoTo(page);
    }

    void ShowWindow()
    {
        window ??= new MainWindow();
        window.Refresh();
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    void SetUpTray()
    {
        tray = new Forms.NotifyIcon
        {
            Text = "Knack",
            Icon = LoadIcon(),
            Visible = true,
        };
        var menu = new Forms.ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
        void TintMenu() { menu.BackColor = DarkColors.Bg; menu.ForeColor = DarkColors.Text; menu.Renderer = new DarkMenuRenderer(); }
        TintMenu();
        Themes.Changed += TintMenu;
        var open = new Forms.ToolStripMenuItem("Open Knack", null, (_, _) => ShowWindow()) { Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold) };
        var pause = new Forms.ToolStripMenuItem("Pause window zones", null, (_, _) =>
        {
            SettingsStore.Current.SnappingPaused = !SettingsStore.Current.SnappingPaused;
            SettingsStore.Save();
            window?.Refresh();
        });
        var spot = new Forms.ToolStripMenuItem("Spotlight", null, (_, _) => Spot?.Toggle());
        menu.Opening += (_, _) => { pause.Checked = SettingsStore.Current.SnappingPaused; spot.Checked = Spot?.On == true; };
        menu.Items.Add(open);
        menu.Items.Add(pause);
        menu.Items.Add(spot);
        menu.Items.Add(new Forms.ToolStripMenuItem("Quick palette…", null, (_, _) => Palette?.Open()));
        menu.Items.Add(new Forms.ToolStripMenuItem("Media controls", null, (_, _) => Media?.Toggle()));
        menu.Items.Add(new Forms.ToolStripMenuItem("Send feedback…", null, (_, _) => Tools.Feedback.Open(true)));
        menu.Items.Add(new Forms.ToolStripMenuItem("Put apps in their homes", null, (_, _) => AppHomes.PutAllHome()));
        menu.Items.Add(new Forms.ToolStripMenuItem("Unpin and unfade all windows", null, (_, _) => Pin?.ResetAll()));
        var scenes = new Forms.ToolStripMenuItem("Scenes");
        scenes.DropDown.BackColor = menu.BackColor;
        scenes.DropDown.ForeColor = menu.ForeColor;
        menu.Items.Add(scenes);
        menu.Opening += (_, _) =>
        {
            scenes.DropDownItems.Clear();
            foreach (var sc in SettingsStore.Current.Scenes)
            {
                var scene = sc;
                scenes.DropDownItems.Add(new Forms.ToolStripMenuItem(scene.Name, null, (_, _) => Scenes.Run(scene)));
            }
            scenes.Visible = scenes.DropDownItems.Count > 0;
        };
        menu.Items.Add(new Forms.ToolStripMenuItem("Update now", null, async (_, _) => await Updater.UpdateNowAsync()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Quit", null, (_, _) => Quit()));
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) ShowWindow(); };
        _ = PromoteTrayIconAsync();
    }

    /// <summary>
    /// Windows 11 hides new tray icons in the ^ overflow. Show Knack's on the taskbar the first time, unless the user
    /// has already chosen (IsPromoted set to 0 in Settings → Personalisation → Taskbar is left alone).
    /// Windows creates the entry a moment after the icon first appears, so look for it for a little while.
    /// </summary>
    static async System.Threading.Tasks.Task PromoteTrayIconAsync()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        for (int i = 0; i < 10; i++)
        {
            await System.Threading.Tasks.Task.Delay(3000);
            try
            {
                using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root == null) return;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var key = root.OpenSubKey(name, writable: true);
                    if (key?.GetValue("ExecutablePath") is not string path ||
                        !string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (key.GetValue("IsPromoted") == null) key.SetValue("IsPromoted", 1, Microsoft.Win32.RegistryValueKind.DWord);
                    return;
                }
            }
            catch { return; }
        }
    }

    static Drawing.Icon LoadIcon()
    {
        try
        {
            var info = GetResourceStream(new Uri("pack://application:,,,/Assets/Knack.ico"));
            if (info != null) return new Drawing.Icon(info.Stream, new Drawing.Size(16, 16));
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }

    /// <summary>A small Windows notification from the tray icon.</summary>
    public void Notify(string title, string text) => tray?.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.None);

    public void ShowTrayHintOnce()
    {
        if (SettingsStore.Current.TrayHintShown || tray == null) return;
        tray.ShowBalloonTip(4000, "Knack is still running", "Window zones keep working. Find Knack in the tray to open it or quit.", Forms.ToolTipIcon.None);
        SettingsStore.Current.TrayHintShown = true;
        SettingsStore.Save();
    }

    public void Quit()
    {
        Quitting = true;
        Engine?.Dispose();
        Homes?.Dispose();
        Pin?.Dispose();
        Mini?.Dispose();
        SceneKeys?.Dispose();
        Spot?.Dispose();
        WinKey?.Dispose();
        Palette?.Dispose();
        Media?.Dispose();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        window?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (tray != null) tray.Visible = false;
        mutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Tray menu in the app's theme (dark or light).</summary>
    sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = DarkColors.Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            var a = Themes.AccentColor;
            using var b = new Drawing.SolidBrush(Drawing.Color.FromArgb(a.R, a.G, a.B));
            var r = e.ImageRectangle;
            e.Graphics.FillEllipse(b, r.X + r.Width / 2 - 3, r.Y + r.Height / 2 - 3, 6, 6);
        }
    }

    sealed class DarkColors : Forms.ProfessionalColorTable
    {
        static bool L => Themes.IsLight;
        static Drawing.Color Mix(System.Windows.Media.Color c, int toward, double f) =>
            Drawing.Color.FromArgb((int)(c.R + (toward - c.R) * f), (int)(c.G + (toward - c.G) * f), (int)(c.B + (toward - c.B) * f));
        internal static Drawing.Color Bg => L ? Drawing.Color.FromArgb(252, 252, 252) : Mix(Themes.Current.Panel, 255, 0.04);
        static Drawing.Color Hover => L ? Drawing.Color.FromArgb(232, 232, 232) : Mix(Themes.Current.Panel, 255, 0.12);
        static Drawing.Color Line => L ? Drawing.Color.FromArgb(220, 220, 220) : Mix(Themes.Current.Panel, 255, 0.16);
        internal static Drawing.Color Text => L ? Drawing.Color.FromArgb(22, 22, 22) : Drawing.Color.FromArgb(242, 242, 242);
        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color MenuBorder => Line;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color SeparatorDark => Line;
        public override Drawing.Color SeparatorLight => Bg;
    }
}
