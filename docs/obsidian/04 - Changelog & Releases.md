---
title: RoMulti — Changelog & Releases
tags:
  - romulti
  - changelog
  - releases
updated: 2026-12-13
---

# Changelog & Releases

Kembali ke [[00 - RoMulti Home]] · Status aktif: [[01 - Current State]].

## Unreleased (Post-v1.5.0 Deep Audit & Polish — 2026-12-13)
- **RoMulti Core (`D:\Roblox\Romulti\RoMulti`):**
  - **Fix Multi-Scout & Anti-AFK Idle Starvation:** `AntiAfkKeeper.BorrowWindowFocus` melestarikan jam idle desktop asli melintasi `SendInput` sintetis (`SyntheticIdleLock`) agar Clover Auto-Peek tidak mereset jam idle Scout #2 maupun Anti-AFK 120 detik.
  - **Updater & Installer Security Hardening:** Validasi header PE x64 penuh (`MZ`/`PE\0\0`/`0x8664`) + `RollbackSwap` di `AppUpdater`; validasi slug/port/UserInfo/URL + streaming cancelable/timeout 60s + `ContentLength` 25 MB + rollback penuh di `ExtensionInstaller`; `OnAssemblyResolve` scoped & marshal `Dispose()` fault ke UI thread di `ExtensionManager`.
  - **Runtime & UI Polish:** Fix double-free `QueryObjectString` (`RobloxHandleEngine`), fix shutdown race `PhysicalInputMonitor`, satukan semua restart ke `RestartSelf` (`--wait-pid`), `LaunchNewRobloxAsync` non-blocking, horizontal `ScrollBar` template, dark title bar modal Add Extension, guard per-ID update, ekstraksi `AppRegistry`, pembersihan dead code & file usang (`.superpowers/`, `docs/superpowers/`, `build/RoMulti-1.4.1-x64.zip`), dan update `app.manifest` ke `1.5.0.0` + `README.md`.
- **Clover Event Watcher (`D:\Roblox\Romulti\CloverEventWatcher`):**
  - Thread-safety `_config` & `_scanTimer`, cache `(Length, LastWriteUtc)` pada `RobloxLogTracker`, skip OCR/Auto-Peek di Clover Library (`14891672511`), kirim map-change lokal meski webhook kosong, tight event-box crop (`CropEventBoxFromCapture`) dengan guard span `DualAuto`, multi-user + `<@&roleId>` mentions, `CloverView.Detach()` saat `Dispose()`, preservasi custom scan interval, `.ConfigureAwait(false)` + exception-safety `Bitmap`/`LockBits` + pembersihan dead code di `ChatOcrEngine`.
- **Verifikasi:** `RoMulti/test.ps1` **69/69 PASS**, `CloverEventWatcher/test.ps1` **21/21 PASS**, `/warn:4` **0 warning**, `LayoutCheck.exe` (`980px`) **PASS**, dan `CloverE2E.exe` **PASS**.
- **Audit Putaran Ke-2 (37 Bug Fix + RAM Optimize):**
  - `RoMulti`: Perbaikan `Optimize RAM` & Auto-Trim untuk akun AFK ter-dock / `Set AFK Saver` / fallback Main + feedback tombol instan; tangkap `UnauthorizedAccessException` mutex admin; persempit jendela synthetic idle (`<= 32ms`) + preservasi idle di `ExecutePulse`; hilangkan AB-BA deadlock `_listLock`↔`_resolveLock`; fix `UpdateCoreAffinity` return on guard fail, `GetWindowPlacement` di `ReleaseDockedStage`, guard uninstall mid-update, timeout HTTP bersih, fresh `GetForegroundWindow`, fresh `target` di `ToggleRoleForPidAsync`, `_shutdownCts` di updater, guard `P-|` cleanup, tray `_closed` guard, dan hardening webhook port/UserInfo.
  - `CloverEventWatcher`: Fix bug critical chat chrome memblokir spawn ke-2 di `LastScanLineSigs`; `minIdleMs=15000` di Auto-Peek; `_sessionEpoch` + `CancellationToken` anti-race scan; absorb fragmen duplikat di `MergePositionedLines`; server-hop re-arm baseline; reservasi log semua instance + incremental `FileStream` tail; backoff map-change webhook; `WindowFromPoint` sebelum klik; `CropSection` guard; fallback `PrintWindow` client crop + DPI-scaled crop caps; prefer English `OcrEngine`; readable player chat + Auto-Peek baseline gating; tag-less 7 Stars + 3-line despawn + word-boundary `"off"`; `Enum.IsDefined`; `try/catch` save & `volatile _detached` + WinRT `AwaitOp` cleanup.

