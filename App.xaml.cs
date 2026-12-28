using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Zashik.Core;

namespace Zashik;

public sealed class LogEntry
{
    public string Time { get; init; } = "";
    public string Tag { get; init; } = "INFO";
    public string Message { get; init; } = "";
    public System.Windows.Media.Brush TagBrush { get; init; } = Frozen(148, 163, 184);

    public static readonly System.Windows.Media.Brush BrushOk = Frozen(5, 150, 105);
    public static readonly System.Windows.Media.Brush BrushMode = Frozen(37, 99, 235);
    public static readonly System.Windows.Media.Brush BrushMem = Frozen(79, 70, 229);
    public static readonly System.Windows.Media.Brush BrushEco = Frozen(15, 118, 110);
    public static readonly System.Windows.Media.Brush BrushGame = Frozen(180, 83, 9);
    public static readonly System.Windows.Media.Brush BrushErr = Frozen(220, 38, 38);
    public static readonly System.Windows.Media.Brush BrushInfo = Frozen(71, 85, 105);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}

public partial class App : System.Windows.Application
{
    public const string CurrentVersion = "1.4.2";

    private static Mutex? _mutex;
    private TrayAndHotkeyManager? _trayManager;
    private MainWindow? _mainWindow;
    private DispatcherTimer? _ramGuardTimer;
    private DispatcherTimer? _autoGameTimer;
    private string? _activeAutoGameName;
    private bool _isSwitching;

    public AppSettings Settings { get; private set; } = new();
    public string CurrentMode { get; private set; } = "Normal";
    public bool IsAdmin { get; private set; }
    public string ActiveHotkeyName => _trayManager?.ActiveHotkeyName ?? "Unavailable";
    public bool HotkeyOk => _trayManager?.HotkeyRegistered ?? false;
    public string? PendingUpdateTag { get; private set; }
    public string? PendingUpdateUrl { get; private set; }
    public string LastSwitchReceipt { get; private set; } = "";
    public ObservableCollection<LogEntry> ActivityLogs { get; } = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SessionEnding += (_, _) => SystemOptimizer.EmergencyShutdownCleanup();

