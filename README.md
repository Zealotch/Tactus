# Tactus

[![CI](https://github.com/Zealotch/Tactus/actions/workflows/ci.yml/badge.svg)](https://github.com/Zealotch/Tactus/actions/workflows/ci.yml)
![Version](https://img.shields.io/badge/version-v0.4.0-E09F3E)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-1F1F1C)
![License](https://img.shields.io/badge/license-MIT-34D399)

**100% offline-first, split-process PC game playtime tracker for Windows.**

Tactus passively records playtime across standalone executables, install folders, emulators, and local Steam libraries—without game launcher bloat, cloud accounts, telemetry, or invasive hooks.

---

## Design Philosophy

- **Split-Process Architecture:** `Tactus.Daemon` runs quietly in the system tray (~8–9 MB private RAM, single-threaded Win32 message loop, Native AOT compatible). `Tactus.UI` is a pure WPF dashboard (`ShutdownMode="OnMainWindowClose"`) that runs strictly on demand and consumes 0 MB RAM when closed.
- **Sleep & Hibernation Accurate:** Session durations are measured with Win32 `QueryUnbiasedInterruptTime` (`IUnbiasedClock`), preventing inflated playtime across system suspend/hibernate cycles.
- **Anti-Cheat Safe:** Uses read-only Win32 process snapshots (`CreateToolhelp32Snapshot`, `QueryFullProcessImageNameW` with `PROCESS_QUERY_LIMITED_INFORMATION`) and cached window titles (`GetWindowTextW`). Zero DLL injection, zero memory reading, zero global input hooks.
- **Zero-Network by Construction:** No HTTP client, no metadata scraping, no telemetry, and no external UI libraries.
- **Crash-Resilient Local Storage:** Raw ADO.NET SQLite (`Microsoft.Data.Sqlite`) in WAL mode (`PRAGMA journal_mode=WAL`) with periodic session heartbeats and automatic crash recovery.

---

## Key Features (v0.4.0)

- **System Tray QoL & Global Tracking Pause:**
  - Dynamic tray tooltip displaying active game & duration, global paused state, or monitored game count; rich right-click menu (`Open Tactus`, `Pause/Resume Tracking`, `Open Data Folder`, `Exit`) and double-click to raise or launch the UI.
  - Persistent **Global Tracking Pause** synchronized two-way between the tray icon, Unified Title Bar status chip, and Diagnostics dialog.
- **Flexible Game Detection:**
  - Single or **Multi-Executable Rules** per game (with anti-double-counting deduplication).
  - **Folder-Based Tracking** with built-in ignore filters for crash handlers, uninstallers, updaters, and redistributables.
  - **Offline Emulator Presets & Live Window-Title Picker** (`EnumWindows`) with a 100ms-timeout live regex tester.
  - **Folder Relocation** that rebases all executable/folder rules when moving a game drive.
- **Offline Steam Local Importer:** Reads `libraryfolders.vdf`, `appmanifest_*.acf`, and `userdata\*\config\localconfig.vdf` directly from disk to import installed games and historical total hours into `Manual Offset` (with multi-account switching and duplicate protection).
- **Precision Telemetry & Chronology:**
  - **Global Overview:** All-time / 7D / 30D metrics, 52-week **Activity Heatmap**, Top Games share breakdown, and Cross-Game Recent Feed.
  - **Local Period Recap:** Monthly and yearly summaries with longest streak, peak day, Mon–Sun rhythm, **24-Hour Time-of-Day Rhythm**, and Markdown export.
  - **Live-Ticking Sessions:** Uniform live counter across Library Rail, Footer, Overview, Period Recap, and Game Dossier.
- **Session Ledger & Library Hygiene:**
  - **Library Rail Status & Tag Filtering** (exact tag/status dropdowns, `tag:` search syntax, `Esc` quick clear, and filtered footer summary).
  - Log dated manual sessions, edit/trim closed session durations, attach per-session notes, delete bad/AFK sessions, and paginate full history.
  - Per-game **Pause Tracking**, `Hidden` privacy toggle, `Completed` date stamping, tag filtering, game merging, persistent install-size calculation, and **Custom Local Icons** (`.png`/`.jpg`/`.ico` or Win32 `SHIL_JUMBO` extraction).
- **Data Ownership & Maintenance:**
  - JSON Backup & Restore, **Auto-Rolling Weekly Backups** (up to 5 snapshots), RFC 4180 **CSV** & **Markdown** exports.
  - Built-in **Diagnostics Dialog** with live Daemon telemetry, DB storage stats, `Optimize DB` (`wal_checkpoint(TRUNCATE)` + `VACUUM`), and one-click report copy.
  - **Portable Mode** via an empty `portable.flag` file next to the executables.

---

## Architecture & Data Storage

```text
Tactus.sln
├── src/
│   ├── Tactus.Core/        # SQLite WAL repository, RuleMatcher, SessionTracker, Steam VDF importer, Export & Backup
│   ├── Tactus.Daemon/      # Single-threaded Win32 tray daemon (Native AOT compatible, zero WPF/WinForms)
│   └── Tactus.UI/          # Pure WPF "Matte Chronograph" dashboard (on-demand)
└── tests/
    └── Tactus.Core.Tests/  # Deterministic xUnit test suite
```

### Data Locations

| Mode | Trigger | Location |
| --- | --- | --- |
| **Standard** | Default | `%LocalAppData%\Tactus\` (`tactus.db`, `icons\`, `backups\`, `ui-state.json`) |
| **Portable** | `portable.flag` next to `Tactus.UI.exe` / `Tactus.Daemon.exe` | Application directory |

### Installation (Releases)

Download the latest release from [GitHub Releases](https://github.com/Zealotch/Tactus/releases):

1. **Windows Installer (`Tactus-v0.4.0-win-x64-setup.exe`) — Recommended:** Per-user install to `%LocalAppData%\Programs\Tactus` (zero admin/UAC prompts), checks for `.NET 10 Desktop Runtime (x64)`, gracefully stops the daemon on upgrades, optionally registers Windows Startup, and preserves `%LocalAppData%\Tactus` data on upgrade/uninstall.
2. **Standard Archive (`Tactus-v0.4.0-win-x64.zip`):** Extract anywhere; stores data in `%LocalAppData%\Tactus\`.
3. **Portable Archive (`Tactus-v0.4.0-win-x64-portable.zip`):** Pre-configured with `portable.flag`; stores `tactus.db`, icons, and backups alongside the executables.

### System Requirements

- Windows 10 (19041+) or Windows 11 (x64)
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) for `Tactus.UI.exe` *(Release packages compile `Tactus.Daemon.exe` as standalone Native AOT — ~4.4 MB private RAM)*

---

## Building from Source

Requires the **.NET 10 SDK** on Windows x64:

```powershell
# Restore & build (strict warnings-as-errors + AOT/Trim analyzers)
dotnet build Tactus.sln -c Release -warnaserror

# Run deterministic unit test suite
dotnet test Tactus.sln -c Release --no-build

# Publish framework-dependent binaries (no C++ toolchain required)
dotnet publish src/Tactus.Daemon/Tactus.Daemon.csproj -c Release -r win-x64 --no-self-contained -o artifacts/publish-app
dotnet publish src/Tactus.UI/Tactus.UI.csproj -c Release -r win-x64 --no-self-contained -o artifacts/publish-app

# Optional: Publish Native AOT Tactus.Daemon (requires VS C++ Build Tools)
dotnet publish src/Tactus.Daemon/Tactus.Daemon.csproj -c Release -r win-x64 -p:PublishAot=true -o artifacts/daemon-aot
```

---

## License

MIT License — see [LICENSE](LICENSE).