## v1.5.0 (2026-12-13 — Current GitHub Release)
- **In-App GitHub Self-Updater (`AppUpdater.cs`):**
  - Pengecekan otomatis ringan saat startup ke `NoOnesZ/RoMulti-RobloxInstance` (non-blocking, diam saat offline) + tombol manual **`Check for Updates`** di menu **Settings ▾** + tombol **`Update vX.Y.Z`** di bottom status bar saat ada rilis baru.
  - Download aset `.exe` (atau ekstrak `RoMulti.exe` dari `.zip` rilis) hanya dari host HTTPS GitHub allowlisted, validasi PE header `MZ`, rename-swap atomik (`RoMulti.exe` → `.old`, auto-rollback bila gagal), restart otomatis `--wait-pid <pid>`, menjaga Registry & folder `Extensions` tetap utuh.
- **Native `.NET` Extensions System (`Extensions` Tab):**
  - Tab baru `Extensions` di top bar (`Windows | Instances | Extensions`, terverifikasi bebas clipping di `MinWidth = 980px`) dengan layout master-detail menyatu dan dukungan live Dark/Light theme.
  - Install add-on langsung dari **link GitHub** (repo URL, release tag URL, atau direct `.zip` asset dengan HTTPS host allowlist) maupun file `.zip` lokal, dilengkapi validasi `manifest.json`, proteksi zip-slip, batas 25 MB / 200 file, dan dialog konfirmasi trust.
  - Loader DLL in-memory (`Assembly.Load(File.ReadAllBytes(...))`) sehingga **Uninstall** langsung menghapus seluruh folder add-on tanpa file-lock; **Update** mempertahankan `data/` dan menyediakan tombol 1-klik **Restart RoMulti** (`--wait-pid`) bila versi lama sempat dimuat di sesi tersebut.
  - `IRoMultiHost` v1 dengan shared `ExtensionFocusLock`, `TryBorrowInstanceFocus` (dilindungi `IsDocked` + `PhysicalInputMonitor`), hook `AntiAfkInstanceFocused` di jendela fokus yang sama (tanpa *double flash*), serta `HasActiveBackgroundWork` agar klik `X` otomatis sembunyi ke System Tray saat add-on aktif.
- **Standalone Clover Event Watcher Add-On (`NoOnesZ/Clover-Retribution-Event-Watcher` `v1.6.0`):**
  - Dipisah bersih dari `EventDetector/Legacy-Windows` menjadi proyek add-on mandiri siap rilis GitHub (`CloverEventWatcher-Extension-1.6.0.zip`, mempertahankan `Android/` di repo GitHub), tanpa menambah ketergantungan WinRT/OCR ke `RoMulti.exe` inti.
  - Mempertahankan penuh WinRT multi-pass color-isolation OCR, DualAuto Kingdom/Jungle, 30+ rules Clover, Discord Rich Embed + screenshot, map-change / Clover Library alert, Smart Auto-Peek (via host `TryBorrowInstanceFocus`), `WakeChatOnAntiAfk` (via host `AntiAfkInstanceFocused`), serta tombol `Import Legacy Config...`.
- **Verifikasi Rilis:** `RoMulti/test.ps1` **56/56 PASS**, `CloverEventWatcher/test.ps1` **11/11 PASS**, plus uji E2E load ZIP → render WPF `CloverView` → toggle Watcher → zero-lock Uninstall **PASS**.

