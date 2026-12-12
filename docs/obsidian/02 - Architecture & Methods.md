---
title: RoMulti — Architecture & Methods
tags:
  - romulti
  - architecture
  - methods
  - win32
updated: 2026-12-13
---

# Architecture & Methods

Kembali ke [[00 - RoMulti Home]] · Lihat juga [[03 - Pitfalls & Hard Constraints]].

## Diagram Alur Utama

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
- **Handle Scan:** Menggunakan `NtQuerySystemInformation(SystemExtendedHandleInformation)` dengan buffer native reusable (`_handleSnapshotBuffer`), filter PID cepat sebelum struct marshaling, dan cache kernel `ObjectTypeIndex` (`_objectTypeCache`) sehingga warm scan hanya ~40–50 ms.
- **Selective Scan & Startup Grace:** Proses Roblox berumur `< 20 detik` atau belum punya window selalu di-scan ulang karena Roblox membuat `ROBLOX_singletonEvent` ~0,5–2 detik *setelah* proses mulai.
- **Unlock Aman:** Duplikasi handle target ke proses RoMulti untuk verifikasi tipe (`Event`/`Mutant`/`Semaphore`) + nama objek (`ROBLOX_singletonEvent`, opsional `ROBLOX_singletonMutex`), lalu tutup sumbernya dengan `DuplicateHandle(..., DUPLICATE_CLOSE_SOURCE)`.
- **Active-Channel Launch (`FindLatestRobloxPlayerExe`):**
  1. Prioritas 1: Path `RobloxPlayerBeta.exe` dari instance Roblox yang sedang berjalan (mencegah installer loop saat Roblox punya folder channel test `ztest*` dengan timestamp lebih baru).
  2. Prioritas 2: Protocol handler `HKCU\Software\Classes\roblox-player\shell\open\command`.
  3. Prioritas 3: Folder `version-*` terbaru di `LocalAppData` / `ProgramFiles`.
- **Safe Close (`CloseOrKillProcess`):** Verifikasi `ProcessName == "RobloxPlayerBeta"` lalu `Process.Kill()` langsung (tidak memakai `WM_CLOSE`, lihat [[03 - Pitfalls & Hard Constraints]]).

## 2. Live Interactive Window Stage & DWM Thumbnails
- **File:** `MainWindow.Windows.cs`, `WindowStageLayout.cs`
- **Live Sidebar Cards:** GPU-composited via `DwmRegisterThumbnail` dengan `SourceClientAreaOnly = true` dan sumber ukuran dari `GetClientRect`.
- **Manual Viewport Clipping:** Karena DWM thumbnail tidak otomatis terpotong oleh WPF `ScrollViewer`, `WindowStageLayout.ComputeClippedThumbnail` menghitung `Destination` rect + crop proporsional `DWM_TNP_RECTSOURCE` agar tidak meluber keluar sidebar.
- **Live Docking Tanpa `SetParent`:** Window Roblox diposisikan di atas `_stageHost` via `SetWindowPos` dengan kompensasi shadow frame transparan Windows 10/11 (`DWMWA_EXTENDED_FRAME_BOUNDS` via `ComputeFrameInsets` + `ComputeCompensatedDockRect`).
- **Restore Mode (`Normal | 720p | Fullscreen`):**
  - `Normal`: Memulihkan bounds asli pra-AFK/pra-dock (`_preAfkWindowStates`) jika `≥ 640×420`, atau fallback centered `1280×720` (clamp 85% di layar kecil).
  - `720p`: Centered `1280×720` (`Compute720pMainRect`) untuk memangkas beban pixel >50% di iGPU lemah.
  - `Fullscreen`: `ShowWindow(SW_MAXIMIZE)`.

