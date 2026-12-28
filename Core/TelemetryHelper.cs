using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Zashik.Core;

public sealed record TelemetryPayload(
    string install_id,
    string app_ver,
    string @event,
    string os,
    string cpu,
    int ram_gb,
    string gpu,
    bool is_admin,
    string? mode,
    int? ram_before_mb,
    int? ram_after_mb,
    int? cpu_before,
    int? cpu_after,
    int? closed,
    int? skipped,
    int? services_paused,
    int? eco_count,
    string? standby_status,
    bool? hotkey_ok,
    string? error_step,
    string? error_code
);

public static class TelemetryHelper
{
    public const string EndpointUrl = "https://zashik.ashikmahammadmolla62.workers.dev/event";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private static readonly Regex RxUserPath = new(@"(?i)[a-z]:\\users\\[^\\\/\r\n""']+", RegexOptions.Compiled);
    private static readonly Regex RxEmail = new(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.Compiled);
    private static readonly Regex RxIp = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
    private static readonly Regex RxHex = new(@"0x[0-9A-Fa-f]+", RegexOptions.Compiled);

    private static string? _cachedOs;
    private static string? _cachedCpu;
    private static string? _cachedGpu;
    private static int _cachedRamGb;

    static TelemetryHelper()
    {
        try { Http.DefaultRequestHeaders.UserAgent.ParseAdd("Zashik-Telemetry/1.2"); } catch { }
    }

