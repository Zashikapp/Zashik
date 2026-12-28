# Security & Verification

## Verifying Downloads (SHA256)
Every tagged GitHub Release attaches `SHA256SUMS.txt`. After downloading, verify the file hash in PowerShell:

```powershell
Get-FileHash .\Zashik-v1.4.2-win-x64-standalone.exe -Algorithm SHA256
```

Compare the output hash against the matching line in `SHA256SUMS.txt` on the Releases page.

## Windows SmartScreen Notice
Because Zashik is released as an unsigned indie utility, Windows Defender SmartScreen may display *"Windows protected your PC"* on first launch. You can verify the SHA256 hash above, review the full source code in this repository, or build locally from source with the .NET 8 SDK.

## Built-In Safety Design
- Core Windows and security processes (`svchost`, `MsMpEng`, `NisSrv`, `SecurityHealthService`, `dwm`, `lsass`, `Memory Compression`, `Registry`, `Secure System`, `AMDRSServ`, `atiesrxx`, `atieclxx`) are locked from closing.
- Zashik does not disable Windows Defender programmatically; Toggle 12 only opens the built-in Windows Security settings page.
- Temporary changes (power plan, transparency, Search Web UI registry values, paused services, EcoQoS priority, and frozen helper processes) are saved in `%LOCALAPPDATA%\Zashik\original_state.json` and reverted on Normal Mode, app exit, or crash recovery.
- A standalone `%LOCALAPPDATA%\Zashik\Emergency_Reset.bat` is generated automatically.
- Restored apps launched while Zashik is elevated use Explorer's standard user token so browsers and desktop apps do not run unnecessarily as Administrator.

## Reporting Bugs or Security Issues
Please open an issue at https://github.com/Zashikapp/Zashik/issues. Avoid sharing personal file paths, account details, or secrets.
