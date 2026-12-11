---
title: RoMulti — Current State
tags:
  - romulti
  - current-state
  - status
updated: 2026-12-11
version_released: 1.4.0
version_working: 1.4.0
---

# Current State — RoMulti

Kembali ke [[00 - RoMulti Home]].

## Snapshot Status (2026-12-11)

- **Repo Path:** `D:\Roblox\Romulti\RoMulti` (branch `main`)
- **Latest GitHub Release:** **`v1.4.0`** — https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/tag/v1.4.0
- **Working Tree:** Clean & released at **`v1.4.0`** (Performance Mode v2 + Priority 1–2 Features + 12 audit bug fixes).
- **Latest Local Build:** `D:\Roblox\Romulti\RoMulti\build\RoMulti.exe` & `build\RoMulti-1.4.0-x64.zip` (0 error, 0 warning; 96/96 unit/live tests passed).

## Daftar File Source (`src/`)

| File | Tanggung Jawab Utama |
| :--- | :--- |
| `Program.cs` | Entry point, single-instance mutex `RoMulti_SingleInstance_AppGuard`, routing `--cpu-cap-guard`, versi `Program.Version`. |
| `AssemblyInfo.cs` | Metadata versi assembly (`AssemblyVersion`, `AssemblyFileVersion`, `AssemblyInformationalVersion`). |
| `NativeMethods.cs` | Semua P/Invoke & struct Win32 (`ntdll`, `kernel32`, `psapi`, `user32`, `dwmapi`, `advapi32`, `winmm`, `powrprof`), termasuk `RegisterHotKey` / `WM_HOTKEY`. |
| `Models.cs` | Enum & model data (`SingletonState`, `InstanceRole`, `TileLayout` termasuk `MainAndAfkStrip` & `AfkToSecondMonitor`, `AfkWindowSize`, `RobloxInstanceInfo` + `CpuPercent` / `PlaceId` / `IsDisconnected`, `RobloxHandleInfo`, `UnlockResult`). |
| `RobloxHandleEngine.cs` | Scan proses/window Roblox, per-instance CPU %, `PopulateHandleDetails`, unlock singleton handle, active-channel `FindLatestRobloxPlayerExe()`, `LaunchRobloxUri()`, Smart Layouts (`Main + AFK Strip`, `AFK → 2nd Monitor`), safe `CloseOrKillProcess()`. |
| `AfkOptimizer.cs` | EcoQoS + Idle priority + `MEMORY_PRIORITY_VERY_LOW`, Job Object 8% Hard CPU Cap, Core Affinity & Main Core Isolation, `--cpu-cap-guard` crash-safe child monitor, 1ms Timer (`timeBeginPeriod`), High-Perf Power Plan, `UserGpuPreferences` (`GpuPreference=2;`), Smart Conditional RAM Trim, Core Audio COM per-PID mute. |
| `AntiAfkKeeper.cs` | Dual-mode Anti-AFK (`ClickOnly` / `MovementPattern`), per-instance override (`Default` / `ClickOnly` / `Movement` / `Off`), 2-menit desktop idle guard, `AllowSetForegroundWindow` + `AttachThreadInput` handoff, `IsUncoveredViewportPoint` safety check. |
| `RobloxGraphicsSettings.cs` | Manipulasi XML DOM `GlobalBasicSettings_13.xml` atomik, temporary Low-Spec AFK swap + SHA-256 fingerprint + selective restore + self-heal backup korup, serta Low-End Main preset (`G1·45 / G2·60 / G3·60`). |
| `RobloxLogWatcher.cs` | Read-only incremental tailing `%LOCALAPPDATA%\Roblox\logs\*_Player_*.log` (`FileShare.ReadWrite \| FileShare.Delete`) untuk deteksi Place ID & Error 277/273/267/278, plus async Discord Webhook alert. |
| `GameBookmarkStore.cs` | Parser & normalizer URL/Place ID/Private Server (`TryBuildLaunchUri`) + persistensi bookmark game di Registry (`GameBookmarks`). |
| `WindowStageLayout.cs` | Kalkulasi geometri murni: `ComputeFrameInsets`, `ComputeCompensatedDockRect`, `ComputeClippedThumbnail`, `ComputeNormalMainRect`, `Compute720pMainRect`, `ComputeMainAndAfkStripRects`, `ComputeGridRects`. |
| `InstanceSessionStore.cs` | Persistensi sesi akun aktif (`PID \| StartTimeUtcTicks \| Role \| CustomLabelB64 \| AntiAfkOverride`) di Registry. |
| `MainWindow.cs` | Shell UI utama, top bar, popovers (`Games ▾`, `Anti-AFK ▾`, `Settings ▾`), tab `Instances` (+ kolom `CPU`), Global Hotkeys (`RegisterHotKey`), Crash/Disconnect detector, Performance Mode v2 orchestration, System Tray. |
| `MainWindow.Theme.cs` | Palet Dark/Light live-bound, helper Registry, style global (`ToolTip`, slim `ScrollBar`, `ContextMenu`, `MenuItem`, themed `ComboBox`), switch/segment/card factory. |
| `MainWindow.Windows.cs` | Tab `Windows`: sidebar live DWM thumbnail + CPU % + tombol Quick Mute/Unmute + badge merah `DC`, Live Interactive Stage, `Set Main / Pop Out mode` (`Normal \| 720p \| Fullscreen`), `SyncGamingDwmPauseState()`. |

