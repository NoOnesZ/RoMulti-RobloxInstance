---
title: RoMulti — Current State
tags:
  - romulti
  - current-state
  - status
updated: 2026-12-13
version_released: 1.5.0
version_working: 1.5.0
---

# Current State — RoMulti

Kembali ke [[00 - RoMulti Home]].

## Snapshot Status (2026-12-13)

- **Repo Path:** `D:\Roblox\Romulti\RoMulti` (branch `main`)
- **Standalone Add-On Repo:** `D:\Roblox\Romulti\CloverEventWatcher` (branch `master`, GitHub release **`v1.6.0`** di `NoOnesZ/Clover-Retribution-Event-Watcher`)
- **Latest GitHub Release:** **`v1.5.0`** — https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/tag/v1.5.0
- **Working Tree:** Post-`v1.5.0` audit & polish pass (perbaikan bug concurrency/security/DPI/OCR/UX, pembersihan dead code & file usang, plus perluasan regression test; siap di-commit lokal dan menunggu konfirmasi user untuk rilis patch baru).
- **Verifikasi Lokal:** `RoMulti/test.ps1` **69/69 PASS**, `CloverEventWatcher/test.ps1` **21/21 PASS**, `/warn:4` **0 warning**, `LayoutCheck.exe` (`MinWidth = 980px`) **PASS**, dan `CloverE2E.exe` (load ZIP → render WPF `CloverView` → toggle Watcher → zero-lock Uninstall) **PASS**.

## Daftar File Source (`src/`)

