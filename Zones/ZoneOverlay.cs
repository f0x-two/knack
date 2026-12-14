using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Knack.Zones;

/// <summary>
/// A see-through window covering one screen that draws its zones while you drag.
///
/// Smoothness: the window is NOT a WPF "AllowsTransparency" layered window (those copy every frame back from the GPU,
/// which stutters on a 5120×1440 screen). Instead DWM's frame is extended over the whole window and WPF renders onto a
/// transparent background, so everything stays on the GPU. The zone grid is drawn once per show; only the small
/// highlight moves, and it glides to its target every display frame.
/// </summary>
internal sealed class ZoneOverlay : Window
{
    readonly Canvas root = new() { Opacity = 0 };
    readonly ZoneGrid grid = new();
    readonly Border hot;
    readonly Border hotGlow;

    public ScreenInfo Screen { get; private set; }

    // Highlight animation state, in window-local DIPs.
    Rect hotNow, hotGoal;
    double hotAlpha, hotAlphaGoal;
    bool hasGoal;
    TimeSpan lastFrame;
    bool rendering;
    public bool Showing { get; private set; }

    static readonly Color AccentColor = Color.FromRgb(0xF2, 0x8C, 0x28);

    public ZoneOverlay(ScreenInfo screen)
    {
        Screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;

        hotGlow = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Color.FromArgb(0x30, AccentColor.R, AccentColor.G, AccentColor.B)),
            IsHitTestVisible = false,
        };
        hot = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0x55, AccentColor.R, AccentColor.G, AccentColor.B)),
            BorderBrush = new SolidColorBrush(AccentColor),
            BorderThickness = new Thickness(3),
            IsHitTestVisible = false,
        };
        root.Children.Add(grid);
        root.Children.Add(hotGlow);
        root.Children.Add(hot);
        Content = root;
        SizeChanged += (_, _) => { grid.Width = ActualWidth; grid.Height = ActualHeight; };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

            // GPU transparency: transparent render target + DWM frame over the whole client area.
            var src = HwndSource.FromHwnd(hwnd);
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            src.AddHook(WndProc);
            var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(hwnd, ref m);
            int none = 1; // DWMSBT_NONE: no Mica/acrylic behind the overlay
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
            int square = 1; // DWMWCP_DONOTROUND
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref square, sizeof(int));
            int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
            Place();
        };
    }

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
        if (msg == WM_NCHITTEST) { handled = true; return new IntPtr(HTTRANSPARENT); }
        return IntPtr.Zero;
    }

    /// <summary>Create the window now so the first drag doesn't pay for it.</summary>
    public void WarmUp() => new WindowInteropHelper(this).EnsureHandle();

    public void ShowFor(ScreenInfo screen, List<Native.RECT> zones)
    {
        Screen = screen;
        grid.Set(screen, zones);
        hasGoal = false;
        hotAlpha = hotAlphaGoal = 0;
        ApplyHot();
        Showing = true;
        if (!IsVisible) Show();
        Place();
        Fade(1, 130);
        StartFrames();
    }

    public void FadeOut()
    {
        if (!Showing) return;
        Showing = false;
        Fade(0, 110, () => { if (!Showing) { Hide(); StopFrames(); } });
    }

    /// <summary>Point the highlight at a zone (physical pixels), or null for none. It glides there.</summary>
    public void Highlight(Native.RECT? target)
    {
        if (target is not { } t)
        {
            hotAlphaGoal = 0;
            return;
        }
        var goal = Local(t);
        if (!hasGoal || hotAlpha < 0.05) hotNow = goal; // appear in place, don't fly in from the last spot
        hotGoal = goal;
        hasGoal = true;
        hotAlphaGoal = 1;
    }

    Rect Local(Native.RECT r)
    {
        var w = Screen.Work;
        double sx = ActualWidth / Math.Max(1, w.Width), sy = ActualHeight / Math.Max(1, w.Height);
        return new Rect((r.Left - w.Left) * sx, (r.Top - w.Top) * sy, r.Width * sx, r.Height * sy);
    }

    void Fade(double to, int ms, Action? done = null)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (done != null) a.Completed += (_, _) => done();
        root.BeginAnimation(OpacityProperty, a, HandoffBehavior.SnapshotAndReplace);
    }

    void StartFrames()
    {
        if (rendering) return;
        rendering = true;
        lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    void StopFrames()
    {
        if (!rendering) return;
        rendering = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == lastFrame) return; // WPF can call twice per frame
        double dt = lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.05, (now - lastFrame).TotalSeconds);
        lastFrame = now;

        // Frame-rate independent ease toward the goal (about 90% of the way in 100 ms).
        double k = 1 - Math.Exp(-dt * 23);
        hotNow = new Rect(
            Lerp(hotNow.X, hotGoal.X, k), Lerp(hotNow.Y, hotGoal.Y, k),
            Lerp(hotNow.Width, hotGoal.Width, k), Lerp(hotNow.Height, hotGoal.Height, k));
        hotAlpha = Lerp(hotAlpha, hotAlphaGoal, 1 - Math.Exp(-dt * 28));
        ApplyHot();
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    void ApplyHot()
    {
        var r = hotNow;
        if (r.Width > 3 && r.Height > 3) r.Inflate(-1.5, -1.5);
        r.Width = Math.Max(1, r.Width); r.Height = Math.Max(1, r.Height);
        Canvas.SetLeft(hot, r.X); Canvas.SetTop(hot, r.Y);
        hot.Width = r.Width; hot.Height = r.Height;
        hot.Opacity = hotAlpha;
        var g = r; g.Inflate(6, 6);
        Canvas.SetLeft(hotGlow, g.X); Canvas.SetTop(hotGlow, g.Y);
        hotGlow.Width = g.Width; hotGlow.Height = g.Height;
        hotGlow.Opacity = hotAlpha;
    }

    /// <summary>
    /// Size the window to the screen's work area. Only shows it while the overlay is meant to be on screen: the
    /// warm-up at start also lands here, and showing the window then left an invisible, click-swallowing window over
    /// the whole screen (WS_EX_TRANSPARENT alone doesn't pass clicks through a non-layered window).
    /// </summary>
    void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var w = Screen.Work;
        uint flags = Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        if (Showing) flags |= Native.SWP_SHOWWINDOW;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, w.Left, w.Top, w.Width, w.Height, flags);
    }
}

