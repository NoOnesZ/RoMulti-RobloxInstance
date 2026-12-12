# RoMulti Extensions System & Clover Event Watcher Add-On — Design Document

**Date:** 2026-12-13  
**Status:** Builder-Checked — Ready for User Approval  
**Scope:** Project (2 connected deliverables: RoMulti Extension Host + Standalone Clover Event Watcher Add-On)

---

## 1. Intent & Why

Clover Retribution Event Watcher currently lives inside an older monolithic fork of RoMulti (`D:\Roblox\Romulti\EventDetector\Legacy-Windows`). Because it was forked directly from an older RoMulti codebase, it missed every RoMulti upgrade through `v1.4.1` (Live Interactive Stage, Performance Mode v2, Dual-Mode Anti-AFK with `PhysicalInputMonitor`, Game Bookmarks, Global Hotkeys, Disconnect Alerts, Dark/Light UI).

At the same time, RoMulti core is intentionally designed as a lightweight, single-file Windows x64 utility (~313 KB) suited for low-end PCs. Future add-ons — starting with **Clover Event Watcher**, and later optional non-injection **Macros** or **other game event watchers** — should not bloat `RoMulti.exe` for everyone or require re-forking RoMulti on every release.

This design introduces a native **Extensions** system inside RoMulti (1 dedicated `Extensions` tab to install from a GitHub link or local `.zip`, enable/disable, update, and uninstall cleanly) and extracts **Clover Event Watcher** out of `Legacy-Windows` into its own standalone add-on project ready to be published on its own GitHub repository.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals
1. **Single `Extensions` Tab in RoMulti:** Add an `Extensions` tab in the top navigation bar (`Windows | Instances | Extensions`) where users manage and interact with all installed add-ons inside one unified window.
2. **GitHub Link Install + Local `.zip` Install + Clean Uninstall:**
   - Users can paste a GitHub repository/release link to download and install an add-on package (`.zip`), or browse a local `.zip` file for offline/dev testing.
   - Users can Enable/Disable, Check for Updates (when installed from GitHub), and Uninstall cleanly (removing the add-on's files from disk without Windows file-lock errors).
3. **Integrated Add-On Experience & Shared Coordination:**
   - Installed add-ons render native WPF UI directly inside the `Extensions` tab and automatically match RoMulti's live Dark/Light theme.
   - Add-ons receive live Roblox instance snapshots (`PID`, `HWND`, `Label`, `Role`, `PlaceId`, `IsDisconnected`, `StartTimeUtc`) and share a **Focus Lock** + **Physical User Activity check** with RoMulti's `AntiAfkKeeper` so add-on actions (such as Clover's `AutoPeek` or a future Macro) never collide with Anti-AFK or interrupt an active player.
4. **Standalone Clover Event Watcher Add-On:**
   - Extract Clover Event Watcher from `EventDetector/Legacy-Windows` into a standalone repo/project (`D:\Roblox\Romulti\CloverEventWatcher`) that builds `CloverEventWatcher-<version>.zip` ready for GitHub Releases.
   - Preserve all Clover Event Watcher capabilities (WinRT 2-pass color-isolation OCR, DualAuto Kingdom/Jungle capture, 30+ Clover rules with `Ping`/`Normal`/`Ignore`, Discord rich embeds + screenshot + PlaceId/JobId/PrivateServerCode, Clover Library map-change alert, BackgroundChatHover, AutoPeek, Live Test Capture preview) while dropping legacy duplicated Multi-Instance / AFK Saver / Anti-AFK code.
5. **Lightweight RoMulti Core:** `RoMulti.exe` stays a single executable with zero WinRT/OCR/Clover dependencies.

### Non-Goals
- Building a Macro add-on in this milestone (only ensuring the extension API cleanly supports future non-injection macro add-ons).
- Modifying, moving, or deleting `D:\Roblox\Romulti\EventDetector` (Android app & `Legacy-Windows` archive remain untouched).
- Multi-language/cross-process plugin runtimes (Python/Rust `.exe` plugins) or OS-level sandboxing of add-on DLLs.
- Cookie storage or any form of Roblox memory/process injection.

