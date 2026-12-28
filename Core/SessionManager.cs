using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zashik.Core;

public sealed class SnapshotWindow
{
    public string Title { get; set; } = "";
    public int Flags { get; set; }
    public int ShowCmd { get; set; } = 1; // 1=Normal, 2=Minimized, 3=Maximized
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public int ZOrder { get; set; }
    public string? FolderPath { get; set; }
}

public sealed class SnapshotItem
{
    public string ProcessName { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string CommandArgs { get; set; } = "";
    public string ProfileKey { get; set; } = "";
    public bool IsBrowser { get; set; }
    public bool IsUwp { get; set; }
    public string AppUserModelId { get; set; } = "";
    public bool IsExplorerFolder { get; set; }
    public bool WasClosedByZashik { get; set; }
    public List<SnapshotWindow> Windows { get; set; } = new();
}

public sealed class SessionSnapshot
{
    public DateTime SavedAt { get; set; }
    public bool SessionActive { get; set; }
    public List<SnapshotItem> Apps { get; set; } = new();
}

public static class SessionManager
{
    private const int WM_CLOSE = 0x0010;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const uint GW_OWNER = 4;
    private const uint GW_CHILD = 5;
    private const int DWMWA_CLOAKED = 14;
    private const int SW_SHOWNORMAL = 1;
    private const int SW_SHOWMINIMIZED = 2;
    private const int SW_SHOWMAXIMIZED = 3;
    private const int SW_SHOWMINNOACTIVE = 7;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
    private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const int STARTF_USESHOWWINDOW = 0x00000001;

    private static readonly string LockFile = Path.Combine(SettingsManager.DataDir, "active_session.lock");
    private static readonly string SnapshotFile = Path.Combine(SettingsManager.DataDir, "normal_session.json");
    private static readonly object SnapshotLock = new();

    private static readonly Regex RxChromiumProfile = new(@"--profile-directory=(?:""([^""]+)""|([^\s""]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxFirefoxProfile = new(@"(?:^|\s)(-(?:P|profile))\s+(?:""([^""]+)""|([^\s""]+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> BrowserNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "chrome", "msedge", "firefox", "opera", "vivaldi"
    };

    private static readonly HashSet<string> ChromiumBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "chrome", "msedge", "opera", "vivaldi"
    };

    private static readonly HashSet<string> NoRawArgsApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord", "spotify", "slack", "teams", "ms-teams", "steam", "epicgameslauncher",
        "code", "telegram", "whatsapp", "obs64", "prism", "radeonsoftware", "amdrssrcext"
    };