## v1.4.1 (2026-12-12)
- **Physical Input Guard & Fokus Anti-AFK:** `PhysicalInputMonitor` menjalankan hook `WH_KEYBOARD_LL`/`WH_MOUSE_LL` di thread message-pump khusus (`GetMessage`) agar input desktop & `SendInput` tidak pernah tersendat, mengabaikan `WM_KEYUP` & injected flags, hanya memasang hook jika ada target aktif non-DC, dan melaporkan kegagalan restore fokus dengan akurat.
- **Atomic Graphics Recovery:** Mempertahankan backup valid selama XML aktif belum siap, mengarantina backup korup ke `.invalid-*`, dan mempertahankan pesan error karantina saat retry.
- **Multi-Instance Log Watcher:** Pencocokan log multi-instance anti-stranding + tie-breaker deterministik, mempertahankan `PlaceId`/`DC` saat log lama di-prune, dan skip baris panjang >512 KB tanpa macet.
- **Bookmarks & Core Isolation:** Role bookmark mengikuti PID/StartTime terverifikasi, Share link otomatis unlock klien lama sebelum membuka browser, isolasi Main mengikuti keberhasilan pembatasan AFK, dan power plan retry yang aman di `--cpu-cap-guard`.
- **Simplifikasi Codebase:** Menghapus dead code & over-engineering (-322 LOC), menyatukan 16 koleksi per-PID menjadi `InstanceRuntimeState`, 5 segmented picker, 3 modal dialog, serta menyederhanakan `ThemeColor` & helper Win32.
- **Verifikasi:** `test.ps1` **40/40 PASS**; build & paket x64 terverifikasi di `build/RoMulti-1.4.1-x64.zip`.

