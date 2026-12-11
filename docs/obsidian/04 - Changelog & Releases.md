---
title: RoMulti — Changelog & Releases
tags:
  - romulti
  - changelog
  - releases
updated: 2026-12-11
---

# Changelog & Releases

Kembali ke [[00 - RoMulti Home]] · Status aktif: [[01 - Current State]].

## v1.4.0 (WIP — Uncommitted Lokal, Verified 80/80 Tests)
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

## v1.3.1 (2026-12-11 — Commit `6b9e117`, Current GitHub Release)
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
