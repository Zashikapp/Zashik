using System.Diagnostics;

namespace Zashik.Core;

public enum HogCategory { SafeApp, Helper, Protected }

public sealed class RamHogItem
{
    public string GroupKey { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public string HostLabel { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string KeepKey { get; init; } = "";
    public List<int> TargetPids { get; init; } = new();
    public int Count { get; init; }
    public double WorkingSetMb { get; init; }
    public double PrivateMb { get; init; }
    public bool HasVisibleWindow { get; init; }
    public bool IsWebView2 { get; init; }
    public bool IsWhitelisted { get; init; }
    public bool IsGame { get; init; }
    public bool IsFrozen { get; init; }
    public bool IsEcoQos { get; init; }
    public bool CanFreeze { get; init; }
    public bool CanEco { get; init; }
    public HogCategory Category { get; init; }
    public string Note { get; init; } = "";
    public bool IsSelected { get; set; }

    public string RamLabel => $"~{PrivateMb:0} MB";
    public string RamTooltip
    {
        get
        {
            string hostLine = string.IsNullOrWhiteSpace(HostLabel) ? "" : $"\nParent/Host: {HostLabel}.exe";
            return $"Private (est. real RAM): {PrivateMb:0.0} MB\nWorking Set (incl. shared DLLs): {WorkingSetMb:0.0} MB\nInstances: {Count}{hostLine}";
        }
    }

    public string BadgeText => IsGame ? "GAME"
        : IsFrozen ? "FROZEN"
        : IsEcoQos ? "ECO"
        : IsWhitelisted ? "KEPT"
        : Category switch
        {
            HogCategory.SafeApp => "SAFE",
            HogCategory.Helper => "HELPER",
            _ => "LOCKED"
        };
}

public sealed record RamHogScanResult(
    List<RamHogItem> ActionableHogs,
    List<RamHogItem> LockedSummary,
    int TotalActionableFound
);

public static class RamHogScanner
{
    private static readonly Dictionary<string, string> ProtectedReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["explorer"] = "Toggle 11 to hide",
        ["svchost"] = "Pause services in Toggles",
        ["msmpeng"] = "Defender (protected)",
        ["nissrv"] = "Defender network",
        ["securityhealthservice"] = "Windows Security",
        ["securityhealthsystray"] = "Security tray",
        ["memory compression"] = "Saves RAM on 8GB",
        ["dwm"] = "Desktop compositor",
        ["lsass"] = "Core security",
        ["registry"] = "Core OS hive",
        ["secure system"] = "Core VBS kernel",
        ["csrss"] = "Core subsystem",
        ["wininit"] = "Core startup",
        ["winlogon"] = "Sign-in manager",
        ["services"] = "Service manager",
        ["smss"] = "Session manager",
        ["audiodg"] = "Audio engine",
        ["fontdrvhost"] = "Font driver",
        ["sihost"] = "Shell host",
        ["ctfmon"] = "Text input",
        ["conhost"] = "Console host",
        ["wudfhost"] = "Driver host",
        ["dllhost"] = "COM host",
        ["runtimebroker"] = "UWP broker",
        ["startmenuexperiencehost"] = "Auto-respawns UI",
        ["searchhost"] = "Toggle 14 for Web UI",
        ["shellexperiencehost"] = "Auto-respawns UI",
        ["applicationframehost"] = "UWP frame",
        ["textinputhost"] = "Input host",
        ["systemsettings"] = "Settings app",
        ["spoolsv"] = "Tier 2 Spooler",
        ["dashost"] = "Device host",
        ["sppsvc"] = "Software protection",
        ["searchindexer"] = "Tier 1 WSearch",
        ["wmiprvse"] = "Query provider",
        ["amdrsserv"] = "AMD core driver",
        ["atiesrxx"] = "AMD display driver",
        ["atieclxx"] = "AMD display driver",
        ["powershell"] = "Active terminal",
        ["pwsh"] = "Active terminal",
        ["cmd"] = "Active terminal",
        ["windowsterminal"] = "Active terminal",
        ["dotnet"] = "Active dev host",
        ["taskmgr"] = "Task Manager"
    };

    private static readonly Dictionary<string, (string LabelTag, string Note)> KnownHelpers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedgewebview2"] = ("", "WebView2 UI (host may refresh)"),
        ["radeonsoftware"] = ("AMD UI", "AMD panel/UI (driver safe)"),
        ["amdrssrcext"] = ("AMD Overlay", "Overlay ext (driver safe)"),
        ["widgets"] = ("", "Windows Widgets"),
        ["widgetservice"] = ("", "Widgets service"),
        ["onedrive"] = ("", "Cloud sync"),
        ["phoneexperiencehost"] = ("", "Phone Link BG"),
        ["gamebar"] = ("", "Game Bar overlay"),
        ["gamebarftserver"] = ("", "Game Bar helper"),
        ["copilot"] = ("", "Copilot wrapper"),
        ["mscopilot"] = ("", "Copilot wrapper"),
        ["cortana"] = ("", "Assistant BG"),
        ["googleupdate"] = ("", "Updater"),
        ["braveupdate"] = ("", "Updater"),
        ["microsoftedgeupdate"] = ("", "Updater"),
        ["edgeupdate"] = ("", "Updater"),
        ["adobedesktopservice"] = ("", "Adobe helper"),
        ["armsvc"] = ("", "Adobe updater"),
        ["ccxprocess"] = ("", "Adobe CC helper"),
        ["crossdeviceresume"] = ("", "Cross-device sync"),
        ["backgroundtaskhost"] = ("", "UWP background"),
        ["steamwebhelper"] = ("", "Steam UI helper"),
        ["epicwebhelper"] = ("", "Epic UI helper")
    };

