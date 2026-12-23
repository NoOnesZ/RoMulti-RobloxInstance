---
title: RoMulti — Pitfalls & Hard Constraints
tags:
  - romulti
  - constraints
  - pitfalls
  - lessons-learned
updated: 2026-12-24
---

# Pitfalls & Hard Constraints

Back to [[00 - RoMulti Home]] · See also [[02 - Architecture & Methods]].

> [!CAUTION] Must Read Before Modifying Code
> Every item below comes from a real bug or hard technical constraint encountered in this project. Never violate these rules.

## 1. Compiler & Shell Constraints
- **Strictly C# 5 (`csc.exe` .NET Framework 4.0.30319):**
  - **FORBIDDEN** C# 6+ syntax: `?.`, `$""` string interpolation, `out var`, `is Type var`, expression-bodied members, or named arguments before positional `ref`/`out`.
  - Use `string.Format(...)`, `if (x != null)`, and positional arguments for `out`/`ref` parameters.
- **Windows PowerShell 5.1:**
  - **FORBIDDEN** `&&` or `||`; use `;` and check `$LASTEXITCODE`.
  - Do not use `@(...)` single-element array assignment inside `if` when splatting `csc.exe` (unwraps to `string` → `CS2007`); build a single `$cscArgs` array.

## 2. Anti-Cheat & Roblox Process Safety
- **ZERO Injection & ZERO Memory Editing:** Never inject DLLs, hook D3D11, or write memory in `RobloxPlayerBeta.exe`. Use only standard Win32 APIs + `GlobalBasicSettings_13.xml` + Windows Registry.
- **Do Not Rely on Rendering FastFlags (`ClientAppSettings.json`):** Roblox enforces a strict allowlist so most graphics FFlags are ignored.
- **Never Set `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`:** CPU cap Job Objects must never terminate Roblox if RoMulti closes or crashes.
- **Never Send `WM_CLOSE` to Roblox:** `WM_CLOSE` triggers Roblox Systray relaunch (`[FLog::Systray]`) which signals `ROBLOX_singletonEvent` and closes all other Roblox instances! Always verify `ProcessName == "RobloxPlayerBeta"` then call `Process.Kill()`.
- **Never Call `SetParent` on a Roblox Window:** Breaks the Direct3D11 swapchain and Shift-Lock; docking must use `SetWindowPos`.
- **Never Kill User Processes During Build/Test:** Never kill user's running `RobloxPlayerBeta.exe` or `RoMulti.exe`. If `RoMulti.exe` is locked during build, output to `build\RoMulti.exe` or temporarily rename to `*.bak`.

## v1.4.0 Audit — 2026-12-12

Findings reproduced on `c4ace54`. Candidate v1.4.1 included fixes with local regression passing. Live Windows + two-client Roblox validation remained owner-scheduled.

| Priority | Location in `src/` | Finding and Fix Criteria |
| --- | --- | --- |
| P1 | `RobloxGraphicsSettings.cs` 254–282 | Missing or partially written active XML caused valid backup deletion; matching fingerprints could overwrite active XML with truncated backups. Validate both documents separately, retain backup until recovery succeeds, and retry once stable. |
| P1 | `AntiAfkKeeper.cs` 181–207, 331–340 | Alt-Tab during the second recovery attempt still activated the old window; mouse movement while a button was held still fired two pulses for two targets. Check focus ownership before each attempt, distinguish physical from synthetic input, release keys and abort queue on user takeover. |
| P2 | `MainWindow.cs` 1270–1275, 2286–2294 | Main bookmark with active Main and Auto AFK enabled became AFK Saver; browser-opened AFK bookmark assigned that role to another client within 25s. Store both Main and AFK launch intents and match against verified launched processes. |
| P2 | `RobloxLogWatcher.cs` 99–106, 262–278, 301–310 | Old logs from 15s before process start remained selected after a better-matching log appeared; a single line > 512 KiB stalled offset progress across four poll ticks. Re-evaluate initial match and skip oversized lines to newline. |
| P2 | `MainWindow.cs` 3374–3387 | Disconnected (`DC`) AFK Saver clients still passed pulse selection. Skip confirmed disconnected clients until rejoin is detected. |
| P2 | `MainWindow.cs` 2056, 2088 & `AfkOptimizer.cs` 1084 | Performance Mode isolated Main based on AFK presence even when CPU cap was disabled. Tie Main core isolation to successful AFK affinity restriction. |
| P2 | `AfkOptimizer.cs` 175–181 | Code review showed power plan restore data was discarded even when Windows failed to restore the plan. Retain restore data and guard until recovery succeeds or the user selects another plan. |

