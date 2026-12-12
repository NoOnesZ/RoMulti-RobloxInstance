# RoMulti Extensions System & Clover Event Watcher Add-On Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a native `.NET` DLL Extensions system to RoMulti (1 `Extensions` tab with GitHub Release / local `.zip` install, enable/disable, update, clean uninstall, and shared focus-safety host API) and extract Clover Event Watcher from `EventDetector/Legacy-Windows` into a standalone add-on project (`D:\Roblox\Romulti\CloverEventWatcher`).

**Architecture:** `RoMulti.exe` stays a single x64 .NET Framework 4.x WPF executable exposing `namespace RoMulti.Extensions` (`apiVersion = 1`). Add-ons compile against `RoMulti.exe`, ship as `.zip` packages (`manifest.json` + `.dll`), extract into `%LocalAppData%\RoMulti\Extensions\<id>\app\`, load via in-memory byte arrays (`Assembly.Load(File.ReadAllBytes(...))`) so disk files are never locked on uninstall, and share RoMulti's live theme brushes, instance snapshots, and `PhysicalInputMonitor`-guarded focus borrowing.

**Tech Stack:** C# 5 (`Framework64\v4.0.30319\csc.exe`), .NET Framework 4.x WPF (`PresentationFramework`, `System.Net.Http`, `System.Web.Extensions`, `System.IO.Compression`), Windows WinRT OCR (`Windows.Media.Ocr` — **Clover add-on only**, zero WinRT refs in `RoMulti.exe`), Windows PowerShell 5.1.

**Spec:** [2026-12-13-extensions-and-clover-addon-design.md](file:///D:/Roblox/Romulti/RoMulti/docs/superpowers/specs/2026-12-13-extensions-and-clover-addon-design.md)

## Global Constraints

- Strictly **C# 5** compiled with `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (no `?.`, `$""`, `out var`, `is Type var`, expression-bodied members, or NuGet packages).
- Windows PowerShell 5.1 syntax in all `.ps1` scripts (`;` instead of `&&`).
- `RoMulti.exe` remains a single-file executable with **zero** WinRT `.winmd`, OCR, or Clover-specific dependencies.
- Never modify, move, or delete anything inside `D:\Roblox\Romulti\EventDetector` or `D:\Roblox\Romulti\RoMulti.exe`.
- Zero memory/process injection; never send `WM_CLOSE` to Roblox; never log or print Discord webhook URLs or GitHub tokens; never kill user's running `RobloxPlayerBeta.exe` or `RoMulti.exe`.
- Top navigation bar must not clip or overflow at `MinWidth = 980px`.

## Review Focus

