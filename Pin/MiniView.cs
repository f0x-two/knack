using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Knack.Tools;

/// <summary>
/// Live mini-view: the mini-view shortcut (Ctrl+Win+Alt+V by default) floats a small, always-on-top, live copy of the
/// active window (a DWM thumbnail, so it costs almost nothing and updates as the window changes, even when it is
/// covered). Press it again on the same window, or ✕, to close it. Drag to move, scroll to resize, double-click to
/// jump to the real window.
/// </summary>
internal sealed class MiniViews : IDisposable
{
    const int IdMini = 1;
    readonly HwndSource hotkeys;
    readonly List<MiniViewWindow> open = new();

    public bool HotkeyProblem { get; private set; }
    public event Action? Changed;

    public MiniViews()
    {
        var p = new HwndSourceParameters("KnackMiniView") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        hotkeys = new HwndSource(p);
        hotkeys.AddHook(WndProc);
        SettingsStore.Changed += Apply;
        Apply();
    }

    void Apply()
    {
        Native.UnregisterHotKey(hotkeys.Handle, IdMini);
        HotkeyProblem = false;
        if (Shortcuts.Suspended) return;
        var b = Shortcuts.Get("miniview");
        if (b.Key != 0) HotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdMini, b.Mods | Native.MOD_NOREPEAT, b.Key);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == IdMini)
        {
            handled = true;
            Toggle(Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT));
        }
        return IntPtr.Zero;
    }

    public int Count => open.Count;

    public bool IsShowing(IntPtr source) => open.Any(m => m.Source == source);

    /// <summary>Can this window get a mini-view? Not the desktop, the taskbar or Knack's own windows.</summary>
    public static bool CanShow(IntPtr hwnd, bool allowOwn = false)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd)) return false;
        if (Native.ClassOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return allowOwn || pid != (uint)Environment.ProcessId;
    }

    /// <summary>Open a mini-view of this window, or close it if it already has one.</summary>
    public void Toggle(IntPtr source)
    {
        var existing = open.FirstOrDefault(m => m.Source == source);
        if (existing != null) { existing.Close(); return; }
        Show(source);
    }

    public MiniViewWindow? Show(IntPtr source, bool allowOwn = false)
    {
        if (!CanShow(source, allowOwn)) return null;
        var m = new MiniViewWindow(source, open.Count);
        m.Closed += (_, _) => { open.Remove(m); Changed?.Invoke(); };
        open.Add(m);
        m.ShowInCorner();
        Changed?.Invoke();
        return m;
    }

    public void CloseAll()
    {
        foreach (var m in open.ToList()) m.Close();
    }

    public void Dispose()
    {
        SettingsStore.Changed -= Apply;
        CloseAll();
        Native.UnregisterHotKey(hotkeys.Handle, IdMini);
        hotkeys.Dispose();
    }

    /// <summary>
    /// `Knack.exe --test-miniview &lt;png&gt;`: opens a throwaway Knack test window (never one of the user's), shows a
    /// mini-view of it in the bottom-right corner for about a second, screenshots that, then closes both.
    /// </summary>
    public static void RunTest(string png)
    {
        var src = new Window
        {
            Title = "Mini-view test source", Width = 800, Height = 450, Left = 40, Top = 40, ShowActivated = false, ShowInTaskbar = false,
            Background = new LinearGradientBrush(Color.FromRgb(0xF2, 0x8C, 0x28), Color.FromRgb(0x20, 0x40, 0x90), 30),
            Content = new TextBlock { Text = "LIVE 0", FontSize = 72, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                                      HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        src.Show();
        var srcHwnd = new WindowInteropHelper(src).Handle;
        var tools = new MiniViews();
        var mini = tools.Show(srcHwnd, allowOwn: true);
        int tick = 0;
        var log = new List<string> { $"opened={mini != null} count={tools.Count} showing={tools.IsShowing(srcHwnd)}" };
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) =>
        {
            tick++;
            ((TextBlock)src.Content).Text = "LIVE " + tick; // the mini-view should follow along
            if (tick == 5 && mini != null)
            {
                Native.GetWindowRect(mini.Handle, out var r);
                log.Add($"mini rect {r}");
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                src.Close(); // closing the source should close the mini-view by itself
            }
            if (tick == 9)
            {
                t.Stop();
                log.Add($"after source closed: count={tools.Count}");
                tools.Dispose();
                System.IO.File.WriteAllLines(System.IO.Path.ChangeExtension(png, ".txt"), log);
                Application.Current.Shutdown();
            }
        };
        t.Start();
    }
}

