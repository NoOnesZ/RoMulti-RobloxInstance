---
title: RoMulti — Macros Hub
tags:
  - romulti
  - moc
  - macro
  - extensions
updated: 2026-12-24
---

# Macros Hub

Back to [[00 - RoMulti Home]].

> [!INFO] Dedicated Macro Branch
> All **Macro** apps and add-ons (whether standalone or installable as RoMulti extensions) branch directly from this page to keep the Obsidian Graph View clean. Whenever a new Macro is created, add a new note under `Macros/` and link it back to `[[06 - Macros Hub]]`.

## Branch Structure (Graph Tree)

```mermaid
flowchart LR
    Home["00 - RoMulti Home"] --> MacroHub["06 - Macros Hub"]
    MacroHub --> Fisch["FischMacro"]
    MacroHub -.-> FutureMacro["Future Macro..."]
    MacroHub -.-> BgFish["Background Fishing (research)"]
```

## Macros Registry

| Name | Target Game | Packaging Mode | Local Repo | Version |
| :--- | :--- | :--- | :--- | :--- |
| [[FischMacro]] | Roblox Fisch | Standalone `.exe` + RoMulti Extension `.dll` / `.zip` + Android `.apk` | `D:\Roblox\FischMacro` (`NoOnesZ/FischMacro`) | `v1.0.13` (PC, released), `1.0.14` (PC, local, not released) / `android-v1.0.2` |

Background desktop (RoMulti feature, not released): [[Background Fishing]] (works in the working copy, tested live 2026-12-24).

## Mandatory Standards for All Macros
1. **100% External & Anti-Cheat Safe:** **ZERO memory injection**, **ZERO DLL injection**, **ZERO D3D11/Roblox hooking**. All detection uses screen pixel capture / OCR and all actions use standard Win32 `SendInput`.
2. **Decoupled from RoMulti Core:** Macros live in separate projects so core `RoMulti.exe` stays clean and lightweight; RoMulti integration uses the `IRoMultiExtension` v1 contract (manual `.zip` install).
3. **Consistent Toolchain:** `.NET Framework 4.8` (`csc.exe`, **C# 5 only**, `/warn:4 /warnaserror`), 100% English UI, Dark/Light theme support, and automated unit tests.

## Convention for Adding a New Macro
1. Create a new note at `docs/obsidian/Macros/<Macro Name>.md`.
2. Include frontmatter tags: `romulti`, `macro`, `extension`, plus the game tag.
3. On the first line of the body, link back ONLY to **`[[06 - Macros Hub]]`** so the graph branches cleanly through this hub.
4. Add a row to the **Macros Registry** table and diagram above.
5. Document: repo path, `manifest.json`, `src/` layout, tracking/control/calibration methods, game-specific pitfalls, and build + test commands.
