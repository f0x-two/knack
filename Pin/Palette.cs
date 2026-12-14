using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Knack.Zones;

namespace Knack.Tools;

/// <summary>
/// Quick palette: one shortcut (Ctrl+Win+Alt+Space by default) opens a search box with every Knack action.
/// Type a few letters, Enter runs the top match. Actions on "this window" act on the window that was active
/// before the palette opened.
/// </summary>
internal sealed class Palette : IDisposable
{
    const int IdPalette = 1;
    readonly HwndSource hotkeys;
    PaletteWindow? window;

    const int IdUpdate = 2;
    const int IdForceQuit = 3;

    public bool HotkeyProblem { get; private set; }
    public bool UpdateHotkeyProblem { get; private set; }
    public bool ForceQuitHotkeyProblem { get; private set; }

    public Palette()
    {
        var p = new HwndSourceParameters("KnackPalette") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        hotkeys = new HwndSource(p);
        hotkeys.AddHook(WndProc);
        SettingsStore.Changed += Apply;
        Apply();
        FileSearch.Warm();
    }

    void Apply()
    {
        Native.UnregisterHotKey(hotkeys.Handle, IdPalette);
        Native.UnregisterHotKey(hotkeys.Handle, IdUpdate);
        Native.UnregisterHotKey(hotkeys.Handle, IdForceQuit);
        HotkeyProblem = UpdateHotkeyProblem = ForceQuitHotkeyProblem = false;
        if (Shortcuts.Suspended) return;
        var b = Shortcuts.Get("palette");
        if (b.Key != 0) HotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdPalette, b.Mods | Native.MOD_NOREPEAT, b.Key);
        // The Update now shortcut lives here too: it's one more "run an action" hotkey, like the palette.
        var u = Shortcuts.Get("update");
        if (u.Key != 0) UpdateHotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdUpdate, u.Mods | Native.MOD_NOREPEAT, u.Key);
        var f = Shortcuts.Get("forcequit");
        if (f.Key != 0) ForceQuitHotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdForceQuit, f.Mods | Native.MOD_NOREPEAT, f.Key);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        if (wParam.ToInt32() == IdPalette) { handled = true; Open(); }
        else if (wParam.ToInt32() == IdUpdate) { handled = true; _ = Updater.UpdateNowAsync(); }
        else if (wParam.ToInt32() == IdForceQuit) { handled = true; ForceQuit.Start(); }
        return IntPtr.Zero;
    }

    public void Open()
    {
        if (window is { IsVisible: true }) { window.Close(); return; } // the shortcut again closes it
        var prev = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT);
        WindowSearch.RefreshAppsIfStale(); // ready for next time if it was out of date
        FileSearch.Warm(); // read Windows' recent files now so "f" answers at once
        window = new PaletteWindow(prev, Actions(prev));
        window.Closed += (_, _) => window = null;
        window.ShowCentered();
    }

    /// <param name="Tags">Extra words the search matches but doesn't show (other ways people might say it).</param>
    /// <param name="SwitchTo">For open windows: the window to bring to the front (instead of going back to the previous one).</param>
    /// <param name="App">For open windows: the app's name, ranked as if it started the name (so "chrome" finds
    /// Chrome's windows before the "open Chrome" app entry).</param>
    /// <param name="Fill">Instead of running: put this text in the search box (e.g. "yt " to start a YouTube search).</param>
    /// <param name="Alt">What Ctrl+Enter does instead (files: show in folder; emoji: copy only).</param>
    /// <param name="Id">A steady name for favourites when the row's text changes (e.g. "Turn Spotlight on/off").
    /// <see cref="NoPin"/> marks rows that can't be pinned (placeholders).</param>
    /// <param name="Saved">For files and emoji: how to save the row as a favourite.</param>
    /// <param name="Confirm">Needs Enter twice: the row shows this text after the first.</param>
    /// <param name="Share">Draws a thin bar under the row: how much of the whole it is (folder sizes, drive fullness).</param>
    /// <param name="Extra">Draws something under the row (Boost's CPU and memory bars and graphs). Called on the UI thread.</param>
    /// <param name="Stay">Run without closing the palette, then refresh the list (toggles, closing apps in Boost…).</param>
    public sealed record Item(string Name, string Hint, string Keys, Action Run, string Tags = "", IntPtr SwitchTo = default, string App = "", string? Fill = null,
        Action? Alt = null, string Id = "", Favourite? Saved = null, string? Confirm = null, bool Stay = false, double Share = -1, Func<FrameworkElement>? Extra = null);

    public const string NoPin = "-";

    /// <summary>A palette mode that fills in from the background: file search, the app store, drive sizes, Boost…
    /// <paramref name="QueryOf"/> says whether the text is for it (and what's left after its word); Fill pushes rows,
    /// once or several times (Live ones keep pushing until cancelled).</summary>
    public sealed record Source(Func<string, string?> QueryOf, Func<string, string> Waiting,
        Action<string, Action<List<Item>>, System.Threading.CancellationToken> Fill, int PauseMs = 0, bool Live = false);

    static Source[]? sources;
    static Source[] Sources => sources ??= new[] { FileSearch.Source, AppStore.Search, AppStore.Updates, StartupApps.Source, SpaceFinder.Source, Boost.Source, NetWatch.Source, Dupes.Source, Tidy.Source, Health.Source, Uninstaller.Source, PhoneSend.Source, Themes.Source };

    public static Source? SourceFor(string text, out string query)
    {
        foreach (var s in Sources)
            if (s.QueryOf(text) is { } q) { query = q; return s; }
        query = "";
        return null;
    }

    /// <summary>"install vlc" → After(text, "install") = "vlc"; null when the text doesn't start with the word and a space.</summary>
    public static string? After(string text, string word)
    {
        var t = text.TrimStart();
        return t.StartsWith(word + " ", StringComparison.OrdinalIgnoreCase) ? t[(word.Length + 1)..].Trim() : null;
    }

    /// <summary>A tray notification, from any thread.</summary>
    public static void Tell(string title, string text) =>
        Application.Current?.Dispatcher.BeginInvoke(() => (Application.Current as App)?.Notify(title, text.Length > 0 ? text : " "));

    /// <summary>A row that only shows information: Enter does nothing.</summary>
    public static Item Info(string name, string hint = "") => new(name, hint, "", () => { }, InfoTag, Id: NoPin, Stay: true);

    public const string InfoTag = "\u0001info";

    /// <summary>Where the selection starts: past a summary row at the top (Enter on it would do nothing).</summary>
    public static int FirstUseful(List<Item> rows) => rows.Count > 1 && rows[0].Tags == InfoTag && rows[1].Tags != InfoTag ? 1 : 0;

    const int MaxShownRows = 9;

    /// <summary>What the palette shows for what's typed: matching actions, windows and apps, plus web search rows.
    /// "yt cats" puts the YouTube search first; any other text gets a web search as the last visible row.</summary>
    /// <param name="now">Fill background modes (file search, app store…) right away; the palette window does it in the background instead.</param>
    public static List<Item> Search(List<Item> all, string query, bool now = false)
    {
        if (SourceFor(query, out var sq) is { } src)
        {
            if (!now) return new() { new(src.Waiting(sq), "", "", () => { }, Fill: query, Id: NoPin, Stay: true) };
            var last = new List<Item>();
            using var cts = new System.Threading.CancellationTokenSource();
            src.Fill(sq, l => { last = l; if (src.Live) cts.Cancel(); }, cts.Token);
            return last;
        }
        if (query.Trim().Length == 0) return Favourites.Arrange(all, SearchHistory.Frequent(4));
        if (Emoji.QueryOf(query) is { } eq) return Emoji.Items(eq.Query, eq.SymbolsOnly);
        if (PhoneQr.QueryOf(query) is { } qq)
        {
            var item = PhoneQr.Item(qq);
            if (qq.Length > 0) return new() { item };
            var rest = Filter(all, query).Where(i => i.Name != item.Name).ToList();
            rest.Insert(0, item);
            return rest;
        }
        var results = Filter(all, query);
        int exact = results.Count;
        if (results.Count < 3) // few or no exact hits: try what was probably meant before offering a web search
        {
            var close = Typos.Close(all, query).Where(i => !results.Contains(i)).ToList();
            if (close.Count > 0 && results.Count == 0) results.Add(Info($"No exact match for \"{query.Trim()}\"", "Closest matches below · the web search is last"));
            results.AddRange(close);
        }
        if (Typos.Mode(query) is { } fixedMode && (query.Trim().Contains(' ') || query.EndsWith(' ') || exact == 0)) // "boot" alone finds boot things, not boost
            results.Insert(0, new($"Did you mean \"{fixedMode.Trim()}\"?", "Enter fixes the typo", "", () => { }, Fill: fixedMode, Id: NoPin));
        if (WebSearch.PrefixItem(query) is { } site) results.Insert(0, site);
        else if (WebSearch.AnyItem(query) is { } any) results.Insert(Math.Min(results.Count, MaxShownRows - 1), any);
        return results;
    }

    /// <summary>Every action, in the order shown before anything is typed.</summary>
    public static List<Item> Actions(IntPtr prev)
    {
        var list = new List<Item>();
        string K(string id) { var b = Shortcuts.Get(id); return b.Key == 0 ? "" : Shortcuts.Label(b); }
        bool hasWindow = prev != IntPtr.Zero && Native.IsWindow(prev) &&
                         Native.ClassOf(prev) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
        string title = hasWindow ? Native.TitleOf(prev) : "";
        if (title.Length > 40) title = title[..40] + "…";

        foreach (var sc in SettingsStore.Current.Scenes)
        {
            var scene = sc;
            list.Add(new($"Set up the \"{scene.Name}\" scene", $"{scene.Apps.Count} apps" + (scene.CloseOthers ? ", closes the rest" : ""),
                K(Scenes.ShortcutId(scene)), () => Scenes.Run(scene)));
        }

        if (App.Media is { } media)
        {
            list.Add(new("Show media controls", "What's playing, skip, volume", K("media"), media.Toggle));
            list.Add(new("Play / pause music", "Whatever is playing", "", media.PlayPause));
            list.Add(new("Next track", "Whatever is playing", "", media.Next));
            list.Add(new("Previous track", "Whatever is playing", "", media.Previous));
            if (SettingsStore.Current.MediaX != null)
                list.Add(new("Put the music bar back at the bottom", "Forgets where you dragged it", "", media.ResetSpot,
                    "media controls reset position move centre center"));
        }

        var spot = App.Spot;
        if (spot != null)
            list.Add(new(spot.On ? "Turn Spotlight off" : "Turn Spotlight on", "Dim everything but the active window", K("spotlight"),
                () => { if (spot.On) spot.TurnOff(); else spot.TurnOn(prev); }, Id: "spotlight"));

        if (hasWindow)
        {
            var screen = Screens.FromHandle(Native.MonitorFromWindow(prev, Native.MONITOR_DEFAULTTONEAREST));
            if (screen != null)
            {
                int n = Screens.ZoneRects(screen, SettingsStore.LayoutFor(screen), SettingsStore.Current.Gap).Count;
                for (int i = 0; i < n && i < 9; i++)
                {
                    int z = i;
                    list.Add(new($"Put this window in zone {z + 1}", title, K($"zone{z + 1}"), () => ZoneEngine.SnapToZone(prev, z)));
                }
            }
            list.Add(new("Move this window to the next zone", title, K("next"), () => ZoneEngine.Cycle(prev, +1)));
            list.Add(new("Move this window to the previous zone", title, K("prev"), () => ZoneEngine.Cycle(prev, -1)));
            if (App.Pin is { } pin && SettingsStore.Current.PinEnabled)
                list.Add(new(pin.IsPinned(prev) ? "Unpin this window" : "Pin this window on top", title, K("pin"), () => pin.Toggle(prev), Id: "pin"));
            if (App.Mini is { } mini && MiniViews.CanShow(prev))
                list.Add(new(mini.IsShowing(prev) ? "Close this window's mini-view" : "Mini-view this window", title, K("miniview"), () => mini.Toggle(prev),
                    "live mini view preview picture in picture pip float floating thumbnail watch small copy", Id: "miniview"));
        }
        if (App.Mini is { Count: > 0 } minis)
            list.Add(new("Close all mini-views", $"{minis.Count} open", "", minis.CloseAll, "live mini view picture in picture pip"));

        list.Add(new("Find a file", "Type f, a space and part of its name · Ctrl+Enter shows it in its folder", "", () => { },
            "file search find document folder open explorer", Fill: FileSearch.Prefix + " "));
        list.Add(new("Recent files", "The files you use most and opened lately", "", () => { },
            "recent files last opened history documents latest", Fill: FileSearch.Prefix + " "));
        list.Add(new("Emoji", "Type : and a word, like :fire · Enter pastes it where you were typing", "", () => { },
            "emoji emoticon smiley face icon paste insert", Fill: ":"));
        list.Add(new("Symbols", "Type sym and a word, like sym degree · ° × → © ½ ¯\\_(ツ)_/¯", "", () => { },
            "symbol special character degree arrow copyright dash accent shrug paste insert", Fill: "sym "));
        list.Add(PhoneQr.HelpItem());
        list.Add(new("Force quit an app", "Click a frozen window to close it at once", K("forcequit"), ForceQuit.Start,
            "kill end task frozen not responding hung stuck crash close terminate"));
        list.Add(new("What's slowing my PC down", "Boost: live CPU and memory by app, close the heavy ones, faster power plan", "", () => { },
            "boost slow lag laggy performance speed up optimize optimise resources cpu ram memory task manager hog fps", Fill: "boost "));
        list.Add(new("Install an app", "Type install and its name, like install vlc · from winget, Windows' own app store", "", () => { },
            "install app store get download program software winget new", Fill: "install "));
        list.Add(new("Update your apps", "Finds apps with a newer version · update one or all", "", () => { },
            "updates update upgrade apps outdated winget new versions", Fill: "updates "));
        list.Add(new("Startup apps", "What starts with Windows · Enter turns each off or on", "", () => { },
            "startup boot start with windows slow startup autostart launch at login cleaner", Fill: "startup "));
        list.Add(new("Space finder: what's filling your drives", "Biggest folders first · go in, open in Explorer, recycle", "", () => { },
            "space disk drive storage full free up big large folders size cleanup", Fill: "space "));
        list.Add(new("Network watch: what's using your internet", "Live download and upload, and which apps are online", "", () => { },
            "net network internet bandwidth wifi download upload traffic connections online data usage", Fill: "net "));
        list.Add(new("Duplicate finder: files you have twice", "Same files under different names · frees space · to the Recycle Bin", "", () => { },
            "dupes duplicates duplicate copies same identical files clean free space", Fill: "dupes "));
        list.Add(new("Uninstall apps", "Your apps biggest first · runs the app's own uninstaller, then clears what it leaves behind", "", () => { },
            "uninstall remove delete apps programs software leftovers installed size", Fill: "uninstall "));
        list.Add(new("Send a file to your phone", "Pick a file, scan the QR code · downloads over Wi-Fi, straight from this PC", "", () => { },
            "send file phone mobile transfer share qr download android iphone", Fill: "send "));
        list.Add(new("PC health check", "One report card: drives, memory, startup, updates, Downloads, Recycle Bin · fix buttons", "", () => { },
            "health check checkup check-up report doctor scan status pc care problems fix optimise optimize tune up", Fill: "health "));
        list.Add(new("Theme and accent colour", "Black, Graphite, Midnight, Forest, Light or match Windows · pick a highlight colour", "", () => { },
            "theme themes look colour color colours colors dark mode light mode accent appearance skin style personalise personalize", Fill: "theme "));
        list.Add(new("Tidy Downloads", "Your Downloads by kind and age · clear old installers and unpacked zips", "", () => { },
            "tidy downloads clean cleanup clutter old installers zips organise organize", Fill: "tidy "));
        list.Add(new("Send feedback: report a bug", "Something not working? Tell the maker", "", () => Feedback.Open(true),
            "feedback bug report problem broken issue crash help contact", Id: "feedback-bug"));
        list.Add(new("Send feedback: suggest a feature", "An idea for Knack? Send it", "", () => Feedback.Open(false),
            "feedback idea feature request suggest suggestion wish contact", Id: "feedback-idea"));
        list.Add(new("Live graphs: what's hogging your PC", "CPU and memory by app over the last few minutes", "", () => BoostGraphs.Open(),
            "graphs chart hog hogging resource monitor cpu memory ram usage performance", Id: "boostgraphs"));
        list.Add(new("Space map: your drive as boxes", "Like WinDirStat · every folder sized by what it holds · click to go in", "", () => SpaceMap.Open(null),
            "windirstat treemap map space disk usage visual wiztree spacesniffer", Id: "spacemap"));

        list.Add(new("Put every app back in its home", "App homes", K("home"), () => AppHomes.PutAllHome()));
        list.Add(new("Unpin and unfade all windows", "Pin & fade", "", () => App.Pin?.ResetAll()));
        bool paused = SettingsStore.Current.SnappingPaused;
        list.Add(new(paused ? "Resume window zones" : "Pause window zones", "Snapping while dragging", "", () =>
        {
            SettingsStore.Current.SnappingPaused = !paused;
            SettingsStore.Save();
        }, Id: "pausezones"));

        foreach (var (page, name) in new[] { ("zones", "Window zones"), ("homes", "App homes"), ("pin", "Pin & fade"),
                     ("spotlight", "Spotlight"), ("scenes", "Scenes"), ("bookmarks", "Bookmarks"), ("settings", "Settings") })
        {
            var p = page;
            list.Add(new($"Open Knack: {name}", "Opens the Knack window", "", () => (Application.Current as App)?.OpenPage(p)));
        }
        list.Add(new("Add a bookmark", "A website, folder or file to find here by name", "", () => (Application.Current as App)?.OpenPage("bookmarks"),
            "new bookmark link website site url folder file shortcut favourite favorite save"));
        if (SettingsStore.Current.WinKeyOpensPalette)
            list.Add(new("Open the Start menu", "The Windows key opens this palette now · Ctrl+Esc opens Start too", "", Tools.WinKey.OpenStart,
                "start menu windows key pinned all apps power shut down restart"));
        list.AddRange(Power.Items());
        list.Add(new("Change keyboard shortcuts", "Settings → Shortcuts", "", () => (Application.Current as App)?.OpenPage("settings")));
        list.Add(new("Choose which folders file search covers", "Opens Windows' Indexing Options", "", FileSearch.OpenIndexingOptions,
            "file search index indexing drives folders add locations"));
        list.Add(new("Forget what search has learned", "The palette and file search learn what you pick · this starts them fresh", "", SearchHistory.Clear,
            "clear reset history learned recent picks privacy suggestions recommendations"));
        list.Add(new("Update Knack now", "Get the latest version · you have " + Updater.Current.ToString(3), K("update"), () => _ = Updater.UpdateNowAsync(),
            "check for updates upgrade latest new version install download refresh"));
        list.Add(new("Quit Knack", "Pinned and faded windows go back to normal", "", () => (Application.Current as App)?.Quit()));

        // Bookmarks after the actions (so they don't crowd the empty palette) but before windows and apps, so "jelly"
        // finds the user's Jellyfin bookmark before a Jellyfin app or window.
        list.AddRange(Bookmarks.Items());
        list.AddRange(Favourites.Extras()); // pinned files and emoji, so typing finds them
        list.AddRange(WebSearch.HelpItems());
        list.AddRange(SettingsJumps.Items()); // "bluetooth", "display", "default apps"… open that page of Windows Settings

        if (SettingsStore.Demo) return list; // public screenshots: keep this PC's windows and apps out

        // Open windows: type part of an app name or window title to jump to it.
        foreach (var w in WindowSearch.OpenWindows())
        {
            list.Add(new(WindowSearch.Label(w), "Switch to this window · " + w.App, "", () => { }, "window switch go to open " + w.App, w.Hwnd, w.App));
        }
        // Installed apps (everything in the Start menu's All apps), to open them.
        list.AddRange(AppItems());
        return list;
    }

    internal const string AppTags = "app open launch start run program";

    /// <summary>A row per installed app (everything in the Start menu's All apps), to open it.</summary>
    internal static IEnumerable<Item> AppItems() =>
        WindowSearch.Apps.Select(app => new Item(app.Name, "Open this app", "", () => WindowSearch.Launch(app), AppTags));

    /// <summary>Items matching the search, best first: every word must appear; names starting with it come first.</summary>
    public static List<Item> Filter(List<Item> all, string query)
    {
        var words = query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return all;
        var matches = all
            .Select((it, i) => (it, i, text: (it.Name + " " + it.Hint + " " + it.Tags).ToLowerInvariant(), name: (it.App.Length > 0 ? it.App + " " + it.Name : it.Name).ToLowerInvariant()))
            .Where(x => words.All(w => x.text.Contains(w) || Initials(x.name).Contains(w)))
            .ToList();
        // What was picked before for this text (or longer text starting with it) goes first: the likeliest row.
        var learned = SearchHistory.Learned(query);
        var used = SearchHistory.RowUse();
        string? top = learned.Count == 0 ? null : matches.Select(x => SearchHistory.KeyOf(x.it)).Where(learned.ContainsKey)
            .OrderByDescending(k => learned[k]).FirstOrDefault();
        return matches
            .OrderBy(x => top != null && SearchHistory.KeyOf(x.it) == top ? 0 : 1)
            .ThenBy(x => x.name.StartsWith(words[0]) ? 0
                        : x.name.Split(' ').Any(t => t.TrimStart('"').StartsWith(words[0])) ? 1
                        : words.All(w => x.name.Contains(w) || Initials(x.name).Contains(w)) ? 2 : 3) // 3: only the hint matched
            .ThenBy(x => Favourites.IsPinned(x.it) ? 0 : 1) // pinned rows first among equally good matches
            .ThenByDescending(x => learned.GetValueOrDefault(SearchHistory.KeyOf(x.it)) * 10 + used.GetValueOrDefault(SearchHistory.KeyOf(x.it))) // then the ones you use
            .ThenBy(x => x.i)
            .Select(x => x.it).ToList();
    }

    static string Initials(string name) =>
        new(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.TrimStart('"')).Where(t => t.Length > 0).Select(t => t[0]).ToArray());

    public void Dispose()
    {
        SettingsStore.Changed -= Apply;
        Native.UnregisterHotKey(hotkeys.Handle, IdPalette);
        hotkeys.Dispose();
        window?.Close();
    }
}

