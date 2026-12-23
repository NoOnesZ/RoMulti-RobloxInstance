---
title: RoMulti — Architecture & Methods
tags:
  - romulti
  - architecture
  - methods
  - win32
updated: 2026-12-24
---

# Architecture & Methods

Back to [[00 - RoMulti Home]] · See also [[03 - Pitfalls & Hard Constraints]].

## Main Flow Diagram

```mermaid
flowchart TD
    UI["MainWindow (WPF Dark/Light)"] --> Engine["RobloxHandleEngine (Scan & Unlock)"]
    UI --> Stage["MainWindow.Windows + WindowStageLayout (Live DWM Stage)"]
    UI --> Opt["AfkOptimizer (CPU/RAM/Power/GPU/Audio)"]
    UI --> Keeper["AntiAfkKeeper (Click / Movement)"]
    UI --> Gfx["RobloxGraphicsSettings (Atomic XML)"]
    UI --> LogWatch["RobloxLogWatcher (Read-Only Log Tail + Discord)"]
    UI --> Bookmarks["GameBookmarkStore (URI Normalizer + Registry)"]
    UI --> Ext["ExtensionManager + ExtensionInstaller + ExtensionHostContext"]
    UI --> Updater["AppUpdater (GitHub Releases Self-Updater)"]
    Opt <-->|"stdin/stdout pipe"| Guard["RoMulti.exe --cpu-cap-guard (Crash-Safe Cleanup)"]
    UI --> Store["InstanceSessionStore + AppRegistry (HKCU\\Software\\RoMulti)"]
```

---

## 1. Multi-Instance Unlock & Active-Channel Launcher
- **File:** `RobloxHandleEngine.cs`
- **Handle Scan:** Uses `NtQuerySystemInformation(SystemExtendedHandleInformation)` with a reusable native buffer (`_handleSnapshotBuffer`), fast PID filtering before struct marshaling, and kernel `ObjectTypeIndex` caching (`_objectTypeCache`) so warm scans take only ~40–50 ms.
- **Selective Scan & Startup Grace:** Roblox processes younger than `< 20 seconds` or without a window are always re-scanned because Roblox creates `ROBLOX_singletonEvent` ~0.5–2 seconds *after* process startup.
- **Safe Unlock:** Duplicates target handles into the RoMulti process to verify type (`Event`/`Mutant`/`Semaphore`) + object name (`ROBLOX_singletonEvent`, optionally `ROBLOX_singletonMutex`), then closes the source handle via `DuplicateHandle(..., DUPLICATE_CLOSE_SOURCE)`.
- **Active-Channel Launch (`FindLatestRobloxPlayerExe`):**
  1. Priority 1: `RobloxPlayerBeta.exe` path from a currently running Roblox instance (prevents installer loops when Roblox has test channel folders `ztest*` with newer timestamps).
  2. Priority 2: Protocol handler `HKCU\Software\Classes\roblox-player\shell\open\command`.
  3. Priority 3: Latest `version-*` folder in `LocalAppData` / `ProgramFiles`.
- **Safe Close (`CloseOrKillProcess`):** Verifies `ProcessName == "RobloxPlayerBeta"` then calls `Process.Kill()` directly (never `WM_CLOSE`, see [[03 - Pitfalls & Hard Constraints]]).

## 2. Live Interactive Window Stage & DWM Thumbnails
- **Files:** `MainWindow.Windows.cs`, `WindowStageLayout.cs`
- **Live Sidebar Cards:** GPU-composited via `DwmRegisterThumbnail` with `SourceClientAreaOnly = true` and source dimensions from `GetClientRect`.
- **Manual Viewport Clipping:** Because DWM thumbnails are not automatically clipped by WPF `ScrollViewer`, `WindowStageLayout.ComputeClippedThumbnail` computes the `Destination` rect + proportional `DWM_TNP_RECTSOURCE` crop so previews never overflow the sidebar.
- **Docking rules (working copy, not released, 2026-12-24):** a docked Roblox stays in RoMulti until the owner clicks Pop Out or Release. Set Main no longer pops it out. Roblox is moved out of sight instead of minimized. Still no `SetParent`.
- **Live Docking Without `SetParent`:** The Roblox window is positioned over `_stageHost` via `SetWindowPos` with Windows 10/11 transparent shadow frame compensation (`DWMWA_EXTENDED_FRAME_BOUNDS` via `ComputeFrameInsets` + `ComputeCompensatedDockRect`).
- **Restore Modes (`Normal | 720p | Fullscreen`):**
  - `Normal`: Restores original pre-AFK/pre-dock bounds (`_preAfkWindowStates`) if `≥ 640×420`, or falls back to centered `1280×720` (clamped to 85% on small displays).
  - `720p`: Centered `1280×720` (`Compute720pMainRect`) to cut pixel load by >50% on weak iGPUs.
  - `Fullscreen`: `ShowWindow(SW_MAXIMIZE)`.