1. **Malicious or malformed `.zip` / `manifest.json`** (zip-slip `../evil.dll`, >25 MB uncompressed or >200 entries, missing `manifest.json`, wrong `apiVersion`, or invalid `id`) -> installer rejects before writing to `%LocalAppData%\RoMulti\Extensions` and deletes temp staging. *(Pinned in Task 2)*
2. **Untrusted or non-GitHub URLs / releases without `.zip` asset** (`http://`, arbitrary host redirect, or GitHub release containing only source zipball) -> rejected with a clear error before downloading or staging. *(Pinned in Task 2)*
3. **Faulty extension throwing during `Initialize`, `CreateView`, `InstancesUpdated`, or `AntiAfkInstanceFocused`** -> caught by fault boundary, marked `Error` in sidebar with Disable/Uninstall available; RoMulti core and `AntiAfkKeeper`'s `finally` focus restoration never fail. *(Pinned in Task 3 & Task 4)*
4. **Focus-lock collision or docked-window borrow attempt** (extension calling `TryBorrowInstanceFocus` during an active Anti-AFK pulse, or targeting `_dockedHwnd`) -> non-blocking lock returns `false` without altering focus or minimizing the Live Stage window. *(Pinned in Task 4)*
5. **Uninstall & same-session update/reinstall of an already-loaded DLL** -> `Uninstall` deletes `<id>\app\` and `<id>\data\` immediately with zero file-lock errors; `Update` preserves `<id>\data\` and sets `PendingRestart = true` when the assembly was already loaded in-memory during the current session. *(Pinned in Task 3)*

---

## File Map

### `D:\Roblox\Romulti\RoMulti\`
- **Create:** `src/ExtensionApi.cs` — Public `RoMulti.Extensions` contracts (`IRoMultiExtension`, `IRoMultiHost`, `ExtensionInstanceSnapshot`, `ExtensionThemePalette`, `ExtensionManifest`, `InstalledExtensionRecord`).
- **Create:** `src/ExtensionInstaller.cs` — Manifest validation, zip-slip-safe staging/extraction, GitHub URL/release resolver & allowlisted HTTPS download, atomic commit/update/uninstall.
- **Create:** `src/ExtensionManager.cs` — In-memory `Assembly.Load(byte[])` loader, `AppDomain.AssemblyResolve` hook, fault-isolated lifecycle & event dispatch, `HasActiveBackgroundWork`.
- **Create:** `src/ExtensionHostContext.cs` — Concrete `IRoMultiHost` implementation + shared `ExtensionFocusLock`.
- **Create:** `src/MainWindow.Extensions.cs` — `Extensions` tab master-detail WPF UI, Add Extension modal (GitHub link + local `.zip`), Trust confirmation modal, Update & Restart banner.
- **Create:** `tests/ExtensionRegressionTests.cs` — Automated unit & end-to-end tests for Tasks 1–4.
- **Modify:** `src/Program.cs` (add `--wait-pid <pid>` restart handoff, version `"1.5.0"`), `src/AssemblyInfo.cs` (`1.5.0.0`), `src/AntiAfkKeeper.cs` (in-focus `onInstanceFocused` callback + reusable `BorrowWindowFocus`), `src/MainWindow.cs` (`_extensionsTab`, `OnLoadedAsync`, `RefreshAsync`, Anti-AFK focus lock, `OnWindowClosing` tray check), `src/MainWindow.Theme.cs` (fire `ThemeChanged` in `ApplyTheme`), `build.ps1`, `test.ps1`.
- **Modify (Task 7):** `docs/obsidian/01 - Current State.md`, `docs/obsidian/04 - Changelog & Releases.md`.

### `D:\Roblox\Romulti\CloverEventWatcher\` (New Standalone Add-On Repo)
- **Create:** `manifest.json`, `.gitignore`, `build.ps1`, `package.ps1`, `test.ps1`, `README.md`.
- **Create:** `src/NativeMethods.cs`, `src/CloverConfig.cs`, `src/EventCatalog.cs`, `src/ChatOcrEngine.cs`, `src/DiscordNotifier.cs`, `src/RobloxLogTracker.cs`, `src/CloverExtension.cs`, `src/CloverView.cs`.
- **Create:** `tests/CloverSelfTests.cs`.

---

### Task 1: Public Extension Contract, Build Refs & Restart Handoff (`RoMulti`)

**Files:**
- Create: `D:\Roblox\Romulti\RoMulti\src\ExtensionApi.cs`
- Modify: `D:\Roblox\Romulti\RoMulti\src\Program.cs:1-52`
- Modify: `D:\Roblox\Romulti\RoMulti\src\AssemblyInfo.cs`
- Modify: `D:\Roblox\Romulti\RoMulti\build.ps1:21-33`
- Modify: `D:\Roblox\Romulti\RoMulti\test.ps1:19-29`
- Test: `D:\Roblox\Romulti\RoMulti\tests\ExtensionRegressionTests.cs`

**Interfaces:**
- Produces in `namespace RoMulti.Extensions`:
  - `public interface IRoMultiExtension : IDisposable` (`string Id { get; }`, `string DisplayName { get; }`, `string Version { get; }`, `bool HasActiveBackgroundWork { get; }`, `void Initialize(IRoMultiHost host)`, `UIElement CreateView()`, `void OnActiveChanged(bool isSelectedInUi)`)
  - `public sealed class ExtensionInstanceSnapshot` (`int ProcessId`, `IntPtr WindowHandle`, `string Label`, `bool IsMain`, `bool IsAfkSaver`, `bool IsDocked`, `string PlaceId`, `bool IsDisconnected`, `DateTime StartTimeUtc`)
  - `public sealed class ExtensionThemePalette` (`bool IsDark`, plus all 16 live `SolidColorBrush` properties matching `MainWindow.Theme.cs`: `BgCanvas`, `BgSurface`, `BgElevated`, `BgHover`, `BorderSubtle`, `TextPrimary`, `TextSecondary`, `AccentBlue`, `AccentBlueBg`, `TealAccent`, `TealBg`, `StatusGreen`, `StatusGreenBg`, `StatusAmber`, `StatusAmberBg`, `StatusRed`, `StatusRedBg`)
  - `public interface IRoMultiHost` (`int ApiVersion { get; }`, `string HostVersion { get; }`, `string ExtensionDataDir { get; }`, `ExtensionThemePalette CurrentTheme { get; }`, `IReadOnlyList<ExtensionInstanceSnapshot> GetInstances()`, `bool TryAcquireFocusLock(string ownerId, string reason, out IDisposable lease)`, `bool TryBorrowInstanceFocus(int processId, string reason, int minIdleMs, Func<Func<bool>, bool> onFocused)`, `bool IsUserPhysicallyActive(int minIdleMs)`, `bool FocusInstanceWindow(int processId)`, `string GetSharedDiscordWebhookUrl()`, `void Log(string level, string message)`, `void ShowNotification(string title, string message, bool isWarning)`, `event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesUpdated`, `event Action<ExtensionThemePalette> ThemeChanged`, `event Action<int, Func<bool>> AntiAfkInstanceFocused`)
  - `public sealed class ExtensionManifest` (`Id`, `Name`, `Version`, `ApiVersion`, `Author`, `Description`, `EntryAssembly`, `EntryType`, `RepoUrl`)
  - `public sealed class InstalledExtensionRecord` (`Id`, `Name`, `Version`, `Author`, `Description`, `EntryAssembly`, `EntryType`, `RepoUrl`, `SourceUrl`, `Enabled`, `PendingRestart`, `InstalledUtc`)
- Produces in `Program`:
  - `internal const string Version = "1.5.0";`
  - `internal static bool TryParseWaitPidArg(string[] args, out int pid)` (parses `--wait-pid <positive-int>`)

- [ ] **Step 1: Write the failing contract & `--wait-pid` test in `tests/ExtensionRegressionTests.cs`**

Create `D:\Roblox\Romulti\RoMulti\tests\ExtensionRegressionTests.cs` with `Main(string[] args)` testing:
- `TestContractDefaults`: verifies `ExtensionApi.CurrentApiVersion == 1`, `Program.Version == "1.5.0"`, and `Program.TryParseWaitPidArg(new[] { "--wait-pid", "12345" }, out pid)` returns `true` with `pid == 12345`, while invalid/missing args return `false`.
Wire `ExtensionRegressionTests.cs` into `test.ps1` (compiling against `src\*.cs` with `System.Net.Http.dll`, `System.Web.Extensions.dll`, `System.IO.Compression.dll`, `System.IO.Compression.FileSystem.dll`).

- [ ] **Step 2: Run `test.ps1` to verify it fails**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'`
Expected: FAIL because `ExtensionApi` and `Program.TryParseWaitPidArg` do not exist yet.

- [ ] **Step 3: Implement `src/ExtensionApi.cs`, update `Program.cs`, `AssemblyInfo.cs`, `build.ps1`, and `test.ps1`**

