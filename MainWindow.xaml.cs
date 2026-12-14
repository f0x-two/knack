using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Knack.Zones;

namespace Knack;

public partial class MainWindow : Window
{
    string? screenDevice;
    bool loading;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Themes.TitleBar(new WindowInteropHelper(this).Handle);
        Action retheme = () => { Themes.TitleBar(new WindowInteropHelper(this).Handle); if (IsLoaded) Refresh(); };
        Themes.Changed += retheme;
        Closed += (_, _) => Themes.Changed -= retheme;
        Editor.LayoutChanged += () => { SettingsStore.Save(); BuildLayoutList(); };
        VersionText.Text = "Version " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");
        Activated += (_, _) => Refresh();
        Updater.StatusChanged += () => Dispatcher.BeginInvoke(ShowUpdateStatus);
        if (App.Pin != null) App.Pin.Changed += () => Dispatcher.BeginInvoke(BuildPinList);
        if (App.Mini != null) App.Mini.Changed += () => Dispatcher.BeginInvoke(ShowMini);
        if (App.Spot != null) App.Spot.Changed += () => Dispatcher.BeginInvoke(() => SpotOn.IsChecked = App.Spot.On);
        PreviewKeyDown += Capture_KeyDown;
        Deactivated += (_, _) => EndCapture();
        SwitchLabel(SnapOn, "Snapping");
        SwitchLabel(HomesOn, "App homes");
        SwitchLabel(PinOn, "Pin & fade");
        SwitchLabel(SpotOn, "Spotlight");
        Refresh();
    }

    /// <summary>A switch's label says what state it's in ("Spotlight off"), not always "on".</summary>
    static void SwitchLabel(CheckBox cb, string name)
    {
        void Set() => cb.Content = $"{name} {(cb.IsChecked == true ? "on" : "off")}";
        cb.Checked += (_, _) => Set();
        cb.Unchecked += (_, _) => Set();
        Set();
    }

    /// <summary>"Press Ctrl + Win + Alt + P", or a pointer to the palette when that shortcut is turned off.</summary>
    static string PressOrPalette(string id)
    {
        var b = Shortcuts.Get(id);
        return b.Key == 0 ? "Use the quick palette" : $"Press {Shortcuts.Label(b)}";
    }

    void ShowUpdateStatus()
    {
        UpdateStatus.Text = $"Version {Updater.Current.ToString(3)} · {Updater.Status}";
        InstallUpdateButton.Visibility = Updater.ReadyVersion != null ? Visibility.Visible : Visibility.Collapsed;
        if (Updater.ReadyVersion != null) InstallUpdateButton.Content = $"Install {Updater.ReadyVersion}";
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await Updater.UpdateNowAsync();

    void InstallUpdate_Click(object sender, RoutedEventArgs e) => Updater.TryApply(force: true);

    void WinKey_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.WinKeyOpensPalette = WinKeyOn.IsChecked == true;
        SettingsStore.Save();
    }

    void Engine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) { SettingsStore.Current.SearchEngine = id; SettingsStore.Save(); }
    }

    /// <summary>Settings → Look: a pill per theme and a round swatch per accent colour. Picking one changes Knack at once.</summary>
    void BuildThemePicker()
    {
        var s = SettingsStore.Current;
        ThemeChoices.Children.Clear();
        foreach (var look in Themes.Looks)
        {
            var id = look.Id;
            var shown = id == "system" ? Themes.LookFor("system") : look;
            var dot = new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(shown.Bg), BorderBrush = Themes.Ink(0x55), BorderThickness = new Thickness(1),
            };
            var rb = new RadioButton
            {
                GroupName = "theme", Style = (Style)FindResource("Segment"), Margin = new Thickness(0, 0, 8, 8), ToolTip = look.Hint,
                IsChecked = (s.Theme ?? "black") == id,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, new TextBlock { Text = look.Name, VerticalAlignment = VerticalAlignment.Center } } },
            };
            rb.Click += (_, _) => { if (!loading) Themes.Pick(theme: id); };
            ThemeChoices.Children.Add(rb);
        }
        AccentChoices.Children.Clear();
        foreach (var tint in Themes.Tints)
        {
            var id = tint.Id;
            bool on = (s.Accent ?? "orange") == id;
            var c = Themes.TintFor(id);
            var swatch = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(c),
                BorderBrush = on ? (Brush)FindResource("Fg") : Brushes.Transparent, BorderThickness = new Thickness(on ? 2.5 : 0),
                Child = on ? new TextBlock { Text = "✓", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Themes.OnAccent(c)),
                                             HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
            };
            var b = new Button
            {
                Content = swatch, Padding = new Thickness(0), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Margin = new Thickness(0, 0, 10, 8),
                ToolTip = tint.Name + (id == "windows" ? " (the accent colour picked in Windows)" : ""),
            };
            b.Click += (_, _) => Themes.Pick(accent: id);
            AccentChoices.Children.Add(new StackPanel
            {
                Children = { b, new TextBlock { Text = tint.Name, FontSize = 11, Foreground = (Brush)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -4, 10, 0) } },
            });
        }
    }

    void AutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.AutoUpdate = AutoUpdateOn.IsChecked == true;
        SettingsStore.Save();
    }

    /// <summary>Re-read screens and settings into the page.</summary>
    public void Refresh()
    {
        loading = true;
        var s = SettingsStore.Current;
        SnapOn.IsChecked = !s.SnappingPaused;
        ActShift.IsChecked = s.Activation == ZoneActivation.HoldShift;
        ActAlways.IsChecked = s.Activation == ZoneActivation.Always;
        GapSlider.Value = s.Gap;
        GapLabel.Text = $"{s.Gap} px";
        HotkeysOn.IsChecked = s.HotkeysEnabled;
        StartupOn.IsChecked = SettingsStore.StartWithWindows;
        AutoUpdateOn.IsChecked = s.AutoUpdate;
        WinKeyOn.IsChecked = s.WinKeyOpensPalette;
        foreach (var rb in new[] { EngGoogle, EngBing, EngDdg, EngBrave })
            rb.IsChecked = (string)rb.Tag == Tools.WebSearch.Engine.Id;
        BuildThemePicker();
        ShowUpdateStatus();
        HowTo.Text = s.Activation == ZoneActivation.HoldShift
            ? "Drag a window and hold Shift to see the zones, then let go over one. Add Ctrl to stretch across zones."
            : "Drag a window and the zones appear; let go over one. Hold Shift to skip snapping, Ctrl to stretch across zones.";
        BuildHotkeyList();
        BuildScreenList();
        HomesOn.IsChecked = s.AppHomesEnabled;
        BuildHomes();
        PinOn.IsChecked = s.PinEnabled;
        PinHowTo.Text = $"{PressOrPalette("pin")} to keep the active window on top of everything. " +
                        $"Hold {string.Join(" + ", Shortcuts.ModNames(Shortcuts.Get("fade").Mods))} and scroll over any window to fade it.";
        BuildPinList();
        ShowMini();
        ShowSpot();
        if (capturing == null) { BuildShortcutList(); BuildScenes(); }
        var pal = Shortcuts.Get("palette");
        BookmarksHowTo.Text = "Websites, folders and files you open often. " +
            (pal.Key == 0 ? "Open the quick palette" : $"Press {Shortcuts.Label(pal)}") +
            " and type a bookmark's name: Enter opens it in your browser, File Explorer or its usual app.";
        if (!BookmarkList.IsKeyboardFocusWithin) BuildBookmarks(); // don't yank a box out from under the user mid-edit
        loading = false;
    }

    ScreenInfo? CurrentScreen()
    {
        var all = Screens.All();
        return all.FirstOrDefault(x => x.Device == screenDevice) ?? all.FirstOrDefault(x => x.Primary) ?? all.FirstOrDefault();
    }

    void BuildScreenList()
    {
        ScreenList.Children.Clear();
        var screens = Screens.All();
        var current = CurrentScreen();
        screenDevice = current?.Device;
        foreach (var sc in screens)
        {
            var rb = new RadioButton
            {
                GroupName = "screens", IsChecked = sc.Device == screenDevice, Margin = new Thickness(0, 0, 8, 8),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = sc.Label, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = sc.Size, FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                    },
                },
            };
            rb.SetResourceReference(StyleProperty, "Segment");
            var device = sc.Device;
            rb.Checked += (_, _) => { if (loading) return; screenDevice = device; BuildLayoutList(); ShowEditor(); };
            ScreenList.Children.Add(rb);
        }
        BuildLayoutList();
        ShowEditor();
    }

    void BuildLayoutList()
    {
        LayoutList.Children.Clear();
        var screen = CurrentScreen();
        if (screen == null) return;
        var active = SettingsStore.LayoutFor(screen);
        double aspect = Math.Clamp(screen.AspectRatio, 1.2, 3.6);
        foreach (var layout in SettingsStore.Current.Layouts)
        {
            bool on = ReferenceEquals(layout, active);
            var card = new Border
            {
                Width = 176, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                Background = (Brush)FindResource(on ? "AccentSoft" : "Glass"),
                BorderBrush = (Brush)FindResource(on ? "Accent" : "Hairline"),
                Child = new StackPanel
                {
                    Children =
                    {
                        new LayoutThumb { Layout = layout, Selected = on, Height = 156 / aspect, Margin = new Thickness(0, 0, 0, 8) },
                        new TextBlock { Text = layout.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = $"{layout.ZoneCount} zones", FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                    },
                },
            };
            var picked = layout;
            card.MouseLeftButtonUp += (_, _) =>
            {
                SettingsStore.Current.ScreenLayouts[screen.Device] = picked.Name;
                SettingsStore.Save();
                BuildLayoutList();
                ShowEditor();
            };
            LayoutList.Children.Add(card);
        }
    }

    void ShowEditor()
    {
        var screen = CurrentScreen();
        if (screen == null) return;
        var layout = SettingsStore.LayoutFor(screen);
        LayoutName.Text = layout.Name;
        Editor.Show(layout, screen.Work.Height == 0 ? screen.AspectRatio : (double)screen.Work.Width / screen.Work.Height);
        RemoveColumnButton.IsEnabled = layout.Columns.Count > 1;
        DeleteButton.IsEnabled = SettingsStore.Current.Layouts.Count > 1;
    }

    ZoneLayout? EditingLayout() => CurrentScreen() is { } s ? SettingsStore.LayoutFor(s) : null;

    void Changed()
    {
        SettingsStore.Save();
        BuildLayoutList();
        ShowEditor();
    }

    // ---- layout editing ----

    void AddColumn_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        if (l == null || l.Columns.Count >= 8) return;
        double avg = l.Columns.Count == 0 ? 1 : l.Columns.Average(c => c.Width);
        l.Columns.Add(new ZoneColumn(avg));
        Changed();
    }

    void RemoveColumn_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        if (l == null || l.Columns.Count <= 1) return;
        l.Columns.RemoveAt(l.Columns.Count - 1);
        Changed();
    }

    void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        var screen = CurrentScreen();
        if (l == null || screen == null) return;
        var copy = l.Clone(UniqueName(l.Name + " copy"));
        SettingsStore.Current.Layouts.Add(copy);
        SettingsStore.Current.ScreenLayouts[screen.Device] = copy.Name;
        Changed();
        LayoutName.Focus();
        LayoutName.SelectAll();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        var s = SettingsStore.Current;
        if (l == null || s.Layouts.Count <= 1) return;
        s.Layouts.Remove(l);
        foreach (var key in s.ScreenLayouts.Where(kv => kv.Value == l.Name).Select(kv => kv.Key).ToList())
            s.ScreenLayouts.Remove(key);
        Changed();
    }

    static string UniqueName(string wanted)
    {
        var names = SettingsStore.Current.Layouts.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(wanted)) return wanted;
        for (int i = 2; ; i++) if (!names.Contains($"{wanted} {i}")) return $"{wanted} {i}";
    }

    void LayoutName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) LayoutName_Commit(sender, e);
    }

    void LayoutName_Commit(object sender, RoutedEventArgs e)
    {
        var l = EditingLayout();
        var name = LayoutName.Text.Trim();
        if (l == null || name.Length == 0 || name == l.Name) { if (l != null) LayoutName.Text = l.Name; return; }
        name = UniqueName(name);
        var s = SettingsStore.Current;
        foreach (var key in s.ScreenLayouts.Where(kv => kv.Value == l.Name).Select(kv => kv.Key).ToList())
            s.ScreenLayouts[key] = name;
        // A screen without an explicit pick was using this layout by default: pin it so the rename doesn't switch it.
        if (CurrentScreen() is { } screen) s.ScreenLayouts[screen.Device] = name;
        l.Name = name;
        Changed();
    }

    // ---- behaviour ----

    void SnapOn_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.SnappingPaused = SnapOn.IsChecked != true;
        SettingsStore.Save();
    }

    void Activation_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.Activation = ActAlways.IsChecked == true ? ZoneActivation.Always : ZoneActivation.HoldShift;
        SettingsStore.Save();
        Refresh();
    }

    void Gap_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading || GapLabel == null) return;
        SettingsStore.Current.Gap = (int)GapSlider.Value;
        GapLabel.Text = $"{SettingsStore.Current.Gap} px";
        SettingsStore.Save();
    }

    void Hotkeys_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.HotkeysEnabled = HotkeysOn.IsChecked == true;
        SettingsStore.Save();
        BuildHotkeyList();
    }

    void BuildHotkeyList()
    {
        HotkeyList.Children.Clear();
        bool on = SettingsStore.Current.HotkeysEnabled;
        HotkeyList.Opacity = on ? 1 : 0.4;
        void Row(string keys, string what)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var k in keys.Split('+'))
            {
                var kbd = new Border { Child = new TextBlock { Text = k.Trim(), FontSize = 12 } };
                kbd.SetResourceReference(StyleProperty, "Kbd");
                row.Children.Add(kbd);
            }
            row.Children.Add(new TextBlock { Text = what, Foreground = (Brush)FindResource("Muted"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            HotkeyList.Children.Add(row);
        }
        var z = Enumerable.Range(1, 9).Select(i => Shortcuts.Get($"zone{i}")).ToList();
        bool digits = z.All(b => b.Mods == z[0].Mods) && z.Select((b, i) => b.Key == (uint)('1' + i)).All(x => x);
        if (digits) Row(string.Join(" + ", Shortcuts.ModNames(z[0].Mods)) + " + 1…9", "Put the active window in that zone");
        else for (int i = 0; i < 9; i++) if (z[i].Key != 0) Row(Shortcuts.Label(z[i]), $"Put the active window in zone {i + 1}");
        foreach (var id in new[] { "prev", "next", "home" })
        {
            var b = Shortcuts.Get(id);
            if (b.Key != 0) Row(Shortcuts.Label(b), Shortcuts.Actions.First(a => a.Id == id).Name);
        }

        var problems = App.Engine?.HotkeyProblems;
        if (on && problems is { Count: > 0 })
        {
            HotkeyProblems.Text = "Another app already uses: " + string.Join(", ", problems) + ". Change them in Settings → Shortcuts.";
            HotkeyProblems.Visibility = Visibility.Visible;
        }
        else HotkeyProblems.Visibility = Visibility.Collapsed;
    }

    // ---- app homes ----

    void HomesOn_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.AppHomesEnabled = HomesOn.IsChecked == true;
        SettingsStore.Save();
    }

    void PutHome_Click(object sender, RoutedEventArgs e)
    {
        int n = AppHomes.PutAllHome();
        HomesHint.Text = n == 0 ? "No open windows have a home yet." : $"Moved {n} window{(n == 1 ? "" : "s")} home.";
    }

    void RefreshHomes_Click(object sender, RoutedEventArgs e) => BuildHomes();

    void BuildHomes()
    {
        if (OpenList == null) return;
        OpenList.Children.Clear();
        HomeList.Children.Clear();

        var open = AppHomes.OpenWindows();
        HomesHint.Text = open.Count == 0 ? "No app windows are open." : "Snap a window into a zone first, then press Remember.";
        var homeKey = Shortcuts.Get("home");
        SavedHomesHint.Text = "New windows of these apps go straight to their zone. " +
            (homeKey.Key == 0 ? "“Put apps in their homes” puts every open one back." : $"{Shortcuts.Label(homeKey)} puts every open one back.");
        foreach (var w in open)
        {
            var spot = AppHomes.SpotOf(w.Hwnd);
            var home = AppHomes.HomeFor(w.App);
            var homeSpot = home != null ? AppHomes.SpotFor(home) : null;
            bool atHome = spot != null && homeSpot != null && spot.Screen.Device == homeSpot.Screen.Device
                          && spot.Zone == homeSpot.Zone && spot.ZoneTo == homeSpot.ZoneTo;
            string where = spot == null ? "Not in a zone" : "In " + spot.Label;
            if (home != null && !atHome) where += " · home is " + (homeSpot?.Label ?? "a screen that isn't connected");

            Button? action = null;
            if (atHome)
            {
                action = new Button { Content = "Forget" };
                action.Click += (_, _) => { AppHomes.Forget(home!); BuildHomes(); };
            }
            else if (spot != null)
            {
                action = new Button { Content = home == null ? "Remember" : "Make this its home" };
                action.SetResourceReference(StyleProperty, "AccentButton");
                var win = w;
                action.Click += (_, _) => { AppHomes.Remember(win); BuildHomes(); };
            }
            OpenList.Children.Add(HomeRow(w.Name, $"{w.Title} · {where}", action, atHome));
        }

        var homes = SettingsStore.Current.AppHomes.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (homes.Count == 0)
            HomeList.Children.Add(new TextBlock { Text = "None yet.", Foreground = (Brush)FindResource("Muted") });
        foreach (var h in homes)
        {
            var forget = new Button { Content = "Forget" };
            var home = h;
            forget.Click += (_, _) => { AppHomes.Forget(home); BuildHomes(); };
            HomeList.Children.Add(HomeRow(h.Name, AppHomes.SpotFor(h)?.Label ?? "Screen not connected, or the layout has fewer zones now", forget, true));
        }
    }

    Border HomeRow(string name, string detail, FrameworkElement? action, bool home)
    {
        var dock = new DockPanel();
        if (action != null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(action, Dock.Right);
            dock.Children.Add(action);
        }
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8, Height = 8, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = (Brush)FindResource(home ? "Accent" : "HairlineStrong"),
        };
        DockPanel.SetDock(dot, Dock.Left);
        dock.Children.Add(dot);
        dock.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = detail, FontSize = 12, Foreground = (Brush)FindResource("Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
            },
        });
        return new Border
        {
            Child = dock, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("Glass"), BorderBrush = (Brush)FindResource("Hairline"), BorderThickness = new Thickness(1),
        };
    }

    // ---- pin & fade ----

    void PinOn_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.PinEnabled = PinOn.IsChecked == true;
        if (!SettingsStore.Current.PinEnabled) App.Pin?.ResetAll();
        SettingsStore.Save();
    }

    void UnpinAll_Click(object sender, RoutedEventArgs e) => App.Pin?.ResetAll();

    void ShowMini()
    {
        int n = App.Mini?.Count ?? 0;
        MiniHowTo.Text = $"{PressOrPalette("miniview")} to float a small live copy of the active window in the corner: a stream, " +
                         "a download, a game lobby. It stays on top and keeps updating even when the real window is covered. " +
                         "Drag it to move, scroll over it to resize, double-click to jump to the window, and do it again (or ✕) to close it." +
                         (n > 0 ? $"\n{n} open right now." : "");
        CloseMiniButton.IsEnabled = n > 0;
    }

    void CloseMini_Click(object sender, RoutedEventArgs e) => App.Mini?.CloseAll();

    void IndexingOptions_Click(object sender, RoutedEventArgs e) => Tools.FileSearch.OpenIndexingOptions();

    // ---- spotlight ----

    void ShowSpot()
    {
        SpotOn.IsChecked = App.Spot?.On == true;
        SpotHowTo.Text = $"{PressOrPalette("spotlight")} to dim everything except the window you're using. " +
                         "The dim follows you as you switch windows; do it again to turn it off.";
        SpotDim.Value = SettingsStore.Current.SpotlightDim;
        SpotDimLabel.Text = $"{SettingsStore.Current.SpotlightDim}%";
    }

    void SpotOn_Click(object sender, RoutedEventArgs e)
    {
        if (SpotOn.IsChecked == true) App.Spot?.TurnOn(); else App.Spot?.TurnOff();
        SpotOn.IsChecked = App.Spot?.On == true;
    }

    void SpotDim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading || SpotDimLabel == null) return;
        SettingsStore.Current.SpotlightDim = (int)e.NewValue;
        SpotDimLabel.Text = $"{(int)e.NewValue}%";
        SettingsStore.Save();
    }

    void BuildPinList()
    {
        if (PinList == null) return;
        PinList.Children.Clear();
        var pin = App.Pin;
        var all = pin == null ? new List<IntPtr>() : pin.Pinned().Union(pin.Faded()).ToList();
        if (all.Count == 0)
        {
            PinList.Children.Add(new TextBlock { Text = "Nothing pinned or faded right now.", Foreground = (Brush)FindResource("Muted") });
            return;
        }
        foreach (var h in all)
        {
            bool pinned = pin!.IsPinned(h);
            int pct = (int)Math.Round(pin.AlphaOf(h) / 255.0 * 100);
            string detail = (pinned ? "Pinned on top" : "Not pinned") + (pct < 100 ? $" · faded to {pct}%" : "");
            var hwnd = h;
            var reset = new Button { Content = "Back to normal", Margin = new Thickness(12, 0, 0, 0) };
            reset.Click += (_, _) => { pin.Unpin(hwnd); pin.SetAlpha(hwnd, 255); BuildPinList(); };
            var label = new TextBlock { Text = $"{pct}%", Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var slider = new Slider { Minimum = 20, Maximum = 100, Value = pct, Width = 180, VerticalAlignment = VerticalAlignment.Center, SmallChange = 5, LargeChange = 10 };
            slider.ValueChanged += (_, e) =>
            {
                pin.SetAlpha(hwnd, (int)Math.Round(e.NewValue / 100.0 * 255));
                label.Text = $"{(int)e.NewValue}%";
            };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, slider, reset } };
            var title = Native.TitleOf(h);
            detail = pinned ? "Pinned on top" : "Not pinned";
            PinList.Children.Add(HomeRow(title.Length > 0 ? title : "(untitled window)", detail, controls, pinned));
        }
    }

    // ---- scenes ----

    void ShowScenesHint(string? text)
    {
        ScenesHint.Text = text ?? "";
        ScenesHint.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void SaveScene_Click(object sender, RoutedEventArgs e)
    {
        var list = SettingsStore.Current.Scenes;
        string name = "Scene " + (list.Count + 1);
        for (int i = list.Count + 2; list.Any(x => x.Name == name); i++) name = "Scene " + i;
        var scene = Scenes.FromScreen(name);
        if (scene == null) { ShowScenesHint("No windows are in a zone yet. Snap your apps into zones first, then save."); return; }
        list.Add(scene);
        SettingsStore.Save();
        ShowScenesHint(null);
        BuildScenes();
        BuildShortcutList();
    }

    void BuildKeepOpen()
    {
        if (KeepOpenList == null) return;
        var keep = SettingsStore.Current.KeepOpen;
        KeepOpenList.Children.Clear();
        KeepOpenAdd.Children.Clear();
        if (keep.Count == 0)
            KeepOpenList.Children.Add(new TextBlock { Text = "Nothing yet.", Foreground = (Brush)FindResource("Muted") });
        foreach (var k in keep.ToList())
        {
            var app = k;
            var chip = new Button { Content = app + "  ×", Margin = new Thickness(0, 0, 8, 8), ToolTip = "Remove from Never close" };
            chip.Click += (_, _) => { keep.Remove(app); SettingsStore.Save(); BuildKeepOpen(); };
            KeepOpenList.Children.Add(chip);
        }
        var open = Knack.Zones.AppHomes.OpenWindows()
            .Where(w => !keep.Contains(w.App, StringComparer.OrdinalIgnoreCase))
            .GroupBy(w => w.App, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (open.Count == 0)
            KeepOpenAdd.Children.Add(new TextBlock { Text = "No other apps are open.", Foreground = (Brush)FindResource("Muted") });
        foreach (var w in open)
        {
            var app = w.App;
            var add = new Button { Content = "+ " + w.Name, Margin = new Thickness(0, 0, 8, 8), ToolTip = app + ".exe" };
            add.Click += (_, _) => { keep.Add(app); SettingsStore.Save(); BuildKeepOpen(); };
            KeepOpenAdd.Children.Add(add);
        }
    }

    void BuildScenes()
    {
        if (SceneList == null) return;
        BuildKeepOpen();
        SceneList.Children.Clear();
        var list = SettingsStore.Current.Scenes;
        if (list.Count == 0)
        {
            SceneList.Children.Add(new Border
            {
                Child = new TextBlock { Text = "No scenes yet.", Foreground = (Brush)FindResource("Muted") },
            });
            ((Border)SceneList.Children[0]).SetResourceReference(StyleProperty, "Card");
            return;
        }
        foreach (var sc in list)
        {
            var scene = sc;
            var name = new TextBox { Text = scene.Name, Width = 240, VerticalAlignment = VerticalAlignment.Center };
            void Rename()
            {
                var n = name.Text.Trim();
                if (n.Length == 0 || n == scene.Name) { name.Text = scene.Name; return; }
                scene.Name = n;
                SettingsStore.Save();
                BuildShortcutList();
            }
            name.LostFocus += (_, _) => Rename();
            name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Rename(); };

            var id = Scenes.ShortcutId(scene);
            var keys = new Button { Content = Shortcuts.Label(Shortcuts.Get(id)), MinWidth = 170, Margin = new Thickness(12, 0, 0, 0) };
            keys.Click += (_, _) => BeginCapture(id, keys);

            var run = new Button { Content = "Set it up now", Margin = new Thickness(0, 0, 8, 0) };
            run.SetResourceReference(StyleProperty, "AccentButton");
            run.Click += (_, _) =>
            {
                var (moved, started, failed) = Scenes.Run(scene);
                ShowScenesHint(failed.Count > 0 ? "Couldn't start: " + string.Join(", ", failed) : null);
            };
            var update = new Button { Content = "Replace with current screen", Margin = new Thickness(0, 0, 8, 0) };
            update.Click += (_, _) =>
            {
                var apps = Scenes.Capture();
                if (apps.Count == 0) { ShowScenesHint("No windows are in a zone right now, so the scene was left as it was."); return; }
                scene.Apps = apps;
                SettingsStore.Save();
                ShowScenesHint(null);
                BuildScenes();
            };
            var delete = new Button { Content = "Delete" };
            delete.Click += (_, _) =>
            {
                SettingsStore.Current.Scenes.Remove(scene);
                SettingsStore.Current.Shortcuts.Remove(id);
                SettingsStore.Save();
                BuildScenes();
                BuildShortcutList();
            };

            var closeOthers = new CheckBox
            {
                Content = "Close other apps", IsChecked = scene.CloseOthers, Margin = new Thickness(16, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Running this scene asks every app that isn't in it to close, like pressing its X. Apps with unsaved work still ask first. Apps on the Never close list stay open.",
            };
            closeOthers.SetResourceReference(StyleProperty, "Switch");
            closeOthers.Click += (_, _) => { scene.CloseOthers = closeOthers.IsChecked == true; SettingsStore.Save(); };

            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12), Children = { name, keys, closeOthers } };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { run, update, delete } };

            var body = new StackPanel { Children = { head } };
            foreach (var a in scene.Apps.ToList())
            {
                var app = a;
                var remove = new Button { Content = "Remove" };
                remove.Click += (_, _) => { scene.Apps.Remove(app); SettingsStore.Save(); BuildScenes(); };
                string where = AppHomes.SpotFor(app)?.Label ?? "Screen not connected, or the layout has fewer zones now";
                if (string.IsNullOrEmpty(app.ExePath)) where += " · can't be started by Knack, only moved";
                body.Children.Add(HomeRow(app.Name, where, remove, true));
            }
            body.Children.Add(buttons);
            var card = new Border { Child = body };
            card.SetResourceReference(StyleProperty, "Card");
            SceneList.Children.Add(card);
        }
    }

    // ---- shortcuts ----

    string? capturing;
    Button? captureButton;

    void BuildShortcutList()
    {
        if (ShortcutList == null) return;
        ShortcutList.Children.Clear();
        var problems = (App.Engine?.HotkeyProblems ?? new List<string>()).Concat(App.SceneKeys?.HotkeyProblems ?? new List<string>()).ToList();
        string? group = null;
        foreach (var a in Shortcuts.Actions)
        {
            if (a.Group != group)
            {
                group = a.Group;
                ShortcutList.Children.Add(new TextBlock
                {
                    Text = group.ToUpperInvariant(), FontSize = 11, Foreground = (Brush)FindResource("Muted"),
                    Margin = new Thickness(0, ShortcutList.Children.Count == 0 ? 0 : 14, 0, 6),
                });
            }
            var b = Shortcuts.Get(a.Id);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (a.ModsOnly)
            {
                foreach (var (mod, name) in new[] { (Native.MOD_CONTROL, "Ctrl"), (Native.MOD_WIN, "Win"), (Native.MOD_ALT, "Alt"), (Native.MOD_SHIFT, "Shift") })
                {
                    bool on = (b.Mods & mod) != 0;
                    var t = new Button { Content = name, Margin = new Thickness(6, 0, 0, 0), MinWidth = 56 };
                    if (on) t.SetResourceReference(StyleProperty, "AccentButton");
                    var id = a.Id;
                    t.Click += (_, _) =>
                    {
                        var nb = Shortcuts.Get(id).Clone();
                        nb.Mods ^= mod;
                        if (nb.Mods == 0) return; // needs at least one key held
                        Shortcuts.Set(id, nb);
                        SettingsStore.Save();
                        Refresh();
                    };
                    right.Children.Add(t);
                }
                right.Children.Add(new TextBlock { Text = "+ scroll", Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            }
            else
            {
                var btn = new Button { Content = Shortcuts.Label(b), MinWidth = 200 };
                var id = a.Id;
                btn.Click += (_, _) => BeginCapture(id, btn);
                right.Children.Add(btn);
            }

            string? warn = null;
            var clash = Shortcuts.ClashesWith(a.Id, b).FirstOrDefault();
            if (clash != null) warn = "Same keys as: " + clash.Name;
            else if (!a.ModsOnly && b.Key != 0 && (problems.Contains(Shortcuts.Label(b)) || (a.Id == "pin" && App.Pin?.HotkeyProblem == true) || (a.Id == "spotlight" && App.Spot?.HotkeyProblem == true) ||
                (a.Id == "palette" && App.Palette?.HotkeyProblem == true) ||
                (a.Id == "miniview" && App.Mini?.HotkeyProblem == true) ||
                (a.Id == "update" && App.Palette?.UpdateHotkeyProblem == true) ||
                (a.Id == "forcequit" && App.Palette?.ForceQuitHotkeyProblem == true) ||
                (a.Id == "media" && App.Media?.HotkeyProblem == true)))
                warn = "Another app already uses these keys";

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = a.Name, TextWrapping = TextWrapping.Wrap });
            if (warn != null) left.Children.Add(new TextBlock { Text = warn, FontSize = 12, Foreground = (Brush)FindResource("Accent") });
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(left);
            ShortcutList.Children.Add(row);
        }
    }

    void BeginCapture(string id, Button btn)
    {
        EndCapture();
        capturing = id;
        captureButton = btn;
        btn.Content = "Press keys…";
        btn.SetResourceReference(StyleProperty, "AccentButton");
        Shortcuts.Suspended = true;   // let go of Knack's own hotkeys so the keys reach this window
        SettingsStore.Notify();
    }

    void EndCapture()
    {
        if (capturing == null) return;
        capturing = null;
        captureButton = null;
        Shortcuts.Suspended = false;
        SettingsStore.Notify();
        BuildShortcutList();
    }

    void Capture_KeyDown(object sender, KeyEventArgs e)
    {
        if (capturing == null) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { EndCapture(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return; // wait for the main key
        var id = capturing;
        if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            Shortcuts.Set(id, new KeyBinding(Shortcuts.Get(id).Mods, 0));
        }
        else
        {
            uint mods = 0;
            var m = Keyboard.Modifiers;
            if (m.HasFlag(ModifierKeys.Control)) mods |= Native.MOD_CONTROL;
            if (m.HasFlag(ModifierKeys.Alt)) mods |= Native.MOD_ALT;
            if (m.HasFlag(ModifierKeys.Shift)) mods |= Native.MOD_SHIFT;
            if (m.HasFlag(ModifierKeys.Windows) || Native.KeyDown(Native.VK_LWIN) || Native.KeyDown(Native.VK_RWIN)) mods |= Native.MOD_WIN;
            bool fkey = key >= Key.F1 && key <= Key.F24;
            if (mods == 0 && !fkey)
            {
                if (captureButton != null) captureButton.Content = "Hold Ctrl, Alt, Shift or Win too…";
                return;
            }
            Shortcuts.Set(id, new KeyBinding(mods, (uint)KeyInterop.VirtualKeyFromKey(key)));
        }
        capturing = null;
        captureButton = null;
        Shortcuts.Suspended = false;
        SettingsStore.Save();
        Refresh();
    }

    void ResetShortcuts_Click(object sender, RoutedEventArgs e)
    {
        Shortcuts.ResetAll();
        SettingsStore.Save();
        Refresh();
    }

    // ---- settings page ----

    void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        // A second copy runs the uninstaller (it asks first, then tells this copy to quit).
        if (Environment.ProcessPath != null)
            Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--uninstall") { UseShellExecute = false });
    }

    public void GoTo(string page)
    {
        var nav = page switch
        {
            "homes" => NavHomes, "pin" => NavPin, "spotlight" => NavSpot, "scenes" => NavScenes, "bookmarks" => NavBookmarks, "settings" => NavSettings,
            _ => NavZones,
        };
        nav.IsChecked = true;
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (ZonesPage == null || SettingsPage == null) return;
        ZonesPage.Visibility = NavZones.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HomesPage.Visibility = NavHomes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PinPage.Visibility = NavPin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ScenesPage.Visibility = NavScenes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SpotPage.Visibility = NavSpot.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavHomes.IsChecked == true) BuildHomes();
        BookmarksPage.Visibility = NavBookmarks.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- bookmarks ----

    void BuildBookmarks()
    {
        if (BookmarkList == null) return;
        BookmarkList.Children.Clear();
        var list = SettingsStore.Current.Bookmarks;
        if (list.Count == 0)
        {
            BookmarkList.Children.Add(new TextBlock { Text = "No bookmarks yet. Add one above.", Foreground = (Brush)FindResource("Muted") });
            return;
        }
        foreach (var bm in list.ToList())
        {
            var b = bm;
            var name = new TextBox { Text = b.Name, Tag = "Name", Padding = new Thickness(12, 8, 12, 8) };
            var target = new TextBox { Text = b.Target, Tag = "Web address, folder or file", Padding = new Thickness(12, 8, 12, 8) };
            var tags = new TextBox { Text = b.Tags, Tag = "Extra search words", Padding = new Thickness(12, 8, 12, 8) };
            var about = new TextBlock { Text = Tools.Bookmarks.Describe(b.Target), FontSize = 12, Margin = new Thickness(2, 6, 0, 0),
                                        TextTrimming = TextTrimming.CharacterEllipsis };
            void ShowAbout()
            {
                about.Text = Tools.Bookmarks.Describe(b.Target);
                about.Foreground = Tools.Bookmarks.KindOf(b.Target) == Tools.Bookmarks.Kind.Missing ? (Brush)FindResource("Accent") : (Brush)FindResource("Muted");
            }
            ShowAbout();
            void Commit()
            {
                var t = target.Text.Trim();
                if (t.Length == 0) { target.Text = b.Target; return; } // a bookmark needs somewhere to go; × removes it
                var n = name.Text.Trim();
                if (n.Length == 0) n = Tools.Bookmarks.SuggestName(t);
                if (n == b.Name && t == b.Target && tags.Text.Trim() == b.Tags) return;
                b.Name = n; b.Target = t; b.Tags = tags.Text.Trim();
                name.Text = n;
                SettingsStore.Save();
                ShowAbout();
            }
            foreach (var box in new[] { name, target, tags })
            {
                box.LostFocus += (_, _) => Commit();
                box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); e.Handled = true; } };
            }
            var open = new Button { Content = "Open", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Open it now" };
            open.Click += (_, _) => Tools.Bookmarks.Open(b.Target);
            var remove = new Button { Content = "✕", Style = (Style)FindResource("TinyButton"), Width = 32, Height = 32, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Remove this bookmark" };
            remove.Click += (_, _) =>
            {
                SettingsStore.Current.Bookmarks.Remove(b);
                SettingsStore.Save();
                BuildBookmarks();
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(target, 2); Grid.SetColumn(tags, 4); Grid.SetColumn(open, 5); Grid.SetColumn(remove, 6);
            foreach (UIElement el in new UIElement[] { name, target, tags, open, remove }) grid.Children.Add(el);

            BookmarkList.Children.Add(new Border
            {
                Background = (Brush)FindResource("Glass"), BorderBrush = (Brush)FindResource("Hairline"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8),
                Child = new StackPanel { Children = { grid, about } },
            });
        }
    }

    void NewBookmarkTarget_Changed(object sender, TextChangedEventArgs e)
    {
        if (NewBookmarkHint == null) return;
        var t = NewBookmarkTarget.Text.Trim();
        NewBookmarkHint.Text = t.Length == 0 ? "" : Tools.Bookmarks.Describe(t) +
            (NewBookmarkName.Text.Trim().Length == 0 ? $" · will be called “{Tools.Bookmarks.SuggestName(t)}” unless you name it" : "");
        NewBookmarkHint.Foreground = t.Length > 0 && Tools.Bookmarks.KindOf(t) == Tools.Bookmarks.Kind.Missing
            ? (Brush)FindResource("Accent") : (Brush)FindResource("Muted");
        NewBookmarkHint.Visibility = NewBookmarkHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void NewBookmark_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { AddBookmark_Click(sender, e); e.Handled = true; }
    }

    void AddBookmark_Click(object sender, RoutedEventArgs e)
    {
        var t = NewBookmarkTarget.Text.Trim();
        if (t.Length == 0)
        {
            NewBookmarkHint.Text = "Paste a web address first, or pick a folder or file.";
            NewBookmarkHint.Foreground = (Brush)FindResource("Accent");
            NewBookmarkHint.Visibility = Visibility.Visible;
            NewBookmarkTarget.Focus();
            return;
        }
        var n = NewBookmarkName.Text.Trim();
        if (n.Length == 0) n = Tools.Bookmarks.SuggestName(t);
        SettingsStore.Current.Bookmarks.Add(new Bookmark { Name = n, Target = t, Tags = NewBookmarkTags.Text.Trim() });
        SettingsStore.Save();
        NewBookmarkTarget.Text = NewBookmarkName.Text = NewBookmarkTags.Text = "";
        NewBookmarkHint.Text = $"Added “{n}”. Type its name in the quick palette to open it.";
        NewBookmarkHint.Foreground = (Brush)FindResource("Green");
        NewBookmarkHint.Visibility = Visibility.Visible;
        BuildBookmarks();
    }

    void BookmarkFolder_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Pick a folder to bookmark" };
        if (d.ShowDialog(this) == true) PickedBookmarkTarget(d.FolderName);
    }

    void BookmarkFile_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Pick a file to bookmark", CheckFileExists = true };
        if (d.ShowDialog(this) == true) PickedBookmarkTarget(d.FileName);
    }

    void PickedBookmarkTarget(string path)
    {
        NewBookmarkTarget.Text = path;
        if (NewBookmarkName.Text.Trim().Length == 0) NewBookmarkName.Focus();
    }

    void Startup_Click(object sender, RoutedEventArgs e)
    {
        try { SettingsStore.StartWithWindows = StartupOn.IsChecked == true; }
        catch { StartupOn.IsChecked = SettingsStore.StartWithWindows; }
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        System.IO.Directory.CreateDirectory(SettingsStore.Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsStore.Folder}\"") { UseShellExecute = true });
    }

    void ResetLayouts_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Put back the built-in layouts? Your own layouts will be removed.", "Knack",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SettingsStore.Current.Layouts = ZoneLayout.Presets();
        SettingsStore.Current.ScreenLayouts.Clear();
        Changed();
    }

    void Quit_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).Quit();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps the tools running in the tray.
        if (!((App)Application.Current).Quitting)
        {
            e.Cancel = true;
            Hide();
            ((App)Application.Current).ShowTrayHintOnce();
            Updater.OnWindowClosed();
        }
        base.OnClosing(e);
    }
}
