---
title: RoMulti — Knowledge Base Home
tags:
  - romulti
  - moc
  - roblox
  - windows
updated: 2026-12-14
repo: https://github.com/NoOnesZ/RoMulti-RobloxInstance
path: D:\Roblox\Romulti\RoMulti
---

# RoMulti — Project Knowledge Base

> [!INFO] Purpose
> This vault stores long-term memory for the **RoMulti** ecosystem (Windows x64 WPF Roblox Multi-Instance Manager) along with its dedicated **Event Watchers** and **Macros** branches: current state, architecture & technical methods, pitfalls/hard constraints, and release history.

## Map of Content

### Core RoMulti
- [[01 - Current State]] — Latest code status, version, build, unreleased changes, and next steps.
- [[02 - Architecture & Methods]] — Module architecture, feature workflows, and OS/Win32/WPF methods used.
- [[03 - Pitfalls & Hard Constraints]] — Hard constraints (C# 5, PowerShell 5.1, anti-cheat, Roblox/Win32 bugs) that **must be remembered**.
- [[04 - Changelog & Releases]] — Version history, key commits, and GitHub release notes.

### Ecosystem Branches (Extensions & Companion Tools)
- [[05 - Event Watchers Hub]] — Dedicated hub for all **Event Watchers** (every new event watcher branches from here under `Event Watchers/`).
- [[06 - Macros Hub]] — Dedicated hub for all **Macros** (every new macro branches from here under `Macros/`).

## Quick Reference

| Item | Value |
| :--- | :--- |
| **Local Repo (Core)** | `D:\Roblox\Romulti\RoMulti` |
| **GitHub Repo (Core)** | `https://github.com/NoOnesZ/RoMulti-RobloxInstance` |
| **Event Watchers** | See [[05 - Event Watchers Hub]] (`D:\Roblox\Romulti\CloverEventWatcher`) |
| **Macros** | See [[06 - Macros Hub]] (`D:\Roblox\FischMacro`) |
| **Toolchain** | `.NET Framework 4.x` (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, **C# 5**) |
| **Build Exe** | `powershell -ExecutionPolicy Bypass -File .\build.ps1` |
| **Build Package ZIP** | `powershell -ExecutionPolicy Bypass -File .\package.ps1` |
| **Registry Config** | `HKCU\Software\RoMulti` |
| **Roblox Graphics XML** | `%LOCALAPPDATA%\Roblox\GlobalBasicSettings_13.xml` |

> [!WARNING] Do Not Mix Up Repos!
> In the parent folder `D:\Roblox\Romulti\`, there is a sibling project **EventDetector** (`D:\Roblox\Romulti\EventDetector` + `D:\Roblox\Romulti\RoMulti.exe` v1.5.0). **Never overwrite `D:\Roblox\Romulti\RoMulti.exe`** with the standalone binary from `D:\Roblox\Romulti\RoMulti`.