## 3. Ultra Saver & Performance Mode v2 (Crash-Safe)
- **File:** `AfkOptimizer.cs`, `Program.cs` (`--cpu-cap-guard`)
- **Profil AFK Saver:**
  - `ProcessPriorityClass.Idle` + `EcoQoS` (`ProcessPowerThrottling`) + `MEMORY_PRIORITY_VERY_LOW`.
  - Job Object bernama (`Local\RoMulti.CpuCap.<pid>.<created>`) **TANPA** `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, hard cap 8% CPU (`JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP`).
  - Core Affinity ke 1–2 core terakhir pada CPU `≥ 4` thread.
  - Mute audio per-PID lewat Windows Core Audio COM (`IMMDeviceEnumerator` → `IAudioSessionManager2` → `ISimpleAudioVolume`).
- **Profil Performance Mode v2 (Main):**
  - `ProcessPriorityClass.AboveNormal` + mematikan `EcoQoS` (`StateMask = 0`) + `MEMORY_PRIORITY_NORMAL`.
  - Isolasi Core CPU Main (`ComputeMainAffinityMask`): mengeksklusi 2 core terakhir hanya pada CPU `≥ 6` thread dan saat ada klien AFK dengan cap serta pembatasan affinity aktif.
  - Windows **1ms Timer Resolution** (`timeBeginPeriod(1)`) + **High Performance Power Plan** (`8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c`).
  - Auto-register path `RobloxPlayerBeta.exe` aktif ke `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` (`GpuPreference=2;`).
  - **Auto-Pause DWM Preview & Polling** (`SyncGamingDwmPauseState`): mematikan thumbnail sidebar & melambatkan timer saat Main sedang foreground (tidak di-dock).
  - **Smart Conditional RAM Trim** (`ShouldTrimBackgroundRam`): di Performance Mode hanya trim working set AFK saat Free RAM `< 2.0 GB` atau beban `≥ 80%`.
- **Crash-Safe Cleanup (`--cpu-cap-guard`):**
  - Child process `RoMulti.exe --cpu-cap-guard` menerima pendaftaran lewat stdin/stdout pipe (`Local\RoMulti.CpuCap.*`, `A|...`, `P|...`, `W|...`).
  - Jika proses utama RoMulti crash atau `kill -9`, stdin pipe putus → blok `finally` guard langsung mengangkat semua CPU cap, mengembalikan affinity, prioritas Main, dan Power Plan ke kondisi semula.

## 4. Dual-Mode Anti-AFK Keeper
- **File:** `AntiAfkKeeper.cs`
- **Mode:** `ClickOnly` (klik aman titik tengah-kanan viewport + micro-wiggle mouse) dan `MovementPattern` (klik + nudge kamera kanan + pola 4-langkah `W/S/D/A` + `Space` dengan scan code hardware).
- **Per-Instance Override:** `Default (global)`, `Click Only`, `Movement`, atau `Off` tersimpan di `InstanceSessionStore`.
- **Keamanan Input & Fokus:**
  - Pulse terjadwal menunggu desktop idle 2 menit (`MainIdleMs = 120000`) dan langsung berhenti jika user menyentuh mouse/keyboard atau pindah window (`Interrupted`).
  - Handoff fokus memakai `AllowSetForegroundWindow(ASFW_ANY)` + fallback `AttachThreadInput` sementara (tanpa mengirim tombol palsu sehingga `GetLastInputInfo` tidak terganggu).
  - `PhysicalInputMonitor` memakai hook keyboard dan mouse tingkat rendah pada thread pulse. Hook hanya mencatat ada atau tidaknya input fisik dan dilepas setelah pulse. Pemeriksaan fokus dilakukan sebelum percobaan pemulihan.
  - Validasi `IsUncoveredViewportPoint` memastikan titik klik tidak tertutup window lain sebelum `SendInput`.

## 5. Atomic Roblox Graphics XML Swap & Presets
- **File:** `RobloxGraphicsSettings.cs`
- Menggunakan `XmlDocument` (dengan `DtdProcessing.Prohibit`, `XmlResolver = null`) + penulisan atomik via `.tmp` + `File.Replace`.
- **Temporary Low-Spec AFK Launch:** Menyimpan recovery `.romulti-pending.bak` berisi `fpsCap:SHA256(preset)\n<originalXml>`, menerapkan `Graphics=1 / 30 FPS / ReducedMotion=true`, lalu memulihkan setelah 6 detik (atau saat startup / `Set Main` / exit). Jika Roblox sempat mengubah XML lain selama 6 detik, `RestorePresetProperties` hanya mengembalikan 4 properti preset tanpa menimpa perubahan manual user. Backup rusak dikarantina sebelum penulisan. Saat XML aktif hilang atau belum lengkap, backup yang valid dipertahankan dan pemulihan terjadwal mencoba lagi.
- **Low-End Main Launch Preset:** Opsi `Off | G1·45 | G2·60 | G3·60` diterapkan permanen ke XML sebelum meluncurkan Main jika diaktifkan.

## 6. Disconnect/Crash Detector, Bookmarks, Hotkeys & Smart Layouts
- **Read-Only Log Watcher (`RobloxLogWatcher.cs`):** Membaca `%LOCALAPPDATA%\Roblox\logs\*_Player_*.log` secara inkremental dengan `FileShare.ReadWrite | FileShare.Delete` (tanpa menyentuh/mengunci file Roblox), mem-parse Place ID (`placeid`) dan kode disconnect (`Error 277 / 273 / 267 / 278`), plus mendeteksi unexpected process exit vs manual Close App. Jika aktif, menampilkan badge merah `DC`, Windows Tray Balloon, dan mengirim POST async ke Discord Webhook (validasi URL prefix + TLS 1.2).
- **Game & Private Server Bookmarks (`GameBookmarkStore.cs`):** Mengonversi Place ID mentah, link `roblox.com/games/...` (termasuk `?privateServerLinkCode=...`), `roblox://...`, atau `roblox.com/share?...` ke URI launch aman; disimpan di Registry dengan encoding base64-pipe.
- **Global Hotkeys (`NativeMethods.cs` + `MainWindow.cs`):** Memakai `RegisterHotKey` (`MOD_CONTROL | MOD_ALT | MOD_NOREPEAT`) dengan hook `WndProc(WM_HOTKEY)` — `Ctrl+Alt+1..4` fokus akun, `Ctrl+Alt+P` pause/resume Anti-AFK, `Ctrl+Alt+M` mute/unmute audio. Otomatis di-unregister saat ditutup.
- **Per-Instance CPU % & Smart Layouts (`RobloxHandleEngine.cs` + `WindowStageLayout.cs`):** Menghitung CPU % dari delta `TotalProcessorTime` per PID (dinormalisasi ke `Environment.ProcessorCount`), ditambah layout `Main + AFK Strip` (74% kiri Main / 26% kanan tumpukan AFK) dan `AFK → 2nd Monitor` (memindahkan AFK ke monitor sekunder via `Screen.AllScreens`).

