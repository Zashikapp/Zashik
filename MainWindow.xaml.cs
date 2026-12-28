using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Zashik.Core;

namespace Zashik;

public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly NotifyCollectionChangedEventHandler _logsChangedHandler;
    private readonly List<(RamHogItem Item, System.Windows.Controls.CheckBox Box)> _hogRows = new();
    private bool _loadingToggles;
    private bool _rebuildingHogs;
    private int _activeTab;
    private DateTime _lastDiskPollUtc = DateTime.MinValue;
    private double _cachedDiskUsedPct;
    private string _cachedDiskFreeLabel = "-- GB";
    private string _cachedDiskTotalLabel = "Available";

    public int LastCpuPercent { get; private set; }

    public MainWindow(App app)
    {
        InitializeComponent();
        _app = app;

        LogListBoxFull.ItemsSource = _app.ActivityLogs;
        _logsChangedHandler = (_, _) => UpdateLogsNavCount();
        _app.ActivityLogs.CollectionChanged += _logsChangedHandler;
        UpdateLogsNavCount();

        string osName = Environment.OSVersion.Version.Build >= 22000 ? "Windows 11" : "Windows 10";
        HeaderOsSubtitle.Text = $"{osName} • {(_app.IsAdmin ? "Admin" : "Standard")}";
        EmergencyKeyText.Text = _app.ActiveHotkeyName;
        BtnRunAdmin.Visibility = _app.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        AdminActivePill.Visibility = _app.IsAdmin ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(_app.PendingUpdateTag))
            ShowUpdateBanner(_app.PendingUpdateTag);

        LoadTogglesFromSettings();
        ApplyModeTheme(_app.CurrentMode);
        SwitchTab(0);
        RefreshHogs(preserveChecks: false);
        SyncModeUI(rescanHogs: false);
        UpdateTelemetryUI();

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _telemetryTimer.Tick += (_, _) => UpdateTelemetryUI();
        _telemetryTimer.Start();

        Closed += (_, _) =>
        {
            _telemetryTimer.Stop();
            _app.ActivityLogs.CollectionChanged -= _logsChangedHandler;
        };
    }

    private void UpdateLogsNavCount()
    {
        Dispatcher.Invoke(() =>
        {
            NavLogsCountText.Text = _app.ActivityLogs.Count.ToString();
        });
    }

    public void ShowUpdateBanner(string tag)
    {
        Dispatcher.Invoke(() =>
        {
            BtnUpdate.Content = $"Update {tag}";
            BtnUpdate.Visibility = Visibility.Visible;
        });
    }

    private static System.Windows.Media.Color Hex(string h) =>
        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(h);

    private static SolidColorBrush BrushOf(System.Windows.Media.Color c) => new(c);

    private System.Windows.Media.Color GetModeAccentColor(string mode) => mode switch
    {
        "Balanced" => Hex("#326FD1"),
        "Extreme"  => Hex("#CE4242"),
        "Custom"   => Hex("#5B52C7"),
        _          => Hex("#1E9E73")
    };

    private void ApplyModeTheme(string mode)
    {
        var (canvasBg, accent, accentDark, softBg, borderCol, badgeLabel, hintLabel) = mode switch
        {
            "Balanced" => (
                Hex("#F3F6FA"), Hex("#326FD1"), Hex("#2352A0"), Hex("#EDF3FC"), Hex("#C6D8F3"),
                "BALANCED", "Safe close + Tier 1 + EcoQoS"),
            "Extreme" => (
                Hex("#FAF4F4"), Hex("#CE4242"), Hex("#9F2E2E"), Hex("#FCEFEF"), Hex("#EBC7C7"),
                "EXTREME", "WebView2 + Search UI + Purge"),
            "Custom" => (
                Hex("#F5F4FA"), Hex("#5B52C7"), Hex("#423A9B"), Hex("#F0EEFB"), Hex("#D2CEF2"),
                "CUSTOM", "Selected apps optimized"),
            _ => (
                Hex("#F4F7F5"), Hex("#1E9E73"), Hex("#157354"), Hex("#ECF7F2"), Hex("#CBE3D7"),
                "NORMAL", "All defaults active")
        };

        Resources["ModeCanvasBrush"] = BrushOf(canvasBg);
        Resources["ModeAccentBrush"] = BrushOf(accent);
        Resources["ModeAccentDarkBrush"] = BrushOf(accentDark);
        Resources["ModeSoftBrush"] = BrushOf(softBg);
        Resources["ModeBorderBrush"] = BrushOf(borderCol);

        ModeBadge.Text = badgeLabel;
        ModeHintText.Text = hintLabel;

        var liveIcon = IconFactory.CreateWindowIcon(mode);
        Icon = liveIcon;
        HeaderZIcon.Source = liveIcon;

        ResetModeCard(BtnNormal, NormalTitle, NormalSub, NormalDot, Hex("#1E9E73"));
        ResetModeCard(BtnBalanced, BalancedTitle, BalancedSub, BalancedDot, Hex("#326FD1"));
        ResetModeCard(BtnExtreme, ExtremeTitle, ExtremeSub, ExtremeDot, Hex("#CE4242"));

        if (mode == "Normal")
            ActivateModeCard(BtnNormal, NormalTitle, NormalSub, Hex("#ECF7F2"), Hex("#7DC4A8"), Hex("#157354"));
        else if (mode == "Balanced")
            ActivateModeCard(BtnBalanced, BalancedTitle, BalancedSub, Hex("#EDF3FC"), Hex("#8DB2E6"), Hex("#2352A0"));
        else if (mode == "Extreme")
            ActivateModeCard(BtnExtreme, ExtremeTitle, ExtremeSub, Hex("#FCEFEF"), Hex("#E09B9B"), Hex("#9F2E2E"));

        RefreshNavActiveColors();
    }

    private static void ResetModeCard(
        System.Windows.Controls.Button btn, TextBlock title, TextBlock sub, Ellipse dot, System.Windows.Media.Color dotColor)
    {
        btn.Background = BrushOf(Hex("#F9FAFB"));
        btn.BorderBrush = BrushOf(Hex("#E6EBF1"));
        title.Foreground = BrushOf(Hex("#334155"));
        sub.Foreground = BrushOf(Hex("#94A3B8"));
        dot.Fill = BrushOf(dotColor);
    }

    private static void ActivateModeCard(
        System.Windows.Controls.Button btn, TextBlock title, TextBlock sub,
        System.Windows.Media.Color bg, System.Windows.Media.Color border, System.Windows.Media.Color darkText)
    {
        btn.Background = BrushOf(bg);
        btn.BorderBrush = BrushOf(border);
        title.Foreground = BrushOf(darkText);
        sub.Foreground = BrushOf(darkText);
    }

    private void SwitchTab(int tabIndex)
    {
        _activeTab = tabIndex;
        HomeView.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        TogglesView.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        SafetyView.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        LogsView.Visibility = tabIndex == 3 ? Visibility.Visible : Visibility.Collapsed;

        RefreshNavActiveColors();

        if (tabIndex == 3)
        {
            FullLogSysSummary.Text = TelemetryHelper.BuildSystemHeader(
                _app.IsAdmin, App.CurrentVersion, _app.CurrentMode, _app.HotkeyOk);
        }
    }

    private void RefreshNavActiveColors()
    {
        var accent = (System.Windows.Media.Brush)Resources["ModeAccentBrush"];
        var accentDark = (System.Windows.Media.Brush)Resources["ModeAccentDarkBrush"];
        var soft = (System.Windows.Media.Brush)Resources["ModeSoftBrush"];

        SetSidebarItem(NavHomeBtn, NavHomeBar, NavHomeIcon, NavHomeLabel, _activeTab == 0, soft, accent, accentDark);
        SetSidebarItem(NavTogglesBtn, NavTogglesBar, NavTogglesIcon, NavTogglesLabel, _activeTab == 1, soft, accent, accentDark);
        SetSidebarItem(NavSafetyBtn, NavSafetyBar, NavSafetyIcon, NavSafetyLabel, _activeTab == 2, soft, accent, accentDark);
        SetSidebarItem(NavLogsBtn, NavLogsBar, NavLogsIcon, NavLogsLabel, _activeTab == 3, soft, accent, accentDark);

        NavLogsCountBadge.Background = _activeTab == 3 ? BrushOf(Hex("#FFFFFF")) : BrushOf(Hex("#F1F5F9"));
        NavLogsCountText.Foreground = _activeTab == 3 ? accentDark : BrushOf(Hex("#64748B"));
    }

    private static void SetSidebarItem(
        System.Windows.Controls.Button btn, Border bar, System.Windows.Shapes.Path icon, TextBlock label,
        bool active, System.Windows.Media.Brush softBg, System.Windows.Media.Brush accent, System.Windows.Media.Brush accentDark)
    {
        var inactive = BrushOf(Hex("#64748B"));
        btn.Background = active ? softBg : System.Windows.Media.Brushes.Transparent;
        bar.Background = active ? accent : System.Windows.Media.Brushes.Transparent;
        icon.Stroke = active ? accentDark : inactive;
        label.Foreground = active ? accentDark : BrushOf(Hex("#475569"));
        label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private static (System.Windows.Media.Color Bg, System.Windows.Media.Color Fg, string Letter) GetMonogram(RamHogItem item)
    {
        string raw = string.IsNullOrWhiteSpace(item.ProcessName) ? "?" : item.ProcessName;
        string letter = item.IsWebView2 ? "W" : raw[..1].ToUpperInvariant();
        if (item.IsGame) return (Hex("#FEF3C7"), Hex("#92400E"), letter);
        if (item.IsFrozen) return (Hex("#EEF2FF"), Hex("#4338CA"), letter);
        if (item.IsEcoQos) return (Hex("#ECFEFF"), Hex("#0E7490"), letter);
        if (item.IsWhitelisted) return (Hex("#F1F5F9"), Hex("#64748B"), letter);
        return item.Category == HogCategory.SafeApp
            ? (Hex("#EDF3FC"), Hex("#2352A0"), letter)
            : (Hex("#F4F6F8"), Hex("#475569"), letter);
    }

    private void RefreshHogs(bool preserveChecks = true)
    {
        _rebuildingHogs = true;
        try
        {
            Dictionary<string, bool>? prev = null;
            if (preserveChecks && _hogRows.Count > 0)
            {
                prev = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var (item, box) in _hogRows)
                {
                    if (!item.IsWhitelisted && !item.IsFrozen)
                        prev[item.GroupKey] = box.IsChecked == true;
                }
            }

            var whitelist = SettingsManager.ParseWhitelist(_app.Settings.WhitelistCsv);
            var gameNames = SettingsManager.ParseWhitelist(_app.Settings.GameExeListCsv);
            var frozenPids = SystemOptimizer.GetFrozenPids();
            var ecoPids = SystemOptimizer.GetEcoPids();
            var scan = RamHogScanner.Scan(whitelist, _app.Settings.T7_CloseWebView2, frozenPids, ecoPids, gameNames, prev);

            CpuSubText.Text = $"{Environment.ProcessorCount} threads • Eco: {ecoPids.Count}";
            HogsCountBadge.Text = $"{scan.ActionableHogs.Count} of {scan.TotalActionableFound}";

            RamHogsPanel.Children.Clear();
            _hogRows.Clear();

            if (scan.ActionableHogs.Count == 0)
            {
                RamHogsPanel.Children.Add(new TextBlock
                {
                    Text = "Clean — no heavy user apps or background helpers above threshold.",
                    FontSize = 11.4,
                    Foreground = BrushOf(Hex("#94A3B8")),
                    Margin = new Thickness(4, 34, 4, 34),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                });
            }
            else
            {
                double maxPrivMb = Math.Max(100.0, scan.ActionableHogs.Max(x => x.PrivateMb));
                var modeAccent = GetModeAccentColor(_app.CurrentMode);
                var rowActionStyle = (Style)FindResource("RowActionButton");
                var softCheckStyle = (Style)FindResource("SoftCheckBox");

                for (int i = 0; i < scan.ActionableHogs.Count; i++)
                {
                    var item = scan.ActionableHogs[i];
                    bool isLast = i == scan.ActionableHogs.Count - 1;

                    // Calm hairline-separated rows (NO heavy box-inside-box borders!)
                    var rowBg = item.IsFrozen ? Hex("#F6F7FF")
                        : item.IsEcoQos ? Hex("#F4FBFA")
                        : Hex("#FFFFFF");

                    var rowBorder = new Border
                    {
                        Background = BrushOf(rowBg),
                        BorderBrush = BrushOf(Hex("#EDF1F5")),
                        BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                        Padding = new Thickness(8, 7.5, 8, 7.5),
                        CornerRadius = (item.IsFrozen || item.IsEcoQos) ? new CornerRadius(7) : new CornerRadius(0),
                        ToolTip = item.RamTooltip
                    };

                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(166) });

                    // Col 0: Soft Rounded Checkbox
                    var chk = new System.Windows.Controls.CheckBox
                    {
                        Style = softCheckStyle,
                        IsChecked = item.IsSelected,
                        IsEnabled = !item.IsWhitelisted && !item.IsFrozen,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                    };
                    chk.Click += (_, _) => UpdateOptimizeSelectedButton();
                    Grid.SetColumn(chk, 0);
                    rowGrid.Children.Add(chk);

                    // Col 1: Calm Monogram Pill
                    var (mBg, mFg, mChar) = GetMonogram(item);
                    var mono = new Border
                    {
                        Width = 24,
                        Height = 24,
                        CornerRadius = new CornerRadius(7),
                        Background = BrushOf(mBg),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        Child = new TextBlock
                        {
                            Text = mChar,
                            FontSize = 11.0,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = BrushOf(mFg),
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    Grid.SetColumn(mono, 1);
                    rowGrid.Children.Add(mono);

                    // Col 2: Name + Soft Neutral Badge + Subtitle
                    var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
                    var topLine = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                    topLine.Children.Add(new TextBlock
                    {
                        Text = item.DisplayName,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 11.5,
                        Foreground = BrushOf(item.IsWhitelisted ? Hex("#64748B") : Hex("#1E293B")),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 7, 0)
                    });

                    var (badgeBg, badgeFg) = item.IsGame ? (Hex("#FEF3C7"), Hex("#92400E"))
                        : item.IsFrozen ? (Hex("#EEF2FF"), Hex("#4338CA"))
                        : item.IsEcoQos ? (Hex("#ECFEFF"), Hex("#0E7490"))
                        : item.IsWhitelisted ? (Hex("#F1F5F9"), Hex("#64748B"))
                        : item.Category == HogCategory.SafeApp ? (Hex("#ECF7F2"), Hex("#157354"))
                        : (Hex("#F1F5F9"), Hex("#64748B"));

                    topLine.Children.Add(new Border
                    {
                        Background = BrushOf(badgeBg),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5.5, 0.5, 5.5, 0.5),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = item.BadgeText,
                            FontSize = 8.4,
                            FontWeight = FontWeights.SemiBold,
                            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                            Foreground = BrushOf(badgeFg)
                        }
                    });
                    infoStack.Children.Add(topLine);
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = item.Note,
                        FontSize = 10.1,
                        Foreground = BrushOf(Hex("#94A3B8")),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    Grid.SetColumn(infoStack, 2);
                    rowGrid.Children.Add(infoStack);

                    // Col 3: Calm Proportional Mini RAM Bar
                    double barWidth = Math.Max(4.0, (item.PrivateMb / maxPrivMb) * 92.0);
                    var barColor = item.IsGame ? Hex("#D97706")
                        : item.IsFrozen ? Hex("#6366F1")
                        : item.IsEcoQos ? Hex("#0D9488")
                        : item.IsWhitelisted ? Hex("#CBD5E1")
                        : item.Category == HogCategory.SafeApp ? modeAccent
                        : Hex("#94A3B8");

                    var barTrack = new Border
                    {
                        Width = 92,
                        Height = 5.5,
                        CornerRadius = new CornerRadius(3),
                        Background = BrushOf(Hex("#EDF1F5")),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        Child = new Border
                        {
                            Width = barWidth,
                            Height = 5.5,
                            CornerRadius = new CornerRadius(3),
                            Background = BrushOf(barColor),
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
                        }
                    };
                    Grid.SetColumn(barTrack, 3);
                    rowGrid.Children.Add(barTrack);

                    // Col 4: Right-aligned Monospace RAM Value
                    var ramText = new TextBlock
                    {
                        Text = item.RamLabel,
                        FontWeight = FontWeights.SemiBold,
                        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                        FontSize = 11.2,
                        Foreground = BrushOf(Hex("#334155")),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                        Margin = new Thickness(0, 0, 10, 0)
                    };
                    Grid.SetColumn(ramText, 4);
                    rowGrid.Children.Add(ramText);

                    // Col 5: Smooth Rounded Neutral Action Buttons (colored only when active!)
                    var actionPanel = new StackPanel
                    {
                        Orientation = System.Windows.Controls.Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Right
                    };

                    if (item.CanEco)
                    {
                        var ecoBtn = new System.Windows.Controls.Button
                        {
                            Style = rowActionStyle,
                            Content = item.IsEcoQos ? "UnEco" : "Eco",
                            Margin = new Thickness(0, 0, 4, 0),
                            Background = BrushOf(item.IsEcoQos ? Hex("#ECFEFF") : Hex("#F8FAFC")),
                            Foreground = BrushOf(item.IsEcoQos ? Hex("#0E7490") : Hex("#475569")),
                            BorderBrush = BrushOf(item.IsEcoQos ? Hex("#A5F3FC") : Hex("#E2E8F0")),
                            ToolTip = "Apply Windows EcoQoS + BelowNormal CPU priority"
                        };
                        var capturedEco = item;
                        ecoBtn.Click += async (_, _) => await _app.ToggleEcoHogAsync(capturedEco);
                        actionPanel.Children.Add(ecoBtn);
                    }

                    if (item.CanFreeze)
                    {
                        var freezeBtn = new System.Windows.Controls.Button
                        {
                            Style = rowActionStyle,
                            Content = item.IsFrozen ? "Resume" : "Freeze",
                            Margin = new Thickness(0, 0, 4, 0),
                            Background = BrushOf(item.IsFrozen ? Hex("#ECF7F2") : Hex("#F8FAFC")),
                            Foreground = BrushOf(item.IsFrozen ? Hex("#157354") : Hex("#475569")),
                            BorderBrush = BrushOf(item.IsFrozen ? Hex("#CBE3D7") : Hex("#E2E8F0")),
                            ToolTip = item.IsFrozen ? "Resume helper process" : "Suspend helper (~0% CPU) & trim RAM"
                        };
                        var capturedItem = item;
                        freezeBtn.Click += async (_, _) => await _app.FreezeOrResumeHogAsync(capturedItem);
                        actionPanel.Children.Add(freezeBtn);
                    }

                    if (!item.IsWhitelisted && !item.IsFrozen && !item.IsGame)
                    {
                        var keepBtn = new System.Windows.Controls.Button
                        {
                            Style = rowActionStyle,
                            Content = "Keep",
                            Background = BrushOf(Hex("#F8FAFC")),
                            Foreground = BrushOf(Hex("#64748B")),
                            BorderBrush = BrushOf(Hex("#E2E8F0"))
                        };
                        string keepKey = item.KeepKey;
                        keepBtn.Click += (_, _) =>
                        {
                            TxtWhitelist.Text = SettingsManager.AddToWhitelist(_app.Settings, keepKey);
                            _app.AddLog($"Added '{keepKey}' to App Whitelist.");
                            RefreshHogs(preserveChecks: true);
                        };
                        actionPanel.Children.Add(keepBtn);
                    }

                    Grid.SetColumn(actionPanel, 5);
                    rowGrid.Children.Add(actionPanel);
                    rowBorder.Child = rowGrid;
                    RamHogsPanel.Children.Add(rowBorder);
                    _hogRows.Add((item, chk));
                }
            }

            // Soft Locked Core Chips
            LockedPillsPanel.Children.Clear();
            LockedPillsPanel.Children.Add(new TextBlock
            {
                Text = "LOCKED",
                FontSize = 9.1,
                FontWeight = FontWeights.Bold,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = BrushOf(Hex("#94A3B8")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 2, 8, 2)
            });

            if (scan.LockedSummary.Count > 0)
            {
                foreach (var lk in scan.LockedSummary)
                {
                    LockedPillsPanel.Children.Add(new Border
                    {
                        Background = BrushOf(Hex("#F8FAFC")),
                        BorderBrush = BrushOf(Hex("#EDF1F5")),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(7, 2, 7, 2),
                        Margin = new Thickness(0, 1, 5, 1),
                        ToolTip = lk.Note,
                        Child = new TextBlock
                        {
                            Text = $"{lk.ProcessName} ~{lk.PrivateMb:0} MB",
                            FontSize = 9.7,
                            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                            Foreground = BrushOf(Hex("#64748B"))
                        }
                    });
                }
            }
            else
            {
                LockedPillsPanel.Children.Add(new TextBlock
                {
                    Text = "Core Windows & Defender protected automatically",
                    FontSize = 9.9,
                    Foreground = BrushOf(Hex("#94A3B8")),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
        }
        finally
        {
            _rebuildingHogs = false;
        }

        UpdateOptimizeSelectedButton();
    }

    private void UpdateOptimizeSelectedButton()
    {
        if (_rebuildingHogs) return;
        double estMb = 0;
        int count = 0;
        foreach (var (item, box) in _hogRows)
        {
            if (box.IsChecked == true && !item.IsWhitelisted && !item.IsFrozen && !item.IsGame)
            {
                estMb += item.PrivateMb;
                count++;
            }
        }

        OptimizeBtnTitle.Text = count > 0 ? $"Optimize Selected ({count})" : "Optimize System";
        OptimizeBtnSub.Text = count > 0
            ? $"Est. ~{estMb:0} MB freed • Safe close + trim"
            : "Services + trim only (0 apps checked)";
    }

    public void LoadTogglesFromSettings()
    {
        Dispatcher.Invoke(() =>
        {
            _loadingToggles = true;
            var s = _app.Settings;
            ChkT1.IsChecked = s.T1_SessionSnapshot;
            ChkT2.IsChecked = s.T2_SafeCloseApps;
            ChkT3.IsChecked = s.T3_TrimRam;
            ChkT4.IsChecked = s.T4_HighPerfPower;
            ChkT5.IsChecked = s.T5_PauseTier1Services;
            ChkT6.IsChecked = s.T6_AutoRamGuard;
            ChkT7.IsChecked = s.T7_CloseWebView2;
            ChkT8.IsChecked = s.T8_TimerResolution;
            ChkT9.IsChecked = s.T9_DisableTransparency;
            ChkT10.IsChecked = s.T10_ForceCloseTimeout;
            ChkT11.IsChecked = s.T11_HideExplorer;
            ChkExplorerQuick.IsChecked = s.T11_HideExplorer;
            ChkT13.IsChecked = s.T13_PurgeStandbyList;
            ChkT14.IsChecked = s.T14_DisableSearchWebUi;
            ChkT15.IsChecked = s.T15_CloseAmdOverlayUi;
            ChkT16.IsChecked = s.T16_EcoQosBackground;
            ChkS2Spooler.IsChecked = s.S2_PrintSpooler;
            ChkS2Bluetooth.IsChecked = s.S2_Bluetooth;
            ChkS2Xbox.IsChecked = s.S2_XboxGamingServices;
            ChkS2Cdp.IsChecked = s.S2_PhoneLinkCdp;
            TxtWhitelist.Text = s.WhitelistCsv;
            ChkAutoStart.IsChecked = s.StartWithWindows;
            ChkAnonStats.IsChecked = s.AllowAnonymousStats;
            ChkAutoGame.IsChecked = s.AutoGameEnabled;
            TxtGameList.Text = s.GameExeListCsv;
            CmbAutoGameMode.SelectedIndex = s.AutoGameTargetMode == "Extreme" ? 1 : 0;
            _loadingToggles = false;
        });
    }

    private void ChkExplorerQuick_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingToggles) return;
        bool val = ChkExplorerQuick.IsChecked == true;
        _app.Settings.T11_HideExplorer = val;
        _loadingToggles = true;
        ChkT11.IsChecked = val;
        _loadingToggles = false;
        _app.SaveSettings();
    }

    private void Toggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingToggles) return;
        var s = _app.Settings;
        bool wv2Changed = (ChkT7.IsChecked == true) != s.T7_CloseWebView2;

        s.T1_SessionSnapshot = ChkT1.IsChecked == true;
        s.T2_SafeCloseApps = ChkT2.IsChecked == true;
        s.T3_TrimRam = ChkT3.IsChecked == true;
        s.T4_HighPerfPower = ChkT4.IsChecked == true;
        s.T5_PauseTier1Services = ChkT5.IsChecked == true;
        s.T6_AutoRamGuard = ChkT6.IsChecked == true;
        s.T7_CloseWebView2 = ChkT7.IsChecked == true;
        s.T8_TimerResolution = ChkT8.IsChecked == true;
        s.T9_DisableTransparency = ChkT9.IsChecked == true;
        s.T10_ForceCloseTimeout = ChkT10.IsChecked == true;
        s.T11_HideExplorer = ChkT11.IsChecked == true;
        _loadingToggles = true;
        ChkExplorerQuick.IsChecked = s.T11_HideExplorer;
        _loadingToggles = false;
        s.T13_PurgeStandbyList = ChkT13.IsChecked == true;
        s.T14_DisableSearchWebUi = ChkT14.IsChecked == true;
        s.T15_CloseAmdOverlayUi = ChkT15.IsChecked == true;
        s.T16_EcoQosBackground = ChkT16.IsChecked == true;
        s.S2_PrintSpooler = ChkS2Spooler.IsChecked == true;
        s.S2_Bluetooth = ChkS2Bluetooth.IsChecked == true;
        s.S2_XboxGamingServices = ChkS2Xbox.IsChecked == true;
        s.S2_PhoneLinkCdp = ChkS2Cdp.IsChecked == true;
        _app.SaveSettings();

        if (wv2Changed)
        {
            foreach (var (item, box) in _hogRows)
            {
                if (item.IsWebView2 && !item.IsWhitelisted && !item.IsFrozen)
                    box.IsChecked = s.T7_CloseWebView2;
            }
            UpdateOptimizeSelectedButton();
        }
    }

    private void ChkAutoGame_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingToggles) return;
        _app.Settings.AutoGameEnabled = ChkAutoGame.IsChecked == true;
        _app.SaveSettings();
        _app.AddLog(_app.Settings.AutoGameEnabled
            ? $"Auto-Game Watcher enabled ({_app.Settings.AutoGameTargetMode} Mode)."
            : "Auto-Game Watcher disabled.");
    }

    private void CmbAutoGameMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingToggles) return;
        _app.Settings.AutoGameTargetMode = CmbAutoGameMode.SelectedIndex == 1 ? "Extreme" : "Balanced";
        _app.SaveSettings();
    }

    private void TxtGameList_LostFocus(object sender, RoutedEventArgs e)
    {
        _app.Settings.GameExeListCsv = TxtGameList.Text.Trim();
        _app.SaveSettings();
        _app.AddLog("Auto-Game exe list saved.");
        RefreshHogs(preserveChecks: true);
    }

    private void TxtWhitelist_LostFocus(object sender, RoutedEventArgs e)
    {
        _app.Settings.WhitelistCsv = TxtWhitelist.Text.Trim();
        _app.SaveSettings();
        _app.AddLog("App Whitelist saved.");
        RefreshHogs(preserveChecks: true);
    }

    private void ChkAutoStart_Click(object sender, RoutedEventArgs e)
    {
        bool enable = ChkAutoStart.IsChecked == true;
        if (StartupAndUpdateHelper.SetStartWithWindows(enable, _app.IsAdmin, _app.AddLog))
        {
            _app.Settings.StartWithWindows = enable;
            _app.SaveSettings();
        }
        else
        {
            ChkAutoStart.IsChecked = !enable;
        }
    }

    private void ChkAnonStats_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.AllowAnonymousStats = ChkAnonStats.IsChecked == true;
        _app.Settings.TelemetryPrompted = true;
        if (_app.Settings.AllowAnonymousStats)
        {
            TelemetryHelper.EnsureInstallId(_app.Settings);
            _ = TelemetryHelper.SendHeartbeatIfDueAsync(_app.Settings, _app.IsAdmin, App.CurrentVersion, _app.HotkeyOk);
        }
        _app.SaveSettings();
        _app.AddLog(_app.Settings.AllowAnonymousStats ? "Anonymous stats opted in." : "Anonymous stats disabled.");
    }

    private void BtnPreviewTelemetry_Click(object sender, RoutedEventArgs e)
    {
        TelemetryConsentWindow.ShowPreview(this, _app.Settings, _app.IsAdmin, App.CurrentVersion, _app.CurrentMode, _app.HotkeyOk);
    }

    public void SetBusy(bool busy)
    {
        Dispatcher.Invoke(() =>
        {
            BtnNormal.IsEnabled = !busy;
            BtnBalanced.IsEnabled = !busy;
            BtnExtreme.IsEnabled = !busy;
            BtnOptimizeSelected.IsEnabled = !busy;
            BtnRefreshHogs.IsEnabled = !busy;
            BtnRestoreLast.IsEnabled = !busy;
            BtnPurgeCache.IsEnabled = !busy;
        });
    }

    private void UpdateDiskCacheIfNeeded()
    {
        if ((DateTime.UtcNow - _lastDiskPollUtc).TotalSeconds < 30) return;
        _lastDiskPollUtc = DateTime.UtcNow;
        try
        {
            var cDrive = new DriveInfo("C");
            if (cDrive.IsReady && cDrive.TotalSize > 0)
            {
                double freeGb = cDrive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double totalGb = cDrive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                _cachedDiskUsedPct = Math.Clamp((totalGb - freeGb) / totalGb * 100.0, 0.0, 100.0);
                _cachedDiskFreeLabel = $"{freeGb:0} GB";
                _cachedDiskTotalLabel = $"of {totalGb:0} GB total";
            }
        }
        catch
        {
            _cachedDiskUsedPct = 0;
            _cachedDiskFreeLabel = "-- GB";
            _cachedDiskTotalLabel = "Unavailable";
        }
    }

    private void UpdateTelemetryUI()
    {
        var ram = MemoryHelper.GetRamInfo();
        RamHeroText.Text = $"{ram.FreeGb:0.0} GB";
        RamFreeSubText.Text = $"{ram.UsedGb:0.0} / {ram.TotalGb:0.0} GB used";
        var ramColor = ram.LoadPercent >= 88 ? Hex("#CE4242") : GetModeAccentColor(_app.CurrentMode);
        RamGauge.SetState(ram.LoadPercent, $"{ram.LoadPercent}%", ramColor);

        int cpu = CpuMonitor.GetCpuPercent();
        LastCpuPercent = cpu;
        CpuHeroText.Text = $"{cpu}%";
        var cpuColor = cpu >= 85 ? Hex("#CE4242") : cpu >= 60 ? Hex("#D97706") : Hex("#326FD1");
        string cpuBadge = cpu >= 85 ? "HIGH" : cpu >= 50 ? "LOAD" : cpu >= 15 ? "LOW" : "IDLE";
        CpuGauge.SetState(cpu, cpuBadge, cpuColor);

        UpdateDiskCacheIfNeeded();
        DiskHeroText.Text = _cachedDiskFreeLabel;
        DiskSubText.Text = _cachedDiskTotalLabel;
        DiskGauge.SetState(_cachedDiskUsedPct, $"{_cachedDiskUsedPct:0}%", Hex("#475569"));
    }

    public void SyncModeUI(bool rescanHogs = false)
    {
        Dispatcher.Invoke(() =>
        {
            ApplyModeTheme(_app.CurrentMode);

            if (!string.IsNullOrWhiteSpace(_app.LastSwitchReceipt))
            {
                ReceiptText.Text = _app.LastSwitchReceipt;
                ReceiptBox.Background = (System.Windows.Media.Brush)Resources["ModeSoftBrush"];
                ReceiptBox.BorderBrush = (System.Windows.Media.Brush)Resources["ModeBorderBrush"];
                ReceiptText.Foreground = (System.Windows.Media.Brush)Resources["ModeAccentDarkBrush"];
            }
            else
            {
                ReceiptText.Text = "Ready • Core OS & Defender locked";
                ReceiptBox.Background = BrushOf(Hex("#F8FAFC"));
                ReceiptBox.BorderBrush = BrushOf(Hex("#E6EBF1"));
                ReceiptText.Foreground = BrushOf(Hex("#64748B"));
            }

            BtnRestoreLast.IsEnabled = SessionManager.HasRecentSnapshot();
            UpdateTelemetryUI();
            if (rescanHogs) RefreshHogs(preserveChecks: false);
        });
    }

    private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_app.FormatLogsForCopy());
            _app.AddLog("Copied Activity Log to clipboard.");
        }
        catch { }
    }

    private void BtnCopyBugReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_app.FormatBugReportForCopy());
            _app.AddLog("Copied scrubbed Bug Report to clipboard.");
        }
        catch { }
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) => _app.ClearLogs();

    private void NavHome_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void NavToggles_Click(object sender, RoutedEventArgs e) => SwitchTab(1);
    private void NavSafety_Click(object sender, RoutedEventArgs e) => SwitchTab(2);
    private void NavLogs_Click(object sender, RoutedEventArgs e) => SwitchTab(3);
    private void BtnRefreshHogs_Click(object sender, RoutedEventArgs e) => RefreshHogs(preserveChecks: true);

    private async void BtnNormal_Click(object sender, RoutedEventArgs e) => await _app.SwitchModeAsync("Normal");

    private async void BtnBalanced_Click(object sender, RoutedEventArgs e)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, box) in _hogRows)
        {
            if (box.IsChecked != true) excluded.Add(item.GroupKey);
        }
        await _app.SwitchModeAsync("Balanced", excludedGroupKeys: excluded);
    }

    private async void BtnExtreme_Click(object sender, RoutedEventArgs e)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, box) in _hogRows)
        {
            if (box.IsChecked != true && !item.IsWebView2) excluded.Add(item.GroupKey);
        }
        await _app.SwitchModeAsync("Extreme", excludedGroupKeys: excluded);
    }

    private async void BtnOptimizeSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, box) in _hogRows)
        {
            if (box.IsChecked == true && !item.IsWhitelisted && !item.IsFrozen && !item.IsGame)
                selected.Add(item.GroupKey);
        }
        await _app.SwitchModeAsync("Custom", explicitGroupKeys: selected);
    }

    private async void BtnPurgeCache_Click(object sender, RoutedEventArgs e) => await _app.PurgeStandbyNowAsync();
    private void BtnRestoreLast_Click(object sender, RoutedEventArgs e) => _app.ManualRestoreSession();
    private void BtnDefender_Click(object sender, RoutedEventArgs e) => SystemOptimizer.OpenDefenderSettings(_app.AddLog);
    private void BtnRunAdmin_Click(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();
    private void BtnEmergencyFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", SystemOptimizer.GetEmergencyBatFolder()) { UseShellExecute = true });
    private void BtnGitHub_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/Zashikapp/Zashik") { UseShellExecute = true });
    private void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_app.PendingUpdateUrl))
            Process.Start(new ProcessStartInfo(_app.PendingUpdateUrl) { UseShellExecute = true });
    }
}
