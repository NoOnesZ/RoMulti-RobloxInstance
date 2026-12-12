---
title: RoMulti — Pitfalls & Hard Constraints
tags:
  - romulti
  - constraints
  - pitfalls
  - lessons-learned
updated: 2026-12-13
---

# Pitfalls & Hard Constraints

Kembali ke [[00 - RoMulti Home]] · Lihat juga [[02 - Architecture & Methods]].

> [!CAUTION] Wajib Dibaca Sebelum Mengubah Kode
> Semua poin di bawah ini berasal dari bug nyata atau batasan teknis yang sudah pernah terjadi. Jangan dilanggar.

## 1. Compiler & Shell Constraints
- **Ketat C# 5 (`csc.exe` .NET Framework 4.0.30319):**
  - **DILARANG** memakai syntax C# 6+: `?.`, `$""` string interpolation, `out var`, `is Type var`, expression-bodied members, atau named arguments sebelum positional `ref`/`out`.
  - Gunakan `string.Format(...)`, `if (x != null)`, dan argumen posisional untuk parameter `out`/`ref`.
- **Windows PowerShell 5.1:**
  - **DILARANG** memakai `&&` atau `||`; pakai `;` dan cek `$LASTEXITCODE`.
  - Jangan pakai `@(...)` single-element dalam assignment `if` untuk splatting `csc.exe` (ter-unwrap menjadi `string` → `CS2007`); bangun satu array `$cscArgs`.

## 2. Anti-Cheat & Keamanan Proses Roblox
- **ZERO Injection & ZERO Memory Editing:** Jangan pernah menyuntikkan DLL, hook D3D11, atau menulis memori `RobloxPlayerBeta.exe`. Gunakan hanya Win32 API standar + `GlobalBasicSettings_13.xml` + Registry Windows.
- **Jangan Bergantung pada Rendering FastFlags (`ClientAppSettings.json`):** Roblox sudah menerapkan allowlist ketat sehingga sebagian besar FFlag grafis diabaikan.
- **Jangan Set `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`:** Job Object CPU cap tidak boleh mematikan Roblox ketika RoMulti ditutup/crash.
- **Jangan Kirim `WM_CLOSE` ke Roblox:** `WM_CLOSE` memicu Roblox Systray relaunch (`[FLog::Systray]`) yang mengirim sinyal `ROBLOX_singletonEvent` dan ikut menutup semua instance Roblox lain! Selalu verifikasi `ProcessName == "RobloxPlayerBeta"` lalu `Process.Kill()`.
- **Jangan Set `SetParent` ke Window Roblox:** Mematahkan Direct3D11 swapchain & Shift-Lock; docking wajib via `SetWindowPos`.
- **Jangan Bunuh Proses User Saat Build/Test:** Jangan pernah `Kill` `RobloxPlayerBeta.exe` atau `RoMulti.exe` milik user. Jika `RoMulti.exe` terkunci saat build, output ke `build\RoMulti.exe` atau rename sementara ke `*.bak`.

## Audit v1.4.0 — 2026-12-12

Temuan direproduksi pada `c4ace54`. Kandidat v1.4.1 memuat perbaikan dengan regresi lokal lulus. Validasi Windows dan Roblox dengan dua klien aktif masih dijadwalkan oleh pemilik.

| Prioritas | Lokasi di src | Hasil dan kriteria perbaikan |
| --- | --- | --- |
| P1 | RobloxGraphicsSettings.cs 254–282 | XML aktif hilang atau belum selesai ditulis membuat backup valid terhapus. Jika fingerprint cocok, backup terpotong bisa langsung menimpa XML aktif. Validasi kedua dokumen terpisah, simpan backup sampai pemulihan berhasil, dan coba lagi saat file stabil. |
| P1 | AntiAfkKeeper.cs 181–207, 331–340 | Alt-Tab saat percobaan pemulihan kedua masih diikuti aktivasi jendela lama. Satu gerakan mouse saat tombol ditahan tetap menghasilkan dua pulse untuk dua target. Cek kepemilikan fokus sebelum setiap percobaan, bedakan input fisik dari input aplikasi, lepaskan tombol dan hentikan antrean saat pengguna mengambil alih. |
| P2 | MainWindow.cs 1270–1275, 2286–2294 | Bookmark Main dengan Main aktif dan Auto AFK menyala menjadi AFK Saver. Bookmark AFK yang hanya membuka browser memberi role itu ke klien lain dalam 25 detik. Simpan tujuan Main maupun AFK dan cocokkan dengan proses peluncuran yang terverifikasi. |
| P2 | RobloxLogWatcher.cs 99–106, 262–278, 301–310 | Log lama dari 15 detik sebelum proses dimulai tetap terpilih setelah log yang lebih cocok muncul. Satu baris lebih dari 512 KiB menghentikan kemajuan offset selama empat polling uji. Evaluasi ulang kecocokan awal dan lewati baris terlalu panjang sampai newline. |
| P2 | MainWindow.cs 3374–3387 | Klien AFK Saver berstatus DC masih lolos seleksi pulse. Lewati klien yang terkonfirmasi putus hingga terdeteksi rejoin. |
| P2 | MainWindow.cs 2056, 2088 dan AfkOptimizer.cs 1084 | Performance Mode mengisolasi Main berdasarkan keberadaan AFK meski cap mati. Pada simulasi 16 thread, Main mendapat 14 dan AFK tetap mendapat 16. Kaitkan isolasi dengan keberhasilan pembatasan affinity AFK. |
| P2 | AfkOptimizer.cs 175–181 | Tinjauan kode menunjukkan data pemulihan power plan dibuang meski Windows gagal mengembalikan plan. Pertahankan data dan guard hingga pemulihan berhasil atau pengguna memilih plan lain. Belum diuji pada OS. |

