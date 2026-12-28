# Zashik — Lightweight Gaming Control Hub for Windows

Zashik helps 64-bit Windows 10 and 11 PCs switch cleanly between daily desktop work and gaming—without permanent tweaks, bloated overlays, or destructive registry cleaners.

- **Website:** (https://zashikapp.github.io/Zashik/)
- **Latest Release:** https://github.com/Zashikapp/Zashik/releases/latest
- **Issues & Bug Reports:** https://github.com/Zashikapp/Zashik/issues
- **License:** PolyForm Noncommercial License 1.0.0

## Downloads

| File | Best For |
| :--- | :--- |
| `Zashik-v1.4.2-win-x64-standalone.exe` | Most users — single `.exe`, no extra runtime install required |
| `Zashik-v1.4.2-win-x64-lite.exe` | Smaller file — requires [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |

Verify downloaded executables against `SHA256SUMS.txt` on the Releases page before running.

## Key Features (v1.4.2)

- **Calm Desktop Hub UI (Zero Animations):** Matte light left-sidebar layout with **Memory Free**, **CPU Load** (`GetSystemTimes`), and **C: Drive Free** ring gauges, instant mode color shift (**Normal / Balanced / Extreme**), a dedicated **Activity Logs** tab, and a live color-coded `Z` tray icon.
- **Exact Session Baseline & Window Restore:** Captures visible Win32 apps, Chromium/Firefox profiles, UWP apps (via AUMID), and open File Explorer folders along with **Minimize / Maximize / Normal bounds**. Switching `Normal → Balanced → Extreme → Normal` preserves the original Normal baseline, skips headless background helpers when checking open windows, and launches restored apps de-elevated when Zashik runs as Admin.
- **Top 6 RAM Hogs Inspector:** Native Win32 parent/host detection (such as `msedgewebview2 (SearchHost)`, `RadeonSoftware (AMD UI)`, and `AMDRSSrcExt (AMD Overlay)`), monogram pills, proportional mini RAM bars, and **Private MB** estimates instead of inflated Working Set totals.
- **EcoQoS & Safe Helper Freeze/Resume:** Throttle background apps you want to keep open with Windows EcoQoS + `BelowNormal` CPU priority, or suspend non-protected helpers (`NtSuspendProcess`). All changes revert on Normal Mode.
- **Standby List Purge & Auto RAM Guard:** Admin-mode `NtSetSystemInformation` standby cache purge button plus automatic working-set trimming when RAM load reaches 92%+.
- **Tier 1 Safe Services + Opt-In Tier 2:** Temporarily pauses only currently running Tier 1 services (`SysMain`, `WSearch`, `DiagTrack`, `dmwappushservice`, `diagnosticshub.standardcollector.service`, `WerSvc`, `DoSvc`, `BITS`, `DPS`, `Fax`, `RemoteRegistry`, `lfsvc`, `tzautoupdate`), with optional manual toggles for Print Spooler (`Spooler`), Bluetooth, Xbox/Game Pass services, and `CDPSvc`.
- **Reversible Extras & Auto-Game Watcher:** High Performance power plan, 1ms system timer boost, transparency toggle, Search Web/Bing UI pause, optional `explorer.exe` hide in Extreme Mode, optional AMD UI/Overlay close (core driver stays active), guided Windows Security shortcut, and opt-in Auto-Game launch/exit detection.
- **Emergency Recovery:** Global auto-fallback hotkey (`Ctrl+Alt+End`, `Ctrl+Shift+F11`, or `Ctrl+Alt+F11`), crash-lock detection, and auto-generated `%LOCALAPPDATA%\Zashik\Emergency_Reset.bat`.

## Honest RAM Expectations

Windows 11 keeps core OS and security processes (`MsMpEng`, `dwm`, `lsass`, `Memory Compression`, and core `svchost` services) active—typically around ~2.0–2.5 GB baseline on an 8 GB PC. Zashik does not disable or kill core security/OS processes. Actual freed RAM depends mainly on how many browser tabs, WebView2 helpers, and background apps are open before switching modes.

## Privacy & Telemetry

Telemetry is **strictly opt-in**. On first launch, Zashik asks once before enabling anything, and you can inspect the exact sample JSON inside the app via **Preview exact data**. See [PRIVACY.md](PRIVACY.md) for full details.

## Security & SmartScreen

See [SECURITY.md](SECURITY.md) for SHA256 verification steps, Windows SmartScreen notes, and safety architecture.

## Build From Source

Requirements: 64-bit Windows 10/11 and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish .\Zashik.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o .\Publish
```

Run `.\Publish\Zashik.exe`. Right-click → **Run as administrator** to unlock service pausing and Standby List Purge.

## Disclaimer

Zashik is an independent noncommercial utility provided as-is. Closing or pausing optional apps and services may temporarily pause sync tools or refresh Windows Search/Widgets previews until restored to Normal Mode.
