---
title: Clover Event Watcher
tags:
  - romulti
  - event-watcher
  - extension
  - clover-retribution
updated: 2026-12-23
version: 1.6.0
repo: https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher
path: D:\Roblox\Romulti\CloverEventWatcher
---

# Clover Event Watcher

Branch of [[05 - Event Watchers Hub]].

> [!INFO] Summary
> Official RoMulti add-on (`IRoMultiExtension` v1) for monitoring spawn events in **Clover Retribution** using WinRT multi-pass color-isolation OCR, Roblox log tracking, Smart Auto-Peek multi-scout, and Discord Rich Embed + screenshot notifications.

## Identity & Locations

| Item | Value |
| :--- | :--- |
| **Extension ID** | `clover-event-watcher` (`apiVersion: 1`) |
| **Entry Assembly** | `CloverEventWatcher.dll` (`CloverEventWatcher.CloverExtension`) |
| **Local Repo** | `D:\Roblox\Romulti\CloverEventWatcher` |
| **GitHub Repo** | `https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher` (`v1.6.0`) |
| **Distribution Package** | `CloverEventWatcher-Extension-1.6.0.zip` (install via RoMulti **Extensions** tab) |
| **Test Status** | `test.ps1` **21/21 PASS** + `CloverE2E.exe` **PASS** |

## Module Structure (`src/`)

| File | Primary Responsibility |
| :--- | :--- |
| `CloverExtension.cs` | `IRoMultiExtension` v1 entry point, `IRoMultiHost` integration, Auto-Peek coordination (`TryBorrowInstanceFocus`), `WakeChatOnAntiAfk`, and `HasActiveBackgroundWork`. |
| `CloverView.cs` | Native WPF UI (Dark/Light synced with RoMulti theme), watcher controls, legacy config import, and safe `Detach()` on `Dispose()`. |
| `ChatOcrEngine.cs` | WinRT multi-pass color-isolation OCR, manual `TaskCompletionSource<T>` (`AwaitOp<T>`) without SDK `AsTask<T>`, tight event-box crop (`CropEventBoxFromCapture`), `DualAuto` span guard, and `PrintWindow` client crop fallback. |
| `EventCatalog.cs` | Catalog of 30+ Clover event rules (Kingdom/Jungle `DualAuto`, tag-less 7 Stars, 3-line despawn, word-boundary `"off"`). |
| `RobloxLogTracker.cs` | Read-only Roblox log monitoring with `(Length, LastWriteUtc)` cache, incremental `FileStream` tail, map-change detection & OCR skip in Clover Library (`14891672511`). |
| `DiscordNotifier.cs` | Discord Rich Embed + screenshot crop delivery, multi-user & `<@&roleId>` mentions, and map-change alert backoff. |
| `CloverConfig.cs` | Persistent configuration (safely stored in add-on `data/` folder, preserved across updates). |
| `NativeMethods.cs` | Win32 capture & DPI-aware P/Invoke helpers (`WindowFromPoint`, `PrintWindow`, `GetSystemMetrics`). |

## Technical Notes & Hard Constraints
- **Zero-SDK WinRT Bridge:** Always use the manual `AwaitOp<T>` bridge (never `WindowsRuntimeSystemExtensions.AsTask<T>`) because `.NET Framework 4.x` `csc.exe` does not match the SDK `Windows.winmd` identity.
- **Multi-Scout Anti-Starvation:** `IsUserPhysicallyActive(15000)` is checked once per Auto-Peek batch and relies on `AntiAfkKeeper.BorrowWindowFocus`'s `SyntheticIdleLock` so Scout #2 is not aborted by Scout #1's `SendInput`.
- **Do Not Touch Legacy Sibling:** `D:\Roblox\Romulti\EventDetector` is the legacy sibling repo; active development lives in `D:\Roblox\Romulti\CloverEventWatcher`.

- **Background FischMacro Conflict:** Auto-Peek cannot run while FischMacro runs on the same desktop (focus lock held for the whole Fisch run, plus the 15 s idle check), see [[Background Fishing]].

## Build & Verification
```powershell
powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\CloverEventWatcher\build.ps1'
powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\CloverEventWatcher\test.ps1'
```