- Create `src/ExtensionApi.cs` with all public types listed in **Interfaces** above and `public static class ExtensionApi { public const int CurrentApiVersion = 1; }`.
- Update `src/Program.cs`: bump `Version` to `"1.5.0"`, add `TryParseWaitPidArg`, and before creating `AppMutexName`, if `--wait-pid <pid>` is passed, wait up to 8 seconds for that PID to exit (catching `ArgumentException`/`InvalidOperationException`) and retry mutex acquisition briefly (up to 3s) so 1-click extension restart never hits "RoMulti is already running".
- Update `src/AssemblyInfo.cs` to `1.5.0.0` / `1.5.0`.
- Update `build.ps1` `$refs` to include `System.Net.Http.dll`, `System.Web.Extensions.dll`, `System.IO.Compression.dll`, `System.IO.Compression.FileSystem.dll`, and add `"ExtensionApi"` to `$sources`.

- [ ] **Step 4: Run `test.ps1` and `build.ps1` to verify pass**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'; powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\build.ps1' -OutExe 'D:\Roblox\Romulti\RoMulti\build\RoMulti.exe'`
Expected: All existing 40 tests + Task 1 tests PASS; `RoMulti.exe` builds cleanly with 0 warnings/errors.

- [ ] **Step 5: Commit**

```powershell
git -C 'D:\Roblox\Romulti\RoMulti' add src/ExtensionApi.cs src/Program.cs src/AssemblyInfo.cs build.ps1 test.ps1 tests/ExtensionRegressionTests.cs; git -C 'D:\Roblox\Romulti\RoMulti' commit -m "feat(extensions): add public ExtensionApi v1 contract and --wait-pid restart support"
```

---

### Task 2: Extension Package Validator, Zip Extractor & GitHub Release Installer (`RoMulti`)

**Files:**
- Create: `D:\Roblox\Romulti\RoMulti\src\ExtensionInstaller.cs`
- Modify: `D:\Roblox\Romulti\RoMulti\build.ps1:31-32`
- Test: `D:\Roblox\Romulti\RoMulti\tests\ExtensionRegressionTests.cs`

**Interfaces:**
- Consumes: `ExtensionManifest`, `InstalledExtensionRecord`, `ExtensionApi.CurrentApiVersion` from Task 1.
- Produces in `namespace RoMulti`:
  - `public sealed class StagedExtensionPackage : IDisposable` (`ExtensionManifest Manifest`, `string StagingDir`, `string SourceLabel`, `string SourceUrl`, `void Dispose()`)
  - `public sealed class GitHubTarget` (`string Owner`, `string Repo`, `string Tag`, `string DirectZipUrl`)
  - `public sealed class ReleaseCheckResult` (`string LatestVersion`, `string DownloadUrl`, `bool IsNewer`, `string Error`)
  - `public static class ExtensionInstaller`:
    - `public const long MaxUncompressedBytes = 25L * 1024L * 1024L;`
    - `public const int MaxArchiveEntries = 200;`
    - `public static string GetDefaultExtensionsRoot()` (`%LocalAppData%\RoMulti\Extensions`)
    - `public static string ValidateManifest(ExtensionManifest manifest)` (returns `null` if valid, error string otherwise; checks `^[a-z0-9][a-z0-9\-]{1,47}$` for `Id`, `ApiVersion == 1`, non-empty `Name`/`Version`/`EntryAssembly`/`EntryType`, and relative single-path `EntryAssembly` ending with `.dll` with no `..`/root)
    - `public static bool TryParseGitHubTarget(string input, out GitHubTarget target, out string error)` (supports `owner/repo`, `https://github.com/owner/repo`, `.../releases/tag/<tag>`, `.../releases/download/<tag>/<file>.zip`; rejects non-HTTPS or non-GitHub hosts)
    - `public static bool IsAllowedDownloadUri(Uri uri)` (HTTPS only; host allowlist: `github.com`, `api.github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`)
    - `public static string SelectReleaseZipAsset(string releaseJson, out string tagName, out string assetUrl)` (parses GitHub Releases API JSON, ignores zipball/source URLs, prefers `.zip` asset whose name contains `extension` or `clover`/sole `.zip` asset)
    - `public static bool IsVersionNewer(string candidateVersion, string currentVersion)` (normalizes optional leading `v`, compares numeric segments)
    - `public static StagedExtensionPackage StageZipFile(string zipPath, string sourceLabel, string sourceUrl, out string error)` (enforces `MaxUncompressedBytes`, `MaxArchiveEntries`, canonical zip-slip path check, single top-level folder auto-unwrap, validates `manifest.json` + verifies `EntryAssembly` file exists; deletes temp staging on any failure)
    - `public static Task<StagedExtensionPackage> StageFromGitHubAsync(string inputUrl, CancellationToken ct)` (uses TLS 1.2 + `User-Agent: RoMulti/<ver>` + 15s timeout + validates redirect target with `IsAllowedDownloadUri`)
    - `public static Task<ReleaseCheckResult> CheckForUpdateAsync(string repoUrl, string currentVersion, CancellationToken ct)`
    - `public static InstalledExtensionRecord CommitStagedPackage(string extensionsRoot, StagedExtensionPackage staged, bool markPendingRestart, out string error)` (writes `<root>\<id>\app\` atomically while **preserving** `<root>\<id>\data\`, updates `installed.json`)
    - `public static bool UninstallPackage(string extensionsRoot, string extensionId, out string error)` (deletes entire `<root>\<id>\` directory and removes from `installed.json`)
    - `public static List<InstalledExtensionRecord> LoadRegistry(string extensionsRoot)` / `public static void SaveRegistry(string extensionsRoot, IList<InstalledExtensionRecord> records)`

- [ ] **Step 1: Write failing tests in `tests/ExtensionRegressionTests.cs`**

Add tests covering Review Focus #1 and #2:
- `TestManifestValidation`: accepts valid manifest; rejects invalid `Id` (`../bad`, `Bad_Id`), wrong `ApiVersion` (`2`), missing `EntryAssembly`, traversal `EntryAssembly` (`..\a.dll`).
- `TestGitHubUrlParsingAndAllowlist`: parses `NoOnesZ/Clover-Event-Watcher`, `https://github.com/NoOnesZ/Clover-Event-Watcher`, tag URL, and direct release `.zip` URL; rejects `http://github.com/a/b`, `https://evil.example/x.zip`; verifies `IsAllowedDownloadUri` allows only the 4 HTTPS GitHub hosts; verifies `SelectReleaseZipAsset` picks `.zip` asset and returns error when a release has no `.zip` assets.
- `TestZipSlipAndLimitsRejected`: builds a zip containing `../escape.dll` -> `StageZipFile` fails and leaves no stray files; builds a zip with missing `manifest.json` or missing `EntryAssembly` -> fails cleanly.
- `TestStageCommitUpdatePreservesDataAndUninstall`: builds valid zip (both flat root and wrapped single-folder) -> `StageZipFile` -> `CommitStagedPackage` -> writes marker file into `<id>\data\config.json` -> commits v1.1.0 update -> verifies `<id>\data\config.json` still exists and `app\` has v1.1.0 -> `UninstallPackage` removes entire `<id>\` folder and registry entry.

- [ ] **Step 2: Run `test.ps1` to verify it fails**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'`
Expected: FAIL because `ExtensionInstaller` does not exist.

- [ ] **Step 3: Implement `src/ExtensionInstaller.cs` and add `"ExtensionInstaller"` to `build.ps1`**

Use `ZipArchive` (`System.IO.Compression`) to inspect every entry's full canonical target path (`Path.GetFullPath(...)` must start with `stagingFull + Path.DirectorySeparatorChar`), enforce `MaxArchiveEntries` and running uncompressed byte sum `<= MaxUncompressedBytes`, and parse JSON with `JavaScriptSerializer` (`System.Web.Extensions`). Force `ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12` before HTTP calls, disable automatic redirects on `HttpClientHandler` or validate every redirect URI against `IsAllowedDownloadUri` (max 5 hops).

- [ ] **Step 4: Run `test.ps1` and `build.ps1` to verify pass**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'; powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\build.ps1' -OutExe 'D:\Roblox\Romulti\RoMulti\build\RoMulti.exe'`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git -C 'D:\Roblox\Romulti\RoMulti' add src/ExtensionInstaller.cs build.ps1 tests/ExtensionRegressionTests.cs; git -C 'D:\Roblox\Romulti\RoMulti' commit -m "feat(extensions): add zip validator, GitHub release resolver, and package installer"
```

---

### Task 3: In-Memory Extension Manager, Assembly Resolution & Fault Isolation (`RoMulti`)

**Files:**
- Create: `D:\Roblox\Romulti\RoMulti\src\ExtensionManager.cs`
- Modify: `D:\Roblox\Romulti\RoMulti\build.ps1:31-32`
- Test: `D:\Roblox\Romulti\RoMulti\tests\ExtensionRegressionTests.cs`

**Interfaces:**
- Consumes: `IRoMultiExtension`, `IRoMultiHost`, `ExtensionManifest`, `InstalledExtensionRecord` (Task 1), `ExtensionInstaller` (Task 2).
- Produces in `namespace RoMulti`:
  - `internal interface IExtensionHostEvents` (`void RaiseInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)`, `void RaiseThemeChanged(ExtensionThemePalette palette)`, `void RaiseAntiAfkInstanceFocused(int pid, Func<bool> canContinue)`)
  - `public enum ExtensionRuntimeStatus { Disabled, Active, PendingRestart, Error }`
  - `public sealed class ManagedExtension` (`InstalledExtensionRecord Record`, `ExtensionRuntimeStatus Status`, `string ErrorMessage`, `IRoMultiExtension Instance`, `IRoMultiHost Host`, `UIElement CachedView`, `bool LoadedInCurrentSession`)
  - `public sealed class ExtensionManager : IDisposable`:
    - `public ExtensionManager(string extensionsRoot, Func<InstalledExtensionRecord, string, IRoMultiHost> hostFactory, Action<string, string> log)`
    - `public IReadOnlyList<ManagedExtension> Extensions { get; }`
    - `public bool HasActiveBackgroundWork { get; }` (queries each `Active` extension's `HasActiveBackgroundWork` inside `try/catch`)
    - `public void LoadInstalledRegistry()`
    - `public void InitializeAllEnabled()` (calls `Initialize` eagerly for every enabled extension without calling `CreateView()`)
    - `public ManagedExtension InstallOrUpdate(StagedExtensionPackage staged, out string error)` (if the extension ID was already loaded in the current session, commits files with `markPendingRestart: true` and sets `Status = PendingRestart`; otherwise commits and loads immediately)
    - `public bool SetEnabled(string id, bool enabled, out string error)`
    - `public bool Uninstall(string id, out string error)` (disposes instance inside `try/catch`, removes from disk immediately, records ID in `_previouslyLoadedIds` if it had been loaded so a same-session reinstall triggers `PendingRestart`)
    - `public UIElement EnsureViewCreated(string id)` (lazy `CreateView()` with caching + `try/catch` fault capture)
    - `public void NotifyActiveSelection(string selectedId)` (calls `OnActiveChanged(true/false)` safely)
    - `public void NotifyInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)` (dispatches to each `Active` extension's `Host as IExtensionHostEvents` inside `try/catch`)
    - `public void NotifyThemeChanged(ExtensionThemePalette palette)` (dispatches to each `Active` extension's `Host as IExtensionHostEvents` inside `try/catch`)
    - `public void NotifyAntiAfkInstanceFocused(int pid, Func<bool> canContinue)` (dispatches to each `Active` extension's `Host as IExtensionHostEvents` inside `try/catch`, respecting `canContinue`)
    - `public void Dispose()` (disposes all loaded extensions safely and unregisters `AssemblyResolve`)

- [ ] **Step 1: Write failing dynamic-DLL integration tests in `tests/ExtensionRegressionTests.cs`**

In the test runner, dynamically compile two tiny C# 5 test DLLs at test runtime using `CSharpCodeProvider` (or `csc.exe`) referencing the test assembly itself (which contains `ExtensionApi.cs`):
1. `GoodTestAddon.dll` implementing `IRoMultiExtension` (tracks `InitializeCalled`, `CreateViewCalled`, `HasActiveBackgroundWork`, `Disposed`, `InstancesReceived`, `AntiAfkHookPid`).
2. `FaultyTestAddon.dll` whose `Initialize` (and another variant whose `CreateView` / `AntiAfkInstanceFocused`) throws `InvalidOperationException`.

Tests covering Review Focus #3 and #5:
- `TestLoadInMemoryAndUninstallWithoutFileLock`: installs `GoodTestAddon.zip`, verifies `InitializeAllEnabled()` calls `Initialize` WITHOUT calling `CreateView`, verifies `HasActiveBackgroundWork` propagates, verifies `Uninstall()` calls `Dispose()` and deletes `<id>\app\` + `<id>\data\` immediately with zero file lock errors.
- `TestSameSessionReinstallAndUpdateFlagsPendingRestart`: installs `GoodTestAddon` v1.0.0 -> loads -> updates to v1.1.0 -> verifies `<id>\data\` preserved and `Status == PendingRestart` (and same after uninstall + reinstall of same ID in same session).
- `TestFaultyExtensionIsolated`: installs `FaultyTestAddon.zip` alongside `GoodTestAddon.zip` -> `InitializeAllEnabled()` catches the exception, sets faulty addon `Status == Error` with message, while `GoodTestAddon` remains `Active` and receives `InstancesUpdated` and `AntiAfkInstanceFocused`.

- [ ] **Step 2: Run `test.ps1` to verify it fails**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'`
Expected: FAIL because `ExtensionManager` does not exist.

- [ ] **Step 3: Implement `src/ExtensionManager.cs` and add `"ExtensionManager"` to `build.ps1`**

Register `AppDomain.CurrentDomain.AssemblyResolve` once per manager: when `requestedName.Name == "RoMulti"` (or the executing assembly's simple name), return `Assembly.GetExecutingAssembly()`; otherwise check loaded extension `app\` folders for `<Name>.dll` and load via `Assembly.Load(File.ReadAllBytes(path))`. Load entry assembly exclusively via `Assembly.Load(File.ReadAllBytes(dllPath))` so disk files are never locked.

- [ ] **Step 4: Run `test.ps1` and `build.ps1` to verify pass**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'; powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\build.ps1' -OutExe 'D:\Roblox\Romulti\RoMulti\build\RoMulti.exe'`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git -C 'D:\Roblox\Romulti\RoMulti' add src/ExtensionManager.cs build.ps1 tests/ExtensionRegressionTests.cs; git -C 'D:\Roblox\Romulti\RoMulti' commit -m "feat(extensions): add in-memory ExtensionManager with fault isolation and zero-lock uninstall"
```

---

### Task 4: Shared Focus Lock, Host-Owned `TryBorrowInstanceFocus` & `AntiAfkKeeper` In-Focus Hook (`RoMulti`)

**Files:**
- Modify: `D:\Roblox\Romulti\RoMulti\src\AntiAfkKeeper.cs:117-290`
- Create: `D:\Roblox\Romulti\RoMulti\src\ExtensionHostContext.cs`
- Modify: `D:\Roblox\Romulti\RoMulti\build.ps1:31-32`
- Test: `D:\Roblox\Romulti\RoMulti\tests\FocusRegressionTests.cs`, `D:\Roblox\Romulti\RoMulti\tests\ExtensionRegressionTests.cs`

**Interfaces:**
- Consumes: `IRoMultiHost`, `ExtensionInstanceSnapshot`, `ExtensionThemePalette` (Task 1), `AntiAfkKeeper` focus-borrow internals.
- Produces in `AntiAfkKeeper`:
  - `public static AntiAfkPulseResult ExecutePulse(IList<RobloxInstanceInfo> targetInstances, AntiAfkMode mode, bool respectActiveUser, bool allowMainRole, CancellationToken cancellation = default(CancellationToken), Action<int, Func<bool>> onInstanceFocused = null)` (fires `onInstanceFocused(inst.ProcessId, canContinue)` inside `try` right after `PulseFocusedWindow` succeeds and **before** `finally` calls `RestoreBorrowedFocus`, wrapped in `try/catch` so a throwing listener never blocks focus restoration)
  - `public static bool BorrowWindowFocus(IntPtr hwnd, int pid, int minIdleMs, Func<Func<bool>, bool> onFocused, CancellationToken cancellation = default(CancellationToken))` (reuses the exact `IsUserActivelyHoldingInput`, `PhysicalInputMonitor`, `EnsureWindowFocused`, cursor preservation, and `RestoreBorrowedFocus` pipeline for any single target window)
- Produces in `namespace RoMulti`:
  - `public sealed class ExtensionFocusLock` (`bool TryAcquire(string ownerId, string reason, out IDisposable lease)`, `bool IsLocked { get; }`)
  - `public sealed class ExtensionHostContext : IRoMultiHost, IExtensionHostEvents` (implements all `IRoMultiHost` and `IExtensionHostEvents` members; `TryBorrowInstanceFocus` rejects any snapshot where `IsDocked == true`, acquires `ExtensionFocusLock`, and delegates to `AntiAfkKeeper.BorrowWindowFocus`)

- [ ] **Step 1: Write failing focus-hook & focus-lock tests**

- In `tests/FocusRegressionTests.cs`: add a test verifying that when `onInstanceFocused` is supplied to `AntiAfkKeeper.ExecutePulse` and throws an exception while the target window is focused, `AntiAfkKeeper` catches it and **still** restores focus to the original foreground window (`FocusRestoreFailed == false`) without crashing.
- In `tests/ExtensionRegressionTests.cs` (covering Review Focus #3 and #4):
  - `TestFocusLockMutualExclusion`: acquiring `ExtensionFocusLock` twice returns `false` on the second call until the first lease is disposed, then succeeds.
  - `TestHostRefusesDockedWindowBorrow`: calling `ExtensionHostContext.TryBorrowInstanceFocus` for a PID whose `ExtensionInstanceSnapshot.IsDocked == true` returns `false` immediately without invoking `onFocused` or acquiring/altering focus.
  - `TestHostRefusesBorrowWhenFocusLockHeld`: while Anti-AFK holds `ExtensionFocusLock`, `TryBorrowInstanceFocus` returns `false` immediately without invoking `onFocused`.

- [ ] **Step 2: Run `test.ps1` to verify failure**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'`
Expected: FAIL because `onInstanceFocused`, `BorrowWindowFocus`, `ExtensionFocusLock`, and `ExtensionHostContext` do not exist yet.

- [ ] **Step 3: Implement `AntiAfkKeeper` additions and `src/ExtensionHostContext.cs`**

- In `src/AntiAfkKeeper.cs`: add optional `Action<int, Func<bool>> onInstanceFocused = null` parameter to `ExecutePulse` and `ExecutePulseCore`; invoke `if (completed && onInstanceFocused != null && canContinue()) { try { onInstanceFocused(inst.ProcessId, canContinue); } catch { } }` inside `try` before `finally`. Extract shared borrow/restore logic for `BorrowWindowFocus(...)` so there is zero duplicated Win32 focus code.
- Create `src/ExtensionHostContext.cs` implementing `ExtensionFocusLock` (using `Interlocked.CompareExchange` + idempotent `IDisposable` lease) and `ExtensionHostContext : IRoMultiHost`.
- Add `"ExtensionHostContext"` to `build.ps1`.

- [ ] **Step 4: Run `test.ps1` and `build.ps1` to verify pass**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'; powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\build.ps1' -OutExe 'D:\Roblox\Romulti\RoMulti\build\RoMulti.exe'`
Expected: All Focus + State + Extension regression tests PASS.

- [ ] **Step 5: Commit**

```powershell
git -C 'D:\Roblox\Romulti\RoMulti' add src/AntiAfkKeeper.cs src/ExtensionHostContext.cs build.ps1 tests/FocusRegressionTests.cs tests/ExtensionRegressionTests.cs; git -C 'D:\Roblox\Romulti\RoMulti' commit -m "feat(extensions): add host focus lock, TryBorrowInstanceFocus, and in-focus Anti-AFK hook"
```

---

### Task 5: `Extensions` Tab UI, Top-Bar Wiring & Tray Lifecycle (`RoMulti`)

**Files:**
- Create: `D:\Roblox\Romulti\RoMulti\src\MainWindow.Extensions.cs`
- Modify: `D:\Roblox\Romulti\RoMulti\src\MainWindow.cs:462-488,1298-1324,1955-1970,3271-3325,3480-3530`
- Modify: `D:\Roblox\Romulti\RoMulti\src\MainWindow.Theme.cs:80-88`
- Modify: `D:\Roblox\Romulti\RoMulti\build.ps1:31-32`

**Interfaces:**
- Consumes: `ExtensionManager` (Task 3), `ExtensionInstaller` (Task 2), `ExtensionHostContext` & `ExtensionFocusLock` (Task 4).
- Produces in `MainWindow` (`MainWindow.Extensions.cs`):
  - `private UIElement BuildExtensionsPage()` (master-detail layout: left sidebar `260px` with `+ Add` button, installed add-on cards with Status pill, Enable/Disable toggle, Update button when `RepoUrl` set, Uninstall button with confirm; right workspace hosting selected extension's lazy `UIElement`, empty state, disabled/error card, or `Restart RoMulti` banner)
  - `private void InitializeExtensionsHost()` (called once during startup; loads registry + calls `InitializeAllEnabled()`)
  - `private void NotifyExtensionsInstancesUpdated(List<RobloxInstanceInfo> scanned)`
  - `private void NotifyExtensionsThemeChanged()`
  - `private void ShowAddExtensionDialog()` (modal with GitHub URL input + `Browse .zip...` button -> stages package -> displays Trust Confirmation modal with Name/Version/Author/ID/Source + native code warning -> installs on confirm)
  - `private void RestartRoMultiForExtensions()` (sets `_isExiting = true`, launches `Process.GetCurrentProcess().MainModule.FileName` with `--wait-pid <currentPid>`, calls `Close()`)

- [ ] **Step 1: Implement `src/MainWindow.Extensions.cs` and wire `MainWindow.cs` + `MainWindow.Theme.cs` + `build.ps1`**

Key wiring points:
1. **Top bar (`MainWindow.cs:462-488`):** Add `_extensionsTab = CreateSegmentOption("Extensions", "WorkspaceView", false)` inside `navStack` with compact horizontal padding (`Padding(9, 3, 9, 3)` across the 3 nav pills) so top bar fits cleanly at `MinWidth = 980px`. Update tab text to `"Extensions (" + count + ")"` when `count > 0`.
2. **Workspace switching (`MainWindow.cs:1298-1324`):** Add `extensionsPage` to `pages`; switching to `_extensionsTab` calls `SuspendWindowsOverview()`, hides `windows` & `instances`, shows `extensionsPage`, and refreshes the right pane.
3. **Startup & Refresh (`MainWindow.cs`):** Call `InitializeExtensionsHost()` in `OnLoadedAsync()`; call `NotifyExtensionsInstancesUpdated(scanned)` at the end of `RefreshAsync()` (passing `IsDocked = (inst.WindowHandle != IntPtr.Zero && inst.WindowHandle == _dockedHwnd)`).
4. **Anti-AFK Coordination (`MainWindow.cs:3271-3325`):** Acquire `_extensionFocusLock.TryAcquire("anti-afk", "Anti-AFK pulse", out focusLease)` before calling `AntiAfkKeeper.ExecutePulse`; if busy, defer cleanly (same as user busy); pass `_extensionManager.NotifyAntiAfkInstanceFocused` as `onInstanceFocused`.
5. **Theme Live Sync (`MainWindow.Theme.cs:80-88`):** Call `NotifyExtensionsThemeChanged()` at the end of `ApplyTheme(dark)`.
6. **Close-to-Tray & Dispose (`MainWindow.cs:3480-3530`):** Include `(_extensionManager != null && _extensionManager.HasActiveBackgroundWork)` in `keepInTray`; call `_extensionManager.Dispose()` on real shutdown.
7. **Build:** Add `"MainWindow.Extensions"` to `build.ps1`.

- [ ] **Step 2: Run `test.ps1` and `package.ps1` and verify UI rendering at `MinWidth = 980px`**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'; powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\package.ps1'`
Also run a quick headless WPF visual render check (in scratch dir) of `MainWindow` at `980x660` with `Extensions` tab selected to verify zero top-bar clipping and clean Dark/Light layout.
Expected: All tests PASS, `RoMulti.exe` builds cleanly (verify size stays compact, no WinRT refs), zero UI clipping at `980px`.

- [ ] **Step 3: Commit**

```powershell
git -C 'D:\Roblox\Romulti\RoMulti' add src/MainWindow.Extensions.cs src/MainWindow.cs src/MainWindow.Theme.cs build.ps1; git -C 'D:\Roblox\Romulti\RoMulti' commit -m "feat(extensions): add Extensions tab UI, GitHub installer dialog, and lifecycle wiring"
```

---

### Task 6: Standalone Clover Event Watcher Core Port (`D:\Roblox\Romulti\CloverEventWatcher`)

**Files:**
- Create: `D:\Roblox\Romulti\CloverEventWatcher\manifest.json`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\.gitignore`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\build.ps1`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\package.ps1`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\test.ps1`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\README.md`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\NativeMethods.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\CloverConfig.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\EventCatalog.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\ChatOcrEngine.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\DiscordNotifier.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\RobloxLogTracker.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\tests\CloverSelfTests.cs`

**Interfaces:**
- Consumes: `RoMulti.Extensions` compiled into `D:\Roblox\Romulti\RoMulti\build\RoMulti.exe` (via `-RoMultiExe` parameter in `build.ps1`).
- Produces in `namespace CloverEventWatcher`:
  - `CloverConfig` (`WebhookUrl`, `UseSharedRoMultiWebhook`, `PingText`, `PrivateServerCode`, `ScanIntervalSeconds`, `AttachScreenshot`, `AlertOnMapChange`, `BackgroundChatHover`, `WakeChatOnAntiAfk`, `WatchMainToo`, `AutoPeekEnabled`, `AutoPeekIntervalSeconds`, `EventLevels`; `Load(string path)`, `Save(string path)`, `ImportFromLegacyFile(string legacyPath)`) — **no** duplicated `AntiAfk*` properties.
  - `EventCatalog` (all 30+ Clover rules, fuzzy OCR matching, Star broadcasts, Tier 3 intent & glued despawn filtering, dedupe key generation).
  - `ChatOcrEngine` (WinRT `Windows.Media.Ocr` 2-pass color isolation, DualAuto Bottom-Left Kingdom / Top-Left Jungle crop, `PokeChatHoverBackground`, frozen-capture detection).
  - `DiscordNotifier` (rich embed + multipart screenshot upload + retry/rate-limit handling, never logging webhook URLs).
  - `RobloxLogTracker` (PlaceId + JobId + DirectJoinUri + Clover Library `14891672511` map-change detection).

- [ ] **Step 1: Initialize `D:\Roblox\Romulti\CloverEventWatcher` repo skeleton and port core tests**

Create folder `D:\Roblox\Romulti\CloverEventWatcher` (`git init`), `.gitignore` (ignoring `build/`, `*.bak`, `*config*.json`), `manifest.json` (`id: "clover-event-watcher"`, `version: "1.0.0"`, `apiVersion: 1`, `entryAssembly: "CloverEventWatcher.dll"`, `entryType: "CloverEventWatcher.CloverExtension"`), and `tests/CloverSelfTests.cs` porting all Clover-specific unit tests from `D:\Roblox\Romulti\EventDetector\Legacy-Windows\tests\SelfTest.cs` (config round-trip + legacy `romulti-config.json` import, `EventCatalog` matching & typos, Star broadcasts, Vampire Castle ignore, Tier 3 intent & glued despawns, dedupe & retry, compact Discord payload, frozen capture check — excluding legacy Multi-Instance/Anti-AFK tests). Create `test.ps1`.

- [ ] **Step 2: Run `CloverEventWatcher\test.ps1` to verify failure**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\CloverEventWatcher\test.ps1'`
Expected: FAIL because `src/*.cs` files are not ported yet.

- [ ] **Step 3: Port core Clover modules cleanly into `CloverEventWatcher\src\`**

Port `NativeMethods.cs` (trimmed strictly to OCR capture `PrintWindow`/`GetClientRect`/`GetWindowRect`/`IsIconic`/`DwmGetWindowAttribute` + `PostMessage`/`WM_MOUSEMOVE` + `SendInput` for in-focus `WakeChat` keystroke — **no** `SetForegroundWindow`/`AttachThreadInput`/`WH_KEYBOARD_LL`), `CloverConfig.cs`, `EventCatalog.cs`, `ChatOcrEngine.cs`, `DiscordNotifier.cs`, and `RobloxLogTracker.cs` from `EventDetector/Legacy-Windows/src/` (read-only source; never touch `EventDetector/`), changing namespace to `CloverEventWatcher` and removing all legacy Multi-Instance/AFK Saver/Anti-AFK coupling.

- [ ] **Step 4: Run `CloverEventWatcher\test.ps1` to verify pass**

Run: `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\CloverEventWatcher\test.ps1'`
Expected: All Clover self-tests PASS.

- [ ] **Step 5: Commit in `CloverEventWatcher`**

```powershell
git -C 'D:\Roblox\Romulti\CloverEventWatcher' add .gitignore manifest.json test.ps1 src tests; git -C 'D:\Roblox\Romulti\CloverEventWatcher' commit -m "feat: port Clover Event Watcher core OCR, catalog, log tracker, and Discord notifier"
```

---

### Task 7: Clover Integrated WPF Extension UI, Packaging & End-to-End Verification

**Files:**
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\CloverExtension.cs`
- Create: `D:\Roblox\Romulti\CloverEventWatcher\src\CloverView.cs`
- Modify: `D:\Roblox\Romulti\CloverEventWatcher\build.ps1`, `package.ps1`, `README.md`
- Modify: `D:\Roblox\Romulti\RoMulti\tests\ExtensionRegressionTests.cs` (optional end-to-end load check if built zip exists)
- Modify: `D:\Roblox\Romulti\RoMulti\docs\obsidian\01 - Current State.md`, `04 - Changelog & Releases.md`

**Interfaces:**
- Consumes: `IRoMultiExtension`, `IRoMultiHost`, `ExtensionInstanceSnapshot`, `ExtensionThemePalette` from `RoMulti.exe`, plus all Task 6 Clover modules.
- Produces:
  - `public sealed class CloverExtension : IRoMultiExtension` (decoupled background watcher engine + timer + dedupe state; `HasActiveBackgroundWork` returns `true` iff watcher is ON; starts **OFF** on fresh startup; subscribes to `host.InstancesUpdated` & `host.AntiAfkInstanceFocused` for `WakeChatOnAntiAfk`; uses `host.TryBorrowInstanceFocus` for `AutoPeek`; lazy `CreateView()` returns `CloverView`)
  - `CloverView : UserControl` (themed with live `ExtensionThemePalette` brushes: Watcher ON/OFF toggle + status pill, Discord Webhook input with `Use RoMulti Webhook` checkbox + `Test Webhook`, Ping Text, Private Server Code, Scan Interval / AutoPeek / WatchMain / BackgroundChatHover / WakeChatOnAntiAfk / AlertOnMapChange / AttachScreenshot toggles, `Import Legacy Config...` button, `Test Capture Now` + live OCR crop preview & detected text, interactive 30+ Clover Rules list cycling `Ping` / `Normal` / `Ignore`, and recent event alert log).
  - `build\CloverEventWatcher-1.0.0.zip` containing `manifest.json` + `CloverEventWatcher.dll` ready for GitHub Releases.

- [ ] **Step 1: Implement `CloverExtension.cs`, `CloverView.cs`, `build.ps1`, `package.ps1`, and `README.md`**

Ensure `CloverExtension` never touches WPF controls from background scan threads (marshals UI updates via `Dispatcher.BeginInvoke` only if `_view != null`), handles `AutoPeek` strictly via `host.TryBorrowInstanceFocus(pid, "Clover AutoPeek", 15000, canContinue => ...)` (skipping `IsDocked` / `IsDisconnected`), and handles `WakeChatOnAntiAfk` strictly inside `host.AntiAfkInstanceFocused` checking `canContinue()`.

- [ ] **Step 2: Build both `RoMulti` and `CloverEventWatcher` packages**

Run:
```powershell
powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\package.ps1'; powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\CloverEventWatcher\package.ps1'
```
Expected: `RoMulti\build\RoMulti.exe`, `RoMulti\build\RoMulti-1.5.0-x64.zip`, and `CloverEventWatcher\build\CloverEventWatcher-1.0.0.zip` all build with 0 errors and print SHA-256 hashes.

- [ ] **Step 3: Run full test suites + real end-to-end load/UI/uninstall test of `CloverEventWatcher-1.0.0.zip` inside `RoMulti`**

Run:
1. `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\RoMulti\test.ps1'`
2. `powershell -ExecutionPolicy Bypass -File 'D:\Roblox\Romulti\CloverEventWatcher\test.ps1'`
3. End-to-end verification script (in scratch dir) that passes `D:\Roblox\Romulti\CloverEventWatcher\build\CloverEventWatcher-1.0.0.zip` through `RoMulti`'s real `ExtensionInstaller.StageZipFile` -> `ExtensionManager.InstallOrUpdate` -> `EnsureViewCreated` (on STA WPF thread, verifying `CloverView` renders cleanly in Dark & Light themes) -> toggles Watcher ON/OFF verifying `HasActiveBackgroundWork` flips `false -> true -> false` -> calls `ExtensionManager.Uninstall("clover-event-watcher")` verifying zero files remain and zero file-lock errors.

Expected: All tests PASS.

- [ ] **Step 4: Sync Obsidian notes (`01 - Current State.md`, `04 - Changelog & Releases.md`) and commit**

Update `D:\Roblox\Romulti\RoMulti\docs\obsidian\01 - Current State.md` & `04 - Changelog & Releases.md` with `v1.5.0` Extensions system & standalone `CloverEventWatcher` add-on, then commit cleanly in both `RoMulti` and `CloverEventWatcher` (do **not** push or create GitHub releases until user asks).