## Registry Keys (`HKCU\Software\RoMulti`)

- `Theme` (`"Dark"` / `"Light"`)
- `AutoUnlock`, `AutoAfkSaver`, `AutoTrimAfkRam`, `IncludeLegacyMutex`
- `AfkAutoResize`, `AfkWindowSize` (`Standard` / `Small` / `Mini`), `AfkLowSpecLaunch`, `AfkCpuCapEnabled`, `AfkAutoMinimize`
- `PerformanceMode`, `MainLowEndPreset` (`Off` / `G1_45` / `G2_60` / `G3_60`), `MainWindowRestoreMode` (`Normal` / `720p` / `Fullscreen`)
- `AntiAfkEnabled`, `AntiAfkMode` (`ClickOnly` / `MovementPattern`), `AntiAfkIntervalMin` (`5` / `8` / `12` / `15`), `AntiAfkIncludeMain`
- `DisconnectAlertsEnabled`, `DiscordWebhookUrl`, `GlobalHotkeysEnabled`, `GameBookmarks`
- `ActiveInstanceSession` (serialized active PIDs + start ticks + role + label + per-instance Anti-AFK override)

## Perubahan Belum Di-Commit (Siap untuk `v1.4.0`)

- **Performance Mode v2 (Low-End Boost):**
  - `1ms` Windows Timer (`timeBeginPeriod(1)`) + High Performance Power Plan dengan auto-restore di `--cpu-cap-guard`.
  - Nonaktifkan `EcoQoS` secara eksplisit + `MEMORY_PRIORITY_NORMAL` pada Roblox Main.
  - Isolasi Core CPU Main vs AFK pada CPU `≥ 6` thread.
  - Auto-register `RobloxPlayerBeta.exe` aktif ke `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` (`GpuPreference=2;`).
  - Auto-pause DWM live thumbnails + polling 10 detik saat Performance Mode ON & Roblox Main fokus.
  - Smart Conditional RAM Trim (trim AFK hanya saat Free RAM `< 2.0 GB` atau beban `≥ 80%`).
  - Low-End Main Launch Preset (`Off | G1 · 45 | G2 · 60 | G3 · 60`) di **Settings ▾** + mode restore **`720p`** (`Normal | 720p | Fullscreen`) di sidebar.
- **Priority 1–2 Features:**
  - **Disconnect / Crash Detector + Auto-Alert:** Deteksi crash tak terduga & log Roblox read-only (Error 277/273/267/278 + Place ID) → badge merah `DC` di sidebar + Tray Balloon + optional Discord Webhook.
  - **Game & Private Server Bookmarks (`Games ▾`):** Simpan Place ID / Game URL / Private Server link untuk 1-klik **Main** atau **AFK Low-Spec** launch.
  - **Global Hotkeys (`RegisterHotKey`):** `Ctrl+Alt+1..4` (fokus akun), `Ctrl+Alt+P` (pause/resume Anti-AFK), `Ctrl+Alt+M` (mute/unmute).
  - **Per-Instance CPU % + Quick Mute:** Tampilan CPU % & tombol speaker mute/unmute 1-klik di kartu sidebar + kolom `CPU` di tab Instances.
  - **Smart Layouts:** `Main + AFK Strip` (74% kiri / 26% kanan) & `AFK → 2nd Monitor` (dual-monitor).
- **Dokumentasi & Memori:** Obsidian vault (`docs/obsidian/`) + Antigravity auto-context rules/skill.

## Next Steps

1. Jika user konfirmasi rilis: bump `Program.cs` & `AssemblyInfo.cs` ke `1.4.0`, jalankan `package.ps1`, commit & push `main` + tag `v1.4.0`, publish GitHub Release `v1.4.0` (dan hapus rilis lama jika diminta).
2. Prioritas 3 (Update Checker / Start with Windows) ditunda sesuai permintaan user; cookie storage di-skip permanen; macro disiapkan terpisah di aplikasi sendiri nanti.