## Audit lokal v1.4.0 (2026-12-12)
- Build, pembuatan ZIP x64, instalasi baru, dan instalasi ulang lulus di folder sementara. Hash EXE terpasang sesuai hasil build.
- 16 skenario dasar Anti-AFK dan sesi lulus dengan Win32 simulasi. Kasus tambahan menemukan masalah pada fokus, XML, bookmark, deteksi DC dan Performance Mode. Lihat [[03 - Pitfalls & Hard Constraints#Audit v1.4.0 — 2026-12-12]].
- Pengujian audit terpisah dari hasil historis. Tidak ada uji dua klien langsung, pengiriman webhook, perubahan kode aplikasi, atau rilis baru.

## v1.4.0 (Commit `c4ace54`)
- **Performance Mode v2 (Low-End Boost):**
  - Windows **1ms Timer Resolution** (`timeBeginPeriod(1)`) + **High Performance Power Plan** dengan crash-safe auto-restore di `--cpu-cap-guard`.
  - Eksplisit matikan `EcoQoS` & set `MEMORY_PRIORITY_NORMAL` pada Roblox Main.
  - **Main Core Isolation** (isolasi core CPU Main dari core AFK pada CPU `≥ 6` thread).
  - Auto-register `RobloxPlayerBeta.exe` aktif ke **High Performance GPU** (`UserGpuPreferences` → `GpuPreference=2;`).
  - **Auto-Pause DWM Live Preview & Polling** saat Performance Mode ON dan Roblox Main fokus.
  - **Smart Conditional RAM Trim** (trim AFK hanya saat Free RAM `< 2.0 GB` atau beban `≥ 80%`).
  - **Low-End Main Launch Preset** (`Off | G1 · 45 | G2 · 60 | G3 · 60`) di **Settings ▾** + mode **`720p`** (`Normal | 720p | Fullscreen`).
- **Priority 1–2 Features:**
  - **Crash & Disconnect Detector (`RobloxLogWatcher.cs`):** pantau crash proses & tail log Roblox *read-only* untuk Place ID + Error 277/273/267/278, badge `DC` merah di sidebar, notifikasi Tray, dan opsional **Discord Webhook**.
  - **Game & Private Server Bookmarks (`Games ▾` / `GameBookmarkStore.cs`):** simpan URL game, Place ID, atau Private Server link → 1-klik launch **Main** / **AFK Low-Spec**.
  - **Global Hotkeys (`RegisterHotKey`):** `Ctrl+Alt+1..4` (fokus akun), `Ctrl+Alt+P` (Pause/Resume Anti-AFK), `Ctrl+Alt+M` (Mute/Unmute).
  - **Per-Instance CPU % & Quick Mute 1-Klik:** tampil di kartu sidebar & tab `Instances`.
  - **Smart Layouts:** **Main + AFK Strip** (74%/26%) & **AFK → 2nd Monitor**.
- **Dokumentasi & Memori:** Obsidian vault di `docs/obsidian/` + Antigravity rules/skill auto-context.

## v1.3.1 (2026-12-11 — Commit `6b9e117`)
- **Fix `--cpu-cap-guard`:** Balasan `"ERR"` tidak lagi mematikan guard & mencabut cap/affinity/boost akun lain; tambah `Flush()`, timeout cold-start 5 detik, dan kill fallback di `CloseCpuGuard()`.
- **Fix Anti-AFK Focus Handoff:** `AllowSetForegroundWindow` + fallback `AttachThreadInput` di `EnsureWindowFocused` & `RestoreBorrowedFocus` untuk pulse dari background/tray.
- **Fix Tray Actions:** `UnlockAllAsync` & `TileAllWindows` kini membaca `_latestScan`.
- **Fix Dark Mode `ComboBox`:** Tambah style & `ControlTemplate` themed untuk dropdown Anti-AFK per-instance di tab `Instances`.
- **Fix Graphics Backup Self-Heal:** Backup `.romulti-pending.bak` korup/yatim otomatis dihapus; `Set Main` ikut memulihkan preset pending.
- **Fix Lainnya:** Toleransi `EcoQoS` unsupported (error 87/50), refresh Profile saat toggle CPU cap, hapus `_resizeRetryAfter` saat `Set Main`, countdown Anti-AFK akurat untuk Main, deteksi elevated RoMulti di `Install.ps1`.
- Release lama (`v1.3.0`, `v1.2.0`, `v1.1.0`, `v1.0.0`) dihapus dari GitHub sesuai permintaan user.

## v1.3.0 (2026-12-10 — Commit `1e94f3d`)
- Tambah `Install.cmd`, `Install.ps1`, `package.ps1`, `AssemblyInfo.cs`.
- Tambah **Performance Mode** dasar (`AboveNormal` priority untuk Main) + child monitor `--cpu-cap-guard` crash-safe.
- Tambah override Anti-AFK per-instance (`Default / Click Only / Movement / Off`) + tab `Instances` menampilkan kolom `Profile` & `Anti-AFK` + tombol `Retry profile`.
- Rewrite `RobloxGraphicsSettings.cs` dengan XML DOM, atomic write, dan SHA-256 fingerprint recovery.
- Rewrite `AntiAfkKeeper.cs` dengan 2-menit desktop idle guard, `IsUncoveredViewportPoint`, dan cancellation token.
- Audit & optimasi ukuran binary (`245 KB → 218 KB` sebelum fitur 1.3.0; optimasi `app.ico` ke 4 frame standar `16/32/48/256`).
- Tambah `Set Main / Pop Out mode` (`Normal | Fullscreen`) & fix multi-instance active-channel launcher.

## v1.2.0 (2026-12-08 — Commit `c6e2941`)
- Dual-mode **Anti-AFK Keeper** (`Click Only` vs `Movement Pattern`, interval 5/8/12/15m ±40s jitter).
- **Low-Spec AFK Launch** (`Graphics 1 & 30 FPS`) via temporary XML swap.
- **Ultra Power Saver:** Hard CPU Cap 8% (Job Object) + Core Affinity + `Idle` priority + Auto-Minimize AFK.

## v1.1.0 (2026-12-08 — Commit `f04a5f7`)
- **Live Interactive Window Stage** + live GPU-composited DWM thumbnail sidebar.
- Redesign UI Windows 11 (Dark/Light, slim ScrollBar, toggle switch, floating popovers, status bar + Activity drawer).
- Fix Roblox `WM_CLOSE` Systray cascade, RAM optimizations (cached `ObjectTypeIndex`, `MEMORY_PRIORITY_VERY_LOW`, periodic trim), persistent settings & session restore.

## v1.0.0 (2026-11-24 — Commit `e9519a8`)
- Rilis awal RoMulti standalone WPF x64: handle scanner, unlock `ROBLOX_singletonEvent`, AFK Saver dasar, System Tray.
