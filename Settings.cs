using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Knack.Zones;
using Microsoft.Win32;

namespace Knack;

public enum ZoneActivation { HoldShift, Always }

public sealed class AppSettings
{
    public List<ZoneLayout> Layouts { get; set; } = ZoneLayout.Presets();
    /// <summary>Screen device name (\\.\DISPLAY1) → layout name.</summary>
    public Dictionary<string, string> ScreenLayouts { get; set; } = new();
    public int Gap { get; set; } = 8;
    public ZoneActivation Activation { get; set; } = ZoneActivation.HoldShift;
    public bool HotkeysEnabled { get; set; } = true;
    public bool SnappingPaused { get; set; }
    public bool TrayHintShown { get; set; }
    public bool AutoUpdate { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    public bool AppHomesEnabled { get; set; } = true;
    public List<AppHome> AppHomes { get; set; } = new();
    public bool PinEnabled { get; set; } = true;
    /// <summary>Shortcut id → keys, only for the ones the user changed (see <see cref="Knack.Shortcuts"/>).</summary>
    public Dictionary<string, KeyBinding> Shortcuts { get; set; } = new();
    public List<Scene> Scenes { get; set; } = new();
    /// <summary>App names (exe without .exe) a scene never closes, even with "close other apps" on.</summary>
    public List<string> KeepOpen { get; set; } = new() { "WindowsTerminal" };
    /// <summary>How dark Spotlight makes everything but the active window, in percent.</summary>
    public int SpotlightDim { get; set; } = 60;
    /// <summary>Where the music bar was dragged to (screen pixels, top-left). Null = bottom centre of the mouse's screen.</summary>
    public int? MediaX { get; set; }
    public int? MediaY { get; set; }
    /// <summary>Palette web search engine: google, bing, duckduckgo or brave.</summary>
    public string SearchEngine { get; set; } = "google";
    /// <summary>Palette bookmarks: websites, folders and files the user can find by name.</summary>
    public List<Bookmark> Bookmarks { get; set; } = new();
    /// <summary>Tapping the Windows key on its own opens the palette instead of Start.</summary>
    public bool WinKeyOpensPalette { get; set; }
    /// <summary>Show the guide of everything you can type beside the palette (Ctrl+H in the palette toggles it).</summary>
    public bool PaletteGuide { get; set; } = true;
    /// <summary>The weekly quiet health check that speaks up only when something needs fixing.</summary>
    public bool HealthNudge { get; set; } = true;
    public DateTime? LastHealthNudge { get; set; }
    /// <summary>Palette rows pinned to the top, in order.</summary>
    public List<Favourite> Favourites { get; set; } = new();
    /// <summary>Boost switched the power plan from this one; turning Boost off goes back to it.</summary>
    public Guid? BoostPreviousPlan { get; set; }
    /// <summary>Theme id from <see cref="Themes.Looks"/> (black, graphite, midnight, forest, light, system).</summary>
    public string Theme { get; set; } = "black";
    /// <summary>Accent id from <see cref="Themes.Tints"/> (orange, blue… or windows).</summary>
    public string Accent { get; set; } = "orange";
}

/// <summary>A pinned palette row. Key matches the row; files and emoji also keep what's needed to show them again.</summary>
public sealed class Favourite
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"" for rows that are always in the palette; "file" (Value = path) or "emoji" (Value = the text).</summary>
    public string Kind { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>A palette bookmark. Target is a web address, a folder or a file.</summary>
public sealed class Bookmark
{
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    /// <summary>Extra words the palette search matches (e.g. "movies tv" for a media server).</summary>
    public string Tags { get; set; } = "";
}

/// <summary>A saved screen setup: apps and the zones they go in, started and snapped with one shortcut.</summary>
public sealed class Scene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Scene";
    public List<AppHome> Apps { get; set; } = new();
    /// <summary>Running the scene asks every other app window to close (the normal way, so unsaved work still asks).</summary>
    public bool CloseOthers { get; set; }
}

/// <summary>An app's home: the zone (or stretch of zones) its windows go to when they open.</summary>
public sealed class AppHome
{
    /// <summary>Process name without .exe, e.g. "Discord". Matched case-insensitively.</summary>
    public string App { get; set; } = "";
    public string Name { get; set; } = "";
    public string Screen { get; set; } = "";
    public int ScreenIndex { get; set; } = 1;
    public int Zone { get; set; }
    public int ZoneTo { get; set; }
    /// <summary>Scenes only: the exe to start when the app isn't running.</summary>
    public string? ExePath { get; set; }
}

/// <summary>Loads and saves settings as JSON in %APPDATA%\Knack.</summary>
public static class SettingsStore
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Knack");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static AppSettings Current { get; private set; } = new();
    public static event Action? Changed;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch { Current = new AppSettings(); }
        if (Current.Layouts.Count == 0) Current.Layouts = ZoneLayout.Presets();
        Themes.Apply();
    }

    /// <summary>Snapshots for the website: fresh default settings in memory (never saved), so no personal apps show.</summary>
    public static void UseDemoDefaults() { Demo = true; Current = new AppSettings(); Themes.Apply(); }
    /// <summary>Demo snapshots: no real settings, and nothing from this PC (open windows, installed apps) on screen.</summary>
    public static bool Demo { get; private set; }

    /// <summary>Tell the tools to re-read settings without writing the file.</summary>
    public static void Notify() => Changed?.Invoke();

    public static void Save()
    {
        if (Demo) { Changed?.Invoke(); return; } // demo snapshots never touch the real settings file
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, Json));
        }
        catch { /* settings are best effort */ }
        Changed?.Invoke();
    }

    /// <summary>The layout for a screen: the one picked for it, else a sensible default by shape.</summary>
    public static ZoneLayout LayoutFor(ScreenInfo screen)
    {
        var s = Current;
        if (s.ScreenLayouts.TryGetValue(screen.Device, out var name))
        {
            var picked = s.Layouts.FirstOrDefault(l => l.Name == name);
            if (picked != null) return picked;
        }
        string fallback = screen.AspectRatio >= 2.2 ? "Center focus" : "Halves";
        return s.Layouts.FirstOrDefault(l => l.Name == fallback) ?? s.Layouts[0];
    }

    // ---- Start with Windows (per user, no admin) ----
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Knack") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Knack", $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue("Knack", false);
        }
    }
}