internal sealed class PaletteWindow : Window
{
    /// <summary>Rows built at most (the list scrolls; about nine fit before it does).</summary>
    const int MaxShown = 80;
    const double ListHeight = 470;
    readonly IntPtr prev;
    readonly List<Palette.Item> all;
    List<Palette.Item> shown;
    int selected;
    readonly TextBox box = new() { FontSize = 16, Padding = new Thickness(16, 13, 16, 13), Tag = "Search actions, windows, apps or the web…" };
    readonly StackPanel rows = new();
    readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = ListHeight, Focusable = false };
    readonly List<Border> rowViews = new();
    readonly TextBlock empty = new() { Text = "Nothing matches.", Margin = new Thickness(14, 10, 14, 6), Visibility = Visibility.Collapsed };
    readonly TextBlock footer = new() { FontSize = 11, Margin = new Thickness(14, 8, 14, 2) };
    bool running, closing;
    /// <summary>The row waiting for a second Enter (restart, shut down…).</summary>
    string? confirming;
    /// <summary>That row itself: while it's set, the list makes way for a screen that says what will happen.</summary>
    Palette.Item? confirmItem;

    public PaletteWindow(IntPtr prev, List<Palette.Item> items)
    {
        this.prev = prev;
        all = items;
        shown = Palette.Search(items, "");
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = SettingsStore.Current.PaletteGuide ? 640 + GuideWidth : 640;
        Title = "Knack palette";
        Left = -32000; Top = -32000;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        empty.Foreground = (Brush)Application.Current.FindResource("Muted");
        footer.Foreground = (Brush)Application.Current.FindResource("Muted");
        Content = frame = new Border
        {
            Background = Themes.PanelBrush(),
            BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(10),
            Child = Layout(new StackPanel { Children = { box, new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { scroller, empty, footer } } } }),
        };
        scroller.Content = rows;

        box.TextChanged += (_, _) => Requery();
        PreviewKeyDown += OnKey;
        // Closing deactivates the window too; calling Close() again mid-close throws and used to crash Knack.
        Closing += (_, _) => { closing = true; sourceRun?.Cancel(); };
        // An app installed while the palette is open (or just before) shows up without reopening it.
        Action appsChanged = () => Dispatcher.BeginInvoke(() => { if (!closing) SwapApps(); });
        if (!SettingsStore.Demo) WindowSearch.AppsChanged += appsChanged;
        Closed += (_, _) => WindowSearch.AppsChanged -= appsChanged;
        // A new theme picked from the palette ("theme"): re-colour in place, the palette stays open.
        Action retheme = Retheme;
        Themes.Changed += retheme;
        Closed += (_, _) => Themes.Changed -= retheme;
        Deactivated += (_, _) => { if (!running && !closing) Close(); };
        Render();
    }

    readonly Border frame;

    void Retheme()
    {
        if (closing) return;
        frame.Background = Themes.PanelBrush();
        frame.BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong");
        empty.Foreground = footer.Foreground = (Brush)Application.Current.FindResource("Muted");
        if (guide != null)
        {
            guide.BorderBrush = (Brush)Application.Current.FindResource("Hairline");
            guide.Content = PaletteGuide.Build(t => { box.Text = t; box.CaretIndex = box.Text.Length; box.Focus(); }, () => Feedback.Open(true));
        }
        Render();
    }

    void SwapApps()
    {
        all.RemoveAll(i => i.Tags == Palette.AppTags);
        all.AddRange(Palette.AppItems());
        if (confirmItem == null && Palette.SourceFor(box.Text, out _) == null && box.Text.Trim().Length > 0) Requery(keepSelection: true);
    }

    const double GuideWidth = 300;
    ScrollViewer? guide;

    /// <summary>The search and list on the left, the guide of everything you can type on the right.</summary>
    FrameworkElement Layout(FrameworkElement main)
    {
        main.VerticalAlignment = VerticalAlignment.Top; // its own height, not the guide's
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        guide = new ScrollViewer
        {
            Width = GuideWidth - 10, Margin = new Thickness(10, 0, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            BorderBrush = (Brush)Application.Current.FindResource("Hairline"), BorderThickness = new Thickness(1, 0, 0, 0), MinHeight = 380,
            Content = PaletteGuide.Build(t => { box.Text = t; box.CaretIndex = box.Text.Length; box.Focus(); }, () => Feedback.Open(true)),
            Visibility = SettingsStore.Current.PaletteGuide ? Visibility.Visible : Visibility.Collapsed,
        };
        // As tall as the list beside it (it scrolls), so a short list doesn't make a tall palette.
        guide.SetBinding(HeightProperty, new System.Windows.Data.Binding("ActualHeight") { Source = main });
        Grid.SetColumn(guide, 1);
        grid.Children.Add(main);
        grid.Children.Add(guide);
        return grid;
    }

    void ToggleGuide()
    {
        if (guide == null) return;
        bool show = guide.Visibility != Visibility.Visible;
        guide.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Width = show ? 640 + GuideWidth : 640;
        Left += show ? -GuideWidth / 2 : GuideWidth / 2;
        if (!SettingsStore.Demo) { SettingsStore.Current.PaletteGuide = show; SettingsStore.Save(); }
    }

    /// <summary>Show it centred near the top of the screen the user was working on, and take focus.</summary>
    public void ShowCentered()
    {
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        var mon = prev != IntPtr.Zero ? Native.MonitorFromWindow(prev, Native.MONITOR_DEFAULTTONEAREST)
                                      : Native.MonitorFromPoint(MousePos(), Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (Native.GetMonitorInfo(mon, ref info))
        {
            // Move onto that screen first so WPF picks up its scaling, then centre using the real pixel size.
            var w = info.rcWork;
            Native.SetWindowPos(hwnd, IntPtr.Zero, w.Left + w.Width / 3, w.Top + w.Height / 5, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            UpdateLayout();
            Native.GetWindowRect(hwnd, out var r);
            Native.SetWindowPos(hwnd, IntPtr.Zero, w.Left + (w.Width - r.Width) / 2, w.Top + w.Height / 5, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        Activate();
        // Opened from the Windows key (a keyboard hook, not a hotkey), Windows may refuse to hand over focus. A tap of
        // an unused key from Knack counts as fresh input, which lets it take the foreground.
        if (Native.GetForegroundWindow() != hwnd)
        {
            Tools.WinKey.TapMaskKey();
            SetForegroundWindow(hwnd);
        }
        box.Focus();
        Keyboard.Focus(box);
    }

    /// <summary>Snapshots only: type into the search box (file searches run straight away).</summary>
    internal void SetQuery(string q)
    {
        box.Text = q;
        if (Palette.SourceFor(q, out _) != null) { shown = Palette.Search(all, q, now: true); selected = Palette.FirstUseful(shown); Render(); }
    }

    /// <summary>Snapshots only: show the selected row's "press Enter again" state without running anything.</summary>
    internal void ShowConfirmForTest()
    {
        if (selected < shown.Count && shown[selected].Confirm != null) { confirming = Favourites.KeyOf(shown[selected]); confirmItem = shown[selected]; Render(); }
    }

    int searchId;
    System.Threading.CancellationTokenSource? sourceRun;

    /// <summary>Match what's typed. Background modes (file search, app store, drive sizes, Boost) fill in a moment later,
    /// some several times. <paramref name="keepSelection"/>: refresh after a stay-open row ran, keeping the place.</summary>
    void Requery(bool keepSelection = false)
    {
        var text = box.Text;
        sourceRun?.Cancel();
        sourceRun = null;
        int id = ++searchId;
        var src = Palette.SourceFor(text, out var sq);
        if (!(keepSelection && src != null)) // a refresh keeps the old rows until the new ones arrive
        {
            shown = Palette.Search(all, text);
            selected = keepSelection ? Math.Clamp(selected, 0, Math.Max(0, Math.Min(shown.Count, MaxShown) - 1)) : Palette.FirstUseful(shown); // past a "no exact match" line
        }
        confirming = null;
        confirmItem = null;
        if (!keepSelection) scroller.ScrollToTop();
        Render();
        if (src == null) return;
        var cts = sourceRun = new System.Threading.CancellationTokenSource();
        bool first = !keepSelection;
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                if (src.PauseMs > 0 && sq.Length > 0) await System.Threading.Tasks.Task.Delay(src.PauseMs, cts.Token); // a pause in typing
                src.Fill(sq, list => Dispatcher.BeginInvoke(() =>
                {
                    if (id != searchId || closing || cts.IsCancellationRequested) return;
                    shown = list;
                    selected = first ? Palette.FirstUseful(list) : Math.Clamp(selected, 0, Math.Max(0, Math.Min(shown.Count, MaxShown) - 1));
                    first = false;
                    Render();
                }), cts.Token);
            }
            catch { }
        });
    }

    static Native.POINT MousePos() { Native.GetCursorPos(out var p); return p; }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.P) { TogglePin(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.H) { ToggleGuide(); e.Handled = true; return; }
        if (ctrl && e.Key is Key.Up or Key.Down && box.Text.Trim().Length == 0 && selected < shown.Count && Favourites.IsPinned(shown[selected]))
        {
            var item = shown[selected];
            if (Favourites.Move(item, e.Key == Key.Up ? -1 : +1)) { shown = Palette.Search(all, ""); selected = shown.IndexOf(item); Render(); }
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape: if (confirmItem != null) CancelConfirm(); else Close(); e.Handled = true; break;
            case Key.Down: Move(+1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.Tab: Move(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : +1); e.Handled = true; break;
            case Key.PageDown: Move(+8, wrap: false); e.Handled = true; break;
            case Key.PageUp: Move(-8, wrap: false); e.Handled = true; break;
            case Key.Enter: RunSelected(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); e.Handled = true; break;
        }
    }

    /// <summary>Ctrl+P or right-click: pin the row to the top of the palette, or unpin it.</summary>
    void TogglePin(int index = -1)
    {
        if (index < 0) index = selected;
        if (index >= shown.Count) return;
        var item = shown[index];
        if (!Favourites.CanPin(item)) return;
        Favourites.Toggle(item);
        if (box.Text.Trim().Length == 0)
        {
            shown = Palette.Search(all, "");
            selected = Math.Max(0, shown.IndexOf(item));
        }
        Render();
    }

    /// <summary>Back from the confirm screen to the list, on the same row.</summary>
    void CancelConfirm()
    {
        confirming = null;
        confirmItem = null;
        Render(reveal: true);
        box.Focus();
    }

    void Move(int d, bool wrap = true)
    {
        if (confirmItem != null) { CancelConfirm(); return; } // arrows leave the confirm screen first
        int n = Math.Min(shown.Count, MaxShown);
        if (n == 0) return;
        selected = wrap ? ((selected + d) % n + n) % n : Math.Clamp(selected + d, 0, n - 1);
        Render(reveal: true);
    }

    /// <summary>The mouse moved onto a row: light it without rebuilding the list (that would fight the scroll wheel).</summary>
    void Highlight(int index)
    {
        if (selected == index) return;
        if (confirmItem != null) return; // the list is hidden behind the confirm screen
        selected = index;
        var accentSoft = (Brush)Application.Current.FindResource("AccentSoft");
        for (int i = 0; i < rowViews.Count; i++) rowViews[i].Background = i == selected ? accentSoft : Brushes.Transparent;
    }

    void RunSelected(bool alt = false)
    {
        if (confirmItem != null) { Run(confirmItem); return; } // the row on the confirm screen, even if the list refreshed behind it
        if (selected >= shown.Count) return;
        var item = shown[selected];
        Run(alt && item.Alt != null ? item with { Run = item.Alt } : item);
    }

    void Run(Palette.Item item)
    {
        if (item.Confirm != null && confirming != Favourites.KeyOf(item))
        {
            confirming = Favourites.KeyOf(item); // first Enter: ask on a screen of its own
            confirmItem = item;
            Render();
            return;
        }
        // Learn what was picked for what was typed (files learn when they open; see FileSearch.Open).
        if (Palette.SourceFor(box.Text, out _) == null && !SettingsStore.Demo) SearchHistory.RecordPick(item, box.Text);
        if (item.Fill != null && !item.Stay) { box.Text = item.Fill; box.CaretIndex = box.Text.Length; box.Focus(); return; }
        if (item.Stay) // tool menus (tidy, space, boost…): do it and stay, so several changes can follow
        {
            try { item.Run(); } catch { }
            confirming = null;
            confirmItem = null;
            if (item.Fill != null && item.Fill != box.Text) { box.Text = item.Fill; box.CaretIndex = box.Text.Length; box.Focus(); } // e.g. up a level after recycling the folder
            else Requery(keepSelection: true);
            return;
        }
        running = true;
        Close();
        // Switching windows: go straight there while Knack still may set the foreground window.
        if (item.SwitchTo != IntPtr.Zero) { WindowSearch.SwitchTo(item.SwitchTo); return; }
        // Hand focus back to the window the user was in, then act.
        if (prev != IntPtr.Zero && Native.IsWindow(prev)) SetForegroundWindow(prev);
        Dispatcher.BeginInvoke(() => { try { item.Run(); } catch { } }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    void Render(bool reveal = false)
    {
        rows.Children.Clear();
        rowViews.Clear();
        empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var accentSoft = (Brush)Application.Current.FindResource("AccentSoft");
        var accent = (Brush)Application.Current.FindResource("Accent");
        var muted = (Brush)Application.Current.FindResource("Muted");
        bool anyPinned = SettingsStore.Current.Favourites.Count > 0;
        if (confirmItem != null) { RenderConfirm(confirmItem); return; }
        scroller.Visibility = Visibility.Visible;
        footer.Text = "Ctrl+P pins the selected row to the top" + (anyPinned && box.Text.Trim().Length == 0 ? " · Ctrl+↑↓ moves a pinned row" : "") +
                      " · right-click works too";
        for (int i = 0; i < shown.Count && i < MaxShown; i++)
        {
            var item = shown[i];
            var keys = new TextBlock { Text = item.Keys, Foreground = muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(keys, Dock.Right);
            var star = new TextBlock { Text = "★", Foreground = accent, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
                                       Visibility = Favourites.IsPinned(item) ? Visibility.Visible : Visibility.Collapsed, ToolTip = "Pinned · Ctrl+P unpins" };
            DockPanel.SetDock(star, Dock.Right);
            bool asking = confirming != null && confirming == Favourites.KeyOf(item);
            var hint = asking ? item.Confirm! : item.Hint;
            var text = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = item.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = hint, FontSize = 12, Foreground = asking ? accent : muted, TextTrimming = TextTrimming.CharacterEllipsis,
                                    Visibility = hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible },
                },
            };
            if (item.Share >= 0) { var bar = Charts.Bar(item.Share, accent); bar.Margin = new Thickness(0, 5, 0, 1); text.Children.Add(bar); }
            if (item.Extra != null) { try { text.Children.Add(item.Extra()); } catch { } }
            var row = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 7, 12, 7), Cursor = Cursors.Hand,
                Background = i == selected ? accentSoft : Brushes.Transparent,
                Child = new DockPanel { Children = { keys, star, text } },
            };
            int index = i;
            row.MouseEnter += (_, _) => Highlight(index);
            row.MouseLeftButtonUp += (_, _) => Run(item);
            row.MouseRightButtonUp += (_, e) => { e.Handled = true; TogglePin(index); };
            rows.Children.Add(row);
            rowViews.Add(row);
        }
        if (reveal && selected < rowViews.Count)
        {
            var target = rowViews[selected];
            Dispatcher.BeginInvoke(() => target.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>"Restart now" from "Press Enter again to restart now": the action in words, for the confirm screen.</summary>
    internal static string ConfirmAction(string confirm)
    {
        const string lead = "Press Enter again to ";
        var t = confirm.StartsWith(lead, StringComparison.OrdinalIgnoreCase) ? confirm[lead.Length..] : confirm;
        t = t.Trim().TrimEnd('.');
        return t.Length == 0 ? t : char.ToUpper(t[0]) + t[1..] + ".";
    }

    /// <summary>The second-Enter screen: says plainly what was picked and what Enter will do, with Esc to go back.</summary>
    void RenderConfirm(Palette.Item item)
    {
        empty.Visibility = Visibility.Collapsed;
        var accent = (Brush)Application.Current.FindResource("Accent");
        var muted = (Brush)Application.Current.FindResource("Muted");
        var fg = (Brush)Application.Current.FindResource("Fg");
        Border KeyButton(string text, string label, Brush color, Action click)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand,
                Background = (Brush)Application.Current.FindResource("Glass"), BorderBrush = color, BorderThickness = new Thickness(1),
                Child = new TextBlock { Inlines = { new System.Windows.Documents.Run(text) { FontWeight = FontWeights.SemiBold, Foreground = color },
                                                    new System.Windows.Documents.Run("  " + label) { Foreground = fg } }, FontSize = 13 },
            };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }
        var panel = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        panel.Children.Add(new TextBlock { Text = "Press Enter to confirm…", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = accent });
        panel.Children.Add(new TextBlock { Text = "You picked", FontSize = 12, Foreground = muted, Margin = new Thickness(0, 14, 0, 2) });
        panel.Children.Add(new TextBlock { Text = item.Name, FontSize = 15, Foreground = fg, TextWrapping = TextWrapping.Wrap });
        if (item.Hint.Length > 0)
            panel.Children.Add(new TextBlock { Text = item.Hint.Replace(" · Enter twice", ""), FontSize = 12, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        panel.Children.Add(new TextBlock { Text = "Enter will", FontSize = 12, Foreground = muted, Margin = new Thickness(0, 14, 0, 2) });
        panel.Children.Add(new TextBlock { Text = ConfirmAction(item.Confirm ?? ""), FontSize = 15, Foreground = fg, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0),
            Children = { KeyButton("Enter", "Do it", accent, () => Run(item)), KeyButton("Esc", "Go back", muted, CancelConfirm) },
        });
        rows.Children.Clear();
        rowViews.Clear();
        rows.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10), BorderBrush = accent, BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.FindResource("AccentSoft"), Child = panel,
        });
        scroller.ScrollToTop();
        footer.Text = "Enter confirms · Esc or ↑↓ goes back to the list";
    }
}