### Anti-Goals (Failure Conditions)
- `RoMulti.exe` gaining WinRT `.winmd` or OCR dependencies, or crashing at startup because an installed extension is missing, incompatible, or throws an exception.
- Top navigation bar clipping or overflowing at `MinWidth = 980px`.
- Uninstall failing with `UnauthorizedAccessException` / file-in-use errors because Windows locked a loaded `.dll`.
- Clover's `AutoPeek` / `WakeChat` fighting RoMulti's `AntiAfkKeeper` over window focus or stealing focus while the user is actively typing/playing.
- Logging or exposing Discord webhook URLs or tokens in logs, UI traces, or crash messages.

---

## 3. Hard Technical Constraints

- **Compiler & Runtime:** Strictly **C# 5** compiled via `.NET Framework 4.x` `csc.exe` (`Framework64\v4.0.30319\csc.exe`, x64 WPF, no external NuGet/MSBuild SDKs).
- **Scripts:** Windows PowerShell 5.1 (`;` command chaining, no `&&`).
- **Single-File Host:** `RoMulti.exe` remains a single executable (no separate `RoMulti.Contracts.dll` required next to `RoMulti.exe`). Add-on DLLs compile against `RoMulti.exe` (`/r:RoMulti.exe`) for the `RoMulti.Extensions` contract; at runtime `RoMulti.exe` resolves the `RoMulti` assembly reference to `Assembly.GetExecutingAssembly()` via `AppDomain.CurrentDomain.AssemblyResolve`.
- **Safety Boundaries:** Zero memory/process injection; never send `WM_CLOSE` to Roblox; never kill user's running `RobloxPlayerBeta.exe` or `RoMulti.exe`; never log/print webhooks; never touch `D:\Roblox\Romulti\EventDetector`.

---

## 4. Approaches Considered

