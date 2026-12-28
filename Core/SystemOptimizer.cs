using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Zashik.Core;

public record SavedRegValue(bool Existed, int Value);
public record FrozenProcRecord(int Pid, string ProcessName, long StartTimeTicks);
public record EcoProcRecord(int Pid, string ProcessName, long StartTimeTicks, int OriginalPriority);

public class OriginalSystemState
{
    public string? OriginalPowerPlanGuid { get; set; }
    public int? OriginalTransparency { get; set; }
    public List<string> StoppedServices { get; set; } = new();
    public bool ExplorerWasHidden { get; set; }
    public bool TimerBoosted { get; set; }
    public Dictionary<string, SavedRegValue> SavedSearchReg { get; set; } = new();
    public List<FrozenProcRecord> FrozenProcesses { get; set; } = new();
    public List<EcoProcRecord> EcoProcesses { get; set; } = new();
}

public static class SystemOptimizer
{
    private const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly (string KeyPath, string ValueName, int GamingValue)[] SearchWebTargets =
    [
        (@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1),
        (@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0),
        (@"Software\Microsoft\Windows\CurrentVersion\Search", "CortanaConsent", 0),
        (@"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0)
    ];

    private static readonly string[] AmdOverlayProcesses = ["RadeonSoftware", "AMDRSSrcExt"];

    private static readonly HashSet<string> NeverEcoProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "system", "zashik", "explorer", "svchost", "services", "csrss", "smss",
        "wininit", "winlogon", "dwm", "lsass", "registry", "secure system", "memory compression",
        "msmpeng", "nissrv", "securityhealthservice", "audiodg", "amdrsserv", "atiesrxx", "atieclxx",
        "startmenuexperiencehost", "searchhost", "shellexperiencehost", "taskmgr",
        "powershell", "pwsh", "cmd", "dotnet", "conhost", "windowsterminal"
    };

    private static readonly string StateFile = Path.Combine(SettingsManager.DataDir, "original_state.json");
    private static readonly string EmergencyBatPath = Path.Combine(SettingsManager.DataDir, "Emergency_Reset.bat");

    public static readonly string[] Tier1SafeServices =
    [
        "SysMain", "WSearch", "DiagTrack", "dmwappushservice",
        "diagnosticshub.standardcollector.service", "WerSvc",
        "DoSvc", "BITS", "DPS", "Fax", "RemoteRegistry", "lfsvc", "tzautoupdate"
    ];

    private static bool _timerActive;

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public static bool HasPendingRestoreState() => File.Exists(StateFile) || _timerActive;

    public static HashSet<int> GetFrozenPids()
    {
        var state = LoadState();
        var set = new HashSet<int>();
        if (state == null || state.FrozenProcesses.Count == 0) return set;

        foreach (var rec in state.FrozenProcesses)
        {
            if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
            {
                set.Add(rec.Pid);
                proc?.Dispose();
            }
        }
        return set;
    }

    public static HashSet<int> GetEcoPids()
    {
        var state = LoadState();
        var set = new HashSet<int>();
        if (state == null || state.EcoProcesses.Count == 0) return set;

        foreach (var rec in state.EcoProcesses)
        {
            if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
            {
                set.Add(rec.Pid);
                proc?.Dispose();
            }
        }
        return set;
    }