| File | Tanggung Jawab Utama |
| :--- | :--- |
| `Program.cs` | Entry point, single-instance mutex `RoMulti_SingleInstance_AppGuard`, handoff `--wait-pid`, pembersihan `.old` otomatis, routing `--cpu-cap-guard`, versi `Program.Version`. |
| `AssemblyInfo.cs` | Metadata versi assembly (`AssemblyVersion`, `AssemblyFileVersion`, `AssemblyInformationalVersion`). |
| `NativeMethods.cs` | Semua P/Invoke & struct Win32 (`ntdll`, `kernel32`, `psapi`, `user32`, `dwmapi`, `advapi32`, `winmm`, `powrprof`), termasuk `RegisterHotKey` / `WM_HOTKEY`. |
| `Models.cs` | Enum & model data (`SingletonState`, `InstanceRole`, `TileLayout` termasuk `MainAndAfkStrip` & `AfkToSecondMonitor`, `AfkWindowSize`, `RobloxInstanceInfo` + `CpuPercent` / `PlaceId` / `IsDisconnected`, `RobloxHandleInfo`, `UnlockResult`). |
| `RobloxHandleEngine.cs` | Scan proses/window Roblox, per-instance CPU %, `PopulateHandleDetails`, unlock singleton handle, active-channel `FindLatestRobloxPlayerExe()`, `LaunchRobloxUri()`, Smart Layouts (`Main + AFK Strip`, `AFK → 2nd Monitor`), safe `CloseOrKillProcess()`. |
| `AfkOptimizer.cs` | EcoQoS + Idle priority + `MEMORY_PRIORITY_VERY_LOW`, Job Object 8% Hard CPU Cap, Core Affinity & Main Core Isolation, `--cpu-cap-guard` crash-safe child monitor, 1ms Timer (`timeBeginPeriod`), High-Perf Power Plan, `UserGpuPreferences` (`GpuPreference=2;`), Smart Conditional RAM Trim, Core Audio COM per-PID mute. |
| `AntiAfkKeeper.cs` | Dual-mode Anti-AFK (`ClickOnly` / `MovementPattern`), per-instance override (`Default` / `ClickOnly` / `Movement` / `Off`), 2-menit desktop idle guard, `AllowSetForegroundWindow` + `AttachThreadInput` handoff, `BorrowWindowFocus` (mempertahankan real idle melintasi `SendInput` sintetis), `IsUncoveredViewportPoint` safety check, lewati klien DC. |
| `PhysicalInputMonitor.cs` | Low-level keyboard/mouse hook (`WH_KEYBOARD_LL` / `WH_MOUSE_LL`) pada thread message-pump khusus (`GetMessage`) untuk deteksi input fisik tanpa memblokir desktop/`SendInput`. |
| `RobloxGraphicsSettings.cs` | Manipulasi XML DOM `GlobalBasicSettings_13.xml` atomik, temporary Low-Spec AFK swap + SHA-256 fingerprint + selective restore + karantina backup korup (`.invalid-*`), serta Low-End Main preset (`G1·45 / G2·60 / G3·60`). |
| `RobloxLogWatcher.cs` | Read-only incremental tailing `%LOCALAPPDATA%\Roblox\logs\*_Player_*.log` (`FileShare.ReadWrite \| FileShare.Delete`) untuk deteksi Place ID & Error 277/273/267/278, plus async Discord Webhook alert. |
| `GameBookmarkStore.cs` | Parser & normalizer URL/Place ID/Private Server (`TryBuildLaunchUri`) + persistensi bookmark game di Registry (`GameBookmarks`). |
| `WindowStageLayout.cs` | Kalkulasi geometri murni: `ComputeFrameInsets`, `ComputeCompensatedDockRect`, `ComputeClippedThumbnail`, `ComputeNormalMainRect`, `Compute720pMainRect`, `ComputeMainAndAfkStripRects`, `ComputeGridRects`. |
| `InstanceSessionStore.cs` | Persistensi sesi akun aktif (`PID \| StartTimeUtcTicks \| Role \| CustomLabelB64 \| AntiAfkOverride`) di Registry. |
| `MainWindow.cs` | Shell UI utama, top bar, popovers (`Games ▾`, `Anti-AFK ▾`, `Settings ▾`), tab `Instances` (+ kolom `CPU`), Global Hotkeys (`RegisterHotKey`), Crash/Disconnect detector, Performance Mode v2 orchestration, System Tray. |
| `MainWindow.Theme.cs` | Palet Dark/Light live-bound, helper `AppRegistry` bersama (`HKCU\Software\RoMulti`), style global (`ToolTip`, slim `ScrollBar` vertikal & horizontal, `ContextMenu`, `MenuItem`, themed `ComboBox`), switch/segment/card factory. |
| `MainWindow.Windows.cs` | Tab `Windows`: sidebar live DWM thumbnail + CPU % + tombol Quick Mute/Unmute + badge merah `DC`, Live Interactive Stage, `Set Main / Pop Out mode` (`Normal \| 720p \| Fullscreen`), `SyncGamingDwmPauseState()`. |
| `ExtensionApi.cs` | Kontrak publik `RoMulti.Extensions` (`apiVersion = 1`: `IRoMultiExtension`, `IRoMultiHost`, `ExtensionInstanceSnapshot`, `ExtensionThemePalette`, `ExtensionManifest`, `InstalledExtensionRecord`). |
| `ExtensionInstaller.cs` | Validasi manifest & ID/assembly ketat, ekstraksi `.zip` anti zip-slip (batas 25 MB / 200 file), resolver GitHub Releases HTTPS allowlisted + download timeout/cancelable, atomic install/update (mempertahankan `data/` dengan rollback), dan uninstall bersih. |
| `ExtensionManager.cs` | Loader DLL in-memory (`Assembly.Load(File.ReadAllBytes(...))`), `AssemblyResolve` scoped ke add-on aktif/loading, sinkronisasi state & marshal `Dispose()` fault ke UI thread, eager `Initialize` / lazy `CreateView`, dan deteksi `PendingRestart`. |
| `ExtensionHostContext.cs` | Implementasi `IRoMultiHost` + `ExtensionFocusLock` bersama `AntiAfkKeeper` dan `TryBorrowInstanceFocus` (dilindungi `IsDocked`, `PhysicalInputMonitor`, dan shutdown `CancellationToken`). |
| `MainWindow.Extensions.cs` | Tab `Extensions` (master-detail), modal Add via link GitHub / `.zip` lokal, konfirmasi trust, cek/pasang update per-ID tanpa double-run, uninstall, dan restart handoff (`RestartSelf`). |
| `AppUpdater.cs` | In-app GitHub Releases self-updater (`NoOnesZ/RoMulti-RobloxInstance`): cek diam-diam saat startup + tombol manual di `Settings ▾`, pill `Update vX.Y.Z` di status bar, download `.exe`/`.zip` HTTPS allowlisted, validasi PE x64 (`MZ`/`PE\0\0`/`0x8664`), rename-swap atomik `.old` + `RollbackSwap` saat gagal launch, dan pembersihan `.old` otomatis saat restart. |

