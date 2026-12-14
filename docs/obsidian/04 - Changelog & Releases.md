---
title: RoMulti — Changelog & Releases
tags:
  - romulti
  - changelog
  - releases
updated: 2026-12-14
---

# Changelog & Releases

Back to [[00 - RoMulti Home]] · Active status: [[01 - Current State]].

## Unreleased (Post-v1.5.0 Deep Audit & Polish — 2026-12-13)
- **RoMulti Core (`D:\Roblox\Romulti\RoMulti`):**
  - **Fix Multi-Scout & Anti-AFK Idle Starvation:** `AntiAfkKeeper.BorrowWindowFocus` preserves real desktop idle time across synthetic `SendInput` (`SyntheticIdleLock`) so Clover Auto-Peek never resets Scout #2's idle check or the 120s Anti-AFK timer.
  - **Updater & Installer Security Hardening:** Full x64 PE header validation (`MZ`/`PE\0\0`/`0x8664`) + `RollbackSwap` in `AppUpdater`; strict slug/port/UserInfo/URL validation + cancelable/60s timeout streaming + 25 MB `ContentLength` cap + full rollback in `ExtensionInstaller`; scoped `OnAssemblyResolve` & marshaled `Dispose()` faults to UI thread in `ExtensionManager`.
  - **Runtime & UI Polish:** Fixed `QueryObjectString` double-free (`RobloxHandleEngine`), fixed `PhysicalInputMonitor` shutdown race, unified all restarts via `RestartSelf` (`--wait-pid`), non-blocking `LaunchNewRobloxAsync`, horizontal `ScrollBar` template, dark title bar on Add Extension modal, per-ID update guard, `AppRegistry` extraction, dead code & stale file cleanup (`.superpowers/`, `docs/superpowers/`, `build/RoMulti-1.4.1-x64.zip`), and updated `app.manifest` to `1.5.0.0` + `README.md`.
- **Clover Event Watcher (`D:\Roblox\Romulti\CloverEventWatcher`):**
  - Thread-safety on `_config` & `_scanTimer`, `(Length, LastWriteUtc)` cache in `RobloxLogTracker`, skip OCR/Auto-Peek in Clover Library (`14891672511`), send local map-change alerts even when webhook is empty, tight event-box crop (`CropEventBoxFromCapture`) with `DualAuto` span guard, multi-user + `<@&roleId>` mentions, `CloverView.Detach()` on `Dispose()`, custom scan interval preservation, `.ConfigureAwait(false)` + `Bitmap`/`LockBits` exception safety + dead code cleanup in `ChatOcrEngine`.
- **Verification:** `RoMulti/test.ps1` **69/69 PASS**, `CloverEventWatcher/test.ps1` **21/21 PASS**, `/warn:4` **0 warnings**, `LayoutCheck.exe` (`980px`) **PASS**, and `CloverE2E.exe` **PASS**.
- **Audit Round 2 (37 Bug Fixes + RAM Optimize):**
  - `RoMulti`: Fixed `Optimize RAM` & Auto-Trim for docked / `Set AFK Saver` / fallback Main accounts + instant button feedback; catch `UnauthorizedAccessException` on admin mutex; narrow synthetic idle window (`<= 32ms`) + idle preservation in `ExecutePulse`; eliminate `_listLock`↔`_resolveLock` AB-BA deadlock; fix `UpdateCoreAffinity` return on guard failure, `GetWindowPlacement` in `ReleaseDockedStage`, mid-update uninstall guard, clean HTTP timeout, fresh `GetForegroundWindow`, fresh `target` in `ToggleRoleForPidAsync`, `_shutdownCts` in updater, `P-|` cleanup guard, tray `_closed` guard, and webhook port/UserInfo hardening.
  - `CloverEventWatcher`: Fixed critical bug where chat chrome blocked 2nd spawn in `LastScanLineSigs`; `minIdleMs=15000` in Auto-Peek; `_sessionEpoch` + `CancellationToken` anti-race scan; duplicate fragment absorption in `MergePositionedLines`; server-hop baseline re-arm; log reservation for all instances + incremental `FileStream` tail; map-change webhook backoff; `WindowFromPoint` before click; `CropSection` guard; `PrintWindow` client crop fallback + DPI-scaled crop caps; prefer English `OcrEngine`; readable player chat + Auto-Peek baseline gating; tag-less 7 Stars + 3-line despawn + word-boundary `"off"`; `Enum.IsDefined`; `try/catch` save & `volatile _detached` + WinRT `AwaitOp` cleanup.

## v1.5.0 (2026-12-13 — Current GitHub Release)
- **In-App GitHub Self-Updater (`AppUpdater.cs`):**
  - Lightweight silent startup check against `NoOnesZ/RoMulti-RobloxInstance` (non-blocking, silent when offline) + manual **`Check for Updates`** in **Settings ▾** + **`Update vX.Y.Z`** pill in the bottom status bar when a new release is available.
  - Downloads `.exe` assets (or extracts `RoMulti.exe` from release `.zip`) only from allowlisted GitHub HTTPS hosts, verifies PE `MZ` header, performs atomic rename-swap (`RoMulti.exe` → `.old`, auto-rollback on failure), restarts automatically via `--wait-pid <pid>`, preserving Registry settings and the `Extensions` folder.