## 3. Ultra Saver & Performance Mode v2 (Crash-Safe)
- **Files:** `AfkOptimizer.cs`, `Program.cs` (`--cpu-cap-guard`)
- **AFK Saver Profile:**
  - `ProcessPriorityClass.Idle` + `EcoQoS` (`ProcessPowerThrottling`) + `MEMORY_PRIORITY_VERY_LOW`.
  - Named Job Object (`Local\RoMulti.CpuCap.<pid>.<created>`) **WITHOUT** `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, 8% hard CPU cap (`JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP`).
  - Core Affinity pinned to the last 1–2 cores on CPUs with `≥ 4` threads.
  - Per-PID audio mute via Windows Core Audio COM (`IMMDeviceEnumerator` → `IAudioSessionManager2` → `ISimpleAudioVolume`).
- **Performance Mode v2 Profile (Main):**
  - `ProcessPriorityClass.AboveNormal` + disables `EcoQoS` (`StateMask = 0`) + `MEMORY_PRIORITY_NORMAL`.
  - Main CPU Core Isolation (`ComputeMainAffinityMask`): excludes the last 2 cores only on CPUs with `≥ 6` threads when an AFK client has active CPU cap and affinity restriction.
  - Windows **1ms Timer Resolution** (`timeBeginPeriod(1)`) + **High Performance Power Plan** (`8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c`).
  - Auto-registers active `RobloxPlayerBeta.exe` path to `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` (`GpuPreference=2;`).
  - **Auto-Pause DWM Preview & Polling** (`SyncGamingDwmPauseState`): disables sidebar thumbnails and slows timers while Main is foreground (not docked).
  - **Smart Conditional RAM Trim** (`ShouldTrimBackgroundRam`): in Performance Mode, only trims AFK working sets when Free RAM `< 2.0 GB` or load `≥ 80%`.
- **Crash-Safe Cleanup (`--cpu-cap-guard`):**
  - Child process `RoMulti.exe --cpu-cap-guard` receives registrations over stdin/stdout pipe (`Local\RoMulti.CpuCap.*`, `A|...`, `P|...`, `W|...`).
  - If the main RoMulti process crashes or is killed (`kill -9`), the stdin pipe breaks → the guard's `finally` block immediately lifts all CPU caps, restores affinity, Main priority, and Power Plan.

## 4. Dual-Mode Anti-AFK Keeper
- **File:** `AntiAfkKeeper.cs`
- **Modes:** `ClickOnly` (safe mid-right viewport click + mouse micro-wiggle) and `MovementPattern` (click + right camera nudge + 4-step `W/S/D/A` + `Space` pattern using hardware scan codes).
- **Per-Instance Override:** `Default (global)`, `Click Only`, `Movement`, or `Off` saved in `InstanceSessionStore`.
- **Input & Focus Safety:**
  - Scheduled pulses wait for 2 minutes of desktop idle time (`MainIdleMs = 120000`) and abort immediately if the user touches the mouse/keyboard or switches windows (`Interrupted`).
  - Focus handoff uses `AllowSetForegroundWindow(ASFW_ANY)` + temporary `AttachThreadInput` fallback (without sending fake keys so `GetLastInputInfo` is untouched).
  - `PhysicalInputMonitor` runs low-level keyboard and mouse hooks during the pulse thread to detect physical user input and detaches right after the pulse. Focus ownership is checked before every restore attempt.
  - `IsUncoveredViewportPoint` verifies the click point is not occluded by another window before `SendInput`.

## 5. Atomic Roblox Graphics XML Swap & Presets
- **File:** `RobloxGraphicsSettings.cs`
- Uses `XmlDocument` (with `DtdProcessing.Prohibit`, `XmlResolver = null`) + atomic writes via `.tmp` + `File.Replace`.
- **Temporary Low-Spec AFK Launch:** Saves a `.romulti-pending.bak` recovery file containing `fpsCap:SHA256(preset)\n<originalXml>`, applies `Graphics=1 / 30 FPS / ReducedMotion=true`, and restores after 6 seconds (or on startup / `Set Main` / exit). If Roblox modified other XML properties during those 6 seconds, `RestorePresetProperties` restores only the 4 preset properties without overwriting user changes. Corrupt backups are quarantined before writing. When active XML is missing or incomplete, valid backups are kept and scheduled recovery retries.
  - **Working copy, not released (2026-12-24):** the originals are kept until that Roblox has ended and are checked again, because Roblox writes the file back when it joins a game.
- **Low-End Main Launch Preset:** `Off | G1·45 | G2·60 | G3·60` options permanently applied to XML before launching Main when enabled.

## 6. Disconnect/Crash Detector, Bookmarks, Hotkeys & Smart Layouts
- **Read-Only Log Watcher (`RobloxLogWatcher.cs`):** Incrementally tails `%LOCALAPPDATA%\Roblox\logs\*_Player_*.log` with `FileShare.ReadWrite | FileShare.Delete` (never locks Roblox files), parses Place ID (`placeid`) and disconnect codes (`Error 277 / 273 / 267 / 278`), and distinguishes unexpected process exits from manual Close App. When enabled, shows a red `DC` badge, Windows Tray Balloon, and sends async Discord Webhook POSTs (validated URL prefix + TLS 1.2).
- **Game & Private Server Bookmarks (`GameBookmarkStore.cs`):** Converts raw Place IDs, `roblox.com/games/...` URLs (including `?privateServerLinkCode=...`), `roblox://...`, or `roblox.com/share?...` into safe launch URIs; stored in Registry with base64-pipe encoding.
- **Global Hotkeys (`NativeMethods.cs` + `MainWindow.cs`):** Uses `RegisterHotKey` (`MOD_CONTROL | MOD_ALT | MOD_NOREPEAT`) with a `WndProc(WM_HOTKEY)` hook — `Ctrl+Alt+1..4` focuses accounts, `Ctrl+Alt+P` pauses/resumes Anti-AFK, `Ctrl+Alt+M` mutes/unmutes audio. Automatically unregistered on exit.
- **Per-Instance CPU % & Smart Layouts (`RobloxHandleEngine.cs` + `WindowStageLayout.cs`):** Computes CPU % from `TotalProcessorTime` deltas per PID (normalized to `Environment.ProcessorCount`), plus `Main + AFK Strip` (74% left Main / 26% right AFK stack) and `AFK → 2nd Monitor` (moves AFK windows to a secondary display via `Screen.AllScreens`).

