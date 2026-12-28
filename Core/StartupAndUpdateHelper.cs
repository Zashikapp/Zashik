using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32;

namespace Zashik.Core;

public static class StartupAndUpdateHelper
{
    private const string TaskName = "ZashikAutoStart";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ReleasesApi = "https://api.github.com/repos/Zashikapp/Zashik/releases/latest";

    public static string? GetCurrentExePath()
    {
        try { return Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName; }
        catch { return null; }
    }

    public static bool SetStartWithWindows(bool enable, bool isAdmin, Action<string> log)
    {
        string? exePath = GetCurrentExePath();
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        try
        {
            if (enable)
            {
                if (isAdmin)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "schtasks",
                        Arguments = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var p = Process.Start(psi);
                    p?.WaitForExit(3000);
                    if (p?.ExitCode == 0)
                    {
                        log("Auto-start enabled silently via Task Scheduler (Admin).");
                        return true;
                    }
                }

                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.SetValue("Zashik", $"\"{exePath}\" --minimized");
                log("Auto-start enabled via Windows Startup.");
                return true;
            }
            else
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "schtasks",
                        Arguments = $"/Delete /TN \"{TaskName}\" /F",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var p = Process.Start(psi);
                    p?.WaitForExit(2000);
                }
                catch { }

                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.DeleteValue("Zashik", throwOnMissingValue: false);
                log("Auto-start disabled.");
                return true;
            }
        }
        catch (Exception ex)
        {
            log($"Auto-start update skipped: {ex.Message}");
            return false;
        }
    }

    public static async Task<(bool HasUpdate, string LatestTag, string ReleaseUrl)> CheckForUpdateAsync(string currentVersion)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Zashik-App/1.0");
            using var resp = await http.GetAsync(ReleasesApi);
            if (!resp.IsSuccessStatusCode) return (false, "", "");

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            string tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            string url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";

            string cleanTag = tag.TrimStart('v', 'V');
            if (Version.TryParse(cleanTag, out var latest) && Version.TryParse(currentVersion, out var current))
            {
                if (latest > current) return (true, tag, url);
            }
        }
        catch { }
        return (false, "", "");
    }
}