## Registry Keys (`HKCU\Software\RoMulti`)

- `Theme` (`"Dark"` / `"Light"`)
- `AutoUnlock`, `AutoAfkSaver`, `AutoTrimAfkRam`, `IncludeLegacyMutex`
- `AfkAutoResize`, `AfkWindowSize` (`Standard` / `Small` / `Mini`), `AfkLowSpecLaunch`, `AfkCpuCapEnabled`, `AfkAutoMinimize`
- `PerformanceMode`, `MainLowEndPreset` (`Off` / `G1_45` / `G2_60` / `G3_60`), `MainWindowRestoreMode` (`Normal` / `720p` / `Fullscreen`)
- `AntiAfkEnabled`, `AntiAfkMode` (`ClickOnly` / `MovementPattern`), `AntiAfkIntervalMin` (`5` / `8` / `12` / `15`), `AntiAfkIncludeMain`
- `DisconnectAlertsEnabled`, `DiscordWebhookUrl`, `GlobalHotkeysEnabled`, `GameBookmarks`
- `ActiveInstanceSession` (serialized active PIDs + start ticks + role + label + per-instance Anti-AFK override)

## Audit & Polish Post-`v1.5.0` (2026-12-13)

- **RoMulti Core Hardening:**
  - `AntiAfkKeeper.BorrowWindowFocus` kini melestarikan jam idle desktop asli melintasi `SendInput` sintetis (`SyntheticIdleLock`) sehingga Clover Auto-Peek multi-scout tidak membatalkan Scout #2 maupun menghentikan jam idle 120 detik Anti-AFK.
  - `AppUpdater` memvalidasi header PE x64 penuh (`MZ`, `PE\0\0`, Machine `0x8664`), menyediakan `RollbackSwap` saat proses baru gagal start, menghapus file parsial >25 MB, dan menyatukan semua restart lewat `RestartSelf` (`--wait-pid`).
  - `ExtensionInstaller` & `ExtensionManager`: validasi slug/URL/port/UserInfo, streaming cancelable + batas `ContentLength` 25 MB, rollback penuh termasuk `CopyDirectoryRecursive`, `OnAssemblyResolve` scoped ke add-on aktif/loading, marshal `Dispose()` fault dari thread background ke UI thread, dan guard update per-ID.
  - Fix double-free `QueryObjectString` (`RobloxHandleEngine`), shutdown race `PhysicalInputMonitor._ready`, async `LaunchNewRobloxAsync`, `ScrollBar` horizontal template, dan konsolidasi `AppRegistry`.
- **Clover Event Watcher Add-On (`v1.6.0` + Polish):**
  - Thread-safety `_config` & `_scanTimer`, cache `(Length, LastWriteUtc)` pada `RobloxLogTracker`, skip OCR/Auto-Peek di Clover Library (`14891672511`), tight event-box crop (`CropEventBoxFromCapture`) dengan guard span `DualAuto`, dukungan multi-user & `<@&roleId>` mentions, `CloverView.Detach()` pada `Dispose()`, preservasi custom scan interval, serta pembersihan dead code & exception-safety `Bitmap`/`LockBits` di `ChatOcrEngine`.

## Next Steps

1. Bila user menyetujui push & release baru, naikkan versi (`RoMulti` `v1.5.1`, `CloverEventWatcher` `v1.6.1`), publish ke GitHub Releases, dan uji langsung tombol **`Update v1.5.1`** + **`Check Update`** Extension dari aplikasi.
2. Cookie storage tetap di-skip permanen; macro umum tetap dipisahkan bila suatu saat dibuat sebagai extension/aplikasi tersendiri.