### Approach 1 — Native `.NET DLL` Add-On Loaded In-Process *(Selected by User)*
- **Mechanism:** `RoMulti.exe` exposes a small public `RoMulti.Extensions` API. Each add-on is distributed as a `.zip` containing `manifest.json` + `.dll` (plus optional assets), downloaded from a GitHub Release link or selected locally, and extracted into `%LocalAppData%\RoMulti\Extensions\<id>\app\`. RoMulti loads the `.dll` bytes from memory (`Assembly.Load(File.ReadAllBytes(...))`) so files on disk are never locked. The add-on returns a WPF `UIElement` embedded directly inside RoMulti's `Extensions` tab.
- **Pros:** 100% integrated single-window UI, live Dark/Light theme inheritance, zero extra background processes (low-end friendly), zero IPC latency, direct focus-lock coordination with `AntiAfkKeeper`, and clean extraction of Clover (`Legacy-Windows` is already 100% C# WPF).
- **Trade-offs:** Add-ons must target .NET Framework 4.x (C#). Uninstalling immediately deletes all files from disk, and installing/enabling a new add-on works immediately without restarting; however, **upgrading or reinstalling the exact same add-on ID after its DLL was already loaded in the current session** requires 1 RoMulti restart to activate the updated assembly bytes (standard `.NET Framework 4.x` default `AppDomain` limitation; handled with a clear in-UI "Restart RoMulti to apply update" banner + button).

### Approach 2 — Out-of-Process `.exe` Companion + Named Pipe IPC *(Rejected)*
- **Mechanism:** Each add-on runs as a separate `.exe` process communicating over Named Pipe JSON; RoMulti's `Extensions` tab acts as a status launcher.
- **Trade-offs:** Full crash isolation, instant hot-reload on update, and language-agnostic, **but** UI cannot cleanly integrate inside RoMulti's tab (separate window or brittle Win32 cross-process `SetParent` with DPI/focus glitches) and adds extra process/RAM overhead per add-on.

### Approach 3 — Built-In Engines in RoMulti Core + JSON Rule Packs *(Rejected)*
- **Mechanism:** Embed WinRT OCR and future Macro engines inside `RoMulti.exe`; GitHub links only install JSON rules.
- **Trade-offs:** Safest execution model and instant hot-swap, **but** bloats `RoMulti.exe` core with 1,500+ lines of WinRT OCR and future macro code for all users, and prevents add-ons from introducing new detection/automation logic without updating RoMulti core.

---

## 5. System Architecture & Decisions

### 5.1 Extension Package Format (`.zip`)
Every installable add-on package is a `.zip` file containing at its root (or inside a single top-level directory, which the installer unwraps automatically):
- `manifest.json` (required)
- `<entryAssembly>.dll` (required)
- Optional companion `.dll` dependencies or static assets

Example `manifest.json`:
```json
{
  "id": "clover-event-watcher",
  "name": "Clover Event Watcher",
  "version": "1.0.0",
  "apiVersion": 1,
  "author": "NoOnesZ",
  "description": "WinRT OCR event watcher & Discord alerts for Clover Retribution",
  "entryAssembly": "CloverEventWatcher.dll",
  "entryType": "CloverEventWatcher.CloverExtension",
  "repoUrl": "https://github.com/NoOnesZ/Clover-Event-Watcher"
}
```

**Manifest validation rules (our call):**
- `id`: lowercase alphanumeric + hyphens (`^[a-z0-9][a-z0-9\-]{1,47}$`), used as folder name.
- `apiVersion`: must equal `Host.ApiVersion` (`1`); incompatible versions are rejected with a clear message before install/load.
- `entryAssembly` & `entryType`: must be relative single-folder/file paths inside the package and present after validation.
- **Archive safety:** Maximum 25 MB uncompressed, maximum 200 entries, strict canonical path check rejecting any zip-slip (`..` or rooted path) entry before writing to disk.

### 5.2 On-Disk Storage & Lifecycle
- **Base directory:** `%LocalAppData%\RoMulti\Extensions\`
  - `<id>\app\` — extracted package files (`manifest.json`, `.dll`, assets).
  - `<id>\data\` — persistent per-add-on config/settings (e.g., `clover-config.json`).
  - `installed.json` — host registry of installed add-ons (`id`, `enabled`, `sourceUrl`, `installedVersion`, `installedUtc`, `pendingRestart`).
- **Install (fresh ID):** Extract to temp staging folder → validate manifest & entry DLL → confirm trust with user → move staging into `<id>\app\` → register as enabled → load into memory immediately and select in `Extensions` tab.
- **Update (existing ID):** Preserve `<id>\data\`, replace `<id>\app\` atomically (staging → backup/swap). If the old assembly was NOT loaded during this session, load immediately; if it WAS already loaded in-memory, mark `pendingRestart = true` and display an inline banner with a **Restart RoMulti** button (spawns a fresh `RoMulti.exe` process after clean shutdown/mutex release).
- **Disable:** Calls `extension.Dispose()` inside `try/catch`, removes its view from the right pane, sets `enabled = false`. Does not delete `<id>\app\` or `<id>\data\`.
- **Uninstall:** Calls `extension.Dispose()` inside `try/catch`, removes its view, deletes the entire `<id>\` folder (both `app\` and `data\` — safe immediately because DLLs were loaded via `File.ReadAllBytes`), and removes the entry from `installed.json`. If the user later reinstalls the *exact same ID* in the same RoMulti session, RoMulti stages the new files cleanly and prompts a 1-click restart to load the fresh assembly.

### 5.3 GitHub Link Resolution & Security
The **Add Extension** dialog accepts:
1. **GitHub Repository URL** (`https://github.com/<owner>/<repo>` or `<owner>/<repo>`) → fetches `https://api.github.com/repos/<owner>/<repo>/releases/latest` (TLS 1.2 enforced, `User-Agent: RoMulti/<ver>`, 15s timeout), picks the release `.zip` asset (preferring a `.zip` matching `*extension*.zip` or the sole `.zip` asset; ignoring source-code tar/zipballs).
2. **GitHub Release Tag URL** (`https://github.com/<owner>/<repo>/releases/tag/<tag>`) → fetches `/releases/tags/<tag>` and resolves its `.zip` asset.
3. **Direct GitHub Release `.zip` URL** (`https://github.com/<owner>/<repo>/releases/download/<tag>/<file>.zip`) → downloads directly (download redirects restricted to HTTPS on `github.com`, `api.github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`).
4. **Local `.zip` File** via a `Browse .zip...` button in the same dialog (for offline use and local development before pushing to GitHub).

