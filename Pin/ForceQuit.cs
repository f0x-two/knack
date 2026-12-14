using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Knack.Zones;

namespace Knack.Tools;

/// <summary>
/// Force quit: the shortcut (Ctrl+Win+Alt+Q by default) turns the mouse into a crosshair over every screen. The
/// window under it gets an orange outline and its app's name; click it and that app is closed at once, the way Task
/// Manager's "End task" does. It stays on afterwards so several can be closed in a row; Esc (held by Knack as a
/// hotkey while picking, so it always works), a right-click or the shortcut again ends it. Windows itself and Knack
/// can't be picked.
/// </summary>
internal static class ForceQuit
{
    public sealed record Target(IntPtr Hwnd, Native.RECT Frame, int Pid, string App, string? Refusal);

    static List<ForceQuitOverlay>? overlays;
    static HwndSource? escKey;
    const int IdEsc = 1;

    /// <summary>How many apps this session has closed, and the last result (shown in the label).</summary>
    public static int Closed { get; private set; }
    public static string? LastResult { get; private set; }

    public static bool Active => overlays != null;

    /// <summary>Process names that are part of Windows: ending them logs you out, breaks the taskbar or does nothing.</summary>
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "wininit", "lsass", "services", "svchost", "smss", "System", "Idle",
        "sihost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost",
        "LockApp", "ctfmon", "fontdrvhost", "ShellHost", "Widgets", "SystemSettings",
    };

    public static void Start()
    {
        if (overlays != null) { Stop(); return; } // the shortcut again cancels
        Closed = 0;
        LastResult = null;
        overlays = Screens.All().Select(s => new ForceQuitOverlay(s)).ToList();
        foreach (var o in overlays) o.ShowOnScreen();
        // Esc ends it even if the overlay has lost the keyboard (e.g. after the closed app took focus with it).
        escKey = new HwndSource(new HwndSourceParameters("KnackForceQuitEsc") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) });
        escKey.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == Native.WM_HOTKEY && w.ToInt32() == IdEsc) { handled = true; Stop(); }
            return IntPtr.Zero;
        });
        Native.RegisterHotKey(escKey.Handle, IdEsc, Native.MOD_NOREPEAT, 0x1B /* VK_ESCAPE */);
        Native.GetCursorPos(out var p);
        (overlays.FirstOrDefault(o => o.Screen.Bounds.Contains(p)) ?? overlays[0]).TakeFocus();
        Update();
    }

    public static void Stop()
    {
        var list = overlays;
        overlays = null;
        if (escKey != null)
        {
            Native.UnregisterHotKey(escKey.Handle, IdEsc);
            escKey.Dispose();
            escKey = null;
        }
        if (list == null) return;
        foreach (var o in list) o.Close();
        if (Closed > 1) (Application.Current as App)?.Notify($"Force quit closed {Closed} apps", "Esc ended force quit.");
    }

    /// <summary>Move the outline and the label to whatever is under the mouse now.</summary>
    public static void Update()
    {
        if (overlays == null) return;
        Native.GetCursorPos(out var p);
        var t = TargetAt(p);
        foreach (var o in overlays) o.Show(t, p);
    }

    public static void Click()
    {
        Native.GetCursorPos(out var p);
        Click(p);
    }

    public static void Click(Native.POINT p)
    {
        if (overlays == null) return;
        var t = TargetAt(p);
        if (t == null || t.Refusal != null) return; // nothing to close here: keep going so they can pick another
        var error = Kill(t);
        if (error == null) Closed++;
        LastResult = error == null ? $"Closed {t.App}" : $"Couldn't close {t.App}: {error}";
        // Stay on for the next one; take the keyboard back in case the closed app's window had it.
        Native.GetCursorPos(out var now);
        (overlays?.FirstOrDefault(o => o.Screen.Bounds.Contains(now)) ?? overlays?.FirstOrDefault())?.TakeFocus();
        Update();
    }

    /// <summary>The top-most real window under a screen point (skipping Knack's overlays and click-through layers).</summary>
    public static Target? TargetAt(Native.POINT p)
    {
        int self = Environment.ProcessId;
        var first = Native.GetTopWindow(IntPtr.Zero);
        for (var h = first; h != IntPtr.Zero; h = Native.GetWindow(h, 2 /* GW_HWNDNEXT */))
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) continue;
            if (Native.DwmGetWindowAttributeInt(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TRANSPARENT) != 0) continue; // click-through overlays (game and GPU overlays, Knack's own)
            var frame = Native.FrameOf(h);
            if (frame.Width <= 0 || frame.Height <= 0 || !frame.Contains(p)) continue;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == self && overlays?.Any(o => o.Handle == h) == true) continue;
            return Describe(h);
        }
        return null;
    }

    /// <summary>What closing this window would end, or why it can't.</summary>
    public static Target Describe(IntPtr hwnd)
    {
        var frame = Native.FrameOf(hwnd);
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        string cls = Native.ClassOf(hwnd);
        if (cls is "Progman" or "WorkerW") return new(hwnd, frame, (int)pid, "the desktop", "That's the desktop");
        if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return new(hwnd, frame, (int)pid, "the taskbar", "That's the taskbar");
        if (pid == Environment.ProcessId) return new(hwnd, frame, (int)pid, "Knack", "That's Knack: quit it from the tray instead");

        string name = ProcessName((int)pid);
        // Store apps: the frame belongs to ApplicationFrameHost; the app itself runs in the window inside it.
        if (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            uint inner = 0;
            Native.EnumChildWindows(hwnd, (c, _) =>
            {
                Native.GetWindowThreadProcessId(c, out uint cp);
                if (cp != pid && Native.ClassOf(c) == "Windows.UI.Core.CoreWindow") { inner = cp; return false; }
                return true;
            }, IntPtr.Zero);
            if (inner == 0) return new(hwnd, frame, (int)pid, Native.TitleOf(hwnd), "This app is asleep: close it normally");
            pid = inner;
            name = ProcessName((int)pid);
        }
        var app = FriendlyName((int)pid, name);
        if (name.Length == 0) return new(hwnd, frame, (int)pid, Native.TitleOf(hwnd), "Windows won't say which app this is");
        if (Protected.Contains(name)) return new(hwnd, frame, (int)pid, app, "That's part of Windows");
        return new(hwnd, frame, (int)pid, app, null);
    }

    static string ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch { return ""; }
    }

    static string FriendlyName(int pid, string fallback)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var path = p.MainModule?.FileName;
            if (path != null)
            {
                var desc = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length <= 40) return desc;
            }
        }
        catch { } // apps running as admin don't let us look
        return fallback.Length > 0 ? fallback : "this app";
    }

    /// <summary>End the app at once. Returns null when it closed, else why not.</summary>
    public static string? Kill(Target t)
    {
        try
        {
            using var p = Process.GetProcessById(t.Pid);
            p.Kill();
            p.WaitForExit(1000);
            return null;
        }
        catch (ArgumentException) { return null; } // already gone
        catch (System.ComponentModel.Win32Exception)
        {
            return "It's running as administrator. Close it from Task Manager instead.";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>
    /// `Knack.exe --test-forcequit &lt;out.txt&gt;`: starts a throwaway copy of Knack that only shows a test window,
    /// checks force quit finds it under the mouse point and closes it, and checks the desktop and taskbar are refused.
    /// Never touches the user's windows.
    /// </summary>
    public static void RunTest(string outFile)
    {
        var lines = new List<string>();
        Process? child = null;
        try
        {
            child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--test-target") { UseShellExecute = false })!;
            var hwnd = WaitForTarget("Knack force-quit test target");
            System.Threading.Thread.Sleep(300);
            lines.Add($"target window: {hwnd} pid {child.Id}");
            var f = Native.FrameOf(hwnd);
            var center = new Native.POINT { X = f.Left + f.Width / 2, Y = f.Top + f.Height / 2 };
            var t = TargetAt(center);
            lines.Add($"under {center.X},{center.Y}: pid {t?.Pid} app '{t?.App}' refusal '{t?.Refusal}' matches={t?.Pid == child.Id}");
            if (t != null && t.Pid == child.Id && t.Refusal == null)
            {
                var err = Kill(t);
                lines.Add($"kill: {(err ?? "ok")}; exited={child.WaitForExit(3000)}");
            }
            else lines.Add("kill: skipped (wrong target)");
            var desk = Native.FindWindow("Progman", null);
            lines.Add($"desktop: refusal '{Describe(desk).Refusal}'");
            var bar = Native.FindWindow("Shell_TrayWnd", null);
            lines.Add($"taskbar: refusal '{Describe(bar).Refusal}'");

            // Several in a row: picking stays on after each kill until Esc.
            var a = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--test-target 1") { UseShellExecute = false })!;
            var b = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--test-target 2") { UseShellExecute = false })!;
            var ha = WaitForTarget("Knack force-quit test target 1");
            var hb = WaitForTarget("Knack force-quit test target 2");
            System.Threading.Thread.Sleep(300);
            Native.POINT Mid(IntPtr h) { var r = Native.FrameOf(h); return new Native.POINT { X = r.Left + r.Width / 2, Y = r.Top + r.Height / 2 }; }
            var pa = Mid(ha); var pb = Mid(hb);
            Start();
            Click(pa);
            lines.Add($"multi: after 1st click active={Active} closed={Closed} exited={a.WaitForExit(2000)} label='{LastResult}'");
            Click(pb);
            lines.Add($"multi: after 2nd click active={Active} closed={Closed} exited={b.WaitForExit(2000)}");
            bool escHeld = !Native.RegisterHotKey(IntPtr.Zero, 0x7777, Native.MOD_NOREPEAT, 0x1B);
            if (!escHeld) Native.UnregisterHotKey(IntPtr.Zero, 0x7777);
            lines.Add($"multi: Esc held by Knack while picking={escHeld}");
            Stop();
            bool escFree = Native.RegisterHotKey(IntPtr.Zero, 0x7777, Native.MOD_NOREPEAT, 0x1B);
            if (escFree) Native.UnregisterHotKey(IntPtr.Zero, 0x7777);
            lines.Add($"multi: after Esc/Stop active={Active}, Esc given back={escFree}");
        }
        catch (Exception ex) { lines.Add("error: " + ex); }
        finally
        {
            try { if (child is { HasExited: false }) child.Kill(); } catch { }
        }
        File.WriteAllLines(outFile, lines);
        Application.Current.Shutdown();
    }

    static IntPtr WaitForTarget(string title)
    {
        IntPtr h = IntPtr.Zero;
        for (int i = 0; i < 100 && h == IntPtr.Zero; i++)
        {
            System.Threading.Thread.Sleep(100);
            h = Native.FindWindow(null, title);
        }
        return h;
    }

    /// <summary>`Knack.exe --test-target [n]`: a plain window for the force-quit test to close.</summary>
    public static void ShowTestTarget(string n = "")
    {
        int i = int.TryParse(n, out var k) ? k : 0;
        var w = new Window
        {
            Title = "Knack force-quit test target" + (n.Length > 0 ? " " + n : ""), Width = 360, Height = 220, Left = 80 + i * 400, Top = 80, Topmost = true,
            ShowActivated = false, ShowInTaskbar = false, Background = new SolidColorBrush(Color.FromRgb(0x20, 0x40, 0x90)),
            Content = new TextBlock { Text = "Test target", FontSize = 32, Foreground = Brushes.White,
                                      HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        w.Closed += (_, _) => Application.Current.Shutdown();
        w.Show();
        // Safety net: never outlive the test by long.
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        t.Tick += (_, _) => Application.Current.Shutdown();
        t.Start();
    }

    /// <summary>The label as it looks over a window, for public screenshots.</summary>
    internal static FrameworkElement SampleLabel(string app, string? refusal) => ForceQuitOverlay.MakeLabel(app, refusal).border;
}

/// <summary>One see-through, click-catching layer per screen while force quit is picking a window.</summary>
internal sealed class ForceQuitOverlay : Window
{
    public readonly ScreenInfo Screen;
    readonly Canvas canvas = new();
    readonly Border outline = new() { BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(6), Visibility = Visibility.Collapsed };
    readonly Border label;
    readonly TextBlock title, note;
    bool closing;

    public IntPtr Handle { get; private set; }

    public ForceQuitOverlay(ScreenInfo screen)
    {
        Screen = screen;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // nearly invisible, but still catches the click
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "Knack force quit";
        Cursor = Cursors.Cross;
        Left = -32000; Top = -32000; Width = 10; Height = 10;
        outline.BorderBrush = (Brush)Application.Current.FindResource("Accent");
        (label, title, note) = MakeLabel("", null);
        label.Visibility = Visibility.Collapsed;
        canvas.Children.Add(outline);
        canvas.Children.Add(label);
        Content = canvas;
        MouseMove += (_, _) => ForceQuit.Update();
        MouseLeftButtonDown += (_, e) => { e.Handled = true; ForceQuit.Click(); };
        MouseRightButtonDown += (_, e) => { e.Handled = true; ForceQuit.Stop(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; ForceQuit.Stop(); } };
        Closing += (_, _) => closing = true;
        // Clicked away to another app (Alt+Tab, Win key): stop picking.
        Deactivated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (closing || !ForceQuit.Active) return;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
            if (pid != (uint)Environment.ProcessId) ForceQuit.Stop();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    internal static (Border border, TextBlock title, TextBlock note) MakeLabel(string app, string? refusal)
    {
        var t = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        var n = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0), Foreground = (Brush)Application.Current.FindResource("Muted") };
        var b = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0A, 0x0A, 0x0A)),
            BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8),
            Child = new StackPanel { Children = { t, n } },
        };
        TextElement.SetFontFamily(b, (FontFamily)Application.Current.FindResource("UiFont"));
        SetLabel(t, n, app, refusal);
        return (b, t, n);
    }

    static void SetLabel(TextBlock t, TextBlock n, string app, string? refusal)
    {
        t.Text = refusal == null ? $"Click to force quit {app}" : refusal;
        t.Foreground = refusal == null ? Brushes.White : (Brush)Application.Current.FindResource("Muted");
        var done = ForceQuit.LastResult != null ? ForceQuit.LastResult + " · " : "";
        n.Text = done + (refusal == null ? "Unsaved work in it is lost · Esc when you're done" : "Pick another window · Esc when you're done");
    }

    public void ShowOnScreen()
    {
        Show();
        Handle = new WindowInteropHelper(this).Handle;
        var b = Screen.Bounds;
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void TakeFocus()
    {
        Activate();
        Focus();
        Keyboard.Focus(this);
    }

    /// <summary>Draw the outline of the target (the part on this screen) and, on the screen with the mouse, the label.</summary>
    public void Show(ForceQuit.Target? t, Native.POINT mouse)
    {
        var b = Screen.Bounds;
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (s <= 0) s = 1;
        if (t == null) { outline.Visibility = Visibility.Collapsed; label.Visibility = Visibility.Collapsed; return; }
        var f = t.Frame;
        int l = Math.Max(f.Left, b.Left), tp = Math.Max(f.Top, b.Top), r = Math.Min(f.Right, b.Right), bt = Math.Min(f.Bottom, b.Bottom);
        if (r > l && bt > tp)
        {
            outline.Visibility = Visibility.Visible;
            outline.BorderBrush = t.Refusal == null ? (Brush)Application.Current.FindResource("Accent") : (Brush)Application.Current.FindResource("Muted");
            Canvas.SetLeft(outline, (l - b.Left) / s);
            Canvas.SetTop(outline, (tp - b.Top) / s);
            outline.Width = (r - l) / s;
            outline.Height = (bt - tp) / s;
        }
        else outline.Visibility = Visibility.Collapsed;

        if (!b.Contains(mouse)) { label.Visibility = Visibility.Collapsed; return; }
        SetLabel(title, note, t.App, t.Refusal);
        label.Visibility = Visibility.Visible;
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double x = (mouse.X - b.Left) / s + 18, y = (mouse.Y - b.Top) / s + 22;
        double w = b.Width / s, h = b.Height / s;
        if (x + label.DesiredSize.Width > w - 8) x = (mouse.X - b.Left) / s - label.DesiredSize.Width - 12;
        if (y + label.DesiredSize.Height > h - 8) y = (mouse.Y - b.Top) / s - label.DesiredSize.Height - 12;
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
    }
}
