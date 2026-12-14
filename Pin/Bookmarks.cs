using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Knack.Tools;

/// <summary>
/// Palette bookmarks: a name plus a web address, folder or file. Type the name (or one of its extra words) in the
/// palette and Enter opens it: links in the default browser, folders in File Explorer, files in their usual app.
/// </summary>
internal static class Bookmarks
{
    public enum Kind { Link, Folder, File, Missing }

    /// <summary>Environment variables expanded and surrounding quotes removed (as Explorer's "Copy as path" adds them).</summary>
    static string Clean(string target) => Environment.ExpandEnvironmentVariables(target.Trim().Trim('"').Trim());

    static bool LooksLikePath(string t) =>
        t.StartsWith(@"\\") || (t.Length >= 2 && char.IsLetter(t[0]) && t[1] == ':') || t.StartsWith("~");

    /// <summary>A web address with its scheme: "jellyfin.local:8096" becomes "http://jellyfin.local:8096".</summary>
    public static string? AsUrl(string target)
    {
        var t = Clean(target);
        if (t.Length == 0 || LooksLikePath(t)) return null;
        if (Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "ftp" or "mailto" or "steam" or "spotify" or "discord")
            return t;
        if (t.Contains(' ') || !(t.Contains('.') || t.Contains(':') || t.StartsWith("localhost", StringComparison.OrdinalIgnoreCase))) return null;
        return Uri.TryCreate("http://" + t, UriKind.Absolute, out _) ? "http://" + t : null;
    }

    static string AsPath(string target)
    {
        var t = Clean(target);
        if (t.StartsWith("~")) t = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + t[1..];
        return t;
    }

    public static Kind KindOf(string target)
    {
        if (AsUrl(target) != null) return Kind.Link;
        var p = AsPath(target);
        try
        {
            if (Directory.Exists(p)) return Kind.Folder;
            if (File.Exists(p)) return Kind.File;
        }
        catch { }
        return Kind.Missing;
    }

    /// <summary>A short line for the palette and the Bookmarks page: "Website · jellyfin.local", "Folder · F:\Media".</summary>
    public static string Describe(string target)
    {
        var url = AsUrl(target);
        if (url != null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0)
                return "Link · " + url; // steam://, spotify:, mailto: and the like
            return "Website · " + u.Host + (u.IsDefaultPort ? "" : ":" + u.Port);
        }
        var p = AsPath(target);
        return KindOf(target) switch
        {
            Kind.Folder => "Folder · " + p,
            Kind.File => "File · " + p,
            _ => "Can't find " + p,
        };
    }

    /// <summary>A name for a new bookmark when none was typed: the site's host or the folder or file name.</summary>
    public static string SuggestName(string target)
    {
        var url = AsUrl(target);
        if (url != null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
            if (u.Scheme is not ("http" or "https") || u.Host.Length == 0) return char.ToUpper(u.Scheme[0]) + u.Scheme[1..];
            if (u.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6) return u.Host + (u.IsDefaultPort ? "" : ":" + u.Port);
            var host = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
            var first = host.Split('.')[0];
            return first.Length > 0 ? char.ToUpper(first[0]) + first[1..] : host;
        }
        var p = AsPath(target).TrimEnd('\\', '/');
        var name = Path.GetFileName(p);
        return name.Length > 0 ? name : p;
    }

    public static void Open(string target)
    {
        var url = AsUrl(target);
        var what = url ?? AsPath(target);
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); }
        catch { (System.Windows.Application.Current as App)?.Notify("Knack couldn't open that bookmark", what); }
    }

    /// <summary>One palette row per bookmark.</summary>
    public static IEnumerable<Palette.Item> Items() =>
        SettingsStore.Current.Bookmarks.Where(b => b.Target.Trim().Length > 0).Select(b =>
        {
            var bm = b;
            var kind = KindOf(bm.Target);
            var words = kind switch
            {
                Kind.Link => "bookmark website site link web page open",
                Kind.Folder => "bookmark folder directory explorer open",
                _ => "bookmark file document open",
            };
            return new Palette.Item(bm.Name.Trim().Length > 0 ? bm.Name.Trim() : SuggestName(bm.Target), Describe(bm.Target), "",
                () => Open(bm.Target), words + " " + bm.Tags);
        });
}