**Trust & Safety Prompt (our call):**
- Before committing any install (GitHub or local `.zip`), RoMulti reads `manifest.json` from the staged archive and shows a confirmation card displaying: **Name**, **Version**, **Author**, **ID**, **Source URL / File**, and a clear warning: *"Add-ons run native .NET code inside RoMulti. Only install extensions from GitHub repositories you trust."*
- **Check for Updates:** Installed extensions with a `repoUrl` show an `Update` / `Check Update` action that queries `/releases/latest` and compares SemVer/tag against the installed version.

### 5.4 Host-Extension Contract (`namespace RoMulti.Extensions` in `RoMulti.exe`)
Public contract compiled directly into `RoMulti.exe` (`ApiVersion = 1`):

- `public interface IRoMultiExtension : IDisposable`
  - `string Id { get; }`
  - `string DisplayName { get; }`
  - `string Version { get; }`
  - `bool HasActiveBackgroundWork { get; }` *(our call: tells RoMulti whether clicking `X` should hide to System Tray instead of exiting — e.g., `true` while Clover Watcher is ON, `false` when OFF)*
  - `void Initialize(IRoMultiHost host);` *(our call: called eagerly on RoMulti startup for enabled extensions, completely decoupled from WPF UI creation so background logic works before the user opens the `Extensions` tab)*
  - `UIElement CreateView();` *(our call: called lazily the first time the user selects the extension in the `Extensions` tab, then cached for the session)*
  - `void OnActiveChanged(bool isSelectedInUi);`
