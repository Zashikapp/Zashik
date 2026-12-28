using System.IO;
using System.Text.Json;

namespace Zashik.Core;

public class AppSettings
{
    public bool T1_SessionSnapshot { get; set; } = true;
    public bool T2_SafeCloseApps { get; set; } = true;
    public bool T3_TrimRam { get; set; } = true;
    public bool T4_HighPerfPower { get; set; } = true;
    public bool T5_PauseTier1Services { get; set; } = true;
    public bool T6_AutoRamGuard { get; set; } = true;

    public bool T7_CloseWebView2 { get; set; } = false;
    public bool T8_TimerResolution { get; set; } = false;
    public bool T9_DisableTransparency { get; set; } = false;
    public bool T10_ForceCloseTimeout { get; set; } = false;
    public bool T11_HideExplorer { get; set; } = false;

    public bool T13_PurgeStandbyList { get; set; } = true;
    public bool T14_DisableSearchWebUi { get; set; } = false;
    public bool T15_CloseAmdOverlayUi { get; set; } = false;
    public bool T16_EcoQosBackground { get; set; } = true;

    public bool S2_PrintSpooler { get; set; } = false;
    public bool S2_Bluetooth { get; set; } = false;
    public bool S2_XboxGamingServices { get; set; } = false;
    public bool S2_PhoneLinkCdp { get; set; } = false;

    public string WhitelistCsv { get; set; } = "discord, obs64, spotify";
    public bool StartWithWindows { get; set; } = false;

    // Opt-in Anonymous Telemetry (zero personal data)
    public bool AllowAnonymousStats { get; set; } = false;
    public bool TelemetryPrompted { get; set; } = false;
    public string InstallId { get; set; } = "";
    public string LastHeartbeatDate { get; set; } = "";

    // Auto-Game Watcher (opt-in)
    public bool AutoGameEnabled { get; set; } = false;
    public string AutoGameTargetMode { get; set; } = "Balanced";
    public string GameExeListCsv { get; set; } = "cs2, valorant-win64-shipping, gta5, javaw, hd-player";
}

public static class SettingsManager
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zashik");
    private static readonly string SettingsFile = Path.Combine(DataDir, "settings.json");
    private static readonly object SaveLock = new();

    static SettingsManager() => Directory.CreateDirectory(DataDir);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile));
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        lock (SaveLock)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }

    public static HashSet<string> ParseWhitelist(string csv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csv)) return set;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string clean = part.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? part[..^4] : part;
            if (!string.IsNullOrWhiteSpace(clean)) set.Add(clean);
        }
        return set;
    }

    public static string AddToWhitelist(AppSettings settings, string entry)
    {
        var set = ParseWhitelist(settings.WhitelistCsv);
        string clean = entry.Trim();
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4];
        set.Add(clean.ToLowerInvariant());
        settings.WhitelistCsv = string.Join(", ", set.OrderBy(x => x));
        Save(settings);
        return settings.WhitelistCsv;
    }
}