## 3. Historical Bugs Fixed (Prevent Regressions)
1. **Channel/Version Mismatch Launch Loop:** `RobloxPlayerBeta.exe` inside test channel `version-*` folders (`ztest*`) can have a newer timestamp than production, triggering `RobloxPlayerInstaller.exe -force` which kills the first instance. Fix: `FindLatestRobloxPlayerExe()` checks running processes → `roblox-player` registry → disk fallback.
2. **Young Process Caching in Auto-Unlock:** Roblox creates `ROBLOX_singletonEvent` ~0.5–2 seconds after process start. Never cache processes `< 20 seconds` old or without a window as `Unlocked`.
3. **`--cpu-cap-guard` `"ERR"` Protocol vs Pipe Crash:** A clean `"ERR"` response from the guard **MUST NOT** call `CloseCpuGuard()`, because closing the guard's stdin lifts CPU caps, affinity, boosts, and power plans for all other accounts! Always `Console.Out.Flush()` after every `WriteLine("ERR")` in the guard.
4. **EcoQoS Unsupported on Older OS/VMs:** `SetProcessInformation(ProcessPowerThrottling)` can return Win32 error `87` (`ERROR_INVALID_PARAMETER`) or `50` (`ERROR_NOT_SUPPORTED`). Treat as gracefully unsupported to avoid infinite 45-second retry loops.
5. **Tray Actions Reading Stale `_instances`:** When hidden to Tray (`!IsDashboardVisible`), `_instances` is not updated — Tray actions (`UnlockAllAsync`, `TileAllWindows`, `OptimizeRamNowAsync`, `LaunchNewRoblox`) must read `_latestScan`.
6. **WPF Dark Mode `ComboBox` & `ScrollBar`:**
   - Default Aero2 `ComboBox` is light/white while Dark Mode `Foreground` is white → invisible text! Always keep custom `ComboBox` & `ComboBoxItem` styles in `MainWindow.Theme.cs`.
   - `XamlReader.Parse` for `ScrollBar` / `ComboBox` templates must include `xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'`.
7. **DWM Thumbnail Overlap:** `DwmRegisterThumbnail` draws above WPF pixels. Never place WPF buttons or overlays over live video thumbnail areas.
8. **`Install.ps1` + Elevated RoMulti:** `Get-Process -Name RoMulti` from a non-elevated user returns `$_.Path == $null` for elevated processes. Check `$null -eq $p` and catch `IOException`/`UnauthorizedAccessException` in `File.Replace`.
9. **`SendInput` Resetting `GetLastInputInfo` (Multi-Scout & Anti-AFK Starvation):** Synthetic `SendInput` during Auto-Peek resets Windows idle time to `0ms`, causing Scout #2 to immediately fail the 15s idle check and preventing Anti-AFK from reaching 2 minutes. Fix: `AntiAfkKeeper.BorrowWindowFocus` preserves pre-borrow idle time via `SyntheticIdleLock` (`GetSystemIdleMs()`), and `CloverExtension` checks `IsUserPhysicallyActive(15000)` once per Auto-Peek batch.
10. **Zero-SDK `csc.exe` + WinMD `AsTask<T>` Mismatch (WinRT Add-Ons):** `System.Runtime.WindowsRuntime.dll` binds to the SDK `Windows.winmd` identity, so calling `WindowsRuntimeSystemExtensions.AsTask<T>` against `C:\Windows\System32\WinMetadata\Windows.Foundation.winmd` fails to compile (`CS1503`). Always use a manual `TaskCompletionSource<T>` bridge (`AwaitOp<T>`) in WinRT add-ons.
11. **DPI Scaling on `SendInput` Absolute Mouse:** Never use `SystemParameters.VirtualScreen*` (WPF DIPs) for `SendInput(MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK)` as it drifts on >100% DPI displays. Use `GetSystemMetrics(SM_*VIRTUALSCREEN)` in physical pixels, clamp to `[0, 65535]`, and verify cursor position with `GetCursorPos` before clicking.
12. **In-Process `Assembly.Load(byte[])` Cannot Unload in .NET 4.x:** Loaded add-ons cannot be hot-reloaded in the same AppDomain; updates must flag `PendingRestart` and use `RestartSelf("--wait-pid <pid>")`.
13. **Top Bar Width `MainWindow.MinWidth = 980px`:** Net top bar width is only `964px`. After adding buttons or tabs to the top bar, always verify measured layout width stays `≤ 964px` (no clipping).
14. **WPF Theme Brushes Are Frozen:** Styles freeze theme brushes, so changing a brush's colour at a Dark/Light switch throws "read-only state". Bind with `ThemePalette.Live`.
15. **Anti-AFK and Clover Need Reach:** Anti-AFK and Clover use the real mouse, which cannot reach a window outside every screen. Bring the window into reach for the click, then put it back (`AntiAfkKeeper.BringIntoReach`).
16. **Uninstall Deletes Extension Data:** Uninstalling an extension deletes its `data` folder with the settings. Installing a zip over the installed one keeps it.
17. **Roblox Rewrites the Shared Graphics File:** Roblox writes the shared graphics settings file back when it joins a game. Keep the owner's originals until that Roblox has ended and check again. RoMulti's normal *Launch AFK* now does the same, in the working copy (2026-12-24, not released).

## 4. Multi-Account & Background Macro Constraints

See [[Background Fishing]].

- **One mouse and one foreground window per Windows session:** FischMacro sends synthetic input and pauses when its Roblox window loses focus. Two Fisch windows on one desktop cannot reel at once, and they occupy the owner's mouse. Background multi-account fishing needs one session per account.
- **Focus lock held for the whole Fisch run:** `FischExtension` holds `ExtensionFocusLock` during a run, so Clover `TryBorrowInstanceFocus` fails and Anti-AFK pulses retry without running. Clover Auto-Peek also needs 15 s of physical idle, which FischMacro's synthetic clicks reset.
- **Roblox emulator policy:** Roblox announced on 2025-08-07 that players without creator permissions are kicked if detected on an emulator. Do not build emulator-based multi-account setups or detection evasion.
- **Windows Home multi-session:** one child session through the official API works on this PC (see [[Background Fishing]]); do not patch `termsrv` or replace Remote Desktop components from RoMulti. It can break on Windows Update and raises license and security concerns.
- **Docking rules (working copy, not released, 2026-12-24):** a docked Roblox stays in RoMulti until the owner clicks Pop Out or Release. Set Main no longer pops it out. Roblox is moved out of sight instead of minimized. Still no `SetParent`.