    public static bool IsEndpointConfigured =>
        !string.IsNullOrWhiteSpace(EndpointUrl) &&
        EndpointUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public static string EnsureInstallId(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.InstallId))
        {
            settings.InstallId = Guid.NewGuid().ToString("N");
            SettingsManager.Save(settings);
        }
        return settings.InstallId;
    }

    public static string ScrubText(string? raw, int maxLen = 160)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string clean = RxUserPath.Replace(raw, @"C:\Users\<USER>");
        clean = RxEmail.Replace(clean, "<EMAIL>");
        clean = RxIp.Replace(clean, "<IP>");
        clean = clean.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        return clean.Length > maxLen ? clean[..maxLen] : clean;
    }

    public static string ExtractStandbyStatus(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "unknown";
        var m = RxHex.Match(message);
        if (m.Success) return m.Value;
        if (message.Contains("Admin", StringComparison.OrdinalIgnoreCase)) return "no_admin";
        return "skipped";
    }

    public static (int ServicesPaused, int EcoCount, int FrozenCount) ReadAppliedStateCounts()
    {
        try
        {
            string statePath = Path.Combine(SettingsManager.DataDir, "original_state.json");
            if (!File.Exists(statePath)) return (0, 0, 0);

            using var doc = JsonDocument.Parse(File.ReadAllText(statePath));
            var root = doc.RootElement;
            int svc = root.TryGetProperty("StoppedServices", out var sArr) && sArr.ValueKind == JsonValueKind.Array ? sArr.GetArrayLength() : 0;
            int eco = root.TryGetProperty("EcoProcesses", out var eArr) && eArr.ValueKind == JsonValueKind.Array ? eArr.GetArrayLength() : 0;
            int frz = root.TryGetProperty("FrozenProcesses", out var fArr) && fArr.ValueKind == JsonValueKind.Array ? fArr.GetArrayLength() : 0;
            return (svc, eco, frz);
        }
        catch { return (0, 0, 0); }
    }

    private static void EnsureHardwareCache()
    {
        _cachedOs ??= ReadOsLabel();
        _cachedCpu ??= ReadCpuLabel();
        _cachedGpu ??= ReadGpuVendor();
        if (_cachedRamGb <= 0)
            _cachedRamGb = SnapRamBucket(MemoryHelper.GetRamInfo().TotalGb);
    }

    private static string ReadOsLabel()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string buildStr = key?.GetValue("CurrentBuildNumber")?.ToString() ?? "0";
            string displayVer = key?.GetValue("DisplayVersion")?.ToString() ?? "";
            int.TryParse(buildStr, out int build);
            string family = build >= 22000 ? "Win11" : "Win10";
            return string.IsNullOrWhiteSpace(displayVer)
                ? $"{family}_{buildStr}"
                : $"{family}_{displayVer}_{buildStr}";
        }
        catch { return "Windows_Unknown"; }
    }

    private static string ReadCpuLabel()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string vendor = (key?.GetValue("VendorIdentifier")?.ToString() ?? "")
                + " " + (key?.GetValue("ProcessorNameString")?.ToString() ?? "");

            string brand = vendor.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? "AMD"
                : vendor.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel"
                : vendor.Contains("ARM", StringComparison.OrdinalIgnoreCase) || vendor.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase) ? "ARM"
                : "Other";

            return $"{brand}_{Environment.ProcessorCount}T";
        }
        catch { return $"Unknown_{Environment.ProcessorCount}T"; }
    }

    private static string ReadGpuVendor()
    {
        const string gpuClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-b71e-08002be10318}";
        try
        {
            for (int i = 0; i < 4; i++)
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"{gpuClass}\000{i}");
                if (key == null) continue;
                string desc = $"{key.GetValue("DriverDesc")} {key.GetValue("ProviderName")}";
                if (desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || desc.Contains("GeForce", StringComparison.OrdinalIgnoreCase))
                    return "NVIDIA";
                if (desc.Contains("AMD", StringComparison.OrdinalIgnoreCase) || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                    return "AMD";
                if (desc.Contains("Intel", StringComparison.OrdinalIgnoreCase))
                    return "Intel";
            }
        }
        catch { }
        return "Other";
    }

    private static int SnapRamBucket(double totalGb)
    {
        if (totalGb <= 0) return 0;
        if (totalGb <= 5) return 4;
        if (totalGb <= 7) return 6;
        if (totalGb <= 10) return 8;
        if (totalGb <= 14) return 12;
        if (totalGb <= 20) return 16;
        if (totalGb <= 28) return 24;
        if (totalGb <= 40) return 32;
        if (totalGb <= 56) return 48;
        if (totalGb <= 80) return 64;
        return (int)Math.Round(totalGb);
    }

    public static string BuildPreviewJson(AppSettings settings, bool isAdmin, string appVer, string mode, bool hotkeyOk)
    {
        EnsureHardwareCache();
        string idDisplay = !string.IsNullOrWhiteSpace(settings.InstallId) ? settings.InstallId : "<generated-only-if-you-allow>";
        var sample = new TelemetryPayload(
            install_id: idDisplay,
            app_ver: appVer,
            @event: "mode_switch",
            os: _cachedOs ?? "Windows",
            cpu: _cachedCpu ?? "Unknown",
            ram_gb: _cachedRamGb,
            gpu: _cachedGpu ?? "Other",
            is_admin: isAdmin,
            mode: mode,
            ram_before_mb: 4400,
            ram_after_mb: 2700,
            cpu_before: 14,
            cpu_after: 5,
            closed: 2,
            skipped: 0,
            services_paused: 3,
            eco_count: 4,
            standby_status: isAdmin ? "0x0" : "no_admin",
            hotkey_ok: hotkeyOk,
            error_step: null,
            error_code: null
        );
        return JsonSerializer.Serialize(sample, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildSystemHeader(bool isAdmin, string appVer, string mode, bool hotkeyOk)
    {
        EnsureHardwareCache();
        var ram = MemoryHelper.GetRamInfo();
        return string.Join(Environment.NewLine,
            $"Zashik v{appVer} | OS: {_cachedOs} | CPU: {_cachedCpu} | RAM: {_cachedRamGb} GB ({ram.UsedGb:0.0} GB used) | GPU: {_cachedGpu}",
            $"Privilege: {(isAdmin ? "Admin" : "Standard")} | Mode: {mode} | Hotkey OK: {hotkeyOk}",
            "---");
    }

    public static async Task SendHeartbeatIfDueAsync(AppSettings settings, bool isAdmin, string appVer, bool hotkeyOk)
    {
        if (!settings.AllowAnonymousStats || !IsEndpointConfigured) return;

        string today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        if (settings.LastHeartbeatDate == today) return;

        EnsureHardwareCache();
        string id = EnsureInstallId(settings);
        var payload = new TelemetryPayload(
            install_id: id,
            app_ver: appVer,
            @event: "heartbeat",
            os: _cachedOs ?? "Windows",
            cpu: _cachedCpu ?? "Unknown",
            ram_gb: _cachedRamGb,
            gpu: _cachedGpu ?? "Other",
            is_admin: isAdmin,
            mode: "Normal",
            ram_before_mb: null,
            ram_after_mb: null,
            cpu_before: null,
            cpu_after: null,
            closed: null,
            skipped: null,
            services_paused: null,
            eco_count: null,
            standby_status: null,
            hotkey_ok: hotkeyOk,
            error_step: null,
            error_code: null
        );

        bool sent = await PostJsonAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
        if (sent)
        {
            settings.LastHeartbeatDate = today;
            SettingsManager.Save(settings);
        }
    }

    public static async Task SendModeSwitchAsync(
        AppSettings settings, bool isAdmin, string appVer, string mode,
        double ramBeforeUsedGb, double ramAfterUsedGb, int cpuBefore, int cpuAfter,
        int closed, int skipped, int servicesPaused, int ecoCount,
        string standbyStatus, bool hotkeyOk)
    {
        if (!settings.AllowAnonymousStats || !IsEndpointConfigured) return;

        EnsureHardwareCache();
        string id = EnsureInstallId(settings);
        var payload = new TelemetryPayload(
            install_id: id,
            app_ver: appVer,
            @event: "mode_switch",
            os: _cachedOs ?? "Windows",
            cpu: _cachedCpu ?? "Unknown",
            ram_gb: _cachedRamGb,
            gpu: _cachedGpu ?? "Other",
            is_admin: isAdmin,
            mode: mode,
            ram_before_mb: (int)Math.Round(ramBeforeUsedGb * 1024.0),
            ram_after_mb: (int)Math.Round(ramAfterUsedGb * 1024.0),
            cpu_before: cpuBefore,
            cpu_after: cpuAfter,
            closed: closed,
            skipped: skipped,
            services_paused: servicesPaused,
            eco_count: ecoCount,
            standby_status: ScrubText(standbyStatus, 24),
            hotkey_ok: hotkeyOk,
            error_step: null,
            error_code: null
        );

        await PostJsonAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
    }

    public static async Task SendErrorAsync(
        AppSettings settings, bool isAdmin, string appVer, string mode, bool hotkeyOk,
        string step, string errorCode)
    {
        if (!settings.AllowAnonymousStats || !IsEndpointConfigured) return;

        EnsureHardwareCache();
        string id = EnsureInstallId(settings);
        var payload = new TelemetryPayload(
            install_id: id,
            app_ver: appVer,
            @event: "error",
            os: _cachedOs ?? "Windows",
            cpu: _cachedCpu ?? "Unknown",
            ram_gb: _cachedRamGb,
            gpu: _cachedGpu ?? "Other",
            is_admin: isAdmin,
            mode: mode,
            ram_before_mb: null,
            ram_after_mb: null,
            cpu_before: null,
            cpu_after: null,
            closed: null,
            skipped: null,
            services_paused: null,
            eco_count: null,
            standby_status: null,
            hotkey_ok: hotkeyOk,
            error_step: ScrubText(step, 64),
            error_code: ScrubText(errorCode, 160)
        );

        await PostJsonAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
    }

    public static void SendErrorSync(
        AppSettings settings, bool isAdmin, string appVer, string mode, bool hotkeyOk,
        string step, string errorCode)
    {
        if (!settings.AllowAnonymousStats || !IsEndpointConfigured) return;
        try
        {
            Task.Run(() => SendErrorAsync(settings, isAdmin, appVer, mode, hotkeyOk, step, errorCode)).Wait(1500);
        }
        catch { }
    }

    private static async Task<bool> PostJsonAsync(string jsonBody)
    {
        try
        {
            using var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(EndpointUrl, content).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
