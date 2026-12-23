---
title: RoMulti — Current State
tags:
  - romulti
  - current-state
  - status
updated: 2026-12-24
version_released: 1.6.0
version_working: 1.6.0
---

# Current State — RoMulti

Back to [[00 - RoMulti Home]].

## Status Snapshot (2026-12-24)

- **Repo Path:** `D:\Roblox\Romulti\RoMulti` (branch `main`)
- **Event Watchers Hub:** [[05 - Event Watchers Hub]] — active: `CloverEventWatcher` (`D:\Roblox\Romulti\CloverEventWatcher`, `v1.6.0` on `NoOnesZ/Clover-Retribution-Event-Watcher`)
- **Macros Hub:** [[06 - Macros Hub]] — active: `FischMacro` (`D:\Roblox\FischMacro`, local changes on top of `1.0.14`, not committed, version number still `1.0.14`; built into `D:\Roblox\FischMacro\build\` on 2026-12-24; tests 62 passed, 0 failed, 2 skipped on 2026-12-24)
- **Latest GitHub Release:** **`v1.6.0`** — https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/tag/v1.6.0
- **Working Tree (2026-12-24):** `v1.6.0` plus uncommitted work (Desktops tab, background desktop, sticky docking; see [[Background Fishing]] section M). The `v1.6.0` release has: dedicated **`Boost ▾`** top-bar popover separated from `Settings ▾`, Main Target FPS Cap (`Auto / 60 / 120 / 144 / 165 / 240 / 360` FPS via `GlobalBasicSettings_13.xml` `FramerateCap`), Windows Best Performance Power Overlay fallback for Modern Standby laptops, hidden Windows `PERFBOOSTMODE` CPU Turbo Boost picker (`Auto / Aggressive / Cool AFK`), and pure C# zero-DLL `GpuBoostEngine` for NVIDIA NVAPI DRS per-app `RobloxPlayerBeta.exe` profiles & AMD ADLX live Radeon Anti-Lag + Boost (all crash-guarded via `--cpu-cap-guard` and audited for zero race/restore bugs).
- **Local Verification:** `RoMulti/test.ps1` **99/99 PASS** (including live read-only `PowerReadACValueIndex` + live read-only `nvapi64.dll` DRS probe on RTX 3050 host), `/warn:4 /warnaserror` **0 warnings**, worst-case `MinWidth = 1040px` Top-Bar LayoutCheck **PASS** (`+17px` slack), and real `build/RoMulti.exe` (`1.6.0`) launch smoke test **PASS** (0 crash events).

## Baseline Check (2026-12-23)

- **Clover Event Watcher:** `test.ps1` **21/21 PASS**.
- **FischMacro:** compiled in a temp folder with **0 warnings**; tests **49 passed, 0 failed, 2 skipped** when run outside the repo.

## Source Files (`src/`)

| File | Primary Responsibility |
| :--- | :--- |
| `Program.cs` | Entry point, single-instance mutex `RoMulti_SingleInstance_AppGuard`, `--wait-pid` handoff, automatic `.old` cleanup, `--cpu-cap-guard` routing, `Program.Version`. |
| `AssemblyInfo.cs` | Assembly version metadata (`AssemblyVersion`, `AssemblyFileVersion`, `AssemblyInformationalVersion`). |
| `NativeMethods.cs` | All Win32 P/Invoke & structs (`ntdll`, `kernel32`, `psapi`, `user32`, `dwmapi`, `advapi32`, `winmm`, `powrprof`), including `RegisterHotKey` / `WM_HOTKEY`. |
| `Models.cs` | Enums & data models (`SingletonState`, `InstanceRole`, `TileLayout` including `MainAndAfkStrip` & `AfkToSecondMonitor`, `AfkWindowSize`, `RobloxInstanceInfo` + `CpuPercent` / `PlaceId` / `IsDisconnected`, `RobloxHandleInfo`, `UnlockResult`). |
| `RobloxHandleEngine.cs` | Roblox process/window scanning, per-instance CPU %, `PopulateHandleDetails`, singleton handle unlocking, active-channel `FindLatestRobloxPlayerExe()`, `LaunchRobloxUri()`, Smart Layouts (`Main + AFK Strip`, `AFK → 2nd Monitor`), safe `CloseOrKillProcess()`. |
| `AfkOptimizer.cs` | EcoQoS + Idle priority + `MEMORY_PRIORITY_VERY_LOW`, Job Object 8% Hard CPU Cap, Core Affinity & Main Core Isolation, `--cpu-cap-guard` crash-safe child monitor (jobs, affinity, priority, power plan/overlay, `PERFBOOSTMODE`, AMD ADLX), 1ms Timer (`timeBeginPeriod`), High-Perf Power Plan + Modern Standby Best Perf Overlay fallback, hidden Windows `PERFBOOSTMODE` (`Auto` / `Aggressive` / `CoolAfk`), `UserGpuPreferences` (`GpuPreference=2;`), Smart Conditional RAM Trim, Core Audio COM per-PID mute. |
| `GpuBoostEngine.cs` | Zero-injection, zero-external-DLL GPU driver boost engine: NVIDIA `nvapi64.dll` DRS per-app `RobloxPlayerBeta.exe` profile (`PREFERRED_PSTATE_PREFER_MAX`, `PRERENDERLIMIT=1`, `QUALITY_ENHANCEMENTS_HIGHPERFORMANCE`) with per-setting Registry backup/restore (`NvidiaDrsBackup`), and AMD `amdadlx64.dll` ADLX C-Vtbl interop for live Radeon Anti-Lag & Radeon Boost with crash-safe snapshot restoration. |
| `AntiAfkKeeper.cs` | Dual-mode Anti-AFK (`ClickOnly` / `MovementPattern`), per-instance override (`Default` / `ClickOnly` / `Movement` / `Off`), 2-minute desktop idle guard, `AllowSetForegroundWindow` + `AttachThreadInput` handoff, `BorrowWindowFocus` (preserving real idle across synthetic `SendInput`), `IsUncoveredViewportPoint` safety check, skip DC clients. |
| `PhysicalInputMonitor.cs` | Low-level keyboard/mouse hook (`WH_KEYBOARD_LL` / `WH_MOUSE_LL`) on a dedicated message-pump thread (`GetMessage`) to detect physical input without blocking desktop/`SendInput`. |
| `RobloxGraphicsSettings.cs` | Atomic XML DOM manipulation of `GlobalBasicSettings_13.xml`, temporary Low-Spec AFK swap + SHA-256 fingerprint + selective restore + corrupt backup quarantine (`.invalid-*`), plus Low-End Main presets (`G1·45 / G2·60 / G3·60`). |
| `RobloxLogWatcher.cs` | Read-only incremental tailing of `%LOCALAPPDATA%\Roblox\logs\*_Player_*.log` (`FileShare.ReadWrite \| FileShare.Delete`) to detect Place ID & Error 277/273/267/278, plus async Discord Webhook alerts. |
| `GameBookmarkStore.cs` | URL/Place ID/Private Server parser & normalizer (`TryBuildLaunchUri`) + Registry game bookmark persistence (`GameBookmarks`). |
| `WindowStageLayout.cs` | Pure geometry calculations: `ComputeFrameInsets`, `ComputeCompensatedDockRect`, `ComputeClippedThumbnail`, `ComputeNormalMainRect`, `Compute720pMainRect`, `ComputeMainAndAfkStripRects`, `ComputeGridRects`. |
| `InstanceSessionStore.cs` | Active account session persistence (`PID \| StartTimeUtcTicks \| Role \| CustomLabelB64 \| AntiAfkOverride`) in Registry. |
| `MainWindow.cs` | Main UI shell, top bar, popovers (`Games ▾`, `Anti-AFK ▾`, `Settings ▾`), `Instances` tab (+ `CPU` column), Global Hotkeys (`RegisterHotKey`), Crash/Disconnect detector, Performance Mode v2 orchestration, System Tray. |
| `MainWindow.Theme.cs` | Live-bound Dark/Light palettes, shared `AppRegistry` helper (`HKCU\Software\RoMulti`), global styles (`ToolTip`, slim vertical & horizontal `ScrollBar`, `ContextMenu`, `MenuItem`, themed `ComboBox`), switch/segment/card factories. |
| `MainWindow.Windows.cs` | `Windows` tab: live DWM thumbnail sidebar + CPU % + Quick Mute/Unmute button + red `DC` badge, Live Interactive Stage, `Set Main / Pop Out mode` (`Normal \| 720p \| Fullscreen`), `SyncGamingDwmPauseState()`. |
| `ExtensionApi.cs` | Public `RoMulti.Extensions` contract (`apiVersion = 1`: `IRoMultiExtension`, `IRoMultiHost`, `ExtensionInstanceSnapshot`, `ExtensionThemePalette`, `ExtensionManifest`, `InstalledExtensionRecord`). |
| `ExtensionInstaller.cs` | Strict manifest & ID/assembly validation, anti-zip-slip `.zip` extraction (25 MB / 200 files limit), allowlisted HTTPS GitHub Releases resolver + cancelable/timeout download, atomic install/update (preserving `data/` with rollback), and clean uninstall. |
| `ExtensionManager.cs` | In-memory DLL loader (`Assembly.Load(File.ReadAllBytes(...))`), `AssemblyResolve` scoped to active/loading add-ons, state sync & marshaling `Dispose()` faults to UI thread, eager `Initialize` / lazy `CreateView`, and `PendingRestart` detection. |
| `ExtensionHostContext.cs` | `IRoMultiHost` implementation + shared `ExtensionFocusLock` with `AntiAfkKeeper` and `TryBorrowInstanceFocus` (guarded by `IsDocked`, `PhysicalInputMonitor`, and shutdown `CancellationToken`). |
| `MainWindow.Extensions.cs` | `Extensions` tab (master-detail), Add modal via GitHub link / local `.zip`, trust confirmation, per-ID update check/install without double-run, uninstall, and restart handoff (`RestartSelf`). |
| `AppUpdater.cs` | In-app GitHub Releases self-updater (`NoOnesZ/RoMulti-RobloxInstance`): silent startup check + manual button in `Settings ▾`, `Update vX.Y.Z` pill in status bar, allowlisted HTTPS `.exe`/`.zip` download, x64 PE validation (`MZ`/`PE\0\0`/`0x8664`), atomic `.old` rename-swap + `RollbackSwap` on launch failure, and automatic `.old` cleanup on restart. |

## Registry Keys (`HKCU\Software\RoMulti`)

- `Theme` (`"Dark"` / `"Light"`)
- `AutoUnlock`, `AutoAfkSaver`, `AutoTrimAfkRam`, `IncludeLegacyMutex`
- `AfkAutoResize`, `AfkWindowSize` (`Standard` / `Small` / `Mini`), `AfkLowSpecLaunch`, `AfkCpuCapEnabled`, `AfkAutoMinimize`
- `PerformanceMode`, `MainFpsCap` (`0` / `60` / `120` / `144` / `165` / `240` / `360`), `MainLowEndPreset` (`Off` / `G1_45` / `G2_60` / `G3_60`), `CpuBoostMode` (`Auto` / `Aggressive` / `CoolAfk`), `GpuDriverBoost`, `NvidiaDrsBackup` (NVIDIA DRS restore snapshot), `MainWindowRestoreMode` (`Normal` / `720p` / `Fullscreen`)
- `AntiAfkEnabled`, `AntiAfkMode` (`ClickOnly` / `MovementPattern`), `AntiAfkIntervalMin` (`5` / `8` / `12` / `15`), `AntiAfkIncludeMain`
- `DisconnectAlertsEnabled`, `DiscordWebhookUrl`, `GlobalHotkeysEnabled`, `GameBookmarks`
- `ActiveInstanceSession` (serialized active PIDs + start ticks + role + label + per-instance Anti-AFK override)

## Post-`v1.5.0` Audit & Polish (2026-12-13)

- **RoMulti Core Hardening:**
  - `AntiAfkKeeper.BorrowWindowFocus` now preserves real desktop idle time across synthetic `SendInput` (`SyntheticIdleLock`) so Clover Auto-Peek multi-scout never cancels Scout #2 or resets the 120s Anti-AFK idle timer.
  - `AppUpdater` validates full x64 PE headers (`MZ`, `PE\0\0`, Machine `0x8664`), provides `RollbackSwap` when the new process fails to start, deletes partial files >25 MB, and unifies all restarts through `RestartSelf` (`--wait-pid`).
  - `ExtensionInstaller` & `ExtensionManager`: strict slug/URL/port/UserInfo validation, cancelable streaming + 25 MB `ContentLength` limit, full rollback including `CopyDirectoryRecursive`, `OnAssemblyResolve` scoped to active/loading add-ons, marshaling `Dispose()` faults from background threads to the UI thread, and per-ID update guards.
  - Fixed `QueryObjectString` double-free (`RobloxHandleEngine`), `PhysicalInputMonitor._ready` shutdown race, async `LaunchNewRobloxAsync`, horizontal `ScrollBar` template, and `AppRegistry` consolidation.
- **Clover Event Watcher Add-On (`v1.6.0` + Polish):**
  - Thread-safety on `_config` & `_scanTimer`, `(Length, LastWriteUtc)` cache in `RobloxLogTracker`, skip OCR/Auto-Peek in Clover Library (`14891672511`), tight event-box crop (`CropEventBoxFromCapture`) with `DualAuto` span guard, multi-user & `<@&roleId>` mentions, `CloverView.Detach()` on `Dispose()`, custom scan interval preservation, plus dead code cleanup & `Bitmap`/`LockBits` exception safety in `ChatOcrEngine`.

## Next Steps

1. Once the user approves pushing & releasing, bump versions (`RoMulti` `v1.5.1`, `CloverEventWatcher` `v1.6.1`), publish to GitHub Releases, and verify the in-app **`Update v1.5.1`** + Extension **`Check Update`** buttons.
2. Cookie storage remains permanently skipped; all new Event Watchers and Macros are documented under their respective branches in [[05 - Event Watchers Hub]] and [[06 - Macros Hub]].
3. Background fishing works in the RoMulti working copy (tested live 2026-12-24: about 350 fights in one hour while the owner used the PC). The Desktops tab, the Desktop AFK card and sticky docking are implemented there, not committed or released. Next: the owner decides about commit, release and version numbers. See [[Background Fishing]] section M. The owner said not to push to GitHub yet.
