# RoMulti-RobloxInstance

RoMulti adalah pengelola multi-instance Roblox untuk Windows x64 dengan **Live Interactive Window Stage**, kontrol handle, penghematan RAM AFK Saver, dan system tray.

## Fitur Utama

- **Tab Windows (Live Interactive Stage):**
  - Sidebar kiri menampilkan **live preview semua jendela Roblox** yang terbuka secara bersamaan (DWM GPU-composited) lengkap dengan **RAM, CPU %, badge `DC` saat disconnect, dan tombol Mute/Unmute 1-klik** di tiap kartu.
  - Klik salah satu kartu window untuk **dock & langsung mengontrol Roblox di stage sebelah kanan** (WASD, lompat, kamera, mouse, chat berjalan penuh secara native).
  - Jendela lain tetap berjalan di belakang tanpa di-minimize sehingga preview-nya tetap hidup.
  - Klik **Release** (atau tekan `Esc`) untuk mengembalikan posisi dan ukuran jendela Roblox ke semula, atau klik **Pop Out** untuk membuka di desktop (`Normal | 720p | Fullscreen`).
  - Tombol cepat **Control**, **Set AFK / Set Main**, **Rename**, **Pop Out**, **Release**, **Close (`✕`)** (tahan `Shift` untuk langsung tutup tanpa konfirmasi), serta **Wake All** tersedia langsung di tab Windows.
- **Game & Private Server Bookmarks (`Games ▾`):** Simpan URL game Roblox, Place ID, atau link Private Server favorit. RoMulti menetapkan **Main** atau **AFK Saver** jika Windows mengembalikan identitas proses Roblox yang baru dibuat. Untuk link Share yang terbuka di browser, pilih role setelah klien bergabung.
- **Disconnect / Crash Detector + Alert:** Memantau crash proses serta membaca log Roblox secara *read-only* untuk mendeteksi *Error 277 / 273 / 267 / 278* dan **Place ID** aktif, dengan notifikasi Windows Tray serta dukungan opsional **Discord Webhook**.
- **Global Hotkeys (`Ctrl+Alt+1..4`, `P`, `M`):** Lompat fokus cepat ke Akun #1–#4, Pause/Resume Anti-AFK, dan Mute/Unmute cepat langsung dari dalam game.
- **Smart Window Layouts:** Tersedia **Tile Grid**, **Side-by-Side**, **Main + AFK Strip** (Main 74% kiri + AFK berjajar di 26% kanan), dan **AFK → 2nd Monitor** untuk dual-monitor.
- **Tab Instances:** Daftar akun Roblox yang berjalan, role Main / AFK Saver, memori, **CPU %**, audio mute, status profil/Place ID/disconnect, dan inspeksi lock/handle.
- **Tab Extensions (Add-On Native `.NET`):** Pasang, perbarui, nonaktifkan, atau hapus add-on pendamping (seperti [Clover Event Watcher](https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher)) langsung dari link **GitHub Release** atau file **`.zip` lokal**. Add-on berjalan menyatu mengikuti tema Dark/Light, berbagi focus-lock aman dengan Anti-AFK, dimuat di memori sehingga uninstall langsung bersih tanpa file-lock, dan menjaga data add-on tetap utuh saat update.
- **In-App GitHub Self-Updater:** RoMulti memeriksa rilis terbaru GitHub secara otomatis di latar belakang (atau manual lewat **Settings ▾ → Check for Updates**), menampilkan tombol **`Update vX.Y.Z`** di status bar, memvalidasi binary PE x64, melakukan swap atomik dengan rollback otomatis bila gagal, lalu me-restart aplikasi tanpa menghapus pengaturan maupun extension terpasang.
- **Anti-AFK Keeper (Click Only / Movement):** Atur mode dan interval default lewat **Anti-AFK ▾**. Di tab **Instances**, pilih **Default (global)**, **Click Only**, **Movement**, atau **Off** untuk tiap instance. Pilihan tersimpan selama proses Roblox yang sama masih berjalan. Pulse otomatis menunggu desktop idle dua menit, dan **Pause Anti-AFK** dari tray berlaku untuk semua instance.
- **Hemat RAM, CPU & GPU (Ultra Saver):**
  - Handle scanner dengan cache `ObjectTypeIndex`, Windows `ProcessMemoryPriority` (`VERY_LOW`), prioritas `Idle`, **Hard CPU Cap (8%) + Core Affinity**, auto-trim RAM akun AFK tiap 60 detik, opsi **Auto-minimize AFK**, serta tombol 1-klik **Optimize RAM**.
  - **Low-Spec AFK Launch (Grafik 1 & 30 FPS):** Otomatis menerapkan Grafik 1 + 30 FPS saat menjalankan akun AFK (atau lewat tombol `+ Launch AFK` di **Settings ▾** / menu Tray) lalu mengembalikan settingan `GlobalBasicSettings_13.xml` akun Main.
- **Performance Mode (Low-End Smooth Boost):** Aktifkan dari Settings untuk memberi prioritas `Above Normal`, mematikan `EcoQoS` pada Roblox Main, mengaktifkan Windows **1ms Timer Resolution** + **High Performance Power Plan** (auto-restore saat tutup/crash), mendaftarkan `RobloxPlayerBeta.exe` aktif ke **High Performance GPU**, mengisolasi core CPU Main jika CPU cap dan pembatasan core AFK aktif (pada CPU ≥6 thread), **auto-pause live DWM preview & polling** saat Main fokus, serta **Smart Conditional RAM Trim** (hanya memangkas RAM AFK saat Free RAM < 2 GB atau beban ≥ 80%). Tersedia pula **Low-End Main Launch Preset** (`Off | G1·45 | G2·60 | G3·60`) dan mode restore **`720p`** (`1280×720`) di sidebar untuk memangkas beban iGPU hingga >50%.
- **Tema Dark / Light, Settings & Auto-Save Sesi:** Semua preferensi (**Dark / Light**, **Auto-Unlock**, **Anti-AFK**, **Auto AFK Saver**, **Hard CPU Cap**, **Low-Spec Launch**, **AFK Window Size**) serta status role & nama akun Roblox aktif otomatis tersimpan dan dipulihkan saat RoMulti dibuka ulang.

## Instalasi

Ekstrak ZIP dan klik dua kali `Install.cmd`. Jalankan RoMulti dari Start menu setelah instalasi. Untuk versi portable, buka `RoMulti.exe` dari folder hasil ekstrak. Tutup RoMulti lewat menu tray sebelum memperbarui instalasi yang sedang berjalan.

Gunakan **Pause Anti-AFK** di tray untuk menghentikan pulse yang sedang berjalan. Tab **Instances** menampilkan hasil profil per instance dan tombol **Retry profile** untuk akun yang dipilih.

## Build dari Source

Jalankan perintah ini di folder repo:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Jalankan `package.ps1` untuk membuat ZIP instalasi x64 di folder `build`.

Jalankan `test.ps1` untuk menguji regresi dengan simulasi Win32 dan file sementara. Tes ini tidak membuka klien Roblox.