## 3. Bug Historis yang Sudah Diperbaiki (Jangan Sampai Regresi)
1. **Channel/Version Mismatch Launch Loop:** `RobloxPlayerBeta.exe` di folder `version-*` test channel (`ztest*`) bisa punya timestamp lebih baru dari production, memicu `RobloxPlayerInstaller.exe -force` yang mematikan instance pertama. Solusi: `FindLatestRobloxPlayerExe()` cek proses berjalan → registry `roblox-player` → disk fallback.
2. **Young Process Caching di Auto-Unlock:** Roblox membuat `ROBLOX_singletonEvent` ~0,5–2 detik setelah proses start. Jangan cache proses `< 20 detik` atau tanpa window sebagai `Unlocked`.
3. **`--cpu-cap-guard` Protocol `"ERR"` vs Pipe Crash:** Balasan `"ERR"` yang bersih dari guard **TIDAK BOLEH** memanggil `CloseCpuGuard()`, karena menutup stdin guard akan mencabut CPU cap, affinity, boost, dan power plan semua akun lain! Selalu `Console.Out.Flush()` setelah setiap `WriteLine("ERR")` di guard.
4. **EcoQoS Unsupported di OS/VM Lama:** `SetProcessInformation(ProcessPowerThrottling)` bisa mengembalikan Win32 error `87` (`ERROR_INVALID_PARAMETER`) atau `50` (`ERROR_NOT_SUPPORTED`). Perlakukan sebagai gracefully unsupported agar tidak memicu retry loop 45 detik tanpa henti.
5. **Tray Actions Membaca `_instances` Basi:** Saat window tersembunyi di Tray (`!IsDashboardVisible`), `_instances` tidak di-update — aksi Tray (`UnlockAllAsync`, `TileAllWindows`, `OptimizeRamNowAsync`, `LaunchNewRoblox`) wajib membaca `_latestScan`.
6. **WPF Dark Mode `ComboBox` & `ScrollBar`:**
   - Default `ComboBox` Aero2 berwarna putih/terang sementara `Foreground` Dark Mode putih → teks hilang! Selalu pertahankan custom `ComboBox` & `ComboBoxItem` style di `MainWindow.Theme.cs`.
   - `XamlReader.Parse` untuk template `ScrollBar` / `ComboBox` wajib menyertakan `xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'`.
7. **DWM Thumbnail Overlap:** `DwmRegisterThumbnail` menggambar di atas piksel WPF. Jangan menaruh tombol/overlay WPF di atas area live video thumbnail.
8. **`Install.ps1` + Elevated RoMulti:** `Get-Process -Name RoMulti` dari user biasa menghasilkan `$_.Path == $null` untuk proses elevated. Cek `$null -eq $p` dan tangkap `IOException`/`UnauthorizedAccessException` di `File.Replace`.
9. **`SendInput` Mereset `GetLastInputInfo` (Multi-Scout & Anti-AFK Starvation):** `SendInput` sintetis saat Auto-Peek mereset jam idle Windows ke `0ms` sehingga Scout #2 langsung gagal cek idle 15 detik dan Anti-AFK tidak pernah mencapai idle 2 menit. Solusi: `AntiAfkKeeper.BorrowWindowFocus` melestarikan jam idle pra-borrow via `SyntheticIdleLock` (`GetSystemIdleMs()`), dan `CloverExtension` mengecek `IsUserPhysicallyActive(15000)` sekali per batch Auto-Peek.
10. **Zero-SDK `csc.exe` + WinMD `AsTask<T>` Mismatch (Add-On WinRT):** `System.Runtime.WindowsRuntime.dll` terikat ke identitas `Windows.winmd` SDK sehingga memanggil `WindowsRuntimeSystemExtensions.AsTask<T>` terhadap `C:\Windows\System32\WinMetadata\Windows.Foundation.winmd` gagal compile (`CS1503`). Selalu pakai bridge manual `TaskCompletionSource<T>` (`AwaitOp<T>`) pada add-on WinRT.
11. **DPI Scaling pada `SendInput` Absolute Mouse:** Jangan gunakan `SystemParameters.VirtualScreen*` (WPF DIP) untuk `SendInput(MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK)` karena meleset pada layar DPI > 100%. Gunakan `GetSystemMetrics(SM_*VIRTUALSCREEN)` dalam piksel fisik, clamp ke `[0, 65535]`, dan verifikasi posisi kursor dengan `GetCursorPos` sebelum klik.
12. **In-Process `Assembly.Load(byte[])` Tidak Bisa Unload di .NET 4.x:** Add-on yang pernah dimuat tidak dapat di-hot-reload di AppDomain yang sama; pembaruan wajib menandai `PendingRestart` dan memakai `RestartSelf("--wait-pid <pid>")`.
13. **Lebar Top Bar `MainWindow.MinWidth = 980px`:** Ruang bersih top bar hanya `964px`. Setelah menambah tombol atau tab baru di top bar, wajib verifikasi ukuran terukur tetap `≤ 964px` (jangan sampai terpotong).