/// <summary>One floating live copy of a window: a slim title bar with buttons, and the DWM thumbnail under it.</summary>
internal sealed class MiniViewWindow : Window
{
    const double Bar = 28;            // title bar height, DIPs
    const double Border = 1;          // hairline round the edge, DIPs
    const double Pad = 4;             // space between the picture and the window's edges, DIPs
    public IntPtr Source { get; }
    public IntPtr Handle { get; private set; }
    readonly int stackIndex;
    IntPtr thumb;
    readonly TextBlock title = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 4, 0) };
    readonly TextBlock message = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                                         HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(400) };
    bool wasMinimized;
    (int W, int H) lastSize = (16, 9);

    public MiniViewWindow(IntPtr source, int stackIndex)
    {
        Source = source;
        this.stackIndex = stackIndex;
        Title = "Knack mini-view";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Left = -32000; Top = -32000; Width = 480; Height = 300;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A));
        BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong");
        BorderThickness = new Thickness(Border);
        // Borderless but still resizable from every edge; DWM keeps the rounded corners and shadow on Windows 11.
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });

        var muted = (Brush)Application.Current.FindResource("Muted");
        title.Foreground = muted;
        message.Foreground = muted;
        var show = BarButton("↗", "Go to this window (or double-click the mini-view)");
        show.Click += (_, _) => GoToSource();
        var close = BarButton("✕", "Close the mini-view");
        close.Click += (_, _) => Close();
        var bar = new DockPanel { Height = Bar, Background = Brushes.Transparent, LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(show, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(show);
        bar.Children.Add(title);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Bar) });
        grid.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(message, 1);
        grid.Children.Add(bar);
        grid.Children.Add(message);
        Content = grid;
        ToolTip = null;

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { GoToSource(); return; }
            try { DragMove(); } catch { }
        };
        MouseWheel += (_, e) => { Zoom(e.Delta > 0 ? 1.1 : 1 / 1.1); e.Handled = true; };
        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            Native.UseDarkTitleBar(Handle);
            // A tool window: no Alt+Tab entry, and it never takes focus from what you're doing.
            long ex = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            if (DwmRegisterThumbnail(Handle, Source, out thumb) != 0) thumb = IntPtr.Zero;
        };
        watch.Tick += (_, _) => Watch();
        Closed += (_, _) =>
        {
            watch.Stop();
            if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb);
            thumb = IntPtr.Zero;
        };
    }

    Button BarButton(string text, string tip)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource("TinyButton"), Width = 22, Height = 22, FontSize = 11,
                             Margin = new Thickness(0, 0, 4, 0), ToolTip = tip, Focusable = false, BorderThickness = new Thickness(0),
                             Background = Brushes.Transparent };
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }

    double Scale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;

    /// <summary>The size of what the thumbnail shows: the source's client area (no title bar), in pixels.
    /// Minimized windows have none, so the last known size is kept.</summary>
    (int W, int H) SourceSize()
    {
        if (!Native.IsIconic(Source) && Native.GetClientRect(Source, out var r) && r.Width > 0 && r.Height > 0) lastSize = (r.Width, r.Height);
        return lastSize;
    }

    /// <summary>Show it at the bottom-right of the source's screen (stacked up for each extra mini-view), sized to its shape.</summary>
    public void ShowInCorner()
    {
        Show();
        var mon = Native.MonitorFromWindow(Source, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (!Native.GetMonitorInfo(mon, ref info)) return;
        var w = info.rcWork;
        // Move onto that screen first so WPF picks up its scaling, then size and place it in real pixels.
        Native.SetWindowPos(Handle, IntPtr.Zero, w.Left + 100, w.Top + 100, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        double s = Scale;
        var (sw, sh) = SourceSize();
        int width = (int)Math.Round(Math.Clamp(w.Width * 0.18, 360 * s, 560 * s));
        int height = (int)Math.Round((width - 2 * (Border + Pad) * s) * sh / sw + (Bar + Pad + 2 * Border) * s);
        height = Math.Min(height, w.Height / 2);
        int margin = (int)(24 * s);
        int x = w.Right - width - margin;
        int y = w.Bottom - height - margin - stackIndex * (int)(height + 12 * s);
        if (y < w.Top) y = w.Top + margin;
        Native.SetWindowPos(Handle, IntPtr.Zero, x, y, width, height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Watch();
        watch.Start();
    }

    /// <summary>Grow or shrink around its centre, keeping it on screen-ish.</summary>
    void Zoom(double factor)
    {
        Native.GetWindowRect(Handle, out var r);
        double s = Scale;
        int nw = (int)Math.Clamp(r.Width * factor, 200 * s, 2400 * s);
        int nh = (int)Math.Round(nw * (double)r.Height / r.Width);
        int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
        Native.SetWindowPos(Handle, IntPtr.Zero, cx - nw / 2, cy - nh / 2, nw, nh, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>Fit the thumbnail under the title bar, keeping the source's shape (black bars if the mini-view's shape differs).</summary>
    void Place()
    {
        if (thumb == IntPtr.Zero || Handle == IntPtr.Zero) return;
        double s = Scale;
        Native.GetClientRect(Handle, out var c);
        int left = (int)Math.Ceiling((Border + Pad) * s), top = (int)Math.Ceiling((Bar + Border) * s);
        int aw = c.Width - 2 * left, ah = c.Height - top - left;
        if (aw <= 0 || ah <= 0) return;
        var (sw, sh) = SourceSize();
        double k = Math.Min((double)aw / sw, (double)ah / sh);
        int dw = (int)(sw * k), dh = (int)(sh * k);
        int dx = left + (aw - dw) / 2, dy = top + (ah - dh) / 2;
        var p = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
            rcDestination = new Native.RECT(dx, dy, dx + dw, dy + dh),
            opacity = 255,
            fVisible = !wasMinimized,
            fSourceClientAreaOnly = true, // skip the source's own title bar: the mini-view has one
        };
        DwmUpdateThumbnailProperties(thumb, ref p);
    }

    void Watch()
    {
        if (!Native.IsWindow(Source)) { Close(); return; }
        var t = Native.TitleOf(Source);
        title.Text = t.Length > 0 ? t : "(untitled window)";
        bool min = Native.IsIconic(Source);
        message.Text = min ? "This window is minimized, so there's nothing to show.\nDouble-click to bring it back." : "";
        if (min != wasMinimized) wasMinimized = min;
        Place(); // also follows the source when it's resized
    }

    void GoToSource()
    {
        if (Native.IsWindow(Source)) WindowSearch.SwitchTo(Source);
    }

    // ---- DWM thumbnail API ----
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public Native.RECT rcDestination;
        public Native.RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)] struct PSIZE { public int cx, cy; }

    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out PSIZE size);
}
