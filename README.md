# Tactus

[![CI](https://github.com/Zealotch/Tactus/actions/workflows/ci.yml/badge.svg)](https://github.com/Zealotch/Tactus/actions/workflows/ci.yml)
![Version](https://img.shields.io/badge/version-v1.0.0-E09F3E)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-1F1F1C)
![License](https://img.shields.io/badge/license-MIT-34D399)

**100% pure offline, split-process PC game playtime tracker for Windows.**

Tactus passively records playtime across standalone executables, install folders, emulators, and local Steam libraries—with zero game launcher bloat, zero cloud accounts, zero telemetry, zero network requests, and zero invasive hooks.

---

## Design Philosophy

- **Split-Process Architecture:** `Tactus.Daemon` runs quietly in the system tray (~9–11 MB private RAM, single-threaded Win32 message loop, Native AOT standalone binary in release builds). `Tactus.UI` is a pure WPF dashboard (`ShutdownMode="OnMainWindowClose"`) that runs strictly on demand and consumes 0 MB RAM when closed.
- **Sleep & Hibernation Accurate:** Session durations are measured with Win32 `QueryUnbiasedInterruptTime` (`IUnbiasedClock`), preventing inflated playtime across system suspend/hibernate cycles.
- **Anti-Cheat Safe:** Uses read-only Win32 process snapshots (`CreateToolhelp32Snapshot`, `QueryFullProcessImageNameW` with `PROCESS_QUERY_LIMITED_INFORMATION`) and cached window titles (`GetWindowTextW`). Zero DLL injection, zero memory reading, zero global input hooks.
- **100% Pure Offline by Construction:** No HTTP client, no update checker, no metadata scraping, no telemetry, no accounts, and no external UI libraries.
- **Crash-Resilient Local Storage:** Raw ADO.NET SQLite (`Microsoft.Data.Sqlite`) in WAL mode (`PRAGMA journal_mode=WAL`) with periodic session heartbeats and automatic crash recovery.

---

## Key Features (v1.0.0)

- **Zero-Hook Chronograph Telemetry Pill, Sleep Protection & Live Session Control (`Tactus.Daemon`):**
  - **Win32 GDI+ layered Chronograph Telemetry Pill** (*Per-Monitor DPI v2*, non-locking in-memory icon decode, crisp pixel-aligned borders) with **Start Notification** and **Session-End Summary** (including a fast, strictly read-only bounded live **`[📷 N]`** screenshot count), monitor-aware **6-anchor placement**, configurable duration (`3s` / `5s` / `8s`), and 1-click **`Preview Start` / `Preview End`** in Settings—with zero DLL injection or input hooks.
  - Two-layer **Sleep / Hibernate Protection** (`WM_POWERBROADCAST` + Modern Standby `S0ix` clock-jump guard) plus backward NTP clock-jump clamping and duplicate-resume resilience.
  - Real-time **`● LIVE`** indicators with **`Discard Active Session`** (PID-suppressed until exit), dynamic tray tooltip, and two-way persistent **Global Tracking Pause**.
- **Smart Detection, Drive-Letter Fallback & Frictionless Library Management:**
  - **Smart Unreal Engine (`*-Win64-Shipping.exe`) Scanner & Root-Aware `SIZE`:** Automatically prioritizes real UE game shipping executables over root stubs/engine helpers, refines generic shipping names to the game folder title, and computes full install directory sizes while refusing unsafe drive/library root walks.
  - **Multi-Rule per Game** (`+ Add Executable...` with anti-double-counting deduplication), **Folder-Based Tracking** (with built-in prereq/crash-handler ignore list), **Opt-In Drive-Letter Fallback** (matches games cleanly across reassigned external drive letters), **Offline Emulator Presets & Live Window-Title Picker** (`EnumWindows`), **Watched Folders**, and **Broken Path Detector** with 1-click **`Relocate...`**.
  - **Offline Steam Local Importer:** Reads `libraryfolders.vdf`, `appmanifest_*.acf`, and `userdata\*\config\localconfig.vdf` directly from disk to import installed games and historical hours without double-counting recorded sessions.
  - **Sidebar Right-Click Context Menu**, **Prestige Status Icons**, **Atomic Game Merge** (preserving screenshots & tier list entries), sidebar multi-select **Bulk Actions**, **Head-to-Head (`VS`) Comparison** (with `2×` DPI VS Card export), and interactive **Tag Chips**.
- **Overview Hub, Grouped Day Chronicle, Rating Tiers & Replay Deck (`Tactus.UI`):**
  - **Global Overview:** 52-week interactive **Activity Heatmap** + auto-hiding **"On This Day"** memory card, **Period Recap** (`Month`, meteorological **`Season`**, `Year`, `Custom` with clickable **Time-of-Day** drill-down), **Annual Recap** (Playstyle Archetypes & YoY deltas), **Monthly Calendar** (daily top-game icons + **Grouped `DAY CHRONICLE`** per game with representative screenshot previews), and **Hall of Fame** (lifetime leaderboard, records, classics, and **Rating Tiers** with `2×` DPI PNG & clipboard export).
  - **Interactive Replay Deck (`ReplayDeckDialog`):** Adaptive multi-slide annual & seasonal chronicle (`Chronicle`, `Most Played`, `Tempo & Habits`, `Highlights`, `Memories`, `Summary`) with keyboard navigation and offscreen **`2×` DPI** slide copy/PNG export.
  - **Read-Only Session Screenshot Matcher & Mini Lightbox:** Fast, cancellable timestamp/EXIF indexer linking local screenshots to sessions without modifying files, complete with zoomable **Mini Lightbox** and auto-scrolling thumbnail filmstrip.
  - **Offline `2×` DPI PNG & Clipboard Exporters:** Annual Recap Posters (`4:5`, `9:16`, `16:9`), Single-Game Dossier Cards (`v2`), Head-to-Head VS Cards, Rating Tiers boards, and Replay Deck slides.
  - **Frictionless Per-Game Dossier & Session Hygiene:** Auto-saving properties & notes, **`0.5–10.0` half-step Chronograph Rating Scrubber**, unified **First Played** & **Completion Date** editors, **Total Playtime** breakdown popover, **12-Week Activity Chart**, 2-tier inline **Session Ledger** (inline notes, merge, trim/split, `Year` / `Has Notes` filters, manual sessions, quick **`Launch`**), and custom local icons.
  - **Matte Chronograph UX:** Dedicated **`SettingsDialog` (`⚙`)**, global smooth scroll, custom `TactusMessageDialog`, Toast feedback, `1280×720` DPI-safe layouts & work-area dialog clamping, and keyboard shortcuts (`Ctrl+F`, `Ctrl+N`, `Ctrl+1..4`, `F5`, `Esc`).
- **Hardened Backup/Restore, Auto-Backup Rotation & Open Data Export:**
  - **Hardened Complete Backups (`.zip`) & Atomic Rollback Restore:** Non-WAL `DELETE`-mode SQLite snapshots (`tactus.db` + `icons\` + `ui-state.json` with *Zip Slip* protection), mandatory pre-restore safety backup, strict `-wal`/`-shm` cleanup verification, and automatic rollback if restore fails.
  - **Scheduled Auto-Backup Rotation** (`Off` / `Weekly` / `Monthly` / `Custom`, retention `1–30`, custom folder) and **Open Data Export (`Backup ▾ → Export Data ▸`)**: RFC 4180 **Sessions CSV** (UTF-8 BOM), AOT-safe **Full Data JSON**, and Obsidian-ready **Play Log Markdown**.
  - **Diagnostics & Maintenance:** `Verify Integrity` (`PRAGMA integrity_check`), `Compact DB (VACUUM)`, `Clean Orphan Icons`, and **Portable Mode** (`portable.flag`).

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

1. **Windows Installer (`Tactus-v1.0.0-win-x64-setup.exe`) — Recommended:** Per-user install to `%LocalAppData%\Programs\Tactus` (zero admin/UAC prompts), detects `.NET 10 Desktop Runtime (x64)`, gracefully closes running processes on upgrades, optionally registers Windows Startup, and preserves `%LocalAppData%\Tactus` data on upgrade/uninstall.
2. **Portable Archive (`Tactus-v1.0.0-win-x64-portable.zip`):** Pre-configured with `portable.flag`; extract anywhere to store `tactus.db`, icons, and backups alongside the executables.
3. **Checksums (`SHA256SUMS.txt`):** SHA-256 verification hashes for all release binaries.

### System Requirements

- Windows 10 (19041+) or Windows 11 (x64)
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) for `Tactus.UI.exe` *(Release packages compile `Tactus.Daemon.exe` as standalone Native AOT — ~9–11 MB private RAM)*

### Uninstall & Complete Data Removal

1. Uninstall **Tactus** from **Windows Settings → Installed Apps** (or run the Start Menu **Uninstall Tactus** shortcut). The uninstaller gracefully stops `Tactus.Daemon` and removes the `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\TactusDaemon` startup entry automatically.
2. Your playtime database and backups are preserved by default. To perform a **complete clean wipe**, delete `%LocalAppData%\Tactus` (containing `tactus.db`, `icons\`, `backups\`, `ui-state.json`, and any diagnostic logs). For portable installs, delete the extracted folder.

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
