using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace Knack.Tools;

/// <summary>
/// Media mini-player: the media shortcut (Ctrl+Win+Alt+M by default) shows a small card next to the mouse with
/// what's playing (any app in the Windows media flyout: Spotify, a browser tab, ...), play/pause, skip and the
/// system volume (slider, or scroll over the card). It never takes focus, so a game keeps the keyboard, and it hides
/// itself a few seconds after the mouse leaves it.
/// </summary>
internal sealed class MediaPlayer : IDisposable
{
    const int IdMedia = 1;
    readonly HwndSource hotkeys;
    GlobalSystemMediaTransportControlsSessionManager? manager;
    GlobalSystemMediaTransportControlsSession? session;
    MediaCard? card;

    public bool HotkeyProblem { get; private set; }

    public MediaPlayer()
    {
        var p = new HwndSourceParameters("KnackMedia") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
        hotkeys = new HwndSource(p);
        hotkeys.AddHook(WndProc);
        SettingsStore.Changed += Apply;
        Apply();
        _ = ConnectAsync();
    }

    void Apply()
    {
        Native.UnregisterHotKey(hotkeys.Handle, IdMedia);
        HotkeyProblem = false;
        var b = Shortcuts.Get("media");
        if (b.Key != 0 && !Shortcuts.Suspended)
            HotkeyProblem = !Native.RegisterHotKey(hotkeys.Handle, IdMedia, b.Mods | Native.MOD_NOREPEAT, b.Key);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == IdMedia) { handled = true; Toggle(); }
        return IntPtr.Zero;
    }

    async Task ConnectAsync()
    {
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.CurrentSessionChanged += (_, _) => Ui(Watch);
            Ui(Watch);
        }
        catch { manager = null; }
    }

    static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);

    void Watch()
    {
        var now = manager?.GetCurrentSession();
        if (now == session) return;
        if (session != null)
        {
            session.MediaPropertiesChanged -= OnChanged;
            session.PlaybackInfoChanged -= OnChanged;
        }
        session = now;
        if (session != null)
        {
            session.MediaPropertiesChanged += OnChanged;
            session.PlaybackInfoChanged += OnChanged;
        }
        _ = RefreshAsync();
    }

    void OnChanged(GlobalSystemMediaTransportControlsSession s, object e) => Ui(() => _ = RefreshAsync());

    /// <summary>What's playing now, for the card and for tests.</summary>
    public sealed record NowPlaying(string Title, string Artist, string App, bool Playing, bool CanPrev, bool CanNext, ImageSource? Art);

    public async Task<NowPlaying?> ReadAsync()
    {
        var s = session;
        if (s == null) return null;
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            var info = s.GetPlaybackInfo();
            ImageSource? art = null;
            if (props.Thumbnail != null)
            {
                try
                {
                    using var ras = await props.Thumbnail.OpenReadAsync();
                    using var src = ras.AsStreamForRead();
                    var mem = new MemoryStream();
                    await src.CopyToAsync(mem);
                    mem.Position = 0;
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.DecodePixelWidth = 128;
                    img.StreamSource = mem;
                    img.EndInit();
                    img.Freeze();
                    art = img;
                }
                catch { }
            }
            return new NowPlaying(props.Title ?? "", props.Artist ?? "", AppName(s.SourceAppUserModelId),
                info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                info.Controls.IsPreviousEnabled, info.Controls.IsNextEnabled, art);
        }
        catch { return null; }
    }

    static string AppName(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var name = id.Contains('!') ? id[(id.IndexOf('!') + 1)..] : id;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name switch
        {
            "chrome" => "Chrome", "msedge" => "Edge", "firefox" => "Firefox", "opera" => "Opera",
            "Spotify" or "spotify" => "Spotify", _ => name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : name,
        };
    }

    async Task RefreshAsync()
    {
        if (card is not { IsVisible: true }) return;
        card.Show(await ReadAsync(), Volume.Get());
    }

    public void Toggle()
    {
        if (card is { IsVisible: true }) { card.Hide(); return; }
        card ??= new MediaCard(this);
        card.ShowNearMouse();
        _ = RefreshAsync();
    }

    /// <summary>Forget where the bar was dragged; it opens at the bottom centre again.</summary>
    public void ResetSpot()
    {
        if (card != null) card.ResetSpot();
        else { SettingsStore.Current.MediaX = SettingsStore.Current.MediaY = null; SettingsStore.Save(); }
    }

    public async void PlayPause() { if (session != null) await session.TryTogglePlayPauseAsync(); }
    public async void Next() { if (session != null) await session.TrySkipNextAsync(); }
    public async void Previous() { if (session != null) await session.TrySkipPreviousAsync(); }

    /// <summary>
    /// Tests only (`--test-media &lt;folder&gt;`): reads what's playing and the volume (changes nothing), writes them to
    /// media.txt and renders the card to media.png without showing it on screen.
    /// </summary>
    internal static async void RunTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var m = new MediaPlayer();
        for (int i = 0; i < 30 && m.manager == null; i++) await Task.Delay(100);
        m.Watch();
        var now = await m.ReadAsync();
        int vol = Volume.Get();
        File.WriteAllText(Path.Combine(folder, "media.txt"),
            $"connected={m.manager != null} session={m.session?.SourceAppUserModelId ?? "(none)"}\n" +
            (now == null ? "nothing playing\n" : $"title={now.Title}\nartist={now.Artist}\napp={now.App}\nplaying={now.Playing} prev={now.CanPrev} next={now.CanNext} art={now.Art != null}\n") +
            $"volume={vol}\n");
        var card = new MediaCard(m);
        card.ShowForSnapshot(now, vol);
        var root = (FrameworkElement)card.Content;
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(Path.Combine(folder, "media.png"))) enc.Save(fs);
        m.Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        SettingsStore.Changed -= Apply;
        Native.UnregisterHotKey(hotkeys.Handle, IdMedia);
        hotkeys.Dispose();
        card?.Close();
    }
}