    private static readonly HashSet<string> BrowserNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "chrome", "msedge", "firefox", "opera", "vivaldi"
    };

    private static readonly HashSet<string> SkipCompletely = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "system", "zashik"
    };

    private sealed class Bucket
    {
        public string ProcessName { get; init; } = "";
        public string HostLabel { get; set; } = "";
        public List<int> Pids { get; } = new();
        public long WsBytes { get; set; }
        public long PrivBytes { get; set; }
        public bool HasWindow { get; set; }
        public bool AnyFrozen { get; set; }
        public bool AnyEco { get; set; }
    }

    public static RamHogScanResult Scan(
        HashSet<string> whitelist,
        bool defaultCheckWebView2,
        HashSet<int> frozenPids,
        HashSet<int> ecoPids,
        HashSet<string> gameNames,
        Dictionary<string, bool>? previousChecks = null)
    {
        var inspected = ProcessInspector.SnapshotAll();
        var buckets = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
        int myPid = Environment.ProcessId;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id == myPid) continue;
                string name = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(name) || SkipCompletely.Contains(name)) continue;

                long ws = proc.WorkingSet64;
                long priv = proc.PrivateMemorySize64;
                bool hasWin = proc.MainWindowHandle != IntPtr.Zero;
                bool isFrozen = frozenPids.Contains(proc.Id);
                bool isEco = ecoPids.Contains(proc.Id);

                bool isWv2 = name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);
                string host = "";
                if (inspected.TryGetValue(proc.Id, out var info))
                    host = isWv2 ? info.WebViewHost : info.ParentName;

                string groupKey = isWv2 && !string.IsNullOrWhiteSpace(host)
                    ? $"{name}::{host}"
                    : name;

                if (!buckets.TryGetValue(groupKey, out var b))
                {
                    b = new Bucket { ProcessName = name, HostLabel = host };
                    buckets[groupKey] = b;
                }
                else if (string.IsNullOrWhiteSpace(b.HostLabel) && !string.IsNullOrWhiteSpace(host))
                {
                    b.HostLabel = host;
                }
                else if (!isWv2 && !string.IsNullOrWhiteSpace(host) &&
                         !host.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                         b.HostLabel.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    b.HostLabel = host;
                }

                b.Pids.Add(proc.Id);
                b.WsBytes += ws;
                b.PrivBytes += priv;
                b.HasWindow |= hasWin;
                b.AnyFrozen |= isFrozen;
                b.AnyEco |= isEco;
            }
            catch { }
            finally { proc.Dispose(); }
        }

        const double mb = 1024.0 * 1024.0;
        var actionable = new List<RamHogItem>();
        var locked = new List<RamHogItem>();

        foreach (var kv in buckets)
        {
            string groupKey = kv.Key;
            var b = kv.Value;
            string name = b.ProcessName;
            int count = b.Pids.Count;
            double wsMb = b.WsBytes / mb;
            double privMb = b.PrivBytes / mb;

            if (!b.AnyFrozen && !b.AnyEco && privMb < 10 && wsMb < 25) continue;

            if (ProtectedReasons.TryGetValue(name, out string? lockReason))
            {
                locked.Add(new RamHogItem
                {
                    GroupKey = groupKey,
                    ProcessName = name,
                    HostLabel = b.HostLabel,
                    DisplayName = count > 1 ? $"{name} ({count})" : name,
                    KeepKey = name,
                    TargetPids = b.Pids,
                    Count = count,
                    WorkingSetMb = wsMb,
                    PrivateMb = privMb,
                    HasVisibleWindow = b.HasWindow,
                    Category = HogCategory.Protected,
                    Note = lockReason
                });
                continue;
            }

            bool isWv2 = name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);
            bool isGame = gameNames.Contains(name);
            string keepKey = isWv2 && !string.IsNullOrWhiteSpace(b.HostLabel)
                ? $"{name}:{b.HostLabel}"
                : name;

            bool isWhitelisted = isGame || whitelist.Contains(name) ||
                (isWv2 && !string.IsNullOrWhiteSpace(b.HostLabel) && whitelist.Contains($"{name}:{b.HostLabel}"));

            string displayName = BuildDisplayName(name, b.HostLabel, count, isWv2);

            HogCategory category;
            string note;

            if (KnownHelpers.TryGetValue(name, out var helperMeta))
            {
                category = HogCategory.Helper;
                note = isWv2 && !string.IsNullOrWhiteSpace(b.HostLabel)
                    ? $"Host: {b.HostLabel}.exe"
                    : helperMeta.Note;
            }
            else if (BrowserNames.Contains(name) || b.HasWindow)
            {
                category = HogCategory.SafeApp;
                note = BrowserNames.Contains(name) ? "Saves & restores tabs" : "Safe close (WM_CLOSE)";
            }
            else
            {
                category = HogCategory.Helper;
                note = !string.IsNullOrWhiteSpace(b.HostLabel) && !b.HostLabel.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                    ? $"Parent: {b.HostLabel}.exe"
                    : "Background helper";
            }

            if (isGame) note = "Protected active game";
            else if (b.AnyFrozen) note = "Suspended (~0% CPU)";
            else if (b.AnyEco) note = "EcoQoS throttled (CPU saved)";
            else if (isWhitelisted) note = "Whitelisted (Eco available)";

            bool selected = false;
            if (!isWhitelisted && !b.AnyFrozen)
            {
                if (previousChecks != null && previousChecks.TryGetValue(groupKey, out bool prev))
                    selected = prev;
                else if (isWv2)
                    selected = defaultCheckWebView2;
                else if (category == HogCategory.SafeApp)
                    selected = true;
            }

            bool canFreeze = !isWhitelisted && !isGame && category == HogCategory.Helper && !isWv2 && !b.AnyEco;
            bool canEco = !isGame && !b.AnyFrozen && !isWv2;

            actionable.Add(new RamHogItem
            {
                GroupKey = groupKey,
                ProcessName = name,
                HostLabel = b.HostLabel,
                DisplayName = displayName,
                KeepKey = keepKey,
                TargetPids = b.Pids,
                Count = count,
                WorkingSetMb = wsMb,
                PrivateMb = privMb,
                HasVisibleWindow = b.HasWindow,
                IsWebView2 = isWv2,
                IsWhitelisted = isWhitelisted,
                IsGame = isGame,
                IsFrozen = b.AnyFrozen,
                IsEcoQos = b.AnyEco,
                CanFreeze = canFreeze,
                CanEco = canEco,
                Category = category,
                Note = note,
                IsSelected = selected
            });
        }

        var orderedActionable = actionable
            .OrderByDescending(x => x.IsFrozen || x.IsEcoQos)
            .ThenByDescending(x => x.PrivateMb)
            .ThenByDescending(x => x.WorkingSetMb)
            .ToList();

        var orderedLocked = locked
            .Where(x => !x.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase)
                     && !x.ProcessName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.PrivateMb)
            .Take(4)
            .ToList();

        return new RamHogScanResult(orderedActionable.Take(6).ToList(), orderedLocked, orderedActionable.Count);
    }

    private static string BuildDisplayName(string name, string host, int count, bool isWv2)
    {
        string suffix = count > 1 ? $" ({count})" : "";

        if (isWv2)
            return string.IsNullOrWhiteSpace(host) ? $"msedgewebview2{suffix}" : $"msedgewebview2 ({host}){suffix}";

        if (KnownHelpers.TryGetValue(name, out var meta) && !string.IsNullOrWhiteSpace(meta.LabelTag))
            return $"{name} ({meta.LabelTag}){suffix}";

        if (!string.IsNullOrWhiteSpace(host) &&
            !host.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            !host.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            !host.Equals("svchost", StringComparison.OrdinalIgnoreCase) &&
            !host.Equals("services", StringComparison.OrdinalIgnoreCase) &&
            !BrowserNames.Contains(name))
        {
            return $"{name} (via {host}){suffix}";
        }

        return $"{name}{suffix}";
    }
}
