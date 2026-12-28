# Zashik Privacy Policy

Zashik runs locally on your PC and uses **strictly opt-in** anonymous diagnostics.

## Consent First
- On first launch, Zashik prompts once (**No thanks** / **Allow**) before sending any telemetry.
- You can inspect the exact sample JSON inside the app via **Preview exact data** (or **Safety & Auto-Game → Preview Data**).
- Turning off **Share anonymous crash/mode stats** immediately stops future telemetry requests.

## What Is Sent (Only When Opted In)
- A random local `install_id` GUID (created only after opting in)
- App version (`app_ver`), Windows family and build (`os`), CPU brand + thread count (`cpu`), rounded RAM bucket (`ram_gb`), GPU vendor (`gpu`), and `is_admin` flag
- Active mode (`Balanced`, `Extreme`, `Custom`), RAM before/after (`ram_before_mb`, `ram_after_mb`), CPU before/after (`cpu_before`, `cpu_after`), closed/skipped counts, paused service count, EcoQoS count, Standby purge status code (`NTSTATUS`), and hotkey registration status (`hotkey_ok`)
- Scrubbed feature error step and short error message (`error_step`, `error_code`) — Windows user paths (`C:\Users\<USER>`), email addresses, and IP-like strings are masked before sending
- At most one `heartbeat` event per UTC day to estimate active usage (DAU / WAU / MAU)

## What Is Never Collected
- Windows username or computer name
- Client IP address or geolocation (the Worker does not read or store `CF-Connecting-IP`, `X-Forwarded-For`, or `request.cf`)
- Local files, browser history, open tabs, installed programs, running process names, or whitelist entries

## Endpoint & Retention
- **Endpoint:** `https://zashik.ashikmahammadmolla62.workers.dev/event` (Cloudflare Worker + D1 SQLite)
- **Retention:** A daily scheduled cleanup removes database rows older than 180 days.
- **Downloads Count:** Aggregate release download counts come directly from the public GitHub Releases API (no download tracking inside the app).

## Local Bug Reports (No Network)
If you keep telemetry OFF, click **Copy Bug Report** inside the **Activity Logs** tab. It copies a scrubbed system summary and recent log lines to your clipboard without making any network request.

## Questions
Open an issue at https://github.com/Zashikapp/Zashik/issues.
