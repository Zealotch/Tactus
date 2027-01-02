# Changelog

All notable changes to **Tactus** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2027-01-02

### Added
- **Chronograph Telemetry Pill Overlay v3 (`Tactus.Daemon`):**
  - Rebuilt zero-hook notification pill on Win32 **GDI+ layered rendering** with tight content-fitted layout, `PixelOffsetModeHalf` crisp 1px borders, non-locking in-memory icon decode (`SHCreateMemStream` + pre-scaled `GpBitmap`), countdown progress bar, and Settings **`Preview Start` / `Preview End`** triggers.
  - Added fast, strictly read-only, time- and entry-bounded live **`[📷 N]`** screenshot counter (`SessionScreenshotCounter`, `150ms` / `20,000` entries / depth `4` cap, zero DB writes) running off the Win32 message loop on session end.
- **Half-Step Chronograph Rating Scrubber (`0.5–10.0`) & Rating Tiers:**
  - Replaced 10-bar rating ticks with a tactile **Chronograph Precision Scrubber** (`0.5–10.0` half-step precision, drag & wheel support, zero hover-jump) and unified **Rating Tiers** shelves inside `Hall of Fame` with offscreen `2×` DPI PNG & clipboard export.
- **Grouped Day Chronicle, Drive-Letter Fallback, Prestige Icons & `2×` DPI VS Cards:**
  - Upgraded Calendar **`DAY CHRONICLE`** to group multi-session games per day with representative screenshot previews and terminal `"Capture unavailable"` fallback.
  - Added opt-in **Drive-Letter Fallback** in `RuleMatcher` & `SettingsDialog` for external/reassigned drives, **Sidebar Prestige Status Icons** (`Playing`, `Completed`, `Endless`, `On Hold`), unified **First Played** & **Completion Date** editors, interactive **Activity Heatmap** clicks, and **`2×` DPI Head-to-Head VS Card** PNG & clipboard export.
