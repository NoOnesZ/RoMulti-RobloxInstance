---
title: RoMulti — Knowledge Base Home
tags:
  - romulti
  - moc
  - roblox
  - windows
updated: 2026-12-13
repo: https://github.com/NoOnesZ/RoMulti-RobloxInstance
path: D:\Roblox\Romulti\RoMulti
---

# RoMulti — Project Knowledge Base

> [!INFO] Purpose
> Vault ini menyimpan memori jangka panjang untuk project **RoMulti** (Windows x64 WPF Roblox Multi-Instance Manager): state terbaru, arsitektur & metode teknis yang dipakai, daftar bug/batasan keras agar tidak terulang, dan riwayat release.

## Peta Catatan (Map of Content)

- [[01 - Current State]] — Status terbaru kode, versi, build, perubahan yang belum di-release, dan langkah berikutnya.
- [[02 - Architecture & Methods]] — Arsitektur modul, alur kerja fitur, serta metode OS/Win32/WPF yang dipakai.
- [[03 - Pitfalls & Hard Constraints]] — Batasan keras (C# 5, PowerShell 5.1, anti-cheat, bug Roblox/Win32) yang **wajib diingat**.
- [[04 - Changelog & Releases]] — Riwayat versi, commit penting, dan catatan rilis GitHub.

## Quick Reference

| Item | Nilai |
| :--- | :--- |
| **Repo Lokal** | `D:\Roblox\Romulti\RoMulti` |
| **GitHub Repo** | `https://github.com/NoOnesZ/RoMulti-RobloxInstance` |
| **Add-On Repo (Clover)** | `D:\Roblox\Romulti\CloverEventWatcher` (`https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher`, `v1.6.0`) |
| **Toolchain** | `.NET Framework 4.x` (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, **C# 5**) |
| **Build Exe** | `powershell -ExecutionPolicy Bypass -File .\build.ps1` |
| **Build Package ZIP** | `powershell -ExecutionPolicy Bypass -File .\package.ps1` |
| **Registry Config** | `HKCU\Software\RoMulti` |
| **Roblox Graphics XML** | `%LOCALAPPDATA%\Roblox\GlobalBasicSettings_13.xml` |

> [!WARNING] Jangan Salah Repo!
> Di folder induk `D:\Roblox\Romulti\` ada sibling project **EventDetector** (`D:\Roblox\Romulti\EventDetector` + `D:\Roblox\Romulti\RoMulti.exe` v1.5.0). **Jangan pernah menimpa `D:\Roblox\Romulti\RoMulti.exe`** dengan binary standalone dari `D:\Roblox\Romulti\RoMulti`.
