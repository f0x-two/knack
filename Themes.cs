using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Knack.Tools;
using Microsoft.Win32;

namespace Knack;

/// <summary>
/// Knack's looks: a theme (the background and text colours) and an accent colour. Applying one swaps the brushes in
/// the app's resources (Bg, Glass, Fg, Accent…). XAML uses them as DynamicResource, so open windows change at once;
/// windows built in code read them when they open (the palette also re-colours itself, see PaletteWindow).
/// </summary>
public static class Themes
{
    public sealed record Look(string Id, string Name, string Hint, bool Light, Color Bg, Color Panel, Color Fg, Color Muted);
    public sealed record Tint(string Id, string Name, Color Color);

    public static readonly Look[] Looks =
    {
        new("black", "Black", "Pure black, the classic Knack look", false, C(0x000000), C(0x0A0A0A), C(0xF2F2F2), C(0x8C8C8C)),
        new("graphite", "Graphite", "Soft dark grey, easier on the eyes", false, C(0x1C1C1E), C(0x242427), C(0xF2F2F2), C(0x9A9AA0)),
        new("midnight", "Midnight", "Deep navy blue", false, C(0x0B1220), C(0x111A2E), C(0xEEF2F8), C(0x8A96AD)),
        new("forest", "Forest", "Dark green", false, C(0x0C1612), C(0x12201A), C(0xEEF5F0), C(0x8AA396)),
        new("light", "Light", "White and bright, for daytime", true, C(0xF4F4F2), C(0xFFFFFF), C(0x161616), C(0x6B6B6B)),
        new("system", "Match Windows", "Black or Light, whichever Windows uses", false, default, default, default, default),
    };

    public static readonly Tint[] Tints =
    {
        new("orange", "Orange", C(0xF28C28)),
        new("blue", "Blue", C(0x4C9AFF)),
        new("teal", "Teal", C(0x2EC4B6)),
        new("purple", "Purple", C(0xA77BF3)),
        new("pink", "Pink", C(0xF25C9A)),
        new("green", "Green", C(0x3ECF8E)),
        new("yellow", "Yellow", C(0xE8C547)),
        new("red", "Red", C(0xE5484D)),
        new("windows", "Windows", default),
    };

