# RoMulti-RobloxInstance

RoMulti is a Roblox multi-instance manager for Windows x64 featuring a **Live Interactive Window Stage**, a **background desktop** for one account and its macro, handle unlocking, AFK Saver RAM/CPU optimization, and system tray integration.

## Key Features

- **Desktops Tab (Live Interactive Stage):**
  - The left sidebar displays **live previews of all open Roblox windows** simultaneously (DWM GPU-composited) complete with **RAM, CPU %, a `DC` badge on disconnect, and a 1-click Mute/Unmute button** on each card.
  - Click any window card to **dock & directly control Roblox on the right-hand stage** (WASD, jump, camera, mouse, and chat work natively).
  - Other windows keep running in the background without being minimized so their live previews stay active.
  - A docked Roblox stays in RoMulti until you click **Release**, which restores its previous position and size, or **Pop Out**, which opens it on the desktop (`Normal | 720p | Fullscreen`).
  - Quick actions **Control**, **Set AFK / Set Main**, **Rename**, **Pop Out**, **Release**, **Close (`✕`)** (hold `Shift` to close immediately without confirmation), and **Wake All** are available directly in the Desktops tab.
- **Background Desktop (one per PC):** Run one Roblox account and its macro on a second, hidden Windows desktop with its own mouse and keyboard, while you keep using your PC.
  - Click **Add background desktop** in the Desktops tab, follow the setup, then click **Start**. The background desktop shows only Roblox, at Graphics 1 and 30 FPS, and keeps its own extensions and extension settings.
  - It uses a feature that is already in Windows: no Windows files are changed and nothing is injected into Roblox.
  - Setup asks for administrator permission once. It turns on Remote Desktop and adds Windows Firewall rules that block it for every other device, so Windows Firewall must be on. **Remove setup** puts the Windows settings back.
  - If you sign in to Windows with a PIN, Windows asks for your account password at each Start. RoMulti never sees or saves it.
  - Needs at least 4 GB of free RAM to start. Tested on one Windows 11 Home PC so far.
- **Game & Private Server Bookmarks (`Games`):** Save your favorite Roblox game URLs, Place IDs, or Private Server links. RoMulti assigns **Main** or **AFK Saver** when Windows returns the newly launched Roblox process identity. For browser-opened Share links, pick the role after the client joins.
- **Disconnect / Crash Detector + Alerts:** Monitors process crashes and tails Roblox logs *read-only* to detect *Error 277 / 273 / 267 / 278* and active **Place IDs**, with Windows Tray notifications and optional **Discord Webhook** alerts.
- **Global Hotkeys (`Ctrl+Alt+1..4`, `P`, `M`):** Quickly jump focus to Account #1–#4, Pause/Resume Anti-AFK, and Mute/Unmute audio directly from in-game.
- **Smart Window Layouts:** Includes **Tile Grid**, **Side-by-Side**, **Main + AFK Strip** (Main 74% left + AFK stacked in 26% right), and **AFK → 2nd Monitor** for dual-monitor setups.
- **Instances Tab:** Lists running Roblox accounts, Main / AFK Saver roles, memory usage, **CPU %**, audio mute state, profile/Place ID/disconnect status, and lock/handle inspection.
- **Extensions Tab (Native `.NET` Add-Ons):** Install, update, disable, or uninstall companion add-ons (such as [Clover Event Watcher](https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher)) directly from a **GitHub Release** link or local **`.zip`** file. Add-ons seamlessly follow Dark/Light themes, share a safe focus-lock with Anti-AFK, load in-memory so uninstalls are instant with zero file locks, and preserve add-on data across updates. When RoMulti opens, it also looks for newer add-on versions on GitHub and shows them on the add-on's **`Update vX.Y.Z`** button.
- **In-App GitHub Self-Updater:** RoMulti checks GitHub Releases silently in the background (or manually via **Settings → Check for Updates**), displays an **`Update vX.Y.Z`** button in the status bar, validates x64 PE binaries, performs an atomic rename-swap with automatic rollback on failure, and restarts without losing settings or installed extensions.
- **Anti-AFK Keeper (Click Only / Movement):** Configure default mode and interval via **Anti-AFK**. In the **Instances** tab, choose **Default (global)**, **Click Only**, **Movement**, or **Off** per instance. Choices persist while the same Roblox process stays running. Automatic pulses wait for two minutes of desktop idle time, and **Pause Anti-AFK** from the tray applies to all instances.
- **RAM, CPU & GPU Saver (Ultra Saver):**
  - Cached `ObjectTypeIndex` handle scanner, Windows `ProcessMemoryPriority` (`VERY_LOW`), `Idle` priority, **Hard CPU Cap (8%) + Core Affinity**, automatic AFK RAM trim every 60 seconds, optional **Auto-minimize AFK**, and 1-click **Optimize RAM**.
  - **Low-Spec AFK Launch (Graphics 1 & 30 FPS):** Automatically applies Graphics 1 + 30 FPS when launching AFK accounts (or via `Launch AFK account` in **Settings** / Tray menu), then restores Main's `GlobalBasicSettings_13.xml` settings and checks them again until that Roblox has closed.
