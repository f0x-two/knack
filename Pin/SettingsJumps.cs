using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Knack.Tools;

/// <summary>
/// Settings jumps: type "bluetooth", "display", "default apps", "mic"… and Enter opens that exact page of Windows
/// Settings (or the classic tool: Device Manager, Disk Management, environment variables…).
/// </summary>
internal static class SettingsJumps
{
    sealed record Page(string Name, string Target, string Tags, string Args = "");

    const string Tool = "tool:";

    static readonly Page[] Pages =
    {
        // System
        new("Display settings", "ms-settings:display", "screen monitor resolution scale scaling size brightness refresh rate hz orientation"),
        new("Night light", "ms-settings:nightlight", "blue light warm evening screen"),
        new("HDR settings", "ms-settings:display-hdr", "hdr high dynamic range video"),
        new("Graphics settings", "ms-settings:display-advancedgraphics", "gpu graphics card per app high performance power saving hardware accelerated scheduling"),
        new("Sound settings", "ms-settings:sound", "audio speakers headphones output input microphone volume"),
        new("Sound devices", "ms-settings:sound-devices", "audio devices speakers headphones microphone disable"),
        new("Volume mixer", "ms-settings:apps-volume", "app volume per app sound levels"),
        new("Notifications settings", "ms-settings:notifications", "notification alerts banners toast"),
        new("Do not disturb", "ms-settings:quiethours", "focus assist quiet hours notifications silence"),
        new("Power & sleep settings", "ms-settings:powersleep", "power sleep screen timeout energy plan"),
        new("Battery settings", "ms-settings:batterysaver", "battery saver energy laptop usage"),
        new("Storage settings", "ms-settings:storagesense", "storage disk space drive storage sense cleanup free up"),
        new("Multitasking settings", "ms-settings:multitasking", "snap windows alt tab virtual desktops title bar shake"),
        new("Activation", "ms-settings:activation", "windows license product key activate"),
        new("Troubleshoot", "ms-settings:troubleshoot", "troubleshooters fix problems repair"),
        new("Recovery", "ms-settings:recovery", "reset this pc advanced startup go back reinstall"),
        new("Clipboard settings", "ms-settings:clipboard", "clipboard history copy paste sync"),
        new("Remote Desktop settings", "ms-settings:remotedesktop", "rdp remote desktop"),
        new("About this PC", "ms-settings:about", "pc name rename specs system info processor ram windows version edition device"),
        new("Nearby sharing", "ms-settings:crossdevice", "nearby sharing share files devices"),
        // Devices
        new("Bluetooth & devices", "ms-settings:bluetooth", "bluetooth pair devices headphones controller add device"),
        new("Printers & scanners", "ms-settings:printers", "printer scanner print"),
        new("Mouse settings", "ms-settings:mousetouchpad", "mouse speed pointer scroll buttons primary"),
        new("Touchpad settings", "ms-settings:devices-touchpad", "touchpad trackpad gestures"),
        new("Pen & Windows Ink", "ms-settings:pen", "pen stylus ink"),
        new("AutoPlay", "ms-settings:autoplay", "autoplay usb insert default"),
        new("USB settings", "ms-settings:usb", "usb notifications"),
        new("Phone link / mobile devices", "ms-settings:mobile-devices", "phone link android mobile"),
        new("Cameras", "ms-settings:camera", "webcam camera"),
        // Network
        new("Wi-Fi settings", "ms-settings:network-wifi", "wifi wireless network known networks"),
        new("Network & internet", "ms-settings:network-status", "network internet status connection ethernet"),
        new("Ethernet settings", "ms-settings:network-ethernet", "ethernet wired lan ip"),
        new("VPN settings", "ms-settings:network-vpn", "vpn"),
        new("Mobile hotspot", "ms-settings:network-mobilehotspot", "hotspot share internet tethering"),
        new("Airplane mode", "ms-settings:network-airplanemode", "airplane flight mode"),
        new("Proxy settings", "ms-settings:network-proxy", "proxy"),
        new("Advanced network settings", "ms-settings:network-advancedsettings", "network adapters reset dns"),
        // Personalisation
        new("Background (wallpaper)", "ms-settings:personalization-background", "wallpaper desktop background picture slideshow"),
        new("Colours / dark mode", "ms-settings:colors", "dark mode light mode theme accent color colour transparency"),
        new("Themes", "ms-settings:themes", "theme cursor icons desktop icons"),
        new("Lock screen settings", "ms-settings:lockscreen", "lock screen picture spotlight"),
        new("Start menu settings", "ms-settings:personalization-start", "start menu layout recommended folders"),
        new("Taskbar settings", "ms-settings:taskbar", "taskbar icons tray alignment hide widgets search"),
        new("Fonts", "ms-settings:fonts", "fonts install font"),
        // Apps
        new("Installed apps", "ms-settings:appsfeatures", "uninstall remove apps programs installed"),
        new("Default apps", "ms-settings:defaultapps", "default browser default app open with file types"),
        new("Startup apps (Windows Settings)", "ms-settings:startupapps", "startup boot apps"),
        new("Optional features", "ms-settings:optionalfeatures", "optional features add feature"),
        new("Video playback settings", "ms-settings:videoplayback", "video hdr playback"),
        // Accounts
        new("Your account info", "ms-settings:yourinfo", "account microsoft account picture"),
        new("Email & accounts", "ms-settings:emailandaccounts", "email accounts"),
        new("Sign-in options", "ms-settings:signinoptions", "pin password windows hello fingerprint face sign in"),
        new("Family & other users", "ms-settings:otherusers", "users family add user account"),
        new("Windows Backup", "ms-settings:backup", "backup onedrive sync"),
        // Time & language
        new("Date & time", "ms-settings:dateandtime", "date time clock timezone time zone sync"),
        new("Language & region", "ms-settings:regionlanguage", "language region keyboard layout format"),
        new("Typing settings", "ms-settings:typing", "typing autocorrect spelling touch keyboard"),
        new("Speech settings", "ms-settings:speech", "speech voice"),
        // Gaming
        new("Game Bar settings", "ms-settings:gaming-gamebar", "game bar xbox win g"),
        new("Captures settings", "ms-settings:gaming-gamedvr", "record clips captures game dvr"),
        new("Game Mode", "ms-settings:gaming-gamemode", "game mode gaming performance"),
        // Accessibility
        new("Text size", "ms-settings:easeofaccess-display", "text size bigger accessibility"),
        new("Mouse pointer & touch", "ms-settings:easeofaccess-mousepointer", "cursor size colour pointer"),
        new("Magnifier", "ms-settings:easeofaccess-magnifier", "zoom magnify accessibility"),
        new("Colour filters", "ms-settings:easeofaccess-colorfilter", "color blind filters grayscale"),
        new("Narrator", "ms-settings:easeofaccess-narrator", "screen reader narrator"),
        new("Keyboard accessibility", "ms-settings:easeofaccess-keyboard", "sticky keys filter keys on screen keyboard"),
        // Privacy
        new("Privacy & security", "ms-settings:privacy", "privacy permissions"),
        new("Microphone permissions", "ms-settings:privacy-microphone", "mic microphone privacy access apps"),
        new("Camera permissions", "ms-settings:privacy-webcam", "webcam camera privacy access apps"),
        new("Location settings", "ms-settings:privacy-location", "location gps"),
        new("Windows Security", "windowsdefender:", "antivirus defender virus firewall security scan"),
        new("Windows Update", "ms-settings:windowsupdate", "update updates patch check for updates"),
        new("Update history", "ms-settings:windowsupdate-history", "update history uninstall updates"),
        new("Windows Update advanced options", "ms-settings:windowsupdate-options", "active hours restart optional updates"),
        new("For developers", "ms-settings:developers", "developer mode sudo dev drive"),
        // Classic tools
        new("Device Manager", Tool + "devmgmt.msc", "drivers devices hardware"),
        new("Disk Management", Tool + "diskmgmt.msc", "partitions drives format volume disk"),
        new("Task Manager", Tool + "taskmgr", "processes performance task manager end task"),
        new("Control Panel", Tool + "control", "control panel classic"),
        new("Network connections", Tool + "ncpa.cpl", "network adapters ethernet wifi ipv4 dns"),
        new("Programs and Features", Tool + "appwiz.cpl", "uninstall programs classic"),
        new("Environment variables", Tool + "rundll32.exe", "path env environment variables system", "sysdm.cpl,EditEnvironmentVariables"),
        new("System properties (advanced)", Tool + "SystemPropertiesAdvanced.exe", "virtual memory page file performance options computer name"),
        new("Services", Tool + "services.msc", "services background"),
        new("Event Viewer", Tool + "eventvwr.msc", "events logs errors crash"),
        new("Registry Editor", Tool + "regedit.exe", "registry regedit"),
        new("Sound control panel", Tool + "mmsys.cpl", "playback recording devices classic sound"),
        new("Power options (classic)", Tool + "powercfg.cpl", "power plan high performance balanced"),
        new("Resource Monitor", Tool + "resmon.exe", "resources disk network cpu memory"),
        new("Disk Cleanup", Tool + "cleanmgr.exe", "clean temp files free space junk"),
        new("Credential Manager", Tool + "control.exe", "passwords credentials saved logins", "/name Microsoft.CredentialManager"),
        new("Task Scheduler", Tool + "taskschd.msc", "scheduled tasks"),
        new("Computer Management", Tool + "compmgmt.msc", "computer management users groups"),
        new("Reliability Monitor", Tool + "perfmon.exe", "reliability crashes history problems", "/rel"),
        new("System Information", Tool + "msinfo32.exe", "system info specs hardware bios"),
        new("DirectX Diagnostic Tool", Tool + "dxdiag.exe", "directx gpu graphics diagnostics"),
        new("Character Map", Tool + "charmap.exe", "characters symbols unicode"),
        new("Windows Tools", Tool + "control.exe", "admin tools administrative", "admintools"),
        new("Startup folder", Tool + "explorer.exe", "startup folder shell", "shell:startup"),
    };

    public static int Count => Pages.Length;

    public static IEnumerable<Palette.Item> Items() => Pages.Select(p =>
    {
        bool tool = p.Target.StartsWith(Tool);
        return new Palette.Item(p.Name, tool ? "Windows tool" : "Windows Settings", "", () => Open(p), "settings windows " + p.Tags,
            Id: "settings:" + p.Name);
    });

    static void Open(Page p)
    {
        try
        {
            var psi = p.Target.StartsWith(Tool)
                ? new ProcessStartInfo(p.Target[Tool.Length..], p.Args) { UseShellExecute = true }
                : new ProcessStartInfo(p.Target) { UseShellExecute = true };
            Process.Start(psi);
        }
        catch { Palette.Tell("Knack couldn't open that", p.Name); }
    }
}