        DispatcherUnhandledException += (_, exArgs) =>
        {
            TelemetryHelper.SendErrorSync(
                Settings, IsAdmin, CurrentVersion, CurrentMode, HotkeyOk,
                "dispatcher_unhandled", $"{exArgs.Exception.GetType().Name}: {exArgs.Exception.Message}");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex)
            {
                TelemetryHelper.SendErrorSync(
                    Settings, IsAdmin, CurrentVersion, CurrentMode, HotkeyOk,
                    "appdomain_unhandled", $"{ex.GetType().Name}: {ex.Message}");
            }
        };
        TaskScheduler.UnobservedTaskException += (_, exArgs) =>
        {
            var baseEx = exArgs.Exception.GetBaseException();
            _ = TelemetryHelper.SendErrorAsync(
                Settings, IsAdmin, CurrentVersion, CurrentMode, HotkeyOk,
                "unobserved_task", $"{baseEx.GetType().Name}: {baseEx.Message}");
            exArgs.SetObserved();
        };

        if (!Environment.Is64BitOperatingSystem)
        {
            System.Windows.MessageBox.Show("Zashik requires 64-bit Windows 10 or 11.", "Unsupported OS");
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, "Zashik_SingleInstance_Mutex_v1", out bool isNew);
        if (!isNew)
        {
            System.Windows.MessageBox.Show("Zashik is already running in the System Tray.", "Zashik");
            Shutdown();
            return;
        }

        CpuMonitor.Prime();
        Settings = SettingsManager.Load();
        IsAdmin = SystemOptimizer.IsAdministrator();
        SystemOptimizer.EnsureEmergencyResetScript();

        AddLog($"Zashik v{CurrentVersion} started ({(IsAdmin ? "Admin" : "Standard")}).");

        if (SessionManager.HasCrashLock() || SystemOptimizer.HasPendingRestoreState())
        {
            AddLog("Crash recovery detected! Restoring Windows settings, EcoQoS & helpers...");
            await SystemOptimizer.RestoreSystemStateAsync(AddLog);
            SessionManager.ClearCrashLock();
        }

        _trayManager = new TrayAndHotkeyManager(
            onOpen: ShowMainWindow,
            onEmergencyRestore: () => _ = SwitchModeAsync("Normal", fromEmergency: true),
            onExit: ExitApplication
        );

        if (_trayManager.HotkeyRegistered)
        {
            AddLog($"Global hotkey active: {_trayManager.ActiveHotkeyName}");
        }
        else
        {
            AddLog("Warning: Could not register global hotkey.");
            _ = TelemetryHelper.SendErrorAsync(Settings, IsAdmin, CurrentVersion, CurrentMode, false, "hotkey_register", "all_candidates_busy");
        }

        _ramGuardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _ramGuardTimer.Tick += async (_, _) => await RunAutoRamGuardAsync();
        _ramGuardTimer.Start();

        _autoGameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autoGameTimer.Tick += async (_, _) => await RunAutoGameWatcherAsync();
        _autoGameTimer.Start();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
            ShowMainWindow();
        else
            MemoryHelper.TrimSelfMemory();

        if (!startMinimized && !Settings.TelemetryPrompted)
        {
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                var consent = new TelemetryConsentWindow(_mainWindow, Settings, IsAdmin, CurrentVersion, CurrentMode, HotkeyOk);
                consent.ShowDialog();
                Settings.TelemetryPrompted = true;
                Settings.AllowAnonymousStats = consent.UserAllowed;
                if (consent.UserAllowed) TelemetryHelper.EnsureInstallId(Settings);
                SettingsManager.Save(Settings);
                _mainWindow?.LoadTogglesFromSettings();
                AddLog(consent.UserAllowed
                    ? "Anonymous stats enabled (thank you!)."
                    : "Anonymous stats kept OFF.");
                if (consent.UserAllowed)
                    _ = TelemetryHelper.SendHeartbeatIfDueAsync(Settings, IsAdmin, CurrentVersion, HotkeyOk);
            }));
        }
        else if (Settings.AllowAnonymousStats)
        {
            _ = TelemetryHelper.SendHeartbeatIfDueAsync(Settings, IsAdmin, CurrentVersion, HotkeyOk);
        }

        _ = CheckForUpdatesSilentlyAsync();
    }

    private async Task CheckForUpdatesSilentlyAsync()
    {
        var (hasUpdate, tag, url) = await StartupAndUpdateHelper.CheckForUpdateAsync(CurrentVersion);
        if (hasUpdate)
        {
            PendingUpdateTag = tag;
            PendingUpdateUrl = url;
            AddLog($"New update available: {tag}");
            _mainWindow?.ShowUpdateBanner(tag);
        }
    }

    private async Task RunAutoRamGuardAsync()
    {
        if (CurrentMode == "Normal" || !Settings.T6_AutoRamGuard || _isSwitching) return;
        var ram = MemoryHelper.GetRamInfo();
        if (ram.LoadPercent >= 92)
        {
            var (trimmed, _) = await Task.Run(MemoryHelper.TrimBackgroundWorkingSets);
            string standbyMsg = "";
            if (Settings.T13_PurgeStandbyList && IsAdmin)
            {
                var (ok, _) = await Task.Run(MemoryHelper.PurgeStandbyList);
                if (ok) standbyMsg = " + Standby purged";
            }
            AddLog($"Auto RAM Guard (92%+): Trimmed {trimmed} proc(s){standbyMsg}.");
        }
    }

    private async Task RunAutoGameWatcherAsync()
    {
        if (!Settings.AutoGameEnabled || _isSwitching) return;
        var gameNames = SettingsManager.ParseWhitelist(Settings.GameExeListCsv);
        if (gameNames.Count == 0) return;

        string? runningGame = await Task.Run(() =>
        {
            foreach (var g in gameNames)
            {
                var list = Process.GetProcessesByName(g);
                bool found = list.Length > 0;
                foreach (var p in list) p.Dispose();
                if (found) return g;
            }
            return null;
        });

        if (runningGame != null && _activeAutoGameName == null)
        {
            _activeAutoGameName = runningGame;
            if (CurrentMode == "Normal")
            {
                string mode = Settings.AutoGameTargetMode == "Extreme" ? "Extreme" : "Balanced";
                AddLog($"Auto-Game detected '{runningGame}' -> activating {mode} Mode.");
                await SwitchModeAsync(mode, fromAutoGame: true);
            }
        }
        else if (runningGame == null && _activeAutoGameName != null)
        {
            string ended = _activeAutoGameName;
            _activeAutoGameName = null;
            if (CurrentMode != "Normal")
            {
                AddLog($"Auto-Game ended '{ended}' -> returning to Normal Mode.");
                await SwitchModeAsync("Normal", fromEmergency: true);
            }
        }
    }

    public void SaveSettings() => SettingsManager.Save(Settings);

    public void RestartAsAdmin()
    {
        string? exe = StartupAndUpdateHelper.GetCurrentExePath();
        if (string.IsNullOrWhiteSpace(exe)) return;

        try
        {
            _trayManager?.Dispose();
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
            _mutex = null;

            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            Shutdown();
        }
        catch
        {
            AddLog("Admin elevation canceled by user.");
            _mutex = new Mutex(true, "Zashik_SingleInstance_Mutex_v1", out _);
        }
    }

    public void AddLog(string message)
    {
        var (tag, brush) = ClassifyLog(message);
        Dispatcher.Invoke(() =>
        {
            ActivityLogs.Insert(0, new LogEntry
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                Tag = tag,
                Message = message,
                TagBrush = brush
            });
            if (ActivityLogs.Count > 150) ActivityLogs.RemoveAt(ActivityLogs.Count - 1);
        });
    }

    private static (string Tag, System.Windows.Media.Brush Brush) ClassifyLog(string msg)
    {
        if (msg.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("EMERGENCY", StringComparison.OrdinalIgnoreCase))
            return ("ALERT", LogEntry.BrushErr);

        if (msg.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("skipped", StringComparison.OrdinalIgnoreCase))
            return ("WARN", LogEntry.BrushGame);

        if (msg.Contains("Auto-Game", StringComparison.OrdinalIgnoreCase))
            return ("GAME", LogEntry.BrushGame);

        if (msg.Contains("EcoQoS", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("CPU priority", StringComparison.OrdinalIgnoreCase))
            return ("ECO", LogEntry.BrushEco);

        if (msg.Contains("Standby", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("RAM Guard", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Trimmed", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("freed", StringComparison.OrdinalIgnoreCase))
            return ("MEM", LogEntry.BrushMem);

        if (msg.Contains("Activating", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Switching", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("ready", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("done:", StringComparison.OrdinalIgnoreCase))
            return ("MODE", LogEntry.BrushMode);

        if (msg.Contains("Restored", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Resumed", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Snapshot", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("started", StringComparison.OrdinalIgnoreCase))
            return ("OK", LogEntry.BrushOk);

        return ("INFO", LogEntry.BrushInfo);
    }

    public void ClearLogs() => Dispatcher.Invoke(() => ActivityLogs.Clear());

    public string FormatLogsForCopy() =>
        string.Join(Environment.NewLine, ActivityLogs.Select(x => $"[{x.Time}] [{x.Tag}] {x.Message}"));

    public string FormatBugReportForCopy()
    {
        string header = TelemetryHelper.BuildSystemHeader(IsAdmin, CurrentVersion, CurrentMode, HotkeyOk);
        var lines = ActivityLogs.Take(50).Select(x => $"[{x.Time}] [{x.Tag}] {TelemetryHelper.ScrubText(x.Message, 220)}");
        return header + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    public async Task PurgeStandbyNowAsync()
    {
        var beforeRam = MemoryHelper.GetRamInfo();
        var (_, msg) = await Task.Run(MemoryHelper.PurgeStandbyList);
        await Task.Delay(250);
        var afterRam = MemoryHelper.GetRamInfo();
        double deltaMb = Math.Max(0, (afterRam.FreeGb - beforeRam.FreeGb) * 1024.0);
        AddLog(deltaMb >= 10 ? $"{msg} (~{deltaMb:0} MB freed)" : msg);
        _mainWindow?.SyncModeUI(rescanHogs: false);
    }

    public async Task FreezeOrResumeHogAsync(RamHogItem item)
    {
        if (item.IsFrozen)
            await Task.Run(() => SystemOptimizer.ResumePids(item.ProcessName, item.TargetPids, AddLog));
        else
        {
            SessionManager.WriteCrashLock(CurrentMode == "Normal" ? "Custom" : CurrentMode);
            await Task.Run(() => SystemOptimizer.FreezePids(item.ProcessName, item.TargetPids, AddLog));
        }
        _mainWindow?.SyncModeUI(rescanHogs: true);
    }

    public async Task ToggleEcoHogAsync(RamHogItem item)
    {
        if (item.IsEcoQos)
            await Task.Run(() => SystemOptimizer.RemoveEcoFromPids(item.ProcessName, item.TargetPids, AddLog));
        else
        {
            SessionManager.WriteCrashLock(CurrentMode == "Normal" ? "Custom" : CurrentMode);
            await Task.Run(() => SystemOptimizer.ApplyEcoToPids(item.ProcessName, item.TargetPids, AddLog));
        }
        _mainWindow?.SyncModeUI(rescanHogs: true);
    }

    public async Task SwitchModeAsync(
        string targetMode,
        bool fromEmergency = false,
        HashSet<string>? explicitGroupKeys = null,
        HashSet<string>? excludedGroupKeys = null,
        bool fromAutoGame = false)
    {
        if (_isSwitching) return;
        _isSwitching = true;
        _mainWindow?.SetBusy(true);

        try
        {
            var beforeRam = MemoryHelper.GetRamInfo();
            int beforeCpu = _mainWindow?.LastCpuPercent ?? CpuMonitor.GetCpuPercent();

            if (targetMode == "Normal")
            {
                CurrentMode = "Normal";
                LastSwitchReceipt = "";
                _trayManager?.UpdateModeIcon("Normal");

                AddLog(fromEmergency
                    ? $"EMERGENCY RESTORE ({ActiveHotkeyName}) -> Restoring Normal Mode..."
                    : "Switching to Normal Mode...");

                await SystemOptimizer.RestoreSystemStateAsync(AddLog);
                SessionManager.ClearCrashLock();

                if (SessionManager.HasActiveSession() || SessionManager.HasRecentSnapshot())
                {
                    if (fromEmergency)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            var popup = new RestorePopupWindow(() => ManualRestoreSession());
                            popup.Show();
                        });
                    }
                    else
                    {
                        await SessionManager.RestoreLastSnapshotAsync(AddLog, restoreOnlyClosedByZashik: true);
                    }
                }
                else if (fromEmergency)
                {
                    _trayManager?.ShowToast("Zashik Restored", "System & helpers restored to Normal Mode.");
                }
            }
            else
            {
                string prevMode = CurrentMode;
                bool preserveBaseline = prevMode != "Normal" && SessionManager.HasActiveSession();

                if (targetMode == "Balanced")
                {
                    if (prevMode == "Extreme")
                        await SystemOptimizer.RevertExtremeOnlyTweaksAsync(AddLog);

                    Settings.T7_CloseWebView2 = false;
                    Settings.T8_TimerResolution = false;
                    Settings.T9_DisableTransparency = false;
                    Settings.T10_ForceCloseTimeout = false;
                    Settings.T13_PurgeStandbyList = true;
                    Settings.T14_DisableSearchWebUi = false;
                    Settings.T16_EcoQosBackground = true;
                    SaveSettings();
                    _mainWindow?.LoadTogglesFromSettings();
                }
                else if (targetMode == "Extreme")
                {
                    Settings.T7_CloseWebView2 = true;
                    Settings.T8_TimerResolution = true;
                    Settings.T9_DisableTransparency = true;
                    Settings.T13_PurgeStandbyList = true;
                    Settings.T14_DisableSearchWebUi = true;
                    Settings.T16_EcoQosBackground = true;
                    SaveSettings();
                    _mainWindow?.LoadTogglesFromSettings();
                }

                SessionManager.WriteCrashLock(targetMode);
                CurrentMode = targetMode;
                _trayManager?.UpdateModeIcon(targetMode);

                AddLog(fromAutoGame
                    ? $"Activating {targetMode} Mode (Auto-Game)..."
                    : $"Activating {targetMode} Mode...");

                var baseWhitelist = SettingsManager.ParseWhitelist(Settings.WhitelistCsv);
                var gameNames = SettingsManager.ParseWhitelist(Settings.GameExeListCsv);
                var effectiveWhitelist = new HashSet<string>(baseWhitelist, StringComparer.OrdinalIgnoreCase);
                effectiveWhitelist.UnionWith(gameNames);

                var frozenPids = SystemOptimizer.GetFrozenPids();
                bool allowHideExplorer = targetMode == "Extreme" && Settings.T11_HideExplorer;

                var (closed, skipped) = await Task.Run(() =>
                    SessionManager.CaptureAndCloseAppsAsync(
                        Settings.T1_SessionSnapshot,
                        Settings.T2_SafeCloseApps,
                        Settings.T10_ForceCloseTimeout,
                        preserveBaseline,
                        effectiveWhitelist,
                        frozenPids,
                        explicitGroupKeys,
                        excludedGroupKeys,
                        Settings.T7_CloseWebView2,
                        allowHideExplorer,
                        AddLog));

                await SystemOptimizer.ApplyOptimizationsAsync(Settings, effectiveWhitelist, gameNames, allowHideExplorer, AddLog);

                int trimmed = 0;
                int trimSkipped = 0;
                if (Settings.T3_TrimRam)
                    (trimmed, trimSkipped) = await Task.Run(MemoryHelper.TrimBackgroundWorkingSets);

                string standbyStatus = "disabled";
                if (Settings.T13_PurgeStandbyList)
                {
                    var (sOk, standbyMsg) = await Task.Run(MemoryHelper.PurgeStandbyList);
                    standbyStatus = TelemetryHelper.ExtractStandbyStatus(standbyMsg);
                    AddLog(standbyMsg);
                    if (!sOk && standbyStatus != "no_admin")
                        _ = TelemetryHelper.SendErrorAsync(Settings, IsAdmin, CurrentVersion, targetMode, HotkeyOk, "standby_purge", standbyStatus);
                }

                await Task.Delay(500);
                var afterRam = MemoryHelper.GetRamInfo();
                int afterCpu = CpuMonitor.GetCpuPercent();
                double freedMb = Math.Max(0, (afterRam.FreeGb - beforeRam.FreeGb) * 1024.0);

                LastSwitchReceipt = freedMb >= 20
                    ? $"RAM {beforeRam.UsedGb:0.0}→{afterRam.UsedGb:0.0} GB (-{freedMb:0} MB) • CPU {beforeCpu}%→{afterCpu}%"
                    : $"RAM {afterRam.UsedGb:0.0} GB • CPU {afterCpu}%";

                string trimInfo = Settings.T3_TrimRam ? $", Trimmed {trimmed} ({trimSkipped} skipped)" : "";
                var (svcPaused, ecoCnt, _) = TelemetryHelper.ReadAppliedStateCounts();
                _ = TelemetryHelper.SendModeSwitchAsync(
                    Settings, IsAdmin, CurrentVersion, targetMode,
                    beforeRam.UsedGb, afterRam.UsedGb, beforeCpu, afterCpu,
                    closed, skipped, svcPaused, ecoCnt, standbyStatus, HotkeyOk);

                AddLog($"{targetMode} done: Closed {closed}, Skipped {skipped}{trimInfo} (~{freedMb:0} MB freed).");
                _trayManager?.ShowToast($"Zashik {targetMode} Mode", $"Closed {closed} target(s), ~{freedMb:0} MB RAM freed.");
            }
        }
        catch (Exception ex)
        {
            AddLog($"Error fallback triggered: {ex.Message}");
            _ = TelemetryHelper.SendErrorAsync(Settings, IsAdmin, CurrentVersion, CurrentMode, HotkeyOk, "mode_switch", $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _isSwitching = false;
            _mainWindow?.SetBusy(false);
            _mainWindow?.SyncModeUI(rescanHogs: true);
        }
    }

    public async void ManualRestoreSession()
    {
        if (_isSwitching) return;
        _isSwitching = true;
        _mainWindow?.SetBusy(true);
        try
        {
            await SessionManager.RestoreLastSnapshotAsync(AddLog, restoreOnlyClosedByZashik: false);
        }
        finally
        {
            _isSwitching = false;
            _mainWindow?.SetBusy(false);
            _mainWindow?.SyncModeUI(rescanHogs: true);
        }
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(this);
            _mainWindow.Closed += (_, _) =>
            {
                _mainWindow = null;
                MemoryHelper.TrimSelfMemory();
            };
            _mainWindow.Show();
        }
        else
        {
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
        }
    }

    private async void ExitApplication()
    {
        _ramGuardTimer?.Stop();
        _autoGameTimer?.Stop();
        if (CurrentMode != "Normal" || SystemOptimizer.HasPendingRestoreState())
            await SystemOptimizer.RestoreSystemStateAsync(AddLog);
        SessionManager.ClearCrashLock();
        _trayManager?.Dispose();
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        Shutdown();
    }
}