- **Performance Boost (`Boost`):** Dedicated top-bar boost menu separated from Settings:
  - **Performance Mode (Gaming Boost):** Applies `Above Normal` priority and disables `EcoQoS` on Roblox Main, enables Windows **1ms Timer Resolution** + **High Performance Power Plan** (automatically falling back to Windows **Best Performance Power Overlay** on Modern Standby / OEM laptops, auto-restored on exit/crash), registers `RobloxPlayerBeta.exe` to **High Performance GPU**, isolates Main CPU cores when AFK CPU cap + affinity are active (≥6 threads), **auto-pauses live DWM previews & polling** while Main is focused, and uses **Smart Conditional RAM Trim** (< 2 GB free or ≥ 80% load).
  - **Main Target FPS Cap (60–360 FPS):** Choose `Auto | 60 | 120 | 144 | 165 | 240 | 360` FPS to write `FramerateCap` directly into `GlobalBasicSettings_13.xml` without touching graphics quality, plus optional **Low-End Main Graphics Presets** (`Off | G1 · 45 | G2 · 60 | G3 · 60`) and **`720p`** restore mode (`1280×720`).
  - **CPU Turbo Boost (Windows `PERFBOOSTMODE`):** Switch between `Auto`, `Aggressive` (maximum single-core boost while Main runs), and `Cool AFK` (disables Turbo Boost while Roblox runs to cut laptop heat & fan noise during long AFK sessions), with crash-safe auto-restore via `--cpu-cap-guard`.
  - **GPU Driver Boost (NVIDIA / AMD — Zero Injection, Zero Overclocking):** Automatically detects installed driver APIs (`nvapi64.dll` / `amdadlx64.dll`) with zero external DLLs: applies a per-app `RobloxPlayerBeta.exe` NVIDIA DRS profile (**Prefer Max Performance**, **Low Latency**, **High-Perf Textures**) with exact per-setting backup/restore, or enables live AMD **Radeon Anti-Lag & Boost** via ADLX while Main runs (auto-restored on exit/crash).
- **Dark / Light Theme, Settings & Auto-Save Session:** All preferences (**Dark / Light**, **Auto-Unlock**, **Anti-AFK**, **Auto AFK Saver**, **Hard CPU Cap**, **Low-Spec Launch**, **AFK Window Size**) plus active Roblox account roles and custom labels are automatically saved and restored on relaunch.

## Installation

Extract the ZIP and double-click `Install.cmd`. Launch RoMulti from the Start menu after installation. For portable use, run `RoMulti.exe` directly from the extracted folder. Close RoMulti via the tray menu before updating an existing installation.

Use **Pause Anti-AFK** in the tray to stop running pulses. The **Instances** tab shows per-instance profile results and a **Retry profile** button for the selected account.

## Build from Source

Run these commands inside the repository folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Run `package.ps1` to create the x64 installation ZIP inside `build`.

Run `test.ps1` to run regression tests using Win32 simulations and temporary files. These tests do not launch Roblox clients.
