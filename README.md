# RoMulti-RobloxInstance

RoMulti adalah pengelola multi-instance Roblox untuk Windows x64 dengan **Live Interactive Window Stage**, kontrol handle, penghematan RAM AFK Saver, dan system tray.

## Fitur Utama

- **Tab Windows (Live Interactive Stage):**
  - Sidebar kiri menampilkan **live preview semua jendela Roblox** yang terbuka secara bersamaan (DWM GPU-composited).
  - Klik salah satu kartu window untuk **dock & langsung mengontrol Roblox di stage sebelah kanan** (WASD, lompat, kamera, mouse, chat berjalan penuh secara native).
  - Jendela lain tetap berjalan di belakang tanpa di-minimize sehingga preview-nya tetap hidup.
  - Klik **Release** (atau tekan `Esc`) untuk mengembalikan posisi dan ukuran jendela Roblox ke semula, atau klik **Pop Out** untuk membuka di desktop.
  - Tombol cepat **Control**, **Set AFK / Set Main**, **Rename**, **Pop Out**, **Release**, **Close (`✕`)** (tahan `Shift` untuk langsung tutup tanpa konfirmasi), serta **Wake All** tersedia langsung di tab Windows.
- **Tab Instances:** Daftar akun Roblox yang berjalan, role Main / AFK Saver, memori, audio mute, dan inspeksi lock/handle.
- **Anti-AFK Keeper (Click Only / Movement Pattern):** Atur lewat tombol **Anti-AFK ▾** di top bar. Pilih **Click Only** (klik viewport aman tanpa gerak/skill) untuk game tanpa sistem anti-AFK khusus, atau **Movement Pattern** (patrol acak `W/S/D/A` + lompat + geser kamera halus) untuk game dengan deteksi anti-AFK ketat. Otomatis jeda saat kamu sedang aktif main.
- **Hemat RAM, CPU & GPU (Ultra Saver):**
  - Handle scanner dengan cache `ObjectTypeIndex`, Windows `ProcessMemoryPriority` (`VERY_LOW`), prioritas `Idle`, **Hard CPU Cap (8%) + Core Affinity**, auto-trim RAM akun AFK tiap 60 detik, opsi **Auto-minimize AFK (~0% GPU)**, serta tombol 1-klik **Optimize RAM**.
  - **Low-Spec AFK Launch (Grafik 1 & 30 FPS):** Otomatis menerapkan Grafik 1 + 30 FPS saat menjalankan akun AFK (atau lewat tombol `+ Launch AFK` di **Settings ▾** / menu Tray) lalu mengembalikan settingan `GlobalBasicSettings_13.xml` akun Main.
- **Tema Dark / Light, Settings & Auto-Save Sesi:** Semua preferensi (**Dark / Light**, **Auto-Unlock**, **Anti-AFK**, **Auto AFK Saver**, **Hard CPU Cap**, **Low-Spec Launch**, **AFK Window Size**) serta status role & nama akun Roblox aktif otomatis tersimpan dan dipulihkan saat RoMulti dibuka ulang.

## Build dari Source

Jalankan perintah ini di folder repo:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
