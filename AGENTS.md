---
description: Project memory, current-state bootstrap, and hard constraints for RoMulti (Windows x64 WPF Roblox Multi-Instance Manager).
---

# RoMulti Project Rules & State Bootstrap

## 1. Mandatory Startup Context (Read Current State First)
Before analyzing bugs, editing code, or planning new features in `D:\Roblox\Romulti\RoMulti`:
1. Read `docs/obsidian/01 - Current State.md` and `docs/obsidian/03 - Pitfalls & Hard Constraints.md` (and `docs/obsidian/02 - Architecture & Methods.md` when touching Win32/DWM/AfkOptimizer/AntiAfk/XML).
2. Run a quick live check (`git status -u` and `git log -n 5 --oneline`) so your understanding reflects both the Obsidian memory notes and any uncommitted local changes.
3. Never confuse this standalone repo (`D:\Roblox\Romulti\RoMulti`) with the sibling repo `D:\Roblox\Romulti\EventDetector` or its binary `D:\Roblox\Romulti\RoMulti.exe`.

## 2. Hard Technical & Safety Constraints
- **Strictly C# 5 syntax** (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` via `build.ps1` / `package.ps1`): NO `?.`, `$""`, `out var`, `is Type var`, or named args before positional `ref`/`out`.
- **PowerShell 5.1 only**: use `;` and check `$LASTEXITCODE` (never `&&`/`||`).
- **100% Anti-Cheat Safe**: zero DLL injection, zero Roblox memory editing, no reliance on restricted rendering FastFlags (`ClientAppSettings.json`), and NEVER set `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` on Roblox Job Objects.
- **Process Safety**: never send `WM_CLOSE` to `RobloxPlayerBeta.exe` (causes Systray cascade closing sibling instances); never kill user's running `RobloxPlayerBeta.exe` or `RoMulti.exe` during build/test.
- **Secrets**: never print, log, or commit GitHub tokens or `romulti-config.json`.

## 3. Keep Obsidian Memory Updated
After completing significant features, bug fixes, audits, or releases:
- Update `docs/obsidian/01 - Current State.md` (version, working tree state, new files/settings, next steps).
- Update `docs/obsidian/02 - Architecture & Methods.md` if new OS/UI methods were introduced.
- Append new releases/milestones to `docs/obsidian/04 - Changelog & Releases.md`, and add any newly discovered gotchas to `docs/obsidian/03 - Pitfalls & Hard Constraints.md`.
