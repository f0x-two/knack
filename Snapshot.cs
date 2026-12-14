using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Animation;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Knack.Zones;

namespace Knack;

/// <summary>
/// `Knack.exe --snapshot &lt;folder&gt;` renders the main window and the zone overlay to PNGs without touching any
/// real windows. Used for testing (works even when the PC is locked).
/// </summary>
internal static class Snapshot
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        if (SettingsStore.Demo) // sample bookmarks: nothing personal (a LAN address, a shared folder, a Windows file)
            SettingsStore.Current.Bookmarks.AddRange(new[]
            {
                new Bookmark { Name = "Jellyfin", Target = "192.168.1.20:8096", Tags = "movies tv shows server" },
                new Bookmark { Name = "Shared documents", Target = @"C:\Users\Public\Documents" },
                new Bookmark { Name = "Hosts file", Target = @"C:\Windows\System32\drivers\etc\hosts" },
                new Bookmark { Name = "Knack on GitHub", Target = "https://github.com/f0x-two/knack" },
            });
        if (SettingsStore.Demo) // sample favourites: an action, a bookmark, a web search, an emoji and a power command
            SettingsStore.Current.Favourites.AddRange(new[]
            {
                new Favourite { Key = "Jellyfin", Name = "Jellyfin" },
                new Favourite { Key = "spotlight", Name = "Turn Spotlight on" },
                new Favourite { Key = "Search YouTube", Name = "Search YouTube" },
                new Favourite { Key = "emoji:🔥", Name = "fire", Kind = "emoji", Value = "🔥" },
                new Favourite { Key = "power:lock", Name = "Lock the PC" },
            });

        var w = new MainWindow { Left = -20000, Top = -20000, ShowActivated = false };
        w.Show();
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "main.png"));
        Save(w.ZonesPage, Path.Combine(folder, "zones-page-full.png"));
        w.NavHomes.IsChecked = true;
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "homes.png"));
        w.NavPin.IsChecked = true;
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "pin.png"));
        w.NavSpot.IsChecked = true;
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "spotlight.png"));
        w.NavScenes.IsChecked = true;
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "scenes.png"));
        w.NavBookmarks.IsChecked = true;
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "bookmarks.png"));
        w.NavSettings.IsChecked = true;
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "settings.png"));
        Save(w.SettingsPage, Path.Combine(folder, "settings-page-full.png"));
        // Live switch: pick another look with the window open; it must re-colour without reopening (demo: never saved).
        var (oldTheme, oldAccent) = (SettingsStore.Current.Theme, SettingsStore.Current.Accent);
        Themes.Pick(theme: oldTheme == "light" ? "black" : "light", accent: oldAccent == "pink" ? "teal" : "pink");
        w.UpdateLayout();
        Save((FrameworkElement)w.Content, Path.Combine(folder, "settings-live-switch.png"));
        Themes.Pick(theme: oldTheme, accent: oldAccent);
        w.UpdateLayout();

        // The quick palette, acting on the (off-screen) Knack window, before and after typing.
        var self = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var items = Tools.Palette.Actions(self);
        var lines = new List<string> { "(nothing typed): " + string.Join(" | ", items.ConvertAll(i => i.Name)) };
        foreach (var q in new[] { "zone 2", "spot", "pin", "scene", "qk", "set", "upd", "upgrade", "latest", "check", "version", "xyz", "yt lofi beats", "w black holes", "g ", "weather tomorrow", "search", "youtube", "jelly", "movies", "hosts", "shared", "bookmark", "github", "add book",
                     "f budget", "f ", "f zzz", ":fire", ":heart", ":", "sym deg", "sym arrow", "sym shrug", "qr", "qr hello there", "kill", "frozen", "emoji", "recent", "phone", "find file", "index", "lock", "restart", "shut", "sleep", "screen", "bin", "fire", "spot",
                     "bluetooth", "display", "mic", "env", "default apps", "dark", "install", "install ", "install vlc", "updates", "updates ", "startup", "startup ", "startup steam",
                     "space", "space ", "space C:\\", "space engineers", "boost", "boost ", "slow", "disk", "uninstall", "windirstat", "treemap", "graphs", "task manager", "net", "net ", "dupes", "dupes ", "health", "health ", "checkup", "uninstall", "uninstall ", "uninstall steam", "send", "send ", "send feedback", "send budget", "theme", "dark mode", "colours", "tidy", "tidy ", "tidy archives", "feedback", "bug", "idea", "network", "duplicates" })
            lines.Add($"{q}: " + string.Join(" | ", Tools.Palette.Search(items, q, now: true).Take(9).Select(i => i.Name + (i.Fill != null ? $" [fills '{i.Fill}']" : ""))));
        File.WriteAllLines(Path.Combine(folder, "palette-search.txt"), lines);
        // How bookmark targets are read: address with/without scheme, LAN address, quoted path, env var, junk.
        File.WriteAllLines(Path.Combine(folder, "bookmark-targets.txt"),
            new[] { "jellyfin.local:8096", "192.168.1.20:8096", "localhost:3000", "https://example.com/a?b=c", "example.com",
                    "\"C:\\Windows\"", "%WINDIR%\\notepad.exe", @"C:\nope\missing", "just words", "steam://open/games" }
            .Select(t => $"{t} -> {Tools.Bookmarks.KindOf(t)} | {Tools.Bookmarks.Describe(t)} | name {Tools.Bookmarks.SuggestName(t)} | url {Tools.Bookmarks.AsUrl(t)}"));
        lines.Insert(1, "(arranged, nothing typed): " + string.Join(" | ", Tools.Palette.Search(items, "").Take(9).Select(i => i.Name + (Tools.Favourites.IsPinned(i) ? " ★" : ""))));
        File.WriteAllLines(Path.Combine(folder, "palette-search.txt"), lines);
        foreach (var q in new[] { "", "sp", "jelly", "f budget", ":heart", "qr", "restart", "boost ", "space C:\\", "space ", "f ", "net ", "dupes ", "dupes #1", "tidy ", "tidy archives", "updates ", "startup ", "install vlc", "bluetooth", "empty recycle bin", "health ", "uninstall ", "send ", "theme " })
        {
            var p = new Tools.PaletteWindow(self, items) { ShowActivated = false };
            p.Show();
            p.SetQuery(q);
            if (q is "restart" or "empty recycle bin") p.ShowConfirmForTest();
            p.UpdateLayout();
            var safe = new string(q.Where(char.IsLetterOrDigit).ToArray());
            Save((FrameworkElement)p.Content, Path.Combine(folder, $"palette{(safe.Length > 0 ? "-" + safe : "")}.png"));
            p.Close();
        }
        // The Space map and Boost's live graphs, on made-up data.
        foreach (var (tool, file) in new (Window, string)[] { (new Tools.SpaceMap(@"C:\", demo: true), "space-map.png"), (new Tools.BoostGraphs(demo: true), "boost-graphs.png"), (new Tools.Feedback(true), "feedback.png"), (DemoSend(), "send-window.png") })
        {
            tool.WindowStartupLocation = WindowStartupLocation.Manual;
            tool.Left = -20000; tool.Top = -20000; tool.ShowActivated = false;
            tool.Show();
            tool.UpdateLayout();
            tool.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            tool.UpdateLayout();
            Save((FrameworkElement)tool.Content, Path.Combine(folder, file));
            tool.Close();
        }
        // Send to phone and force quit, as they look on screen.
        var qr = new Tools.QrWindow("https://github.com/f0x-two/knack") { ShowActivated = false };
        qr.Show();
        qr.UpdateLayout();
        Save((FrameworkElement)qr.Content, Path.Combine(folder, "send-to-phone.png"));
        qr.Close();
        foreach (var (app, refusal, file) in new[] { ("Notepad", (string?)null, "force-quit.png"), ("File Explorer", "That's part of Windows", "force-quit-refused.png") })
        {
            var holder = new Window { Left = -20000, Top = -20000, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false,
                                      WindowStyle = WindowStyle.None, Content = Tools.ForceQuit.SampleLabel(app, refusal) };
            holder.Show();
            holder.UpdateLayout();
            Save((FrameworkElement)holder.Content, Path.Combine(folder, file));
            holder.Close();
        }
        w.Hide();

        // The overlay as it would look on a 5120×1440 ultrawide, with zone 2 lit, then zones 1–2 stretched.
        var screen = new ScreenInfo(System.IntPtr.Zero, "ultrawide", new Native.RECT(0, 0, 5120, 1440),
            new Native.RECT(0, 0, 5120, 1392), true, 1);
        foreach (var name in new[] { "Center focus", "Focus + stacked sides" })
        {
            var layout = SettingsStore.Current.Layouts.Find(l => l.Name == name) ?? SettingsStore.Current.Layouts[0];
            var zones = Screens.ZoneRects(screen, layout, SettingsStore.Current.Gap);
            var canvas = new ZoneGrid { StaticHighlight = zones.Count > 1 ? zones[1] : zones[0] };
            canvas.Set(screen, zones);
            Save(canvas, Path.Combine(folder, $"overlay-{name.Replace(' ', '-').Replace("+", "and")}.png"), 2560, 696, Brushes.DimGray);
            if (name == "Center focus")
            {
                var stretch = new ZoneGrid { StaticHighlight = Native.RECT.Union(zones[0], zones[1]) };
                stretch.Set(screen, zones);
                Save(stretch, Path.Combine(folder, "overlay-stretch.png"), 2560, 696, Brushes.DimGray);
            }
            File.WriteAllLines(Path.Combine(folder, $"zones-{name.Replace(' ', '-').Replace("+", "and")}.txt"),
                zones.ConvertAll(z => z.ToString()));
        }
    }

    /// <summary>
    /// `Knack.exe --overlay-test &lt;png&gt;`: shows the real overlay on the main screen, glides the highlight across every
    /// zone, screenshots it mid-way, and writes frame-rate stats next to the PNG. Flashes on screen for about 2 s.
    /// </summary>
    public static void OverlayTest(string png)
    {
        var screen = Screens.All().Find(s => s.Primary) ?? Screens.All()[0];
        var zones = Screens.ZoneRects(screen, SettingsStore.LayoutFor(screen), SettingsStore.Current.Gap);
        var o = new ZoneOverlay(screen);
        o.ShowFor(screen, zones);
        int frames = 0;
        var gaps = new List<double>();
        var last = System.TimeSpan.Zero;
        void Count(object? s, System.EventArgs e)
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (t == last) return;
            if (last != System.TimeSpan.Zero) gaps.Add((t - last).TotalMilliseconds);
            last = t; frames++;
        }
        CompositionTarget.Rendering += Count;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int step = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = System.TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            if (step < zones.Count) o.Highlight(zones[step]);
            if (step == 3) Shot(screen, png);
            step++;
            if (step > zones.Count + 2)
            {
                timer.Stop();
                CompositionTarget.Rendering -= Count;
                gaps.Sort();
                double secs = sw.Elapsed.TotalSeconds;
                File.WriteAllText(Path.ChangeExtension(png, ".txt"),
                    $"frames {frames} in {secs:F2}s = {frames / secs:F0} fps; frame gap median {gaps[gaps.Count / 2]:F1} ms, " +
                    $"95th {gaps[(int)(gaps.Count * 0.95)]:F1} ms, worst {gaps[^1]:F1} ms\n");
                o.FadeOut();
                var end = new System.Windows.Threading.DispatcherTimer { Interval = System.TimeSpan.FromMilliseconds(300) };
                end.Tick += (_, _) => Application.Current.Shutdown();
                end.Start();
            }
        };
        timer.Start();
    }

    static void Shot(ScreenInfo screen, string png)
    {
        var b = screen.Bounds;
        using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.Left, b.Top, 0, 0, bmp.Size);
        using var half = new System.Drawing.Bitmap(bmp, b.Width / 2, b.Height / 2);
        half.Save(png, System.Drawing.Imaging.ImageFormat.Png);
    }

    static void Save(FrameworkElement e, string path, double width = 0, double height = 0, Brush? backdrop = null)
    {
        if (width > 0)
        {
            e.Measure(new Size(width, height));
            e.Arrange(new Rect(0, 0, width, height));
            e.UpdateLayout();
        }
        double wd = width > 0 ? width : e.ActualWidth, ht = height > 0 ? height : e.ActualHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(backdrop ?? Themes.BgBrush, null, new Rect(0, 0, wd, ht));
            dc.DrawRectangle(new VisualBrush(e), null, new Rect(0, 0, wd, ht));
        }
        var bmp = new RenderTargetBitmap((int)wd, (int)ht, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>The send-to-phone window on a made-up file and address (served on loopback only).</summary>
    static Window DemoSend()
    {
        var f = Path.Combine(Path.GetTempPath(), "knack-snap", "Holiday photos.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[48 << 20 >> 4]);
        var srv = new Tools.PhoneSend.Server(new List<string> { f }, System.Net.IPAddress.Parse("192.168.1.20"), bind: System.Net.IPAddress.Loopback);
        var w = new Tools.SendWindow(srv);
        w.Closed += (_, _) => srv.Dispose();
        return w;
    }

}