/// <summary>System (default speakers) volume through Core Audio.</summary>
internal static class Volume
{
    static IAudioEndpointVolume? Endpoint()
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var dev) != 0 || dev == null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) != 0) return null;
            return o as IAudioEndpointVolume;
        }
        catch { return null; }
    }

    /// <summary>0–100, or -1 if there's no audio device.</summary>
    public static int Get()
    {
        var ep = Endpoint();
        if (ep == null) return -1;
        ep.GetMasterVolumeLevelScalar(out float v);
        return (int)Math.Round(v * 100);
    }

    public static void Set(int percent)
    {
        var ep = Endpoint();
        if (ep == null) return;
        var ctx = Guid.Empty;
        ep.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref ctx);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    }
}

/// <summary>The card itself: art, title, artist, prev / play-pause / next, volume.</summary>
internal sealed class MediaCard : Window
{
    readonly MediaPlayer player;
    readonly Border art = new() { Width = 64, Height = 64, CornerRadius = new CornerRadius(8) };
    readonly TextBlock title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock artist = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button prev, play, next;
    readonly Slider volume = new() { Minimum = 0, Maximum = 100, Width = 150, VerticalAlignment = VerticalAlignment.Center, SmallChange = 2, LargeChange = 10 };
    readonly TextBlock volLabel = new() { Width = 38, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
    readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly FontFamily icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    bool settingVolume;

    public MediaCard(MediaPlayer player)
    {
        this.player = player;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = -32000; Top = -32000;
        Title = "Knack media";
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        var muted = (Brush)Application.Current.FindResource("Muted");
        artist.Foreground = muted;
        volLabel.Foreground = muted;
        art.Background = (Brush)Application.Current.FindResource("GlassStrong");

        prev = IconButton("", "Previous", player.Previous);
        play = IconButton("", "Play / pause", player.PlayPause);
        next = IconButton("", "Next", player.Next);
        play.Width = play.Height = 40;
        play.SetResourceReference(StyleProperty, "AccentButton");

        volume.ValueChanged += (_, e) =>
        {
            volLabel.Text = $"{(int)e.NewValue}%";
            if (!settingVolume) Volume.Set((int)e.NewValue);
        };
        var volIcon = new TextBlock { Text = "", FontFamily = icons, FontSize = 14, Foreground = muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Width = 240, Children = { title, artist } };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Children = { art, text } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { prev, play, next } };
        var vol = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { volIcon, volume, volLabel } };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { buttons, vol } };

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0A, 0x0A, 0x0A)),
            BorderBrush = (Brush)Application.Current.FindResource("HairlineStrong"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14),
            Child = new StackPanel { Children = { top, bottom } },
        };

        // Scroll anywhere on the card for volume.
        PreviewMouseWheel += (_, e) => { volume.Value = Math.Clamp(volume.Value + Math.Sign(e.Delta) * 2, 0, 100); e.Handled = true; };
        SizeChanged += (_, _) => { if (!HasSavedSpot) PlaceBottomCentre(); }; // stay centred if the content changes size
        // Drag it anywhere by its background, art or text (buttons and the slider keep their clicks); it stays there.
        // Double-click the background to send it back to the bottom centre.
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { ResetSpot(); e.Handled = true; return; }
            try { DragMove(); } catch (InvalidOperationException) { return; }
            var h = new WindowInteropHelper(this).Handle;
            Native.GetWindowRect(h, out var r);
            SettingsStore.Current.MediaX = r.Left;
            SettingsStore.Current.MediaY = r.Top;
            SettingsStore.Save();
        };
        MouseEnter += (_, _) => hideTimer.Stop();
        MouseLeave += (_, _) => hideTimer.Start();
        hideTimer.Tick += (_, _) => { hideTimer.Stop(); if (!IsMouseOver) Hide(); };

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        };
    }

    Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = icons, FontSize = 15 },
            Width = 36, Height = 36, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip, Focusable = false,
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Show it at the bottom centre of the screen the mouse is on, just above the taskbar.</summary>
    public void ShowNearMouse()
    {
        Native.GetCursorPos(out var p);
        screen = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
        Show();
        UpdateLayout();
        if (!PlaceAtSavedSpot()) PlaceBottomCentre();
        hideTimer.Start();
    }

    IntPtr screen;

    static bool HasSavedSpot => SettingsStore.Current.MediaX != null && SettingsStore.Current.MediaY != null;

    /// <summary>Back to the default spot: bottom centre of the mouse's screen.</summary>
    public void ResetSpot()
    {
        SettingsStore.Current.MediaX = SettingsStore.Current.MediaY = null;
        SettingsStore.Save();
        if (!IsVisible) return;
        Native.GetCursorPos(out var p);
        screen = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
        PlaceBottomCentre();
    }

    /// <summary>Put it where it was dragged to, if that spot is still on a screen (monitors can change).</summary>
    bool PlaceAtSavedSpot()
    {
        if (SettingsStore.Current is not { MediaX: int x, MediaY: int y }) return false;
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(hwnd, out var r);
        var centre = new Native.POINT { X = x + r.Width / 2, Y = y + r.Height / 2 };
        if (Native.MonitorFromPoint(centre, 0 /* MONITOR_DEFAULTTONULL */) == IntPtr.Zero) return false;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        return true;
    }

    void PlaceBottomCentre()
    {
        if (screen == IntPtr.Zero || !IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (!Native.GetMonitorInfo(screen, ref info)) return;
        Native.GetWindowRect(hwnd, out var r);
        var w = info.rcWork;
        int x = w.Left + (w.Width - r.Width) / 2;
        int y = w.Bottom - r.Height - 16;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void Show(MediaPlayer.NowPlaying? now, int vol)
    {
        bool any = now != null && (now.Title.Length > 0 || now.Artist.Length > 0);
        title.Text = any ? (now!.Title.Length > 0 ? now.Title : now.App) : "Nothing playing";
        artist.Text = any ? string.Join(" · ", new[] { now!.Artist, now.App }.Where(s => s.Length > 0)) : "Play something in any app to control it here";
        art.Child = now?.Art != null ? new Image { Source = now.Art, Stretch = Stretch.UniformToFill, Clip = new RectangleGeometry(new Rect(0, 0, 64, 64), 8, 8) }
                                     : new TextBlock { Text = "", FontFamily = icons, FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = artist.Foreground };
        ((TextBlock)play.Content).Text = now?.Playing == true ? "" : "";
        play.IsEnabled = now != null;
        prev.IsEnabled = now?.CanPrev == true;
        next.IsEnabled = now?.CanNext == true;
        settingVolume = true;
        volume.IsEnabled = vol >= 0;
        volume.Value = Math.Max(0, vol);
        volLabel.Text = vol >= 0 ? $"{vol}%" : "";
        settingVolume = false;
    }

    /// <summary>Snapshots only.</summary>
    internal void ShowForSnapshot(MediaPlayer.NowPlaying? now, int vol) => Show(now, vol);
}
