# Tactus

[![CI](https://github.com/Zealotch/Tactus/actions/workflows/ci.yml/badge.svg)](https://github.com/Zealotch/Tactus/actions/workflows/ci.yml)
![Version](https://img.shields.io/badge/version-v0.7.0-E09F3E)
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

## Key Features (v0.7.0)

- **Zero-Hook Tracking Overlay Pill & Sleep Protection (`Tactus.Daemon`):**
  - Pure Win32 GDI *Per-Monitor DPI v2* solid matte notification pill (Start Notification & Session-End Summary), monitor-aware placement, 4 corner presets, and 1-click **`Test Overlay Pill`**—with zero DLL injection or input hooks.
  - Two-layer **Sleep / Hibernate Protection** (`WM_POWERBROADCAST` + Modern Standby `S0ix` clock-jump guard) closing interrupted sessions cleanly as `SystemSuspend`.
  - Dynamic tray tooltip, quick right-click menu, and two-way persistent **Global Tracking Pause**.
- **Flexible Game Detection & Multi-Rule Safety:**
  - **Multi-Rule per Game** (`+ Add Executable...` with anti-double-counting session deduplication), **Folder-Based Tracking**, **Offline Emulator Presets & Live Window-Title Picker** (`EnumWindows`), and **Broken Path Detector** with 1-click **`Relocate...`**.
  - **Offline Steam Local Importer:** Reads `libraryfolders.vdf`, `appmanifest_*.acf`, and `userdata\*\config\localconfig.vdf` directly from disk to import installed games and historical hours into `Manual Offset`.
- **Deep Telemetry, Annual Recap & PNG Poster Export (`Tactus.UI`):**
  - **Global Overview:** 52-week **Activity Heatmap**, interactive **`BY STATUS`** and **`TOP TAGS`** breakdowns, Top Played (`7D` / `30D` / `ALL`), and Cross-Game Recent Feed.
  - **Local Period Recap & Offline Annual Recap (`Ctrl+3`):** Monthly/yearly rhythm (Mon–Sun & 24-Hour Time-of-Day), full **Year in Review** with 12-month cadence, Top 5 games, completed titles, and 100% offline **`1080×1350`** *Matte Chronograph* PNG poster export.
  - **Per-Game Dossier & Play Log:** **12-Week Activity Chart**, atomic **Session Merge**, `Year` / `Has Notes` ledger filters, manual sessions, trim/edit/delete closed sessions, optional **1–10 Personal Rating**, `CompletedAt` stamping, quick **`Launch`**, and custom local icons.
  - **Matte Chronograph Ergonomics:** Custom `TactusMessageDialog` (zero native Windows `MessageBox`), non-blocking Toast notifications, and keyboard shortcuts (`Ctrl+F`, `Ctrl+N`, `Ctrl+1..3`, `F5`, `Esc`).
- **Complete Backup & Maintenance:**
  - **Complete Backup (`.zip`)** (`tactus.db` snapshot + `icons\` + `ui-state.json` with *Zip Slip* protection), JSON Backup/Restore, **Auto-Rolling Weekly Backups**, RFC 4180 **CSV** & **Markdown** exports, **Diagnostics Dialog** (`Optimize DB`), and **Portable Mode** (`portable.flag`).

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

1. **Windows Installer (`Tactus-v0.7.0-win-x64-setup.exe`) — Recommended:** Per-user install to `%LocalAppData%\Programs\Tactus` (zero admin/UAC prompts), checks for `.NET 10 Desktop Runtime (x64)`, gracefully stops the daemon on upgrades, optionally registers Windows Startup, and preserves `%LocalAppData%\Tactus` data on upgrade/uninstall.
2. **Standard Archive (`Tactus-v0.7.0-win-x64.zip`):** Extract anywhere; stores data in `%LocalAppData%\Tactus\`.
3. **Portable Archive (`Tactus-v0.7.0-win-x64-portable.zip`):** Pre-configured with `portable.flag`; stores `tactus.db`, icons, and backups alongside the executables.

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