- **Native `.NET` Extensions System (`Extensions` Tab):**
  - New `Extensions` tab in the top bar (`Windows | Instances | Extensions`, verified zero clipping at `MinWidth = 980px`) with integrated master-detail layout and live Dark/Light theme support.
  - Installs add-ons directly from a **GitHub link** (repo URL, release tag URL, or direct `.zip` asset with HTTPS host allowlist) or local `.zip` file, with `manifest.json` validation, zip-slip protection, 25 MB / 200 file limit, and trust confirmation dialog.
  - In-memory DLL loader (`Assembly.Load(File.ReadAllBytes(...))`) so **Uninstall** immediately deletes the add-on folder with zero file locks; **Update** preserves `data/` and offers a 1-click **Restart RoMulti** (`--wait-pid`) button if an older version was loaded in the session.
  - `IRoMultiHost` v1 with shared `ExtensionFocusLock`, `TryBorrowInstanceFocus` (protected by `IsDocked` + `PhysicalInputMonitor`), `AntiAfkInstanceFocused` hook in the same focus window (no *double flash*), and `HasActiveBackgroundWork` so clicking `X` minimizes to System Tray while an add-on is active.
- **Standalone Clover Event Watcher Add-On (`NoOnesZ/Clover-Retribution-Event-Watcher` `v1.6.0`):**
  - Cleanly separated from `EventDetector/Legacy-Windows` into a standalone GitHub-ready add-on project (`CloverEventWatcher-Extension-1.6.0.zip`, preserving `Android/` in the GitHub repo), without adding WinRT/OCR dependencies to core `RoMulti.exe`.
  - Retains full WinRT multi-pass color-isolation OCR, DualAuto Kingdom/Jungle, 30+ Clover rules, Discord Rich Embed + screenshot, map-change / Clover Library alerts, Smart Auto-Peek (via host `TryBorrowInstanceFocus`), `WakeChatOnAntiAfk` (via host `AntiAfkInstanceFocused`), and `Import Legacy Config...`.
- **Release Verification:** `RoMulti/test.ps1` **56/56 PASS**, `CloverEventWatcher/test.ps1` **11/11 PASS**, plus E2E ZIP load → WPF `CloverView` render → Watcher toggle → zero-lock Uninstall **PASS**.

## v1.4.1 (2026-12-12)
- **Physical Input Guard & Anti-AFK Focus:** `PhysicalInputMonitor` runs `WH_KEYBOARD_LL`/`WH_MOUSE_LL` hooks on a dedicated message-pump thread (`GetMessage`) so desktop input & `SendInput` never stall, ignores `WM_KEYUP` & injected flags, attaches hooks only when active non-DC targets exist, and accurately reports focus restore failures.
- **Atomic Graphics Recovery:** Preserves valid backups while active XML is not yet ready, quarantines corrupt backups to `.invalid-*`, and keeps quarantine error messages on retry.
- **Multi-Instance Log Watcher:** Anti-stranding multi-instance log matching + deterministic tie-breaker, preserves `PlaceId`/`DC` when old logs are pruned, and skips >512 KB lines without stalling.
- **Bookmarks & Core Isolation:** Bookmark roles follow verified PID/StartTime, Share links auto-unlock prior clients before opening the browser, Main isolation follows AFK restriction success, and safe power plan retries in `--cpu-cap-guard`.
- **Codebase Simplification:** Removed dead code & over-engineering (-322 LOC), unified 16 per-PID collections into `InstanceRuntimeState`, 5 segmented pickers, 3 modal dialogs, and simplified `ThemeColor` & Win32 helpers.
- **Verification:** `test.ps1` **40/40 PASS**; x64 build & package verified in `build/RoMulti-1.4.1-x64.zip`.