## 7. Native `.NET` Extensions System (`RoMulti.Extensions` v1)
- **File:** `ExtensionApi.cs`, `ExtensionInstaller.cs`, `ExtensionManager.cs`, `ExtensionHostContext.cs`, `MainWindow.Extensions.cs`
- **Instalasi & Keamanan:** Mengambil aset `.zip` hanya dari host HTTPS GitHub allowlisted (`api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`) atau `.zip` lokal dengan batas 25 MB / 200 file, anti zip-slip, validasi ID/entry assembly, dan dialog konfirmasi trust.
- **In-Memory Loading & Zero-Lock Uninstall:** `ExtensionManager` memuat DLL lewat `Assembly.Load(File.ReadAllBytes(...))` (serta `AssemblyResolve` scoped ke add-on aktif/loading) agar file DLL tidak pernah dikunci OS saat Uninstall. Saat Update menimpa add-on yang pernah dimuat di sesi aktif, folder `data/` dipertahankan dan status beralih ke `PendingRestart` hingga restart (`RestartSelf("--wait-pid ...")`).
- **Koordinasi Fokus & Anti-AFK:** `ExtensionFocusLock` memastikan Anti-AFK dan add-on tidak pernah berebut jendela. `TryBorrowInstanceFocus` memakai `AntiAfkKeeper.BorrowWindowFocus` yang melindungi user lewat `PhysicalInputMonitor`, melarang borrow saat window `IsDocked`, dan melestarikan jam idle desktop asli melintasi `SendInput` sintetis (`SyntheticIdleLock`).

## 8. In-App GitHub Self-Updater
- **File:** `AppUpdater.cs`, `Program.cs`, `MainWindow.cs`
- **Flow:** Startup check diam-diam (non-blocking) + cek manual di **Settings ▾** menanyakan GitHub Releases `NoOnesZ/RoMulti-RobloxInstance`. Bila ada versi lebih baru, status bar menampilkan pill `Update vX.Y.Z`.
- **Atomic Swap & Rollback:** Download aset `.exe`/`.zip` ke file sementara dengan batas 25 MB, verifikasi PE header x64 (`MZ`, `e_lfanew`, `PE\0\0`, Machine `0x8664`), rename-swap `RoMulti.exe` → `RoMulti.exe.old`, jalankan proses baru dengan `--wait-pid <pid>`, lalu lakukan `RollbackSwap` jika start gagal. Proses baru otomatis menghapus `.old` sekali setelah memegang `AppMutexName`.