    public static int FreezePids(string processName, IEnumerable<int> pids, Action<string> log)
    {
        var state = LoadState() ?? new OriginalSystemState();
        int frozen = 0;

        foreach (int pid in pids.Distinct())
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!proc.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase)) continue;
                long ticks = TryGetStartTicks(proc);

                if (MemoryHelper.SuspendProcessByPid(pid))
                {
                    MemoryHelper.TrimProcessByPid(pid);
                    if (!state.FrozenProcesses.Any(x => x.Pid == pid))
                        state.FrozenProcesses.Add(new FrozenProcRecord(pid, proc.ProcessName, ticks));
                    frozen++;
                }
            }
            catch { }
        }

        if (frozen > 0)
        {
            SaveState(state);
            log($"Frozen {processName} ({frozen} proc(s)) — ~0% CPU until Resume or Normal Mode.");
        }
        else
        {
            log($"Could not freeze {processName} (try 'Run as Admin' if elevated).");
        }
        return frozen;
    }

    public static int ResumePids(string processName, IEnumerable<int> pids, Action<string> log)
    {
        var state = LoadState();
        if (state == null || state.FrozenProcesses.Count == 0) return 0;

        var pidSet = pids.ToHashSet();
        int resumed = 0;
        var remaining = new List<FrozenProcRecord>();

        foreach (var rec in state.FrozenProcesses)
        {
            if (!pidSet.Contains(rec.Pid)) { remaining.Add(rec); continue; }

            if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
            {
                using (proc)
                {
                    if (MemoryHelper.ResumeProcessByPid(rec.Pid)) resumed++;
                    else remaining.Add(rec);
                }
            }
        }

        state.FrozenProcesses = remaining;
        if (IsStateEmpty(state)) ClearState();
        else SaveState(state);

        if (resumed > 0) log($"Resumed {processName} ({resumed} proc(s)).");
        return resumed;
    }

    public static int ApplyEcoToPids(string processName, IEnumerable<int> pids, Action<string> log)
    {
        if (NeverEcoProcesses.Contains(processName)) return 0;
        var state = LoadState() ?? new OriginalSystemState();
        int applied = 0;

        foreach (int pid in pids.Distinct())
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!proc.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase)) continue;
                int origPrio = (int)proc.PriorityClass;
                long ticks = TryGetStartTicks(proc);

                bool ecoOk = MemoryHelper.SetEcoQos(pid, true);
                bool prioOk = false;
                try
                {
                    proc.PriorityClass = ProcessPriorityClass.BelowNormal;
                    prioOk = true;
                }
                catch { }

                if (ecoOk || prioOk)
                {
                    if (!state.EcoProcesses.Any(x => x.Pid == pid))
                        state.EcoProcesses.Add(new EcoProcRecord(pid, proc.ProcessName, ticks, origPrio));
                    applied++;
                }
            }
            catch { }
        }

        if (applied > 0)
        {
            SaveState(state);
            log($"EcoQoS applied to {processName} ({applied} proc(s)) — CPU spikes limited.");
        }
        else
        {
            log($"Could not apply EcoQoS to {processName} (try 'Run as Admin').");
        }
        return applied;
    }

    public static int RemoveEcoFromPids(string processName, IEnumerable<int> pids, Action<string> log)
    {
        var state = LoadState();
        if (state == null || state.EcoProcesses.Count == 0) return 0;

        var pidSet = pids.ToHashSet();
        int restored = 0;
        var remaining = new List<EcoProcRecord>();

        foreach (var rec in state.EcoProcesses)
        {
            if (!pidSet.Contains(rec.Pid)) { remaining.Add(rec); continue; }

            if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
            {
                using (proc)
                {
                    MemoryHelper.SetEcoQos(rec.Pid, false);
                    try { proc!.PriorityClass = (ProcessPriorityClass)rec.OriginalPriority; } catch { }
                    restored++;
                }
            }
        }

        state.EcoProcesses = remaining;
        if (IsStateEmpty(state)) ClearState();
        else SaveState(state);

        if (restored > 0) log($"Restored normal CPU priority for {processName} ({restored} proc(s)).");
        return restored;
    }

    private static int ApplyEcoToBackgroundApps(OriginalSystemState state, HashSet<string> protectedOrGameNames, Action<string> log)
    {
        int myPid = Environment.ProcessId;
        var frozen = state.FrozenProcesses.Select(x => x.Pid).ToHashSet();
        int count = 0;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id == myPid || proc.SessionId == 0 || frozen.Contains(proc.Id)) continue;
                string name = proc.ProcessName;
                if (NeverEcoProcesses.Contains(name) || protectedOrGameNames.Contains(name)) continue;
                if (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)) continue;
                if (proc.WorkingSet64 < 30L * 1024 * 1024) continue;

                int origPrio = (int)proc.PriorityClass;
                long ticks = TryGetStartTicks(proc);

                bool ecoOk = MemoryHelper.SetEcoQos(proc.Id, true);
                bool prioOk = false;
                try
                {
                    if (proc.PriorityClass == ProcessPriorityClass.Normal || proc.PriorityClass == ProcessPriorityClass.AboveNormal)
                    {
                        proc.PriorityClass = ProcessPriorityClass.BelowNormal;
                        prioOk = true;
                    }
                }
                catch { }

                if (ecoOk || prioOk)
                {
                    if (!state.EcoProcesses.Any(x => x.Pid == proc.Id))
                        state.EcoProcesses.Add(new EcoProcRecord(proc.Id, name, ticks, origPrio));
                    count++;
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        if (count > 0) log($"EcoQoS applied to {count} remaining background proc(s) (games stay full speed).");
        return count;
    }

    private static bool IsMatchingAliveProcess(int pid, string name, long startTicks, out Process? proc)
    {
        proc = null;
        try
        {
            var p = Process.GetProcessById(pid);
            if (!p.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                p.Dispose();
                return false;
            }
            if (startTicks != 0)
            {
                long liveTicks = TryGetStartTicks(p);
                if (liveTicks != 0 && Math.Abs(liveTicks - startTicks) > TimeSpan.FromSeconds(2).Ticks)
                {
                    p.Dispose();
                    return false;
                }
            }
            proc = p;
            return true;
        }
        catch { return false; }
    }

    private static long TryGetStartTicks(Process p)
    {
        try { return p.StartTime.ToUniversalTime().Ticks; }
        catch { return 0; }
    }

    private static bool IsStateEmpty(OriginalSystemState s) =>
        string.IsNullOrWhiteSpace(s.OriginalPowerPlanGuid) &&
        !s.OriginalTransparency.HasValue &&
        s.StoppedServices.Count == 0 &&
        !s.ExplorerWasHidden &&
        !s.TimerBoosted &&
        s.SavedSearchReg.Count == 0 &&
        s.FrozenProcesses.Count == 0 &&
        s.EcoProcesses.Count == 0;

    public static void EnsureEmergencyResetScript()
    {
        string bat = """
            @echo off
            title Zashik Emergency Reset
            echo [Zashik] Restoring Windows to Normal State...
            powercfg /setactive 381b4222-f694-41f0-9685-ff5bb260df2e >nul 2>&1
            reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize" /v EnableTransparency /t REG_DWORD /d 1 /f >nul 2>&1
            reg delete "HKCU\Software\Policies\Microsoft\Windows\Explorer" /v DisableSearchBoxSuggestions /f >nul 2>&1
            reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Search" /v BingSearchEnabled /t REG_DWORD /d 1 /f >nul 2>&1
            reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings" /v IsDynamicSearchBoxEnabled /t REG_DWORD /d 1 /f >nul 2>&1
            sc.exe start SysMain >nul 2>&1
            sc.exe start WSearch >nul 2>&1
            sc.exe start Spooler >nul 2>&1
            sc.exe start BITS >nul 2>&1
            sc.exe start DoSvc >nul 2>&1
            sc.exe start DPS >nul 2>&1
            sc.exe start DiagTrack >nul 2>&1
            sc.exe start WerSvc >nul 2>&1
            sc.exe start bthserv >nul 2>&1
            sc.exe start CDPSvc >nul 2>&1
            sc.exe start GamingServices >nul 2>&1
            tasklist /FI "IMAGENAME eq explorer.exe" | find /I "explorer.exe" >nul || start explorer.exe
            del /f /q "%LOCALAPPDATA%\Zashik\active_session.lock" >nul 2>&1
            echo [Zashik] Done! Restart PC if any app was left frozen.
            pause
            """;
        try
        {
            Directory.CreateDirectory(SettingsManager.DataDir);
            File.WriteAllText(EmergencyBatPath, bat);
        }
        catch { }
    }

    public static string GetEmergencyBatFolder() => SettingsManager.DataDir;

    public static void OpenDefenderSettings(Action<string> log)
    {
        try
        {
            Process.Start(new ProcessStartInfo("windowsdefender://threatsettings") { UseShellExecute = true });
            log("Opened Windows Security Threat Settings.");
        }
        catch (Exception ex)
        {
            log($"Could not open Windows Security: {ex.Message}");
        }
    }

    public static async Task ApplyOptimizationsAsync(
        AppSettings s, HashSet<string> whitelist, HashSet<string> gameNames, bool allowHideExplorer, Action<string> log)
    {
        var state = LoadState() ?? new OriginalSystemState();
        bool isAdmin = IsAdministrator();

        if (s.T4_HighPerfPower)
        {
            string? currentGuid = await GetActivePowerPlanGuidAsync();
            if (!string.IsNullOrWhiteSpace(currentGuid) && string.IsNullOrWhiteSpace(state.OriginalPowerPlanGuid))
                state.OriginalPowerPlanGuid = currentGuid;

            var (ok, _) = await RunCmdAsync("powercfg", $"/setactive {HighPerfGuid}", 3000);
            log(ok ? "Power Plan -> High Performance." : "Power Plan skipped (High Performance unavailable).");
        }

        var targetServices = new List<string>();
        if (s.T5_PauseTier1Services) targetServices.AddRange(Tier1SafeServices);
        if (s.S2_PrintSpooler) targetServices.Add("Spooler");
        if (s.S2_Bluetooth) targetServices.AddRange(["bthserv", "BthAvctpSvc", "BTAGService"]);
        if (s.S2_XboxGamingServices) targetServices.AddRange(["GamingServices", "XblAuthManager", "XblGameSave", "XboxNetApiSvc"]);
        if (s.S2_PhoneLinkCdp) targetServices.Add("CDPSvc");

        if (targetServices.Count > 0)
        {
            if (!isAdmin)
            {
                log("Services skipped (Click 'Run as Admin' to pause services).");
            }
            else
            {
                int paused = 0;
                foreach (var svc in targetServices.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (await IsServiceRunningAsync(svc))
                    {
                        var (ok, _) = await RunCmdAsync("sc.exe", $"stop {svc}", 2500);
                        if (ok)
                        {
                            if (!state.StoppedServices.Contains(svc, StringComparer.OrdinalIgnoreCase))
                                state.StoppedServices.Add(svc);
                            paused++;
                        }
                    }
                }
                log(paused > 0 ? $"Paused {paused} background service(s)." : "Target services already stopped.");
            }
        }

        if (s.T8_TimerResolution && !_timerActive)
        {
            timeBeginPeriod(1);
            _timerActive = true;
            state.TimerBoosted = true;
            log("System Timer Resolution locked to 1ms.");
        }

        if (s.T9_DisableTransparency)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: true);
                if (key != null)
                {
                    if (state.OriginalTransparency == null && key.GetValue("EnableTransparency") is int orig)
                        state.OriginalTransparency = orig;
                    key.SetValue("EnableTransparency", 0, RegistryValueKind.DWord);
                    log("Windows Transparency disabled.");
                }
            }
            catch { log("Transparency toggle skipped."); }
        }

        if (s.T14_DisableSearchWebUi)
        {
            int changed = 0;
            foreach (var (keyPath, valueName, gamingVal) in SearchWebTargets)
            {
                try
                {
                    string dictKey = $"{keyPath}|{valueName}";
                    using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
                    if (key == null) continue;

                    if (!state.SavedSearchReg.ContainsKey(dictKey))
                    {
                        object? rawVal = key.GetValue(valueName);
                        state.SavedSearchReg[dictKey] = rawVal is int intVal
                            ? new SavedRegValue(true, intVal)
                            : new SavedRegValue(false, 0);
                    }

                    key.SetValue(valueName, gamingVal, RegistryValueKind.DWord);
                    changed++;
                }
                catch { }
            }

            if (changed > 0)
            {
                log($"Search Web/Bing UI paused ({changed} setting(s), reversible).");
                int closedWv2 = CloseSearchHostWebView2(whitelist);
                if (closedWv2 > 0) log($"Released {closedWv2} SearchHost WebView2 proc(s).");
            }
        }

        if (s.T15_CloseAmdOverlayUi)
        {
            int closedAmd = CloseAmdOverlayUi(whitelist);
            log(closedAmd > 0
                ? $"Closed {closedAmd} AMD UI/Overlay proc(s) (driver stays active)."
                : "No AMD UI/Overlay processes needed closing.");
        }

        if (s.T16_EcoQosBackground)
        {
            ApplyEcoToBackgroundApps(state, gameNames, log);
        }

        if (allowHideExplorer && s.T11_HideExplorer)
        {
            try
            {
                var explorers = Process.GetProcessesByName("explorer");
                if (explorers.Length > 0)
                {
                    foreach (var exp in explorers)
                    {
                        try { exp.Kill(); } catch { }
                        finally { exp.Dispose(); }
                    }
                    state.ExplorerWasHidden = true;
                    log("Explorer/Taskbar hidden (~100-200 MB). Press hotkey to restore.");
                }
            }
            catch { log("Explorer hide skipped."); }
        }

        SaveState(state);
    }

    private static int CloseSearchHostWebView2(HashSet<string> whitelist)
    {
        if (whitelist.Contains("msedgewebview2") || whitelist.Contains("msedgewebview2:searchhost"))
            return 0;

        var inspected = ProcessInspector.SnapshotAll();
        int closed = 0;

        foreach (var kv in inspected)
        {
            if (!kv.Value.Name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)) continue;
            if (!kv.Value.WebViewHost.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var p = Process.GetProcessById(kv.Key);
                p.Kill();
                closed++;
            }
            catch { }
        }
        return closed;
    }

    private static int CloseAmdOverlayUi(HashSet<string> whitelist)
    {
        int closed = 0;
        foreach (string name in AmdOverlayProcesses)
        {
            if (whitelist.Contains(name)) continue;
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    if (!p.WaitForExit(400)) p.Kill();
                    closed++;
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        return closed;
    }

    public static void EmergencyShutdownCleanup()
    {
        try
        {
            if (_timerActive) { timeEndPeriod(1); _timerActive = false; }
            var state = LoadState();
            if (state != null && state.FrozenProcesses.Count > 0)
            {
                foreach (var rec in state.FrozenProcesses)
                {
                    if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
                    {
                        using (proc) { MemoryHelper.ResumeProcessByPid(rec.Pid); }
                    }
                }
            }
        }
        catch { }
    }

    public static async Task RevertExtremeOnlyTweaksAsync(Action<string> log)
    {
        var state = LoadState();

        if (_timerActive)
        {
            timeEndPeriod(1);
            _timerActive = false;
            if (state != null) state.TimerBoosted = false;
            log("System Timer restored to Windows default.");
        }

        if (state == null) return;

        if (state.ExplorerWasHidden || Process.GetProcessesByName("explorer").Length == 0)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                for (int i = 0; i < 20 && GetShellWindow() == IntPtr.Zero; i++)
                    await Task.Delay(200);
                state.ExplorerWasHidden = false;
                log("Windows Explorer/Taskbar restored.");
            }
            catch { }
        }

        if (state.OriginalTransparency.HasValue)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: true);
                key?.SetValue("EnableTransparency", state.OriginalTransparency.Value, RegistryValueKind.DWord);
                state.OriginalTransparency = null;
                log("Windows Transparency restored.");
            }
            catch { }
        }

        if (state.SavedSearchReg.Count > 0)
        {
            int restoredReg = 0;
            foreach (var kv in state.SavedSearchReg)
            {
                var parts = kv.Key.Split('|');
                if (parts.Length != 2) continue;
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(parts[0], writable: true);
                    if (key == null) continue;
                    if (kv.Value.Existed) key.SetValue(parts[1], kv.Value.Value, RegistryValueKind.DWord);
                    else key.DeleteValue(parts[1], throwOnMissingValue: false);
                    restoredReg++;
                }
                catch { }
            }
            state.SavedSearchReg.Clear();
            if (restoredReg > 0) log($"Restored Search Web/Bing UI ({restoredReg} setting(s)).");
        }

        SaveState(state);
    }

    public static async Task RestoreSystemStateAsync(Action<string> log)
    {
        var state = LoadState();

        if (_timerActive)
        {
            timeEndPeriod(1);
            _timerActive = false;
            log("System Timer restored to Windows default.");
        }

        if (state == null) return;

        if (state.EcoProcesses.Count > 0)
        {
            int ecoRestored = 0;
            foreach (var rec in state.EcoProcesses)
            {
                if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
                {
                    using (proc)
                    {
                        MemoryHelper.SetEcoQos(rec.Pid, false);
                        try { proc!.PriorityClass = (ProcessPriorityClass)rec.OriginalPriority; } catch { }
                        ecoRestored++;
                    }
                }
            }
            if (ecoRestored > 0) log($"EcoQoS removed from {ecoRestored} process(es).");
        }

        if (state.FrozenProcesses.Count > 0)
        {
            int resumed = 0;
            foreach (var rec in state.FrozenProcesses)
            {
                if (IsMatchingAliveProcess(rec.Pid, rec.ProcessName, rec.StartTimeTicks, out var proc))
                {
                    using (proc)
                    {
                        if (MemoryHelper.ResumeProcessByPid(rec.Pid)) resumed++;
                    }
                }
            }
            if (resumed > 0) log($"Resumed {resumed} frozen helper process(es).");
        }

        if (state.ExplorerWasHidden || Process.GetProcessesByName("explorer").Length == 0)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                for (int i = 0; i < 20 && GetShellWindow() == IntPtr.Zero; i++)
                    await Task.Delay(200);
                log("Windows Explorer/Taskbar restored.");
            }
            catch { }
        }

        if (state.SavedSearchReg.Count > 0)
        {
            int restoredReg = 0;
            foreach (var kv in state.SavedSearchReg)
            {
                var parts = kv.Key.Split('|');
                if (parts.Length != 2) continue;
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(parts[0], writable: true);
                    if (key == null) continue;
                    if (kv.Value.Existed) key.SetValue(parts[1], kv.Value.Value, RegistryValueKind.DWord);
                    else key.DeleteValue(parts[1], throwOnMissingValue: false);
                    restoredReg++;
                }
                catch { }
            }
            if (restoredReg > 0) log($"Restored Search Web/Bing UI ({restoredReg} setting(s)).");
        }

        if (!string.IsNullOrWhiteSpace(state.OriginalPowerPlanGuid))
        {
            var (ok, _) = await RunCmdAsync("powercfg", $"/setactive {state.OriginalPowerPlanGuid}", 3000);
            if (ok) log("Original Power Plan restored.");
        }

        if (state.OriginalTransparency.HasValue)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: true);
                key?.SetValue("EnableTransparency", state.OriginalTransparency.Value, RegistryValueKind.DWord);
                log("Windows Transparency restored.");
            }
            catch { }
        }

        if (state.StoppedServices.Count > 0 && IsAdministrator())
        {
            int started = 0;
            foreach (var svc in state.StoppedServices)
            {
                if (await IsServiceRunningAsync(svc)) { started++; continue; }
                var (ok, _) = await RunCmdAsync("sc.exe", $"start {svc}", 2500);
                if (ok) started++;
            }
            if (started > 0) log($"Restored {started} paused service(s).");
        }

        ClearState();
    }

    private static async Task<string?> GetActivePowerPlanGuidAsync()
    {
        var (ok, output) = await RunCmdAsync("powercfg", "/getactivescheme", 2500);
        if (!ok) return null;
        var match = Regex.Match(output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return match.Success ? match.Value : null;
    }

    private static async Task<bool> IsServiceRunningAsync(string serviceName)
    {
        var (ok, output) = await RunCmdAsync("sc.exe", $"query {serviceName}", 2000);
        return ok && output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(bool Ok, string Output)> RunCmdAsync(string fileName, string args, int timeoutMs)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.Start();
            var readTask = proc.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(cts.Token);
                string output = await readTask;
                return (proc.ExitCode == 0, output);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(); } catch { }
                return (false, string.Empty);
            }
        }
        catch { return (false, string.Empty); }
    }

    private static OriginalSystemState? LoadState()
    {
        try
        {
            if (File.Exists(StateFile))
                return JsonSerializer.Deserialize<OriginalSystemState>(File.ReadAllText(StateFile));
        }
        catch { }
        return null;
    }

    private static void SaveState(OriginalSystemState state)
    {
        try
        {
            File.WriteAllText(StateFile, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static void ClearState()
    {
        try { if (File.Exists(StateFile)) File.Delete(StateFile); } catch { }
    }
}
