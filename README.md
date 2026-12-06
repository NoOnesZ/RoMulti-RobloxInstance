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
- **Hemat RAM & Optimasi Performa:** Handle scanner dengan cache `ObjectTypeIndex`, Windows `ProcessMemoryPriority` (`VERY_LOW`) untuk akun AFK Saver, auto-trim RAM akun AFK tiap 60 detik, dan tombol 1-klik **Optimize RAM** di status bar.
- **Tema Dark / Light, Settings & Auto-Save Sesi:** Pilihan **Dark / Light**, **Auto-Unlock**, **Auto AFK Saver**, **Auto-trim AFK RAM**, **AFK Window Size** (Standard / Small / Mini), **Legacy Mutex**, serta status role & nama akun Roblox yang sedang berjalan otomatis tersimpan dan dipulihkan saat RoMulti dibuka ulang.

## Build dari Source

Jalankan perintah ini di folder repo:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