    static Color C(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>The look in use now ("Match Windows" already turned into Black or Light).</summary>
    public static Look Current { get; private set; } = Looks[0];
    public static Color AccentColor { get; private set; } = Tints[0].Color;
    public static bool IsLight => Current.Light;
    public static event Action? Changed;

    public static Look LookFor(string? id)
    {
        if (id == "system") return WindowsUsesLight() ? Looks.First(l => l.Id == "light") : Looks[0];
        return Looks.FirstOrDefault(l => l.Id == id) ?? Looks[0];
    }

    public static Color TintFor(string? id)
    {
        if (id == "windows") return WindowsAccent() ?? Tints[0].Color;
        return (Tints.FirstOrDefault(t => t.Id == id) ?? Tints[0]).Color;
    }

    static bool WindowsUsesLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    static Color? WindowsAccent()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int abgr)
                return Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
        }
        catch { }
        return null;
    }

    static bool watching;

    /// <summary>Use the saved theme and accent. Call once at start (before any window) and after a change.</summary>
    public static void Apply()
    {
        var s = SettingsStore.Current;
        Current = LookFor(s.Theme);
        AccentColor = TintFor(s.Accent);
        var res = Application.Current?.Resources;
        if (res != null)
        {
            Color ink = Current.Light ? Colors.Black : Colors.White;
            Set(res, "Bg", Current.Bg);
            Set(res, "Panel", Current.Panel);
            Set(res, "Glass", WithAlpha(ink, Current.Light ? (byte)0x08 : (byte)0x0B));
            Set(res, "GlassHover", WithAlpha(ink, Current.Light ? (byte)0x0F : (byte)0x14));
            Set(res, "GlassStrong", WithAlpha(ink, Current.Light ? (byte)0x17 : (byte)0x1F));
            Set(res, "Hairline", WithAlpha(ink, Current.Light ? (byte)0x1A : (byte)0x14));
            Set(res, "HairlineStrong", WithAlpha(ink, Current.Light ? (byte)0x2B : (byte)0x26));
            Set(res, "Fg", Current.Fg);
            Set(res, "Muted", Current.Muted);
            Set(res, "Knob", Current.Light ? C(0x8C8C8C) : C(0xBFBFBF));
            Set(res, "Accent", AccentColor);
            Set(res, "AccentSoft", WithAlpha(AccentColor, Current.Light ? (byte)0x33 : (byte)0x29));
            Set(res, "AccentFg", OnAccent(AccentColor));
            Set(res, "Green", Current.Light ? C(0x1F9D63) : C(0x3ECF8E));
        }
        if (!watching && (s.Theme == "system" || s.Accent == "windows"))
        {
            watching = true; // follow Windows when it switches light/dark or accent
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        var st = SettingsStore.Current;
                        if ((st.Theme == "system" && LookFor("system") != Current) || (st.Accent == "windows" && TintFor("windows") != AccentColor)) Apply();
                    });
            };
        }
        Changed?.Invoke();
    }

    /// <summary>Pick and save a theme or accent (null keeps that part).</summary>
    public static void Pick(string? theme = null, string? accent = null)
    {
        var s = SettingsStore.Current;
        if (theme != null) s.Theme = theme;
        if (accent != null) s.Accent = accent;
        Apply();
        SettingsStore.Save();
    }

    static void Set(ResourceDictionary res, string key, Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        res[key] = b;
    }

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>Black or white, whichever reads better on the colour.</summary>
    public static Color OnAccent(Color c)
    {
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        double l = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        return (l + 0.05) / 0.05 >= 1.05 / (l + 0.05) ? Colors.Black : Colors.White;
    }

    // ---- brushes for windows built in code ----

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    /// <summary>The background of floating panels (palette, music bar, force quit…), a little see-through.</summary>
    public static Brush PanelBrush(byte alpha = 0xF2) => Frozen(WithAlpha(Current.Panel, alpha));
    /// <summary>Text colour, or a see-through tint of it for lines and tracks.</summary>
    public static Brush Ink(byte alpha = 0xFF) => Frozen(alpha == 0xFF ? Current.Fg : WithAlpha(Current.Light ? Colors.Black : Colors.White, alpha));
    public static Brush Accent(byte alpha = 0xFF) => Frozen(WithAlpha(AccentColor, alpha));
    public static Brush BgBrush => Frozen(Current.Bg);

    /// <summary>The title bar of a normal window: dark or light to match, in the theme's background colour.</summary>
    public static void TitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int dark = Current.Light ? 0 : 1;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var bg = Current.Bg;
        int caption = bg.R | (bg.G << 8) | (bg.B << 16); // COLORREF 0x00BBGGRR
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        var line = Current.Light ? C(0xDDDDDD) : C(0x141414);
        int border = line.R | (line.G << 8) | (line.B << 16);
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }

    // ---- palette: "theme" ----

    internal static readonly Palette.Source Source = new(t => Palette.After(t, "theme") ?? Palette.After(t, "accent"), _ => "Themes…",
        (q, push, _) => push(Rows()));

    internal static List<Palette.Item> Rows()
    {
        var s = SettingsStore.Current;
        var rows = new List<Palette.Item> { Palette.Info("Theme · " + (LookFor(s.Theme) is var l && s.Theme == "system" ? $"Match Windows ({l.Name})" : l.Name) + " with " + TintName(s.Accent),
            "Enter picks one · the palette stays open so you can try a few") };
        foreach (var look in Looks)
        {
            var id = look.Id;
            bool on = (s.Theme ?? "black") == id;
            var shown = id == "system" ? LookFor("system") : look;
            rows.Add(new Palette.Item((on ? "✓ " : "") + "Theme: " + look.Name, look.Hint, "", () => Pick(theme: id), "theme look dark light mode colour color " + id,
                Id: Palette.NoPin, Stay: true, Extra: () => Swatch(shown.Bg, shown.Fg, AccentColor)));
        }
        foreach (var tint in Tints)
        {
            var id = tint.Id;
            bool on = (s.Accent ?? "orange") == id;
            var c = TintFor(id);
            rows.Add(new Palette.Item((on ? "✓ " : "") + "Accent: " + tint.Name, id == "windows" ? "The accent colour picked in Windows' settings" : "Highlights, switches and buttons", "",
                () => Pick(accent: id), "accent colour color highlight " + id, Id: Palette.NoPin, Stay: true, Extra: () => Swatch(Current.Bg, Current.Fg, c)));
        }
        return rows;
    }

    static string TintName(string? id) => (Tints.FirstOrDefault(t => t.Id == id) ?? Tints[0]).Name.ToLowerInvariant() + " accent";

    /// <summary>A little preview: the background with a line of text and an accent pill.</summary>
    internal static FrameworkElement Swatch(Color bg, Color fg, Color accent)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 1) };
        p.Children.Add(new Border
        {
            Width = 120, Height = 22, CornerRadius = new CornerRadius(6), Background = Frozen(bg), BorderBrush = Ink(0x30), BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                Children =
                {
                    new Rectangle { Width = 40, Height = 4, RadiusX = 2, RadiusY = 2, Fill = Frozen(fg), VerticalAlignment = VerticalAlignment.Center },
                    new Border { Width = 36, Height = 10, CornerRadius = new CornerRadius(5), Background = Frozen(accent), Margin = new Thickness(10, 0, 0, 0) },
                },
            },
        });
        return p;
    }
}