- **Smart Unreal Engine (`*-Win64-Shipping.exe`) Scanner & Root-Aware `SIZE`:**
  - Prioritizes game `*-Win64-Shipping.exe` executables over root stubs and unconditionally penalizes `\Engine\Binaries\` binaries, refines single-game generic shipping display names to the game folder title, and computes full root install directory sizes while refusing unsafe drive/library root walks.

### Hardened & Fixed (v1.0.0 Pre-Release Audit)
- **Daemon Reliability (`Tactus.Daemon`):** Fixed `GpStringFormat` handle leak in `TrackingOverlayHost`, routed `Ctrl+C`/`SIGTERM`/`ProcessExit` through `PostMessageW(WM_CLOSE)` to eliminate signal-thread shutdown races, guarded elevated `Mutex` collisions (`UnauthorizedAccessException`), guarded malformed/device process paths in `PathNormalizer` & `ProcessScanner`, and added `UE5Prereq` to folder helper ignores.
- **Core Data Integrity & Backup Safety (`Tactus.Core`):** Forced `PRAGMA journal_mode=DELETE` on standalone backup snapshots (enabling read-only media validation), validated v4/v9 tables (`GameRules`, `ScreenshotCache`, `TierLists`, `TierListEntries`), enforced mandatory pre-restore safety backups with atomic swap, strict `-wal`/`-shm` cleanup checks, and rollback on ZIP & raw DB restore; preserved `ScreenshotCache` & deduplicated `TierListEntries` across `MergeGames`/`MergeClosedSessions`/`SplitSession`; parameterized chunked screenshot queries and added concurrent-delete FK sanitization; fixed Steam re-import offset preservation & `"Observer"` false-positive filtering; clamped backward clock jumps and duplicate `OnSystemResume()` calls in `SessionTracker`.
- **UI Stability, Locale & `1280×720` Polish (`Tactus.UI`):** Caught `RegexMatchTimeoutException` in `EditRuleDialog` and DST spring-forward gaps in `AddManualSessionDialog`; added global `DispatcherUnhandledException` logging (`ui-error.log`), `AsyncRelayCommand` exception guards, serialized Dossier/Rating saves (`SemaphoreSlim`) with stale-selection checks, and Rating Scrubber track-width/mouse-capture guards; fixed `SESSION LEDGER` clipping at `1280×720`, inner scrolling for `DAY CHRONICLE`, `MainWindow.MinHeight=500`, work-area clamping for tall `NoResize` dialogs, and `CultureInfo.InvariantCulture` / Gregorian calendar enforcement across exports and `IsoDatePickerBehavior`.
- **Installer & Release Pipeline:** Fixed `.NET 10 Desktop Runtime (x64)` detection in `installer/Tactus.iss` to check `HKLM32` (`WOW6432Node`), `HKLM64`, and shared folder fallback (preserving `AppId` for seamless upgrades), enforced tag-vs-`Directory.Build.props` version parity in `release.yml`, and derived numeric versions from `-VersionOverride` in `scripts/build-installer.ps1`.
- **Test Coverage:** Expanded deterministic unit test suite to **`297` passing tests** (`0 Warning, 0 Error` on `Debug`/`Release -warnaserror`, SQLite schema frozen at `v9`, 100% pure offline).

## [0.9.0] - 2027-01-02

### Added
- **Schema v9 Freeze & Automatic Pre-Migration Safety Backup (`pre-v9`):**
  - Idempotent migration `v8 -> v9` with mandatory automatic `pre-v9` backup of `tactus.db` prior to schema upgrade, adding `Games.FirstPlayedOverrideUtc`, `ScreenshotCache`, `TierLists`, and `TierListEntries`.
- **6-Position & Configurable Duration Tracking Overlay (`Tactus.Daemon`):**
  - Extended zero-hook Win32 GDI overlay placement to 6 screen anchors (`TopLeft`, `TopCenter`, `TopRight`, `BottomLeft`, `BottomCenter`, `BottomRight`) with configurable display duration (`3s` / `5s` / `8s`) managed from `SettingsDialog`.
- **Frictionless Game Dossier, Inline Session Ledger & Sidebar Context Menu:**
  - Global smooth scrolling across panels and upgraded **2-tier inline Session Ledger** with inline note editing and session screenshot count badges.
  - Frictionless **auto-save** `PROPERTIES & NOTES` (instant save for Status/Rating/Tags/Hidden, debounced auto-save for Notes with subtle `Saved` confirmation), clickable **`First Played`** override editor, and **`TOTAL PLAYTIME`** breakdown popover replacing the cluttered manual-offset form.
  - Rich **Sidebar Right-Click Context Menu** (set status, pause/resume tracking, hide/unhide, adjust playtime, open folder, copy/export game card, compare head-to-head, delete) without disturbing active selection.
- **Hall of Fame, Calendar Top-Game Icons, Head-to-Head & Interactive Time-of-Day:**
  - Dedicated **`Hall of Fame`** overview tab featuring all-time leaderboard, lifetime records (Longest Session, Most Active Day, Longest Streak), Top-Rated Classics, and persisted `Include Hidden` toggle.
  - Upgraded **`Calendar`** cells displaying centered top-played game mini-icons and full-width daily duration badges.
  - Interactive **`Head-to-Head (VS)`** comparison dialog (`CompareGamesDialog`) and clickable **`Playtime by Time of Day`** drill-down revealing top games per circadian window.
- **Read-Only Session Screenshot Matcher, Mini Lightbox & "On This Day":**
  - Fast, cancellable, strictly **read-only** `ScreenshotMatcherService` (streaming enumeration, EXIF `DateTimeOriginal` fast-path within ±48h of sessions, skips `thumbnails`/`.git`, zero file modifications or locks) with manual folder management and live scan progress in `Settings`.
  - **`ScreenshotLightboxDialog`** with `Fit / 1:1 Actual` zoom, keyboard navigation (`Left`/`Right`/`A`/`D`/`Z`/`Esc`), auto-centering horizontal mouse-wheel thumbnail filmstrip, `Copy Image`, `Open in Explorer`, and `Open Default Viewer`.
  - Auto-hiding **`On This Day`** memory card in `Overview -> Activity` surfacing games and matched screenshots played on the same calendar date in prior years.
- **Tier List Studio (`Overview -> Tier List`):**
  - Drag-and-drop & right-click quick-assign Matte Chronograph Tier List studio with multiple named lists, inline tier label editing, unranked pool filters, and offscreen **`2×` DPI** `TierListCardExporter` (`Copy Image` & `Save PNG...`).
- **Custom Range, Seasonal Recap & Interactive Replay Deck:**
  - Integrated **`Custom`** date range and meteorological **`Season`** (`Winter` / `Spring` / `Summer` / `Fall`, leap-year safe with Dec–Feb year rollover via `SeasonRangeHelper`) directly inside `Overview -> Period Recap`, including completed titles per period.
  - Executive Matte Chronograph **`Interactive Replay Deck`** (`ReplayDeckDialog`) launchable from `Annual Recap` and `Seasonal Recap` with adaptive auto-skipping slides (`Chronicle`, `Most Played`, `Tempo & Habits`, `Highlights`, `Memories` with Lightbox drill-down, `Summary`), clickable segmented progress bar, keyboard navigation, and dedicated offscreen **`2×` DPI** `ReplayDeckCardExporter` (`Copy Slide` / `Save PNG...`).
- **`2×` DPI Card Exports:**
  - Upgraded `GameDossierCardExporter` (`v2`) alongside `TierListCardExporter` and `ReplayDeckCardExporter` for crisp `192 DPI` offscreen PNG & clipboard image exports.

## [0.8.0] - 2026-12-30

### Added
- **Dedicated Settings Dialog (`⚙`) & Title Bar Ergonomics:**
  - Added a dedicated *Matte Chronograph* **`SettingsDialog`** (`⚙`) consolidating Tracking Overlay controls (2×2 screen corner picker, independent Start/End toggles, `Test Overlay Pill`), Windows Startup toggle, Watched Folders, and Auto-Backup Rotation.
  - Upgraded the `● DAEMON LIVE ▾` status indicator into a crisp bordered pill with focused quick-action dropdown.
  - Added interactive **Tag Chips** with `Enter`/`,` creation, `Backspace` removal, and local **Quick-Pick** tag suggestions in `GameDossierView`, dynamic sidebar title widths, and selective matte `ⓘ` info tooltips.
- **Live Session Control, Session Trim/Split, Game Merge, Watched Folders & Bulk Actions:**
  - Live ticking amber **`● LIVE`** badge on sidebar items and `Game Dossier` with **`Discard Active`** (IPC `WM_TACTUS_DISCARD_ACTIVE_SESSION`) that drops the active session and suppresses the running PID until process exit.
  - Atomic **`Trim End`** and **`Split Session`** (`SessionTrimSplitDialog`) to cut AFK tails or divide sessions cleanly without losing history.
  - Atomic **`Merge into Another Game...`** (`MergeGameDialog` with impact preview) merging sessions, deduplicated multi-rules, manual offsets, tags, and notes in one SQLite transaction.
  - **`Watched Folders`** (`AppSettings`) with 1-click **`Rescan Now`** discovering newly installed games across watched directories, plus sidebar multi-select **`Bulk Actions`** (status, tag, hide/unhide).
- **Monthly Calendar View, Time-of-Day Profile, Playstyle Archetypes & YoY Comparison:**
  - Added 4th Overview tab **`Calendar`** (`Ctrl+4`) with interactive 6×7 Mon–Sun monthly intensity grid and chronological **Day Chronicle** session viewer (keeping `Overview -> Activity` clean and uncluttered).
  - Added **Circadian / Time-of-Day Play Profile** (`Morning`, `Afternoon`, `Evening`, `Late Night` + Peak highlight) in `Period Recap` and `Annual Recap`.
  - Added 100% offline **Playstyle Archetypes** (*Night Owl*, *Weekend Warrior*, *Evening Regular*, *Daytime Player*, *Marathoner*, *Steady Grinder*, *Quick Sprinter*, *Loyalist*, *Variety Explorer*) and automatic **Year-over-Year (YoY)** delta badges in `Annual Recap`.
- **Multi-Ratio Posters, Single-Game PNG Card & Open Data Export:**
  - Extended `AnnualRecapPosterExporter` with 3 adaptive aspect-ratio presets: **`4:5 Portrait` (`1080×1350`)**, **`9:16 Story` (`1080×1920`)**, and **`16:9 Landscape` (`1920×1080` 2-column)** including Archetype pills and YoY badge.
  - Added **`Export Game Card (.png)`** (`GameDossierCardExporter`, `1200×675` *Matte Chronograph* card with game icon, playtime, KPIs, 12-week activity chart, tags, and notes).
  - Added **`OpenDataExporter`** under `Backup ▾ → Export Data ▸` for atomic RFC 4180 **Sessions CSV** (UTF-8 BOM), AOT-safe **Full Data JSON**, and Obsidian-ready **Play Log Markdown**.
- **Scheduled Auto-Backup Rotation & Database Maintenance:**
  - Configurable **Auto-Backup Rotation** (`Off`, `Weekly`, `Monthly`, `Custom` N days, retention `1–30`, custom destination folder, and `Run Backup Now`) creating atomic `Tactus-AutoBackup-yyyyMMdd-HHmmss.zip` archives on a lightweight non-blocking `Tactus.Daemon` schedule without touching manual backups.
  - Added **`DatabaseMaintenanceService`** and **`MAINTENANCE`** panel in `DiagnosticsDialog`: **`Verify Integrity`** (`PRAGMA integrity_check`), **`Compact DB (VACUUM)`** (guarded against active `Open` sessions), and **`Clean Orphan Icons`** (strictly removing unreferenced files while preserving active custom & cached icons).

### Improved & Fixed
- **Per-User Installer (`installer/Tactus.iss`):** Configured per-user upgrade destination handling (`UsePreviousAppDir=yes` with stale path sanitization) so upgrades cleanly preserve `%LocalAppData%\Programs\Tactus` without broken paths.
- **Overview Activity Cleanup:** Removed redundant status/tag breakdown clutter from `Overview -> Activity` to preserve clean visual rhythm.
- **Test Coverage:** Expanded deterministic unit test suite from `147` to **`188` passing tests** (`0 Warning, 0 Error`, SQLite schema preserved at `v8`, 100% Native AOT clean).

## [0.7.0] - 2026-12-30

### Added
- **Offline Annual Recap ("Year in Review") & Matte Chronograph PNG Poster Export:**
  - Deterministic `GetAnnualRecap` and `GetAvailableRecapYears` analytics queries covering yearly playtime, sessions, active days, played games, longest daily streak, peak month, favorite day of week, longest session, 12-month cadence (`Jan–Dec`), Top 5 games, and completed titles with ratings (respecting `Hidden` privacy and live `Open` sessions).
  - Dedicated **`Annual Recap`** tab in `Overview` (`Ctrl+3`) with year selector, 12-month cadence chart, clickable Top 5 & Completed lists, and 1-click **`Export Poster (.png)`**.
  - Pure WPF offscreen **`1080×1350`** *Game-First Matte Chronograph* PNG renderer (`AnnualRecapPosterExporter`) with `#1 MOST PLAYED` Hero Spotlight, adaptive `#2–#5` rotation (zero dead space for 1–5+ games), unified `IconCacheService` non-locking icon pipeline, Tactus app emblem, and atomic file save.