## 7. Native `.NET` Extensions System (`RoMulti.Extensions` v1)
- **Files:** `ExtensionApi.cs`, `ExtensionInstaller.cs`, `ExtensionManager.cs`, `ExtensionHostContext.cs`, `MainWindow.Extensions.cs`
- **Installation & Security:** Fetches `.zip` assets only from allowlisted GitHub HTTPS hosts (`api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`) or local `.zip` files with a 25 MB / 200 file limit, anti-zip-slip protection, ID/entry assembly validation, and a trust confirmation dialog.
- **In-Memory Loading & Zero-Lock Uninstall:** `ExtensionManager` loads DLLs via `Assembly.Load(File.ReadAllBytes(...))` (with `AssemblyResolve` scoped to active/loading add-ons) so DLL files are never locked by the OS during Uninstall. When an Update overwrites a loaded add-on, `data/` is preserved and status switches to `PendingRestart` until restart (`RestartSelf("--wait-pid ...")`).
- **Focus & Anti-AFK Coordination:** `ExtensionFocusLock` ensures Anti-AFK and add-ons never fight over windows. `TryBorrowInstanceFocus` uses `AntiAfkKeeper.BorrowWindowFocus` protected by `PhysicalInputMonitor`, disallows borrowing while `IsDocked`, and preserves real desktop idle time across synthetic `SendInput` (`SyntheticIdleLock`).

## 8. In-App GitHub Self-Updater
- **Files:** `AppUpdater.cs`, `Program.cs`, `MainWindow.cs`
- **Flow:** Silent non-blocking startup check + manual check in **Settings ▾** queries GitHub Releases `NoOnesZ/RoMulti-RobloxInstance`. When a newer release exists, the status bar displays an `Update vX.Y.Z` pill.
- **Atomic Swap & Rollback:** Downloads `.exe`/`.zip` assets to a temp file (25 MB limit), verifies full x64 PE headers (`MZ`, `e_lfanew`, `PE\0\0`, Machine `0x8664`), rename-swaps `RoMulti.exe` → `RoMulti.exe.old`, launches the new process with `--wait-pid <pid>`, and runs `RollbackSwap` if startup fails. The new process automatically deletes `.old` once it acquires `AppMutexName`.

---

## 9. Background Desktop Session (working copy, not released, 2026-12-24)
- **Official Windows child session:** `WTSEnableChildSessions` plus the RDP ActiveX control with `ConnectToChildSession`. This is the official API only. It works on this Windows 11 Home PC (see [[Background Fishing]]).
- **Own RoMulti copy inside:** a scheduled task starts a RoMulti copy inside the child session. That copy talks to the main RoMulti.
- **Desktop AFK card:** runs in that session and shows only Roblox. Details, tests and results: [[Background Fishing]].