- `public sealed class ExtensionInstanceSnapshot`
  - `int ProcessId`, `IntPtr WindowHandle`, `string Label`, `bool IsMain`, `bool IsAfkSaver`, `bool IsDocked` *(our call: true when currently docked in RoMulti's Live Interactive Stage so add-ons never minimize/re-order it)*, `string PlaceId`, `bool IsDisconnected`, `DateTime StartTimeUtc`
- `public sealed class ExtensionThemePalette`
  - `bool IsDark` + live `SolidColorBrush` references (`BgCanvas`, `BgSurface`, `BgElevated`, `BgHover`, `BorderSubtle`, `TextPrimary`, `TextSecondary`, `AccentBlue`, `AccentBlueBg`, `TealAccent`, `TealBg`, `StatusGreen`, `StatusGreenBg`, `StatusAmber`, `StatusAmberBg`, `StatusRed`, `StatusRedBg`) — since RoMulti's brushes mutate `.Color` live in `ApplyTheme()`, bound add-on UI elements automatically switch Dark/Light instantaneously, plus `ThemeChanged` fires for any custom colors/icons.
- `public interface IRoMultiHost`
  - `int ApiVersion { get; }` (`1`)
  - `string HostVersion { get; }`
  - `string ExtensionDataDir { get; }`
  - `ExtensionThemePalette CurrentTheme { get; }`
  - `IReadOnlyList<ExtensionInstanceSnapshot> GetInstances();`
  - `bool TryAcquireFocusLock(string ownerId, string reason, out IDisposable lease);` *(non-blocking mutual exclusion shared with `AntiAfkKeeper`)*
  - `bool TryBorrowInstanceFocus(int processId, string reason, int minIdleMs, Func<Func<bool>, bool> onFocused);` *(our call: host-owned safe focus borrow that wraps `FocusLock`, `_dockedHwnd` protection, `PhysicalInputMonitor` abort, cursor/minimize preservation, and guarded `RestoreBorrowedFocus` — guarantees v1.4.1 focus-safety parity for Clover's `AutoPeek` and future Macro add-ons without duplicating Win32 focus/hook code)*
  - `bool IsUserPhysicallyActive(int minIdleMs);` *(delegates to `AntiAfkKeeper.IsUserActivelyHoldingInput`)*
  - `bool FocusInstanceWindow(int processId);` *(validates PID ownership before focusing)*
  - `string GetSharedDiscordWebhookUrl();` *(optional helper; never logged)*
  - `void Log(string level, string message);` *(writes to RoMulti Activity Drawer prefixed with `[<ExtensionName>]`)*
  - `void ShowNotification(string title, string message, bool isWarning);` *(System Tray balloon when minimized)*
  - `event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesUpdated;`
  - `event Action<ExtensionThemePalette> ThemeChanged;`
  - `event Action<int, Func<bool>> AntiAfkInstanceFocused;` *(our call: fires synchronously inside `AntiAfkKeeper.ExecutePulseCore` right after `PulseFocusedWindow` succeeds and **before** `RestoreBorrowedFocus`/re-minimize, while `FocusLock` is already held; passes `canContinue` bound to `PhysicalInputMonitor` + foreground ownership + cancellation so Clover's `WakeChatOnAntiAfk` runs in the same single focus window without a double focus flash and aborts immediately on physical user input; listeners must NOT re-acquire `FocusLock` or alter focus)*

**Fault Isolation, Lifecycle & Shutdown:**
- All host calls into an extension (`Initialize`, `CreateView`, `OnActiveChanged`, `HasActiveBackgroundWork`, `Dispose`, and event callbacks including `AntiAfkInstanceFocused`) are wrapped in `try/catch`. Any thrown exception is logged to Activity Drawer, marks the extension state as `Error` with the error summary shown in the right pane, and offers **Disable** / **Uninstall** without affecting RoMulti core or stalling `AntiAfkKeeper`'s `finally` focus restoration.
- Enabled extensions initialize eagerly after `MainWindow` loads (before the `Extensions` tab is visited), while `CreateView()` is deferred until the user selects that extension in the `Extensions` tab.
- **Close-to-Tray:** Clicking `X` hides RoMulti to System Tray if Auto-Unlock, Anti-AFK, an AFK Saver role, **or** any enabled extension reports `HasActiveBackgroundWork == true`; otherwise RoMulti exits cleanly.
- On `MainWindow` closing, RoMulti disposes all active extensions cleanly before exit.
- **Focus Lock Integration:** `AntiAfkKeeper` / `MainWindow`'s Anti-AFK loop acquires the same host focus lock before borrowing focus; if an extension currently holds the lock (via `TryAcquireFocusLock` or `TryBorrowInstanceFocus`), Anti-AFK defers cleanly to the next tick, and vice versa.

### 5.5 UI Layout in RoMulti (`Extensions` Tab)
- **Top Navigation Bar:** `Windows (N)` | `Instances (N)` | `Extensions` (shows count badge when `> 0`, e.g. `Extensions (1)`). Verify zero clipping at `MinWidth = 980px`.
- **Master-Detail Layout inside `Extensions` Tab:**
  - **Left Sidebar (~260px, `BgSurface`):**
    - Header row: `Extensions` title + primary `+ Add` button.
    - Vertical list of installed extension cards showing Name, Version, Status pill (`Active` / `Disabled` / `Restart needed` / `Error`), Enable/Disable toggle, Update button (if `repoUrl` present), and Uninstall button (with confirmation).
    - Empty state card when no extensions are installed explaining how to paste a GitHub link or choose a `.zip`.
  - **Right Workspace (`*`):**
    - Shows the selected enabled extension's `UIElement` view (cached per session so switching tabs doesn't lose extension runtime state/timers!).
    - When disabled, errored, pending restart, or none selected, shows a clean status/instruction card (with Restart button if `pendingRestart`).
- **DWM Thumbnail Coordination:** Switching to the `Extensions` tab suspends the `Windows` tab DWM live stage thumbnails (same as switching to `Instances` tab), keeping CPU/GPU overhead near zero.

### 5.6 Standalone Clover Event Watcher Add-On (`D:\Roblox\Romulti\CloverEventWatcher`)
- **Repository Location (our call, user can adjust):** `D:\Roblox\Romulti\CloverEventWatcher` — completely separate from `D:\Roblox\Romulti\EventDetector` so the Android app and `Legacy-Windows` archive remain intact and Clover Extension can be pushed directly to its own GitHub repository.
- **Files & Build:**
  - `manifest.json`, `build.ps1`, `package.ps1`, `test.ps1`, `README.md`, `.gitignore`
  - `src/`: `CloverExtension.cs` (implements `IRoMultiExtension`), `CloverView.cs` (integrated WPF UI using `ExtensionThemePalette`), `CloverConfig.cs` (`clover-config.json` in `ExtensionDataDir` + explicit `Import Legacy Config...` button to import `romulti-config.json` on demand), `ChatOcrEngine.cs` (WinRT 2-pass color-isolation OCR ported from `Legacy-Windows`), `EventCatalog.cs` (30+ Clover rules ported from `Legacy-Windows`), `DiscordNotifier.cs` (rich embeds + screenshot attachment ported from `Legacy-Windows`), `RobloxLogTracker.cs` (PlaceId + JobId + Clover Library map-change alert), `NativeMethods.cs` (minimal Win32 P/Invoke needed by OCR capture & `PokeChatHoverBackground`).
  - `build.ps1` compiles `CloverEventWatcher.dll` (`/target:library /platform:x64`) referencing `RoMulti.exe` (`-RoMultiExe` param, default `..\RoMulti\build\RoMulti.exe`) + Windows WinRT `.winmd` files (`Windows.Foundation`, `Windows.Globalization`, `Windows.Graphics`, `Windows.Media`, `Windows.Storage`).
  - `package.ps1` packages `manifest.json` + `CloverEventWatcher.dll` into `build\CloverEventWatcher-<version>.zip` + prints SHA-256 checksum ready for GitHub Release upload.
- **What Changes vs `Legacy-Windows`:**
  - **Removed:** Legacy duplicated Multi-Instance unlock, AFK Saver, and Anti-AFK timer/pulse logic (now handled natively by RoMulti v1.4.1+).
  - **Upgraded:** `AutoPeek` uses `host.TryBorrowInstanceFocus` (so RoMulti handles focus-lock, `_dockedHwnd` protection, `PhysicalInputMonitor` abort, and safe focus/minimize restore without duplicating Win32 focus code); `WakeChatOnAntiAfk` listens to `host.AntiAfkInstanceFocused` (running in the same single focus window without double-flashing); watcher engine & timers are decoupled from `CloverView` and default to **OFF** on fresh RoMulti startup *(our call, matching `Legacy-Windows` so it never auto-peeks or alerts unexpectedly)*; UI uses RoMulti's live Dark/Light `ExtensionThemePalette` and fits cleanly inside the right workspace pane; Webhook field supports optional "Use RoMulti Webhook" or Clover-specific override.

---

## 6. What's Left to the Builder

- Exact WPF spacing, typography sizes, and helper reuse inside `MainWindow.Extensions.cs` and `CloverView.cs` (consistent with `MainWindow.Theme.cs` tokens).
- Exact .NET Framework 4.x assembly references added to `RoMulti/build.ps1` (`System.Net.Http.dll`, `System.Web.Extensions.dll`, `System.IO.Compression.dll`, `System.IO.Compression.FileSystem.dll`) — verifying `RoMulti.exe` size remains compact.
- Exact restart handoff implementation when applying an in-place extension update (`--wait-pid <pid>` or single-instance mutex wait loop so the restarted `RoMulti.exe` waits for the old process to release `RoMulti_SingleInstance_AppGuard`).
- Test suite design in `RoMulti/test.ps1` (manifest validation, zip-slip rejection, GitHub URL parsing, in-memory assembly loading & clean file deletion on uninstall, focus-lock mutual exclusion, faulty extension isolation) and `CloverEventWatcher/test.ps1` (porting `EventCatalog` / OCR matching regression tests from `Legacy-Windows/tests/SelfTest.cs`).
- Updating `RoMulti/docs/obsidian/01 - Current State.md` & `04 - Changelog & Releases.md` once shipped.