## Local v1.4.0 Audit (2026-12-12)
- Build, x64 ZIP packaging, fresh install, and reinstall passed in temp directories; installed EXE hash matched build output.
- 16 baseline Anti-AFK and session scenarios passed via Win32 simulation; additional cases surfaced focus, XML, bookmark, DC detection, and Performance Mode issues. See [[03 - Pitfalls & Hard Constraints#v1.4.0 Audit — 2026-12-12]].
- Audit run separate from historical results; no live two-client test, webhook delivery, code edits, or new release.

## v1.4.0 (Commit `c4ace54`)
- **Performance Mode v2 (Low-End Boost):**
  - Windows **1ms Timer Resolution** (`timeBeginPeriod(1)`) + **High Performance Power Plan** with crash-safe auto-restore in `--cpu-cap-guard`.
  - Explicitly disables `EcoQoS` & sets `MEMORY_PRIORITY_NORMAL` on Roblox Main.
  - **Main Core Isolation** (isolates Main CPU cores from AFK cores on CPUs with `≥ 6` threads).
  - Auto-registers active `RobloxPlayerBeta.exe` to **High Performance GPU** (`UserGpuPreferences` → `GpuPreference=2;`).
  - **Auto-Pause DWM Live Preview & Polling** when Performance Mode is ON and Roblox Main is focused.
  - **Smart Conditional RAM Trim** (trims AFK only when Free RAM `< 2.0 GB` or load `≥ 80%`).
  - **Low-End Main Launch Preset** (`Off | G1 · 45 | G2 · 60 | G3 · 60`) in **Settings ▾** + **`720p`** mode (`Normal | 720p | Fullscreen`).
- **Priority 1–2 Features:**
  - **Crash & Disconnect Detector (`RobloxLogWatcher.cs`):** monitors process crashes & tails Roblox logs *read-only* for Place ID + Error 277/273/267/278, red `DC` badge in sidebar, Tray notification, and optional **Discord Webhook**.
  - **Game & Private Server Bookmarks (`Games ▾` / `GameBookmarkStore.cs`):** save game URLs, Place IDs, or Private Server links → 1-click **Main** / **AFK Low-Spec** launch.
  - **Global Hotkeys (`RegisterHotKey`):** `Ctrl+Alt+1..4` (focus account), `Ctrl+Alt+P` (Pause/Resume Anti-AFK), `Ctrl+Alt+M` (Mute/Unmute).
  - **Per-Instance CPU % & 1-Click Quick Mute:** shown on sidebar cards & `Instances` tab.
  - **Smart Layouts:** **Main + AFK Strip** (74%/26%) & **AFK → 2nd Monitor**.
- **Documentation & Memory:** Obsidian vault at `docs/obsidian/` + Antigravity rules/skill auto-context.

## v1.3.1 (2026-12-11 — Commit `6b9e117`)
- **Fix `--cpu-cap-guard`:** `"ERR"` responses no longer kill the guard or strip caps/affinity/boosts from other accounts; added `Flush()`, 5s cold-start timeout, and kill fallback in `CloseCpuGuard()`.
- **Fix Anti-AFK Focus Handoff:** `AllowSetForegroundWindow` + `AttachThreadInput` fallback in `EnsureWindowFocused` & `RestoreBorrowedFocus` for background/tray pulses.
- **Fix Tray Actions:** `UnlockAllAsync` & `TileAllWindows` now read `_latestScan`.
- **Fix Dark Mode `ComboBox`:** Added themed style & `ControlTemplate` for per-instance Anti-AFK dropdowns in `Instances` tab.
- **Fix Graphics Backup Self-Heal:** Corrupt/orphaned `.romulti-pending.bak` files are auto-deleted; `Set Main` also restores pending presets.
- **Other Fixes:** Tolerate unsupported `EcoQoS` (error 87/50), refresh Profile on CPU cap toggle, clear `_resizeRetryAfter` on `Set Main`, accurate Anti-AFK countdown for Main, detect elevated RoMulti in `Install.ps1`.
- Legacy releases (`v1.3.0`, `v1.2.0`, `v1.1.0`, `v1.0.0`) deleted from GitHub per user request.

## v1.3.0 (2026-12-10 — Commit `1e94f3d`)
- Added `Install.cmd`, `Install.ps1`, `package.ps1`, `AssemblyInfo.cs`.
- Added baseline **Performance Mode** (`AboveNormal` priority for Main) + crash-safe `--cpu-cap-guard` child monitor.
- Added per-instance Anti-AFK override (`Default / Click Only / Movement / Off`) + `Instances` tab `Profile` & `Anti-AFK` columns + `Retry profile` button.
- Rewrote `RobloxGraphicsSettings.cs` with XML DOM, atomic writes, and SHA-256 fingerprint recovery.
- Rewrote `AntiAfkKeeper.cs` with 2-minute desktop idle guard, `IsUncoveredViewportPoint`, and cancellation token.
- Audited & optimized binary size (`245 KB → 218 KB` before 1.3.0 features; optimized `app.ico` to 4 standard frames `16/32/48/256`).
- Added `Set Main / Pop Out mode` (`Normal | Fullscreen`) & fixed multi-instance active-channel launcher.

## v1.2.0 (2026-12-08 — Commit `c6e2941`)
- Dual-mode **Anti-AFK Keeper** (`Click Only` vs `Movement Pattern`, 5/8/12/15m intervals ±40s jitter).
- **Low-Spec AFK Launch** (`Graphics 1 & 30 FPS`) via temporary XML swap.
- **Ultra Power Saver:** 8% Hard CPU Cap (Job Object) + Core Affinity + `Idle` priority + Auto-Minimize AFK.

## v1.1.0 (2026-12-08 — Commit `f04a5f7`)
- **Live Interactive Window Stage** + live GPU-composited DWM thumbnail sidebar.
- Windows 11 UI redesign (Dark/Light, slim ScrollBar, toggle switches, floating popovers, status bar + Activity drawer).
- Fixed Roblox `WM_CLOSE` Systray cascade, RAM optimizations (cached `ObjectTypeIndex`, `MEMORY_PRIORITY_VERY_LOW`, periodic trim), persistent settings & session restore.

## v1.0.0 (2026-11-24 — Commit `e9519a8`)
- Initial RoMulti standalone WPF x64 release: handle scanner, `ROBLOX_singletonEvent` unlock, basic AFK Saver, System Tray.
