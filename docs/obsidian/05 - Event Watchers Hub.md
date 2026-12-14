---
title: RoMulti — Event Watchers Hub
tags:
  - romulti
  - moc
  - event-watcher
  - extensions
updated: 2026-12-14
---

# Event Watchers Hub

Back to [[00 - RoMulti Home]].

> [!INFO] Dedicated Event Watcher Branch
> All **Event Watcher** add-ons / tools for the RoMulti ecosystem branch directly from this page to keep the Obsidian Graph View clean. Whenever a new Event Watcher is created, add a new note under `Event Watchers/` and link it back to `[[05 - Event Watchers Hub]]`.

## Branch Structure (Graph Tree)

```mermaid
flowchart LR
    Home["00 - RoMulti Home"] --> EWHub["05 - Event Watchers Hub"]
    EWHub --> Clover["Clover Event Watcher"]
    EWHub -.-> FutureEW["Future Event Watcher..."]
```

## Event Watchers Registry

| Name | Target Game | Status | Local Repo | Version |
| :--- | :--- | :--- | :--- | :--- |
| [[Clover Event Watcher]] | Clover Retribution | Active (RoMulti Add-On) | `D:\Roblox\Romulti\CloverEventWatcher` | `v1.6.0` (post-audit) |

## Convention for Adding a New Event Watcher

1. Create a new note at `docs/obsidian/Event Watchers/<Event Watcher Name>.md`.
2. Include frontmatter tags: `romulti`, `event-watcher`, `extension`, plus the game tag.
3. On the first line of the body, link back ONLY to **`[[05 - Event Watchers Hub]]`** (do not clutter Home directly so the graph branches cleanly through this hub).
4. Add a row to the **Event Watchers Registry** table and diagram above.
5. Document: local & GitHub repo, `manifest.json` (`id`, `apiVersion`, `entryAssembly`), detection architecture (OCR / Log Watcher / Discord Webhook), hard constraints, and build/test commands.