- **Zero-Hook Tracking Overlay Pill v2 (`Tactus.Daemon`):**
  - Pure Win32 GDI *Per-Monitor DPI v2* solid matte (`alpha=255`) non-activating topmost notification pill with 3px vertical amber accent bar (zero DLL injection, zero input hooks).
  - Independent **Start Notification** and **Session-End Summary Pill** (`+duration` + `Total`), monitor-aware placement (`MonitorFromWindow` + `GetMonitorInfoW`), 4 corner presets (`TopRight`, `TopLeft`, `BottomRight`, `BottomLeft`), and 1-click IPC **`Test Overlay Pill`**.
- **Two-Layer Sleep & Hibernate Protection:**
  - Intercepts Win32 `WM_POWERBROADCAST` (`PBT_APMSUSPEND` / `PBT_APMRESUMEAUTOMATIC`) alongside a *heartbeat clock-jump guard* for Modern Standby (`S0ix`) laptops, closing interrupted sessions cleanly with `SessionEndReason.SystemSuspend` without inflating AFK/sleep time.
- **Multi-Rule per Game, Complete Backup (`.zip`) & Broken Path Detector:**
  - Manage multiple executables per game (`+ Add Executable...`) in `EditRuleDialog` with anti-double-counting session deduplication in `SessionTracker`.
  - **Complete Backup (`.zip`)** export & restore bundling a consistent SQLite snapshot (`tactus.db`), `icons\`, and `ui-state.json` with *Zip Slip* path traversal protection and automatic pre-restore safety backup.
  - Non-blocking **Broken Path Detector** in `GameDossierView` highlighting missing rule executables with 1-click **`Relocate...`**.
- **Deep Analytics, Session Tools & Minimalist Play Log (schema `v7 -> v8`):**
  - **Per-Game 12-Week Activity Chart** in `GameDossierView` and atomic **Session Merge** for adjacent closed sessions (preserving pure played time and combining notes).
  - Interactive **`BY STATUS`** and **`TOP TAGS`** breakdown cards in `Overview` (click any row to filter the Library Rail).
  - Client-side **Session Ledger Filters** (`Year` dropdown and `Has Notes` toggle) with strict merge guard when filtered.
  - Optional **`PersonalRating`** (`1–10` dropdown, idempotent schema migration `v7 -> v8`, backward-compatible JSON backup), automatic `CompletedAtUtc` synchronization on `Completed` status, and quick **`Launch`** button in `GameDossierView`.
- **Custom Matte Dialog, Toast Feedback & Keyboard Ergonomics:**
  - Replaced 100% of native `MessageBox.Show()` calls with custom *Matte Chronograph* `TactusMessageDialog` (`Info`, `Warning`, `Error`, `Confirm` + destructive variant).
  - Added non-blocking bottom-right **Toast** feedback and keyboard shortcuts (`Ctrl+F`, `Ctrl+N`, `Ctrl+1`, `Ctrl+2`, `Ctrl+3`, `F5`, `Esc`).

### Improved
- **UI & Menu Polish:** Refined `GameDossierView` bottom spacing/scroll behavior, shortened `Start with Windows` menu label with proper dropdown padding, and fixed `BitmapImage` `StreamSource` icon loading in poster exports.

### Architecture & Safety
- **Partial-Class Modularization:** Split monolithic `TactusDb` and `MainViewModel` into focused domain partial classes (`TactusDb.{Games,Sessions,Analytics,Settings}.cs` and `MainViewModel.{Library,Dossier,Overview,Daemon,Backup}.cs`).
- **Expanded Test Suite:** Deterministic unit test coverage increased from `106` to **`147` passing tests** with strict `0 Warning, 0 Error` across `Debug`, `Release`, and Native AOT CI.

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