/// <summary>The static part of the overlay: dimmed screen, zone outlines and numbers. Redrawn only when zones change.</summary>
internal sealed class ZoneGrid : FrameworkElement
{
    ScreenInfo? screen;
    List<Native.RECT> zones = new();

    static readonly Brush Scrim = Freeze(new SolidColorBrush(Color.FromArgb(0x59, 0, 0, 0)));
    static readonly Brush ZoneFill = Freeze(new SolidColorBrush(Color.FromArgb(0x40, 0x14, 0x14, 0x14)));
    static readonly Pen ZonePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), 1.5));
    static readonly Brush Label = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)));
    static readonly Brush HotFill = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xF2, 0x8C, 0x28)));
    static readonly Pen HotPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xF2, 0x8C, 0x28)), 3));
    static readonly Typeface Face = new(new FontFamily("Inter Variable, Inter, Segoe UI Variable Display, Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public ZoneGrid() { IsHitTestVisible = false; }

    /// <summary>Only used by snapshots: draw a lit zone into the grid itself.</summary>
    public Native.RECT? StaticHighlight { get; set; }

    public void Set(ScreenInfo s, List<Native.RECT> z)
    {
        bool same = screen != null && screen.Work.Equals(s.Work) && zones.Count == z.Count && Same(zones, z);
        screen = s; zones = z;
        if (!same) InvalidateVisual();
    }

    static bool Same(List<Native.RECT> a, List<Native.RECT> b)
    {
        for (int i = 0; i < a.Count; i++) if (!a[i].Equals(b[i])) return false;
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (screen == null || ActualWidth <= 0) return;
        var w = screen.Work;
        double sx = ActualWidth / Math.Max(1, w.Width), sy = ActualHeight / Math.Max(1, w.Height);
        Rect Local(Native.RECT z) => new((z.Left - w.Left) * sx, (z.Top - w.Top) * sy, z.Width * sx, z.Height * sy);

        dc.DrawRectangle(Scrim, null, new Rect(0, 0, ActualWidth, ActualHeight));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < zones.Count; i++)
        {
            var r = Local(zones[i]);
            dc.DrawRoundedRectangle(ZoneFill, ZonePen, r, 12, 12);
            var text = new FormattedText((i + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Face, Math.Clamp(r.Height / 8, 28, 72), Label, dpi);
            dc.DrawText(text, new Point(r.Left + (r.Width - text.Width) / 2, r.Top + (r.Height - text.Height) / 2));
        }
        if (StaticHighlight is { } t)
        {
            var r = Local(t);
            r.Inflate(-1.5, -1.5);
            dc.DrawRoundedRectangle(HotFill, HotPen, r, 12, 12);
        }
    }
}
