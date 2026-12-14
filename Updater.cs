using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Knack;

/// <summary>
/// Keeps Knack up to date from GitHub Releases. Every release carries Knack.exe and latest.json
/// ({"version":"0.2.0","url":"…/Knack.exe","sha256":"…","notes":"…"}). Knack checks shortly after start and every few
/// hours, downloads a newer exe, checks its SHA-256, then swaps it in and restarts quietly in the tray.
/// A running exe can't be overwritten on Windows, but it can be renamed: Knack.exe → Knack.exe.old, new file in place.
/// </summary>
public static class Updater
{
    public const string Repo = "f0x-two/knack";
    /// <summary>The KNACK_UPDATE_FEED environment variable overrides this, for testing against a local server.</summary>
    public static string FeedUrl => Environment.GetEnvironmentVariable("KNACK_UPDATE_FEED")
        ?? $"https://github.com/{Repo}/releases/latest/download/latest.json";

    public static Version Current { get; } = Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 1, 0));

    /// <summary>What to show in Settings.</summary>
    public static string Status { get; private set; } = "Not checked yet";
    public static string? ReadyVersion { get; private set; }
    public static event Action? StatusChanged;

    static string? readyPath;
    static bool busy;
    static DispatcherTimer? timer;

    static string UpdateFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Knack", "updates");

    public static void Start()
    {
        CleanUpOld();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += async (_, _) =>
        {
            timer.Interval = TimeSpan.FromHours(3);
            if (SettingsStore.Current.AutoUpdate) await CheckAsync(manual: false);
        };
        timer.Start();
    }

    public static async Task CheckAsync(bool manual)
    {
        if (busy) return;
        if (readyPath != null) { TryApply(manual); return; }
        busy = true;
        try
        {
            Set("Checking for updates…");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Knack/{Current}");
            var json = await http.GetStringAsync(FeedUrl);
            var feed = JsonSerializer.Deserialize<Feed>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (feed?.Version == null || feed.Url == null || feed.Sha256 == null) { Set("Update info was unreadable"); return; }

            var latest = Normalize(Version.Parse(feed.Version));
            SettingsStore.Current.LastUpdateCheck = DateTime.Now;
            SettingsStore.Save();
            if (latest <= Current) { Set($"Up to date (checked {DateTime.Now:t})"); return; }

            Set($"Downloading {latest}…");
            Directory.CreateDirectory(UpdateFolder);
            var target = Path.Combine(UpdateFolder, $"Knack-{latest}.exe");
            if (!File.Exists(target) || !HashMatches(target, feed.Sha256))
            {
                var partial = target + ".partial";
                await using (var src = await http.GetStreamAsync(feed.Url))
                await using (var dst = File.Create(partial))
                    await src.CopyToAsync(dst);
                if (!HashMatches(partial, feed.Sha256))
                {
                    File.Delete(partial);
                    Set("Download didn't match its checksum; will try again later");
                    return;
                }
                File.Move(partial, target, overwrite: true);
            }
            readyPath = target;
            ReadyVersion = latest.ToString(3);
            Set($"Version {ReadyVersion} is ready");
            TryApply(manual);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Set("No releases published yet");
        }
        catch (Exception ex)
        {
            Set("Couldn't check for updates: " + ex.Message);
        }
        finally { busy = false; }
    }

    /// <summary>
    /// "Update now" (palette, tray, Settings): check, download and install the latest version straight away, with a
    /// notification so it's clear something happened. If it installs, Knack restarts and says so itself.
    /// </summary>
    public static async Task UpdateNowAsync()
    {
        var app = (App)Application.Current;
        if (busy) { app.Notify("Knack is already updating", Status); return; }
        app.Notify("Updating Knack", $"Checking for a version newer than {Current.ToString(3)}…");
        await CheckAsync(manual: true);
        // Still here means nothing was installed: say why (up to date, offline, …).
        app.Notify(Status.StartsWith("Up to date") ? $"Knack {Current.ToString(3)} is the latest" : "Knack didn't update", Status);
    }

    /// <summary>Install now if Knack isn't in use (window closed, no drag), or when asked to.</summary>
    public static void TryApply(bool force)
    {
        if (readyPath == null) return;
        var app = (App)Application.Current;
        if (!force && (app.WindowOpen || App.Engine?.Dragging == true))
        {
            Set($"Version {ReadyVersion} is ready; it installs when you close this window");
            return;
        }
        Apply();
    }

    /// <summary>Called when the main window is hidden, so a waiting update goes in then.</summary>
    public static void OnWindowClosed()
    {
        if (readyPath != null) Application.Current.Dispatcher.BeginInvoke(() => TryApply(false), DispatcherPriority.Background);
    }

    static void Apply()
    {
        var exe = Environment.ProcessPath;
        if (exe == null || readyPath == null) return;
        var old = exe + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Copy(readyPath, exe); }
            catch { File.Move(old, exe); throw; }
        }
        catch (Exception ex)
        {
            Set($"Couldn't install {ReadyVersion}: {ex.Message}");
            return;
        }
        var app = (App)Application.Current;
        // If the Knack window is open (say, Update now in Settings), the new version reopens it; otherwise it comes
        // back quietly in the tray. Either way it says so with a notification.
        var show = app.WindowOpen ? "--open-settings" : "--tray";
        app.ReleaseSingleInstance();
        Process.Start(new ProcessStartInfo(exe, $"{show} --updated {Current.ToString(3)}") { UseShellExecute = false });
        app.Quit();
    }

    /// <summary>Remove the previous exe and downloaded files once the new version is running.</summary>
    static void CleanUpOld()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        Task.Run(async () =>
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (File.Exists(exe + ".old")) File.Delete(exe + ".old");
                    // Anything left in the updates folder is either this version (installed) or a stale download.
                    if (Directory.Exists(UpdateFolder))
                        foreach (var f in Directory.GetFiles(UpdateFolder)) File.Delete(f);
                    return;
                }
                catch { await Task.Delay(500); }
            }
        });
    }

    static bool HashMatches(string path, string sha256)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).Equals(sha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static void Set(string s)
    {
        Status = s;
        StatusChanged?.Invoke();
    }

    sealed class Feed
    {
        public string? Version { get; set; }
        public string? Url { get; set; }
        public string? Sha256 { get; set; }
        public string? Notes { get; set; }
    }
}