    private static readonly HashSet<string> ProtectedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "zashik", "explorer", "taskmgr", "powershell", "pwsh", "cmd", "dotnet",
        "windowsterminal", "conhost", "applicationframehost", "textinputhost",
        "systemsettings", "shellexperiencehost", "startmenuexperiencehost", "searchhost",
        "dwm", "lsass", "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
        "registry", "secure system", "memory compression", "lockapp",
        "amdrsserv", "atiesrxx", "atieclxx", "wmiprvse"
    };

    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "DV2ControlHost", "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow",
        "PopupHost", "tooltips_class32"
    };

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint length, StringBuilder aumid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes, int ImpersonationLevel, int TokenType, out IntPtr phNewToken);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessWithTokenW(IntPtr hToken, int dwLogonFlags, string? lpApplicationName, StringBuilder lpCommandLine, int dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    private sealed class LiveWindowInfo
    {
        public IntPtr Hwnd { get; init; }
        public int Pid { get; init; }
        public string ProcessName { get; init; } = "";
        public string ExePath { get; init; } = "";
        public string ClassName { get; init; } = "";
        public string Title { get; init; } = "";
        public string CommandArgs { get; init; } = "";
        public string ProfileKey { get; init; } = "";
        public bool IsUwp { get; init; }
        public string AppUserModelId { get; init; } = "";
        public bool IsExplorerFolder { get; init; }
        public string? FolderPath { get; init; }
        public WINDOWPLACEMENT Placement { get; init; }
        public int ZOrder { get; init; }
    }

    public static bool HasCrashLock() => File.Exists(LockFile);

    public static void WriteCrashLock(string mode)
    {
        Directory.CreateDirectory(SettingsManager.DataDir);
        File.WriteAllText(LockFile, $"{mode}|{DateTime.Now:O}");
    }

    public static void ClearCrashLock()
    {
        if (File.Exists(LockFile)) File.Delete(LockFile);
    }

    public static bool HasRecentSnapshot()
    {
        var snap = LoadSnapshot();
        return snap != null && snap.Apps.Count > 0 && (DateTime.Now - snap.SavedAt).TotalHours <= 24;
    }

    public static bool HasActiveSession()
    {
        var snap = LoadSnapshot();
        return snap != null && snap.SessionActive && snap.Apps.Count > 0;
    }

    public static bool IsExplorerShellReady() => GetShellWindow() != IntPtr.Zero;

    public static async Task<(int closedCount, int skippedCount)> CaptureAndCloseAppsAsync(
        bool saveSnapshot,
        bool closeApps,
        bool forceCloseOnTimeout,
        bool preserveExistingBaseline,
        HashSet<string> whitelist,
        HashSet<int> frozenPids,
        HashSet<string>? explicitGroupKeys,
        HashSet<string>? excludedGroupKeys,
        bool closeWebView2,
        bool explorerWillBeHidden,
        Action<string> log)
    {
        var liveWindows = EnumerateUserWindows();
        var explorerFolders = EnumerateOpenExplorerFolders();
        var existing = preserveExistingBaseline ? LoadSnapshot() : null;
        bool keepingExistingBaseline = existing != null && existing.SessionActive && existing.Apps.Count > 0;

        var snapshot = keepingExistingBaseline
            ? existing!
            : new SessionSnapshot { SavedAt = DateTime.Now, SessionActive = true };

        // Map live windows into SnapshotItems (only add new items if keeping existing Normal baseline)
        if (saveSnapshot)
        {
            if (!keepingExistingBaseline)
            {
                snapshot.Apps.Clear();
                snapshot.SavedAt = DateTime.Now;
                snapshot.SessionActive = true;
            }

            foreach (var lw in liveWindows)
            {
                if (lw.IsExplorerFolder) continue;
                if (string.IsNullOrWhiteSpace(lw.ProcessName)) continue;
                if (lw.ProcessName.Equals("zashik", StringComparison.OrdinalIgnoreCase)) continue;
                if (!lw.IsUwp && (ProtectedApps.Contains(lw.ProcessName) || string.IsNullOrWhiteSpace(lw.ExePath))) continue;
                if (lw.IsUwp && string.IsNullOrWhiteSpace(lw.AppUserModelId)) continue;

                var itemKey = lw.IsUwp ? $"UWP::{lw.AppUserModelId}" : $"{lw.ExePath}|{lw.ProfileKey}";
                var item = snapshot.Apps.FirstOrDefault(a =>
                    !a.IsExplorerFolder &&
                    (a.IsUwp ? $"UWP::{a.AppUserModelId}" : $"{a.ExePath}|{a.ProfileKey}")
                        .Equals(itemKey, StringComparison.OrdinalIgnoreCase));

                if (item == null)
                {
                    item = new SnapshotItem
                    {
                        ProcessName = lw.ProcessName,
                        ExePath = lw.ExePath,
                        CommandArgs = lw.CommandArgs,
                        ProfileKey = lw.ProfileKey,
                        IsBrowser = BrowserNames.Contains(lw.ProcessName),
                        IsUwp = lw.IsUwp,
                        AppUserModelId = lw.AppUserModelId,
                        IsExplorerFolder = false,
                        WasClosedByZashik = false
                    };
                    snapshot.Apps.Add(item);
                }

                // When creating fresh Normal baseline, capture every window state
                if (!keepingExistingBaseline)
                {
                    item.Windows.Add(ToSnapshotWindow(lw.Title, lw.Placement, lw.ZOrder, null));
                }
                else if (item.Windows.Count == 0)
                {
                    item.Windows.Add(ToSnapshotWindow(lw.Title, lw.Placement, lw.ZOrder, null));
                }
            }

            // Capture open File Explorer folders (saved so Hide Explorer or Normal restore brings them back!)
            if (!keepingExistingBaseline || explorerWillBeHidden)
            {
                foreach (var ef in explorerFolders)
                {
                    if (string.IsNullOrWhiteSpace(ef.FolderPath)) continue;
                    string norm = ef.FolderPath.TrimEnd('\\');
                    bool already = snapshot.Apps.Any(a =>
                        a.IsExplorerFolder &&
                        !string.IsNullOrWhiteSpace(a.ProfileKey) &&
                        a.ProfileKey.Equals(norm, StringComparison.OrdinalIgnoreCase));
                    if (already) continue;

                    snapshot.Apps.Add(new SnapshotItem
                    {
                        ProcessName = "explorer",
                        ExePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                        ProfileKey = norm,
                        IsExplorerFolder = true,
                        WasClosedByZashik = false,
                        Windows = [ToSnapshotWindow(ef.Title, ef.Placement, ef.ZOrder, ef.FolderPath)]
                    });
                }
            }
        }

        if (explorerWillBeHidden)
        {
            foreach (var efItem in snapshot.Apps.Where(a => a.IsExplorerFolder))
                efItem.WasClosedByZashik = true;
        }

        // Determine window targets to close
        var winTargets = new List<LiveWindowInfo>();
        if (closeApps)
        {
            foreach (var lw in liveWindows)
            {
                if (lw.IsExplorerFolder) continue;
                if (lw.ProcessName.Equals("zashik", StringComparison.OrdinalIgnoreCase)) continue;
                if (!lw.IsUwp && ProtectedApps.Contains(lw.ProcessName)) continue;
                if (whitelist.Contains(lw.ProcessName) || frozenPids.Contains(lw.Pid)) continue;

                if (explicitGroupKeys != null)
                {
                    if (!explicitGroupKeys.Contains(lw.ProcessName)) continue;
                }
                else
                {
                    if (excludedGroupKeys != null && excludedGroupKeys.Contains(lw.ProcessName)) continue;
                }

                winTargets.Add(lw);
            }
        }

        // Helper / WebView2 targets
        var inspected = ProcessInspector.SnapshotAll();
        var helperTargets = new List<(Process Proc, string DisplayKey)>();
        int myPid = Environment.ProcessId;

        foreach (var p in Process.GetProcesses())
        {
            bool keep = false;
            try
            {
                if (p.Id == myPid) continue;
                string name = p.ProcessName;
                if (ProtectedApps.Contains(name) || whitelist.Contains(name) || frozenPids.Contains(p.Id)) continue;

                bool isWv2 = name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);
                string host = isWv2 && inspected.TryGetValue(p.Id, out var info) ? info.WebViewHost : "";
                string groupKey = isWv2 && !string.IsNullOrWhiteSpace(host) ? $"{name}::{host}" : name;
                string displayKey = isWv2 && !string.IsNullOrWhiteSpace(host) ? $"msedgewebview2 ({host})" : name;

                if (isWv2 && !string.IsNullOrWhiteSpace(host) && whitelist.Contains($"{name}:{host}"))
                    continue;

                if (explicitGroupKeys != null)
                {
                    if (!explicitGroupKeys.Contains(groupKey)) continue;
                    // Skip processes already handled by graceful WM_CLOSE window list
                    if (winTargets.Any(w => w.Pid == p.Id)) continue;
                    if (!isWv2 && p.MainWindowHandle != IntPtr.Zero) continue;
                    helperTargets.Add((p, displayKey));
                    keep = true;
                }
                else if (isWv2 && closeWebView2)
                {
                    if (excludedGroupKeys != null && (excludedGroupKeys.Contains(groupKey) || excludedGroupKeys.Contains(name)))
                        continue;
                    helperTargets.Add((p, displayKey));
                    keep = true;
                }
            }
            catch { }
            finally { if (!keep) p.Dispose(); }
        }

        int closed = 0;
        int skipped = 0;

        // Gracefully close every targeted window via WM_CLOSE simultaneously
        if (closeApps && winTargets.Count > 0)
        {
            foreach (var wt in winTargets)
            {
                try { PostMessage(wt.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
            }

            // Poll up to 3.5s so browsers flush tabs cleanly
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3500)
            {
                bool anyVisible = winTargets.Any(w => IsWindow(w.Hwnd) && IsWindowVisible(w.Hwnd));
                if (!anyVisible) break;
                await Task.Delay(150);
            }

            var closedAppsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skippedAppsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var group in winTargets.GroupBy(w => w.IsUwp ? $"UWP::{w.AppUserModelId}" : $"{w.ExePath}|{w.ProfileKey}", StringComparer.OrdinalIgnoreCase))
            {
                var sample = group.First();
                var stillOpen = group.Where(w => IsWindow(w.Hwnd) && IsWindowVisible(w.Hwnd)).ToList();

                if (stillOpen.Count == 0)
                {
                    if (closedAppsSet.Add(sample.ProcessName)) closed++;
                    MarkClosedInSnapshot(snapshot, sample, true);
                }
                else if (forceCloseOnTimeout)
                {
                    foreach (var w in stillOpen)
                    {
                        try
                        {
                            using var p = Process.GetProcessById(w.Pid);
                            p.Kill(entireProcessTree: true);
                        }
                        catch { }
                    }
                    if (closedAppsSet.Add(sample.ProcessName)) closed++;
                    MarkClosedInSnapshot(snapshot, sample, true);
                }
                else
                {
                    if (skippedAppsSet.Add(sample.ProcessName))
                    {
                        skipped++;
                        log($"Skipped {sample.ProcessName} (still open / unsaved prompt).");
                    }
                    MarkClosedInSnapshot(snapshot, sample, false);
                }
            }
        }

        // Persist updated Normal baseline snapshot
        if (saveSnapshot && snapshot.Apps.Count > 0)
        {
            SaveSnapshot(snapshot);
            int totalClosedTracked = snapshot.Apps.Count(a => a.WasClosedByZashik);
            int totalWinTracked = snapshot.Apps.Sum(a => a.Windows.Count);
            log(keepingExistingBaseline
                ? $"Session baseline kept intact ({snapshot.Apps.Count} app(s), {totalClosedTracked} pending restore)."
                : $"Snapshot saved: {snapshot.Apps.Count} app(s) / {totalWinTracked} window(s) recorded.");
        }

        // Close WebView2 / background helper targets
        if (helperTargets.Count > 0)
        {
            foreach (var (proc, _) in helperTargets)
            {
                try { if (proc.MainWindowHandle != IntPtr.Zero) proc.CloseMainWindow(); } catch { }
            }

            await Task.Delay(400);

            var helperCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (proc, displayKey) in helperTargets)
            {
                try
                {
                    proc.Refresh();
                    if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                    helperCounts[displayKey] = helperCounts.GetValueOrDefault(displayKey) + 1;
                }
                catch { }
                finally { proc.Dispose(); }
            }

            foreach (var kv in helperCounts)
            {
                closed++;
                log($"Closed helper: {kv.Key} ({kv.Value} proc(s)).");
            }
        }

        return (closed, skipped);
    }

    public static async Task<int> RestoreLastSnapshotAsync(Action<string> log, bool restoreOnlyClosedByZashik = true)
    {
        var snap = LoadSnapshot();
        if (snap == null || snap.Apps.Count == 0)
        {
            log("No saved session found to restore.");
            return 0;
        }

        // Ensure Explorer shell is ready before restoring folders / de-elevated apps
        for (int i = 0; i < 20 && GetShellWindow() == IntPtr.Zero; i++)
            await Task.Delay(200);

        var openWindowsBefore = EnumerateUserWindows();
        var openFoldersBefore = EnumerateOpenExplorerFolders()
            .Where(f => !string.IsNullOrWhiteSpace(f.FolderPath))
            .Select(f => f.FolderPath!.TrimEnd('\\'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = snap.Apps
            .Where(a => !restoreOnlyClosedByZashik || a.WasClosedByZashik)
            .OrderByDescending(a => a.Windows.Count > 0 ? a.Windows.Max(w => w.ZOrder) : 0)
            .ToList();

        if (candidates.Count == 0)
        {
            snap.SessionActive = false;
            SaveSnapshot(snap);
            log("No closed apps needed restoring — existing windows kept intact.");
            return 0;
        }

        int launched = 0;
        var pendingPlacements = new List<(SnapshotItem Item, HashSet<IntPtr> KnownBefore)>();

        foreach (var app in candidates)
        {
            try
            {
                if (app.IsExplorerFolder)
                {
                    string folder = app.ProfileKey.TrimEnd('\\');
                    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
                    if (openFoldersBefore.Contains(folder)) continue;

                    string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    if (LaunchDeElevated(explorerExe, $"\"{folder}\"", SW_SHOWNORMAL))
                    {
                        launched++;
                        openFoldersBefore.Add(folder);
                        if (app.Windows.Count == 1)
                        {
                            var known = openWindowsBefore.Select(w => w.Hwnd).ToHashSet();
                            pendingPlacements.Add((app, known));
                        }
                    }
                    continue;
                }

                if (app.IsUwp)
                {
                    if (string.IsNullOrWhiteSpace(app.AppUserModelId)) continue;
                    bool alreadyOpen = openWindowsBefore.Any(w =>
                        w.IsUwp && w.AppUserModelId.Equals(app.AppUserModelId, StringComparison.OrdinalIgnoreCase));
                    if (alreadyOpen) continue;

                    string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    int showCmd = app.Windows.Count == 1 ? ToLaunchShowCmd(app.Windows[0].ShowCmd) : SW_SHOWNORMAL;
                    if (LaunchDeElevated(explorerExe, $"shell:AppsFolder\\{app.AppUserModelId}", showCmd))
                    {
                        launched++;
                        if (app.Windows.Count == 1)
                            pendingPlacements.Add((app, openWindowsBefore.Select(w => w.Hwnd).ToHashSet()));
                    }
                    continue;
                }

                // Classic Win32 / Browser / Electron: check VISIBLE WINDOWS, NOT headless process names!
                bool hasVisibleWindow = openWindowsBefore.Any(w =>
                    !w.IsExplorerFolder &&
                    w.ProcessName.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(app.ProfileKey) ||
                     w.ProfileKey.Equals(app.ProfileKey, StringComparison.OrdinalIgnoreCase)));

                if (hasVisibleWindow) continue;
                if (string.IsNullOrWhiteSpace(app.ExePath) || !File.Exists(app.ExePath)) continue;

                string args = BuildRestoreArgs(app);
                int launchShow = app.Windows.Count == 1 ? ToLaunchShowCmd(app.Windows[0].ShowCmd) : SW_SHOWNORMAL;

                if (LaunchDeElevated(app.ExePath, args, launchShow))
                {
                    launched++;
                    // For single-window apps (including single-window browsers), restore exact position & state!
                    if (app.Windows.Count == 1)
                        pendingPlacements.Add((app, openWindowsBefore.Select(w => w.Hwnd).ToHashSet()));
                }
            }
            catch (Exception ex)
            {
                log($"Restore skipped for {app.ProcessName}: {ex.Message}");
            }
        }

        // Wait up to 6s for newly launched windows and apply exact ShowCmd + bounds
        if (pendingPlacements.Count > 0)
        {
            var done = new HashSet<int>();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 6000 && done.Count < pendingPlacements.Count)
            {
                await Task.Delay(300);
                var nowWindows = EnumerateUserWindows();
                var nowFolders = EnumerateOpenExplorerFolders();

                for (int i = 0; i < pendingPlacements.Count; i++)
                {
                    if (done.Contains(i)) continue;
                    var (item, knownBefore) = pendingPlacements[i];
                    var targetState = item.Windows[0];

                    IntPtr foundHwnd = IntPtr.Zero;
                    if (item.IsExplorerFolder)
                    {
                        string norm = item.ProfileKey.TrimEnd('\\');
                        var match = nowFolders.FirstOrDefault(f =>
                            !string.IsNullOrWhiteSpace(f.FolderPath) &&
                            f.FolderPath.TrimEnd('\\').Equals(norm, StringComparison.OrdinalIgnoreCase));
                        if (match != null) foundHwnd = match.Hwnd;
                    }
                    else if (item.IsUwp)
                    {
                        var match = nowWindows.FirstOrDefault(w =>
                            !knownBefore.Contains(w.Hwnd) && w.IsUwp &&
                            w.AppUserModelId.Equals(item.AppUserModelId, StringComparison.OrdinalIgnoreCase));
                        if (match != null) foundHwnd = match.Hwnd;
                    }
                    else
                    {
                        var match = nowWindows.FirstOrDefault(w =>
                            !knownBefore.Contains(w.Hwnd) && !w.IsExplorerFolder &&
                            w.ProcessName.Equals(item.ProcessName, StringComparison.OrdinalIgnoreCase));
                        if (match != null) foundHwnd = match.Hwnd;
                    }

                    if (foundHwnd != IntPtr.Zero)
                    {
                        ApplyWindowPlacementSafe(foundHwnd, targetState);
                        done.Add(i);
                    }
                }
            }
        }

        // Keep file as backup for manual Restore button, but mark session no longer active
        snap.SessionActive = false;
        SaveSnapshot(snap);

        log(launched > 0
            ? $"Restored {launched} app/folder window(s) to their saved state."
            : "All saved windows were already open.");
        return launched;
    }

    private static void MarkClosedInSnapshot(SessionSnapshot snapshot, LiveWindowInfo sample, bool wasClosed)
    {
        string key = sample.IsUwp ? $"UWP::{sample.AppUserModelId}" : $"{sample.ExePath}|{sample.ProfileKey}";
        var item = snapshot.Apps.FirstOrDefault(a =>
            !a.IsExplorerFolder &&
            (a.IsUwp ? $"UWP::{a.AppUserModelId}" : $"{a.ExePath}|{a.ProfileKey}")
                .Equals(key, StringComparison.OrdinalIgnoreCase));
        if (item != null && wasClosed)
            item.WasClosedByZashik = true;
    }

    private static string BuildRestoreArgs(SnapshotItem app)
    {
        if (ChromiumBrowsers.Contains(app.ProcessName))
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(app.CommandArgs)) parts.Add(app.CommandArgs.Trim());
            if (!parts.Any(p => p.Contains("--restore-last-session", StringComparison.OrdinalIgnoreCase)))
                parts.Add("--restore-last-session");
            return string.Join(" ", parts);
        }
        return app.CommandArgs?.Trim() ?? "";
    }

    private static (string SafeArgs, string ProfileKey) ExtractSafeArgsAndProfile(string procName, string exePath, string? rawCmd)
    {
        if (string.IsNullOrWhiteSpace(rawCmd)) return ("", "");

        if (ChromiumBrowsers.Contains(procName))
        {
            var m = RxChromiumProfile.Match(rawCmd);
            if (m.Success)
            {
                string prof = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                return ($"--profile-directory=\"{prof}\"", prof);
            }
            return ("", "");
        }

        if (procName.Equals("firefox", StringComparison.OrdinalIgnoreCase))
        {
            var m = RxFirefoxProfile.Match(rawCmd);
            if (m.Success)
            {
                string flag = m.Groups[1].Value;
                string prof = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                return ($"{flag} \"{prof}\"", prof);
            }
            return ("", "");
        }

        if (NoRawArgsApps.Contains(procName)) return ("", "");

        // Windows 11 tabbed Notepad restores tabs automatically without duplicating args
        if (procName.Equals("notepad", StringComparison.OrdinalIgnoreCase) && Environment.OSVersion.Version.Build >= 22000)
            return ("", "");

        string remainder = StripLeadingExe(rawCmd, exePath).Trim();
        if (string.IsNullOrWhiteSpace(remainder)) return ("", "");

        string lower = remainder.ToLowerInvariant();
        if (lower.Contains("--type=") || lower.Contains("-embedding") || lower.Contains("/embedding") ||
            lower.Contains("-servername:") || lower.Contains("--no-sandbox") || lower.Contains("--single-process"))
            return ("", "");

        return (remainder.Length <= 512 ? remainder : "", "");
    }

    private static string StripLeadingExe(string cmd, string exePath)
    {
        string trimmed = cmd.TrimStart();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 0 ? trimmed[(end + 1)..] : "";
        }
        if (!string.IsNullOrWhiteSpace(exePath) && trimmed.StartsWith(exePath, StringComparison.OrdinalIgnoreCase))
            return trimmed[exePath.Length..];
        int sp = trimmed.IndexOf(' ');
        return sp > 0 ? trimmed[(sp + 1)..] : "";
    }

    private static List<LiveWindowInfo> EnumerateUserWindows()
    {
        var list = new List<LiveWindowInfo>();
        int zOrder = 0;

        EnumWindows((hWnd, _) =>
        {
            try
            {
                if (!IsWindowVisible(hWnd)) return true;
                if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero) return true;

                long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                    return true;

                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                int titleLen = GetWindowTextLength(hWnd);
                if (titleLen <= 0) return true;

                var clsSb = new StringBuilder(128);
                GetClassName(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (ShellWindowClasses.Contains(cls)) return true;

                // Explorer folders are handled separately via Shell.Application COM
                if (cls.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("ExploreWClass", StringComparison.OrdinalIgnoreCase))
                    return true;

                var titleSb = new StringBuilder(Math.Min(titleLen + 2, 260));
                GetWindowText(hWnd, titleSb, titleSb.Capacity);
                string title = titleSb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(title)) return true;

                GetWindowThreadProcessId(hWnd, out uint rawPid);
                if (rawPid == 0) return true;

                bool isUwp = false;
                string aumid = "";
                int realPid = (int)rawPid;

                if (cls.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                {
                    IntPtr child = GetWindow(hWnd, GW_CHILD);
                    if (child != IntPtr.Zero)
                    {
                        GetWindowThreadProcessId(child, out uint childPid);
                        if (childPid != 0 && childPid != rawPid)
                            realPid = (int)childPid;
                    }
                    aumid = TryGetAumid(realPid);
                    if (string.IsNullOrWhiteSpace(aumid)) return true;
                    isUwp = true;
                }

                string procName = "";
                string exePath = "";
                try
                {
                    using var p = Process.GetProcessById(realPid);
                    procName = p.ProcessName;
                    if (!isUwp) exePath = TryGetExePath(p) ?? "";
                }
                catch { return true; }

                if (string.IsNullOrWhiteSpace(procName)) return true;
                if (procName.Equals("zashik", StringComparison.OrdinalIgnoreCase)) return true;

                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (!GetWindowPlacement(hWnd, ref wp))
                    wp.showCmd = SW_SHOWNORMAL;

                string safeArgs = "";
                string profileKey = "";
                if (!isUwp)
                {
                    string? rawCmd = ProcessInspector.TryGetCommandLine(realPid);
                    (safeArgs, profileKey) = ExtractSafeArgsAndProfile(procName, exePath, rawCmd);
                }

                list.Add(new LiveWindowInfo
                {
                    Hwnd = hWnd,
                    Pid = realPid,
                    ProcessName = procName,
                    ExePath = exePath,
                    ClassName = cls,
                    Title = title,
                    CommandArgs = safeArgs,
                    ProfileKey = profileKey,
                    IsUwp = isUwp,
                    AppUserModelId = aumid,
                    Placement = wp,
                    ZOrder = zOrder++
                });
            }
            catch { }
            return true;
        }, IntPtr.Zero);

        return list;
    }

    private static List<LiveWindowInfo> EnumerateOpenExplorerFolders()
    {
        var results = new List<LiveWindowInfo>();
        object? shell = null;
        object? windows = null;

        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return results;

            shell = Activator.CreateInstance(shellType);
            if (shell == null) return results;

            windows = shellType.InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
            if (windows == null) return results;

            int count = Convert.ToInt32(windows.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, windows, null));
            for (int i = 0; i < count; i++)
            {
                object? win = null;
                try
                {
                    win = windows.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, windows, [i]);
                    if (win == null) continue;

                    string url = win.GetType().InvokeMember("LocationURL", BindingFlags.GetProperty, null, win, null)?.ToString() ?? "";
                    if (!url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) continue;

                    string localPath = new Uri(url).LocalPath;
                    if (string.IsNullOrWhiteSpace(localPath) || !Directory.Exists(localPath)) continue;

                    long hwndVal = Convert.ToInt64(win.GetType().InvokeMember("HWND", BindingFlags.GetProperty, null, win, null));
                    var hWnd = new IntPtr(hwndVal);
                    var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                    if (hWnd == IntPtr.Zero || !GetWindowPlacement(hWnd, ref wp))
                        wp.showCmd = SW_SHOWNORMAL;

                    string title = win.GetType().InvokeMember("LocationName", BindingFlags.GetProperty, null, win, null)?.ToString() ?? localPath;
                    results.Add(new LiveWindowInfo
                    {
                        Hwnd = hWnd,
                        ProcessName = "explorer",
                        Title = title,
                        IsExplorerFolder = true,
                        FolderPath = localPath,
                        Placement = wp,
                        ZOrder = i
                    });
                }
                catch { }
                finally
                {
                    if (win != null && Marshal.IsComObject(win)) Marshal.FinalReleaseComObject(win);
                }
            }
        }
        catch { }
        finally
        {
            if (windows != null && Marshal.IsComObject(windows)) Marshal.FinalReleaseComObject(windows);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }

        return results;
    }

    private static SnapshotWindow ToSnapshotWindow(string title, WINDOWPLACEMENT wp, int zOrder, string? folderPath) =>
        new()
        {
            Title = title,
            Flags = wp.flags,
            ShowCmd = wp.showCmd,
            Left = wp.rcNormalPosition.Left,
            Top = wp.rcNormalPosition.Top,
            Right = wp.rcNormalPosition.Right,
            Bottom = wp.rcNormalPosition.Bottom,
            ZOrder = zOrder,
            FolderPath = folderPath
        };

    private static int ToLaunchShowCmd(int savedShowCmd) => savedShowCmd switch
    {
        SW_SHOWMINIMIZED => SW_SHOWMINNOACTIVE,
        SW_SHOWMAXIMIZED => SW_SHOWMAXIMIZED,
        _ => SW_SHOWNORMAL
    };

    private static void ApplyWindowPlacementSafe(IntPtr hWnd, SnapshotWindow state)
    {
        try
        {
            if (!IsWindow(hWnd)) return;
            int targetShow = ToLaunchShowCmd(state.ShowCmd);

            int vsLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vsTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vsRight = vsLeft + GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vsBottom = vsTop + GetSystemMetrics(SM_CYVIRTUALSCREEN);

            int w = state.Right - state.Left;
            int h = state.Bottom - state.Top;
            bool boundsValid = w >= 120 && h >= 80 &&
                               state.Right > vsLeft + 40 && state.Left < vsRight - 40 &&
                               state.Bottom > vsTop + 40 && state.Top < vsBottom - 40;

            if (boundsValid)
            {
                var wp = new WINDOWPLACEMENT
                {
                    length = Marshal.SizeOf<WINDOWPLACEMENT>(),
                    flags = state.Flags,
                    showCmd = targetShow,
                    rcNormalPosition = new RECT
                    {
                        Left = state.Left,
                        Top = state.Top,
                        Right = state.Right,
                        Bottom = state.Bottom
                    }
                };
                SetWindowPlacement(hWnd, ref wp);
            }
            else
            {
                ShowWindow(hWnd, targetShow);
            }
        }
        catch { }
    }

    private static bool LaunchDeElevated(string exePath, string args, int showCmd)
    {
        // When Zashik runs elevated, launch restored apps using Explorer's standard user token
        if (SystemOptimizer.IsAdministrator())
        {
            IntPtr hShellWnd = GetShellWindow();
            if (hShellWnd != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hShellWnd, out uint shellPid);
                if (shellPid != 0 && TryCreateWithProcessToken((int)shellPid, exePath, args, showCmd))
                    return true;
            }
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = true,
                WindowStyle = showCmd switch
                {
                    SW_SHOWMAXIMIZED => ProcessWindowStyle.Maximized,
                    SW_SHOWMINNOACTIVE or SW_SHOWMINIMIZED => ProcessWindowStyle.Minimized,
                    _ => ProcessWindowStyle.Normal
                }
            };
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    private static bool TryCreateWithProcessToken(int tokenSourcePid, string exePath, string args, int showCmd)
    {
        IntPtr hProc = IntPtr.Zero;
        IntPtr hToken = IntPtr.Zero;
        IntPtr hPrimary = IntPtr.Zero;
        var pi = new PROCESS_INFORMATION();

        try
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, tokenSourcePid);
            if (hProc == IntPtr.Zero) return false;

            if (!OpenProcessToken(hProc, TOKEN_DUPLICATE | TOKEN_QUERY, out hToken))
                return false;

            if (!DuplicateTokenEx(
                    hToken,
                    TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID | MAXIMUM_ALLOWED,
                    IntPtr.Zero, SecurityImpersonation, TokenPrimary, out hPrimary))
                return false;

            var si = new STARTUPINFOW
            {
                cb = Marshal.SizeOf<STARTUPINFOW>(),
                lpDesktop = @"winsta0\default",
                dwFlags = STARTF_USESHOWWINDOW,
                wShowWindow = (short)showCmd
            };

            var cmdLine = new StringBuilder(string.IsNullOrWhiteSpace(args) ? $"\"{exePath}\"" : $"\"{exePath}\" {args}");
            string? workDir = Path.GetDirectoryName(exePath);

            bool ok = CreateProcessWithTokenW(hPrimary, 0, null, cmdLine, 0, IntPtr.Zero, workDir, ref si, out pi);
            return ok;
        }
        catch { return false; }
        finally
        {
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            if (hPrimary != IntPtr.Zero) CloseHandle(hPrimary);
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }

    private static string TryGetAumid(int pid)
    {
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return "";
        try
        {
            uint len = 260;
            var sb = new StringBuilder((int)len);
            int status = GetApplicationUserModelId(hProc, ref len, sb);
            return status == 0 ? sb.ToString() : "";
        }
        catch { return ""; }
        finally { CloseHandle(hProc); }
    }

    private static string? TryGetExePath(Process p)
    {
        try { return p.MainModule?.FileName; }
        catch { return null; }
    }

    private static SessionSnapshot? LoadSnapshot()
    {
        lock (SnapshotLock)
        {
            try
            {
                if (!File.Exists(SnapshotFile)) return null;
                return JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(SnapshotFile));
            }
            catch { return null; }
        }
    }

    private static void SaveSnapshot(SessionSnapshot snapshot)
    {
        lock (SnapshotLock)
        {
            try
            {
                Directory.CreateDirectory(SettingsManager.DataDir);
                File.WriteAllText(SnapshotFile, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
