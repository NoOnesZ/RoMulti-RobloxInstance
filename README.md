# RoMulti-RobloxInstance

RoMulti is a Roblox multi-instance manager for Windows x64 featuring a **Live Interactive Window Stage**, handle unlocking, AFK Saver RAM/CPU optimization, and system tray integration.

## Key Features

- **Windows Tab (Live Interactive Stage):**
  - The left sidebar displays **live previews of all open Roblox windows** simultaneously (DWM GPU-composited) complete with **RAM, CPU %, a `DC` badge on disconnect, and a 1-click Mute/Unmute button** on each card.
  - Click any window card to **dock & directly control Roblox on the right-hand stage** (WASD, jump, camera, mouse, and chat work natively).
  - Other windows keep running in the background without being minimized so their live previews stay active.
  - Click **Release** (or press `Esc`) to restore the Roblox window to its previous position and size, or click **Pop Out** to open it on the desktop (`Normal | 720p | Fullscreen`).
  - Quick actions **Control**, **Set AFK / Set Main**, **Rename**, **Pop Out**, **Release**, **Close (`✕`)** (hold `Shift` to close immediately without confirmation), and **Wake All** are available directly in the Windows tab.
- **Game & Private Server Bookmarks (`Games ▾`):** Save your favorite Roblox game URLs, Place IDs, or Private Server links. RoMulti assigns **Main** or **AFK Saver** when Windows returns the newly launched Roblox process identity. For browser-opened Share links, pick the role after the client joins.
- **Disconnect / Crash Detector + Alerts:** Monitors process crashes and tails Roblox logs *read-only* to detect *Error 277 / 273 / 267 / 278* and active **Place IDs**, with Windows Tray notifications and optional **Discord Webhook** alerts.
- **Global Hotkeys (`Ctrl+Alt+1..4`, `P`, `M`):** Quickly jump focus to Account #1–#4, Pause/Resume Anti-AFK, and Mute/Unmute audio directly from in-game.
- **Smart Window Layouts:** Includes **Tile Grid**, **Side-by-Side**, **Main + AFK Strip** (Main 74% left + AFK stacked in 26% right), and **AFK → 2nd Monitor** for dual-monitor setups.
- **Instances Tab:** Lists running Roblox accounts, Main / AFK Saver roles, memory usage, **CPU %**, audio mute state, profile/Place ID/disconnect status, and lock/handle inspection.
- **Extensions Tab (Native `.NET` Add-Ons):** Install, update, disable, or uninstall companion add-ons (such as [Clover Event Watcher](https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher)) directly from a **GitHub Release** link or local **`.zip`** file. Add-ons seamlessly follow Dark/Light themes, share a safe focus-lock with Anti-AFK, load in-memory so uninstalls are instant with zero file locks, and preserve add-on data across updates.
- **In-App GitHub Self-Updater:** RoMulti checks GitHub Releases silently in the background (or manually via **Settings ▾ → Check for Updates**), displays an **`Update vX.Y.Z`** button in the status bar, validates x64 PE binaries, performs an atomic rename-swap with automatic rollback on failure, and restarts without losing settings or installed extensions.
- **Anti-AFK Keeper (Click Only / Movement):** Configure default mode and interval via **Anti-AFK ▾**. In the **Instances** tab, choose **Default (global)**, **Click Only**, **Movement**, or **Off** per instance. Choices persist while the same Roblox process stays running. Automatic pulses wait for two minutes of desktop idle time, and **Pause Anti-AFK** from the tray applies to all instances.
- **RAM, CPU & GPU Saver (Ultra Saver):**
  - Cached `ObjectTypeIndex` handle scanner, Windows `ProcessMemoryPriority` (`VERY_LOW`), `Idle` priority, **Hard CPU Cap (8%) + Core Affinity**, automatic AFK RAM trim every 60 seconds, optional **Auto-minimize AFK**, and 1-click **Optimize RAM**.
  - **Low-Spec AFK Launch (Graphics 1 & 30 FPS):** Automatically applies Graphics 1 + 30 FPS when launching AFK accounts (or via `+ Launch AFK` in **Settings ▾** / Tray menu), then restores Main's `GlobalBasicSettings_13.xml` settings.
- **Performance Mode (Low-End Smooth Boost):** Enable from Settings to apply `Above Normal` priority and disable `EcoQoS` on Roblox Main, enable Windows **1ms Timer Resolution** + **High Performance Power Plan** (auto-restored on exit/crash), register active `RobloxPlayerBeta.exe` to **High Performance GPU**, isolate Main CPU cores when AFK CPU cap and core affinity are active (on CPUs with ≥6 threads), **auto-pause live DWM previews & polling** while Main is focused, and use **Smart Conditional RAM Trim** (only trims AFK RAM when Free RAM < 2 GB or load ≥ 80%). Also includes **Low-End Main Launch Presets** (`Off | G1·45 | G2·60 | G3·60`) and **`720p`** restore mode (`1280×720`) in the sidebar to cut iGPU pixel load by >50%.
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
