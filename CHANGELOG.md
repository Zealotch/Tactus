# Changelog

All notable changes to **Tactus** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.4.0] - 2026-12-30

### Added
- **Global Tracking Pause (`AppSettings`, schema `v7`):** Persistent global pause/resume synchronized across the system tray, Unified Title Bar Daemon chip (`DAEMON LIVE` / `TRACKING PAUSED` / `DAEMON STOPPED`), and Diagnostics dialog. Enabling global pause cleanly closes active sessions (`EndReason = Normal`) without losing tracked duration and suspends polling until resumed.
- **System Tray Quality-of-Life (`Tactus.Daemon`):** Dynamic tooltip (`<= 127` chars, updated on state changes and every ~60s only while playing), live status row in the right-click context menu, bold `Open Tactus`, `Pause/Resume Tracking`, `Open Data Folder`, and double-click tray icon to focus or launch `Tactus.UI`.
- **Per-User Windows Installer (`Tactus-v0.4.0-win-x64-setup.exe`):** Zero-UAC Inno Setup installer (`%LocalAppData%\Programs\Tactus`) with graceful `WM_CLOSE` process shutdown before upgrade/uninstall, automatic `.NET 10 Desktop Runtime (x64)` detection, synchronized `HKCU\...\Run\TactusDaemon` startup registration, and full protection of user data in `%LocalAppData%\Tactus`.
- **Library Rail Status & Tag Filtering (`LibraryFilter`):** Collapsible `Status` and `Tag` filter controls in the sidebar with active amber indicator, `tag:` search syntax, `Esc` quick clear, empty filter state, and filtered count/playtime footer summary.

### Changed / Fixed
- **Application Icon & Start Menu Hygiene:** Verified official `tactus.ico` embedding on `Tactus.Daemon.exe` (both managed and Native AOT) and added installer `[InstallDelete]` rules to clean up legacy `Tactus Daemon.lnk` Start Menu shortcuts.

## [0.3.0] - 2026-12-30

### Added
- **Split-Process Offline Core & Daemon:**
  - `Tactus.Core` SQLite WAL storage (`schema v6`), `IUnbiasedClock` (`QueryUnbiasedInterruptTime`), crash recovery, and `RuleMatcher` with zero external ORM or network dependencies.
  - `Tactus.Daemon` single-threaded Win32 system tray daemon using `MsgWaitForMultipleObjectsEx`, `PROCESS_QUERY_LIMITED_INFORMATION`, `GetWindowTextW`, suspend/resume notifications, and IPC config reload (`Local\Tactus_ConfigReload`).
- **Flexible Detection Rules:**
  - Multi-executable rules per game with anti-double-counting deduplication.
  - Folder-based tracking rules (`RuleMatchMode.Folder`) with built-in helper/crash-reporter ignore lists.
  - Offline emulator presets (`RPCS3`, `PCSX2`, `Dolphin`, `PPSSPP`, `DuckStation`, `RetroArch`, `Cemu`, `Ryujinx`, `Citra`, `xemu`, `Xenia`) and Win32 Live Window-Title Picker (`EnumWindows`).
  - Game folder relocation (`RelocateGameFolder`) preserving all sessions and rebasing rules.
- **Offline Steam Local Importer:**
  - Pure recursive-descent Valve KeyValues parser (`ValveVdfParser`) for `libraryfolders.vdf`, `appmanifest_*.acf`, and `localconfig.vdf`.
  - `Steam (Local)` tab in `Add Games` with multi-account playtime lookup, runtime/redistributable filtering, automatic `.exe` detection with folder fallback, duplicate protection, and optional `"Steam"` tagging.
- **Telemetry Dashboard, Heatmap & Chronology (`Tactus.UI`):**
  - Pure WPF *Matte Chronograph* interface with custom `WindowChrome`, multi-monitor/taskbar-safe maximize (`WM_GETMINMAXINFO`), persistent window bounds (`ui-state.json`), and keyboard shortcuts (`Ctrl+1`, `Ctrl+2`, `Ctrl+F`, `F5`, `Esc`).
  - Global Overview with 52-week Activity Heatmap, timeframe rankings (`7D` / `30D` / `ALL`), and Cross-Game Recent Activity Feed.
  - Local Period Recap (Monthly & Yearly) with longest streak, peak day, Mon–Sun breakdown, 24-Hour Time-of-Day Rhythm, and Markdown export.
- **Session Hygiene & Library Management:**
  - Manual dated session logging, closed session duration trimming, per-session notes, closed session deletion, and paginated session ledger (`Load More`).
  - Per-game Pause Tracking, Hidden privacy filter, automatic `None -> Playing` promotion, `CompletedAt` date tracking, bootstrapper heuristic warning, game merging, persistent install-size calculation, and custom local icon overrides.
- **Maintenance, Backup & Release Automation:**
  - JSON backup/restore, auto-rolling weekly local backups (up to 5 snapshots), RFC 4180 CSV session export, and Markdown library summary export.
  - Diagnostics dialog with App Version, Daemon runtime telemetry, SQLite WAL/SHM stats, `Optimize DB` (`wal_checkpoint(TRUNCATE)` + `VACUUM`), and plain-text report copy.
  - Auto-start Daemon on UI launch (`--no-auto-daemon` override), Windows Startup registry toggle, and GitHub Actions CI & Native AOT Release workflows.

### Fixed
- **Live-Tick Parity Invariant:** Unified `Open` session duration calculation across `Tactus.Core` and `Tactus.UI` via `TactusDb.GetEffectiveSessionDurationSeconds` and closed-session baselines so `Overview 7D <= Overview All-Time == Library Footer` and `Period Recap` remain synchronized without double-counting Daemon heartbeats.
- **Folder Scan Resilience:** Hardened `FolderScanService` against corrupt/unreadable subdirectories during lazy enumeration.
- **Unreal Engine Shipping Heuristic:** Prioritized `*-Win64-Shipping.exe` / `\Binaries\Win64\` binaries over root wrapper stubs in Steam import and folder scanning.
