# Background Desktop (Part 2) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One saved *Desktop AFK* card in RoMulti opens a background Windows desktop with only Roblox and the chosen extensions, so the main account fishes while the owner uses the PC.

**Architecture:** RoMulti (main desktop) owns setup, view, card and alerts. It starts the same exe in the child session with `--background-session`; that process is a small dedicated window (extensions, Roblox start, Anti-AFK, cleanup), not a second full RoMulti. The two talk over a named pipe. Decisions live in small static classes without side effects, so they are tested without a session.

**Tech Stack:** C# 5, `csc.exe` (.NET Framework 4.8), WPF, `WindowsFormsHost` + the Remote Desktop ActiveX control, WTS API, Task Scheduler COM, Windows Firewall COM, named pipes. PowerShell 5.1 for scripts.

**Spec:** `docs/superpowers/specs/2026-12-23-background-session-design.md`. Tested reference code (not product code): `D:\Roblox\ChildSessionProbe` (`Probe.cs`, `Lab.cs`, `LabFish.cs`, `LabRules.cs`, `lab-setup.ps1`). Measurements: `lab\results.md` there.

## Global Constraints

- C# 5 only: no `?.`, `$""`, `out var`, `is T x`, expression bodies, `nameof`. New product files are added to the list in `build.ps1`.
- Build has zero warnings with `/warn:4`. `test.ps1` stays green (start: exit 0, 99 PASS lines, 8 s).
- Never: inject into Roblox, edit its memory, `SetParent` or own a Roblox window, send it `WM_CLOSE`, set `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`.
- Never kill the owner's RoMulti or Roblox. Never overwrite `RoMulti.exe` in the repo folder or in `D:\Roblox\Romulti`: build with `build.ps1 -OutExe D:\Roblox\FischSlotTest\dev\RoMulti.exe`.
- Automated tests touch only temp folders: not `HKLM`, `HKCU\Software\RoMulti`, `%LOCALAPPDATA%\RoMulti` or the Roblox settings file.
- Live steps with the dev build use the owner's real settings and extensions: the owner closes their RoMulti first, and RoMulti data, `HKCU\Software\RoMulti` and the Roblox settings file are backed up before and compared after.
- Programs are closed only in the child session, checked again right before each close.
- Remote Desktop is never on while the block rules or the firewall are missing, unless it was on before setup.
- RoMulti never asks for, reads, logs or stores the Windows password. Never print or log a Discord webhook or `romulti-config.json`.
- No Windows system file is changed. FischMacro and Clover sources are not changed.
- UI text is English, Dark and Light theme. No tab is added; "Windows" becomes "Desktops".
- Values: desktop 1280×720; Graphics 1; 30 FPS; Roblox below normal priority; session copy at normal priority; RAM warn < 5.0 GB, block < 4.0 GB; guard warn < 1.0 GB, stop < 0.4 GB for 30 s, 3 min grace after Roblox start and after each join; macro *working* < 60 s; notify and allow Anti-AFK at 3 min; startup app cleanup 90 s; input wait 90 s; self sign-out after 10 min without a view; reconnect 3 times; code 516 before sign-in retried twice.
- **Owner's decision (2026-12-23): no branch, no commit.** Everything stays as uncommitted changes in the working folder, so the owner reviews it under changed files. "Commit" in a step means: save a patch of the finished task in the git-ignored folder `.superpowers/sdd/`. **No push, no pull request, no release, no version bump.**

## Review Focus

1. **Anti-AFK on a window that stays docked.** Today a docked Roblox gets no pulse. With "stays until released" it must get one when it is not the window in use, or the account is kicked for being idle (Task 9).
2. **Anti-AFK or Clover borrowing focus from an out-of-sight Roblox** must not bring RoMulti in front of the owner's game (Task 9).
3. **The owner changes Roblox graphics while the background Roblox runs.** The new value must survive, not the one from before Start (Task 3).
4. **Setup fails half way, or is cancelled.** Remote Desktop is off again or still blocked, and the card says what happened (Task 1).
5. **A damaged `cards.json` or a full disk.** Cards are never silently replaced by an empty list; the extension settings used today stay unchanged (Task 5).

---

### Task 1: Windows setup, repair and removal

**Files:** Create `src/BackgroundSetup.cs`, `tests/BackgroundRegressionTests.cs`. Modify `src/Program.cs` (first branch in `Main`, before the mutex), `build.ps1` (add file, `/r:System.ServiceProcess.dll`, `/r:$wpf\WindowsFormsIntegration.dll`, `/warn:4 /warnaserror+`), `test.ps1` (same references; fourth block, `/main:RoMulti.BackgroundRegressionTests`).

**Interfaces — Produces:**
- `enum SetupStep { SaveOriginal, CheckFirewall, AddBlockRules, EnableChild, AllowRdp, ServiceAutomatic, StartService, DenyRdp, RestoreChild, ServiceStartType, StopServices, RemoveBlockRules, DeleteSaved }`
- `sealed class SetupOriginal { bool RdpWasOff; bool ChildWasOn; uint ServiceStart; bool ServiceWasRunning; int Port; }`
- `interface ISetupActions { void Do(SetupStep step); SetupOriginal ReadSaved(); SetupOriginal ReadLive(); bool RdpIsOff(); }`
- `BackgroundSetup.EnablePlan(SetupOriginal saved, SetupOriginal live) : List<SetupStep>`, `RemovePlan(SetupOriginal saved) : List<SetupStep>`, `Enable(ISetupActions) : int`, `Remove(ISetupActions) : int`
- `BackgroundSetup.IsProtected(bool rdpOn, bool rdpWasOff, int blockRules, bool firewallOn) : bool`
- `BackgroundSetup.ReadStatus() : BackgroundSetupStatus { bool IsSetUp; bool IsProtected; bool ServiceRunning; string Problem; }` (works without administrator)
- `BackgroundSetup.RequestElevated(string verb) : int` with `enable`, `repair`, `remove`. Results: 0 ok, 1 failed and undone, 2 failed and Remote Desktop still on but blocked, 3 firewall off, 4 a session is running, 5 not administrator, -1 the user declined.

- [ ] **Step 1: Failing tests** `CheckSetupPlans` and `CheckSetupFailures`, with a `FakeSetup : ISetupActions` that records steps and throws at a chosen step:

```csharp
var off = new SetupOriginal { RdpWasOff = true, Port = 3389 };
var on = new SetupOriginal { RdpWasOff = false, ServiceWasRunning = true, Port = 3389 };
var plan = BackgroundSetup.EnablePlan(null, off);
Check(plan[0] == SetupStep.SaveOriginal, "originals are saved first");
Check(plan.IndexOf(SetupStep.AddBlockRules) < plan.IndexOf(SetupStep.AllowRdp), "blocked before Remote Desktop is on");
Check(plan.IndexOf(SetupStep.AllowRdp) < plan.IndexOf(SetupStep.StartService), "setting is on before the service starts");
Check(!BackgroundSetup.EnablePlan(null, on).Contains(SetupStep.AddBlockRules), "no rule for someone who uses Remote Desktop");
Check(!BackgroundSetup.EnablePlan(off, on).Contains(SetupStep.SaveOriginal), "a saved original is never overwritten");
Check(BackgroundSetup.EnablePlan(off, on).Contains(SetupStep.AddBlockRules), "repair trusts the saved original, not the live value");
Check(!BackgroundSetup.RemovePlan(on).Contains(SetupStep.DenyRdp), "removal leaves Remote Desktop on for someone who had it on");

var fake = new FakeSetup(off) { FailAt = SetupStep.StartService };
Check(BackgroundSetup.Enable(fake) == 1 && fake.Rdp == "off" && !fake.HasSaved, "a failed setup is undone completely");
fake = new FakeSetup(off) { FailAt = SetupStep.StartService, FailUndoAt = SetupStep.DenyRdp };
Check(BackgroundSetup.Enable(fake) == 2 && fake.HasRules && fake.HasSaved, "block rules and originals stay when Remote Desktop could not be turned off");
Check(!BackgroundSetup.IsProtected(true, true, 1, true), "one missing rule is not protected");
Check(!BackgroundSetup.IsProtected(true, true, 2, false), "firewall off is not protected");
Check(BackgroundSetup.IsProtected(false, true, 0, false), "Remote Desktop off is safe");
```

- [ ] **Step 2:** Run `powershell -ExecutionPolicy Bypass -File test.ps1`. Expected: build error, `BackgroundSetup` does not exist.
- [ ] **Step 3: Implement.** `Enable` runs its plan; on an exception it runs `Remove`, whose `RemoveBlockRules` and `DeleteSaved` run only when `RdpIsOff()`. Real actions: originals in `HKLM\Software\RoMulti\BackgroundSession` with `CreateSubKey`, value `complete`=1 last (a record without it counts as none); rules `RoMulti-BlockRemoteDesktop-TCP` and `-UDP` through `HNetCfg.FwPolicy2`, all profiles, port from `HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp\PortNumber`; child sessions with `WTSEnableChildSessions`; service with `ServiceController` and `ChangeServiceConfig`. `StopServices` stops `UmRdpService`, `TermService`, `SessionEnv`, only when `TermService` was not running before. `Remove` returns 4 while `WTSGetChildSessionId` reports a session.
- [ ] **Step 4:** `Program.Main` handles `--background-setup <verb>` and exits with the result code; `RequestElevated` starts it with verb `runas` and maps Windows error 1223 to -1.
- [ ] **Step 5:** Run `test.ps1`. Expected: exit 0, all new lines PASS. Build the dev exe. Expected: no warning.
- [ ] **Step 6:** Commit `add guarded setup for the background desktop`.

### Task 2: The view inside WPF — go or no-go

The lab hosted the control in WinForms at 1:1. Inside WPF, scaled, moved to another window, and reconnected is untested, and the rest depends on it.

**Files:** Create `src/BackgroundView.cs`, `src/SessionTask.cs`. Throwaway check: `D:\Roblox\ChildSessionProbe\ViewCheck.cs`, `view-check.ps1` (compiles these product files).

**Interfaces — Produces:**
- `sealed class BackgroundView : IDisposable { FrameworkElement Element; bool IsConnected; void Connect(); void Disconnect(); void SetVisible(bool visible); event Action SignedIn; event Action<int, string> Dropped; }` — `Element` is one `WindowsFormsHost`, moved between windows, never recreated while connected.
- `SessionTask.Run(string exe, string args, int session)`, `SessionTask.Delete()` — task `RoMulti-BackgroundDesktop`, `Settings.Priority = 5`, deleted right after launch.
- `ChildSession.TryGetId(out int id) : bool` (never the own session or 0), `ChildSession.Logoff(int id)`.

- [ ] **Step 1:** Port `RdpHost`, its events and the connect options from `Probe.cs:85-136` and `Lab.cs:135-160` (server `localhost`, 1280×720, CredSSP, SmartSizing, no clipboard, printers, drives or sound, visual effects off, `ConnectToChildSession`).
- [ ] **Step 2:** `ViewCheck`: a WPF window with the view in a 900×506 stage. It starts `Lab.exe shell <pid> "<dir>"` in the session (the agent clicks its own window and reads the picture back) and goes through 10 s phases: `stage`, `hidden`, `hidden+minimized`, `stage-2`, `minimized from outside` (`ShowWindow(SW_MINIMIZE)`, then restore, hide, minimize), `popped out`, `back on stage`, `disconnected`, `reconnected`. Report with `LabRules.PhaseReport`.
- [ ] **Step 3: Live, owner present once for the administrator prompt.** Run setup with the dev exe, then `view-check.ps1`. Expected: 0 lost clicks and 0 failed captures in every phase except `disconnected` and the first 2 s of `reconnected`; one single sign-in in the log; 0 injected clicks on the main desktop. Clicking in the scaled stage by hand hits the right spot.
- [ ] **Step 4: Decide and record in the ledger.** Pop out drops the connection → Pop out reconnects instead of moving. The second minimize breaks the picture → RoMulti goes to the tray instead of minimizing. Losses on the stage or while hidden → **stop and come back to the owner.**
- [ ] **Step 5:** Commit `host the background desktop view in WPF`.

### Task 3: Roblox settings survive a low-graphics start

Fixes a fault that is very likely in *Launch AFK* today and was measured in the lab: Roblox writes the low values back about a minute after start.

**Files:** Modify `src/RobloxGraphicsSettings.cs`, `src/MainWindow.cs` (`CompleteLaunchGraphics` 1303, both launch methods, `OnLoadedAsync`, `OnWindowClosing`). Test: `tests/StateRegressionTests.cs` (`CheckPresetHold`).

**Interfaces — Produces:**
- `RobloxGraphicsSettings.RepairHeldFiles(string path, string backup) : bool` (true when something was put back; the backup stays)
- `RobloxGraphicsSettings.HoldPreset(int pid, DateTime startTimeUtc, Action<string> reportFailure)`; pid 0 holds for 3 minutes
- `RobloxGraphicsSettings.ResumeHold(IList<KeyValuePair<int, DateTime>> running, Action<string> reportFailure)`

- [ ] **Step 1: Failing tests** on temp files (`Props(fps, quality)` builds a settings file):

```csharp
// Start: original 120/3, preset 30/1 written, originals put back, Roblox writes 30/1 again.
Check(RobloxGraphicsSettings.RepairHeldFiles(path, backup) && Read(path) == "120/3", "low values written back by Roblox are repaired");
Check(File.Exists(backup), "the originals stay while Roblox runs");
File.WriteAllText(path, Props(144, 3));                       // the owner chooses 144 in their own Roblox
RobloxGraphicsSettings.RepairHeldFiles(path, backup);
Check(Read(path) == "144/3", "a value the user changed is left alone");
File.WriteAllText(path, Props(30, 1));
RobloxGraphicsSettings.RepairHeldFiles(path, backup);
Check(Read(path) == "144/3", "the user's newest value comes back, not the one from before the start");
File.WriteAllText(path, "<roblox>");
try { RobloxGraphicsSettings.RepairHeldFiles(path, backup); } catch (XmlException) { }
Check(File.Exists(backup), "a half written file keeps the originals");
```

- [ ] **Step 2:** Run `test.ps1`. Expected: build error, method missing.
- [ ] **Step 3: Implement.** For each of the four preset properties: current equals the preset → put the original back; otherwise the current value becomes the new original in the backup. First repair 15 s after the start (measured: Roblox keeps the low values it has read), then every 5 s while a held process runs, again 2 s and 7 s after the last one ended, then delete the backup. A second low-graphics start during a hold writes the preset without touching the originals. `ApplyMainFpsCap` and `ApplyMainSmoothSettings` during a hold also update the held originals. Closing RoMulti repairs once and keeps the backup while a held process runs; the next start repairs and resumes.
- [ ] **Step 4:** Replace the 6-second restore in `CompleteLaunchGraphics` with `HoldPreset`.
- [ ] **Step 5:** Run `test.ps1`. Expected: exit 0, old graphics checks still PASS.
- [ ] **Step 6: Live, no owner needed when no Roblox is open:** start Roblox with the preset, wait 90 s, close it, compare. Expected: the shared file has the values from before. Commit `keep the user's Roblox settings after a low graphics start`.

### Task 4: Each copy manages only its own session

**Files:** Modify `src/Models.cs` (`RobloxInstanceInfo.SessionId`), `src/RobloxHandleEngine.cs` (`ScanRobloxInstances` 79), `src/MainWindow.cs` (`RefreshAsync` 2370, `PruneInstanceState` 2843). Test: `tests/StateRegressionTests.cs` (`CheckSessionFilter`).

**Interfaces — Produces:** `RobloxHandleEngine.ScanRobloxInstances(labels, roles, bool queryAudioMute, List<RobloxInstanceInfo> otherSessions)`; `RobloxHandleEngine.SplitBySession(IList<RobloxInstanceInfo> all, int ownSession, List<RobloxInstanceInfo> others) : List<RobloxInstanceInfo>`; field `MainWindow._otherSessionScan`.

- [ ] **Step 1: Failing test:** with sessions 1, 3, 1 and own session 1, `SplitBySession` returns the two of session 1 in order and puts the other in `others`; an unknown session (-1) counts as another session.
- [ ] **Step 2: Failing test:** two processes started 1 s apart in different sessions with two log files: polling both together gives each its own place id (extends the existing two-launch log check).
- [ ] **Step 3:** Run `test.ps1`. Expected: FAIL. Implement: number the default labels after the split; `RobloxLogWatcher` polls and prunes with **both** lists; everything else uses only the own list.
- [ ] **Step 4:** Run `test.ps1`. Expected: exit 0. Commit `ignore Roblox windows of other Windows sessions`.

### Task 5: Saved card and extensions per card

**Files:** Create `src/DesktopCards.cs`. Modify `src/ExtensionManager.cs`, `src/MainWindow.Extensions.cs`. Test: `tests/ExtensionRegressionTests.cs`.

**Interfaces — Produces:**
- `sealed class DesktopCard { string Id; string Name; bool IsBackground; List<string> ExtensionIds; bool PoppedOut; bool KeepAwake; bool FirstStepsClosed; }`
- `DesktopCardStore.Load(string root, out string problem) : List<DesktopCard>`, `Save(string root, IList<DesktopCard>) : bool`, `DefaultRoot()` = `%LOCALAPPDATA%\RoMulti\Desktops`, `DataDir(root, cardId, extensionId)`, `CopySettingsOnce(string extensionsRoot, string root, DesktopCard card, string extensionId) : string` (error or null), `DeleteCard(string root, string cardId) : string`
- `ExtensionPolicy.TakesMouse(string id) : bool` — true for `fisch-macro` only
- `ExtensionManagerOptions { Func<string, string> DataDirFor; Func<string, bool> EnabledFor; bool ReadOnly; }`, new optional constructor argument
- `ExtensionManager.SetRunningOnCard(string id, string cardName)` (null brings it back); status `ExtensionRuntimeStatus.RunningOnCard`

- [ ] **Step 1: Failing tests:**
  - `TestCardStore`: save and load keeps every field; a damaged `cards.json` is kept as `cards.json.invalid-*`, `problem` is set and the list is empty; card ids are 32 hex characters and `DataDir` rejects anything else.
  - `TestCardSettingsCopy`: copying `fischmacro-config.json` to a background card keeps `SelectedRodName` and drops `FishArea` and `ShakeArea`; the original file is byte-identical; a second call changes nothing; an interrupted copy (temp folder present, target missing) is started again.
  - `TestReadOnlyManager`: with `ReadOnly`, `installed.json` is byte-identical after load, enable and dispose; install and uninstall return an error; the extension gets the folder from `DataDirFor`.
  - `TestRunningOnCard`: the running instance is disposed, `Record.Enabled` stays true, `InitializeAllEnabled` does not start it, clearing starts it again.
- [ ] **Step 2:** Run `test.ps1`. Expected: build error.
- [ ] **Step 3: Implement.** Write through a temp file and `File.Replace`. Copy to a temp folder, then `Directory.Move`. FischMacro replaces missing areas with defaults for the current screen (`FischMacro/src/MacroConfig.cs:214`), so dropping them is safe.
- [ ] **Step 4:** Extensions tab: pill and page say *Running on card "name"*. Uninstall names the card that uses the extension, removes its data there too, and is refused while the background desktop runs.
- [ ] **Step 5:** Run `test.ps1`. Expected: exit 0. Commit `save a desktop card with its own extension settings`.

### Task 6: The copy inside the session

**Files:** Create `src/SessionRules.cs`, `src/SessionLink.cs`, `src/SessionWindow.cs`, `src/ThemePalette.cs` (colour table moved out of the `MainWindow` constructor). Modify `src/Program.cs`, `src/PhysicalInputMonitor.cs` (optional constructor callback `Action<bool> onInput`, argument: injected). Test: `tests/BackgroundRegressionTests.cs`.

**Interfaces — Consumes:** Tasks 2, 4, 5. **Produces:**
- Start arguments: `--background-session <parentPid> <cardId>`; exit code 2 when it is not in another session than its parent. Checked before anything else happens.
- `SessionRules`: `MayRunInSession(int mine, int parent)`, `ShouldClose(int processSession, int mine, int parent, string exePath, string[] allowedDirs)`, `Macro(DateTime nowUtc, DateTime? lastMacroInputUtc) : MacroState { NotStarted, Working, Stopped }`, `AntiAfkMayRun(DateTime nowUtc, DateTime? lastMacroInputUtc)`, `ShouldSignOut(DateTime nowUtc, DateTime? viewLostUtc)`
- `SessionLink`: pipe `RoMulti.Background.<sessionId>`, current user only, one JSON line per request and answer. Verbs `status`, `roblox`, `macro-window`, `extensions`. `SessionLinkClient.Ask(string verb, string argument, int timeoutMs) : SessionStatus` (null when not reachable)
- `sealed class SessionStatus { bool InputReady; bool DesktopGone; int RobloxPid; int SecondsSinceMacro; bool MacroWindowVisible; string[] ExtensionErrors; string Error; }` (-1 = never)

- [ ] **Step 1: Failing tests:** port the eleven `MayRunInSession` and `ShouldClose` checks from `LabRules.cs:105-119`; macro state at 59 s, 60 s and never; Anti-AFK at 179 s no, 180 s yes, never yes; sign-out at 599 s no, 600 s yes, view connected no; a link round trip in one process, a second client after the first closed, and `null` within the timeout when nobody listens.
- [ ] **Step 2:** Run `test.ps1`. Expected: build error. Implement the rules and the link; run again. Expected: exit 0.
- [ ] **Step 3: Implement `SessionWindow`** in this order: check session → ask the desktop shell to exit (`Lab.cs:347-365`) and close startup apps for 90 s (`Lab.cs:261-285`, allowed folders as in the design) → wait for input desktop `Default` → load the card's extensions read-only → listen on the link. `roblox` starts Roblox once with `UseShellExecute=false`, the variables `SDL_XINPUT_ENABLED`, `SDL_JOYSTICK_HIDAPI`, `SDL_JOYSTICK_RAWINPUT`, `SDL_JOYSTICK_WGI` set to `0`, then below normal priority. It never writes the Roblox settings file.
- [ ] **Step 4:** Extensions get only this session's Roblox, with `IsMain` and `IsAfkSaver` both true: Clover then watches it, FischMacro falls back to it. Theme, webhook, saved games and Anti-AFK interval and mode are read from the normal settings; this process never writes `HKCU\Software\RoMulti`.
- [ ] **Step 5:** Injected input outside RoMulti's own pulse counts as the macro. Anti-AFK runs by `AntiAfkMayRun`, without the focus lock when the macro has been silent for 3 minutes. Closing the window hides it; `macro-window` toggles front and back and then focuses Roblox (`LabFish.cs:413-440`). Saved games are buttons in this window.
- [ ] **Step 6: Live with stand-in Roblox** (`lab\fake`), setup from Task 2 still on. Expected: desktop gone, startup apps closed only in that session, status answers within 1 s, FischMacro page readable in Dark and Light, `installed.json` and `HKCU\Software\RoMulti` unchanged; killing the view signs the session out after 10 minutes. Commit `add the RoMulti copy for the background desktop`.

### Task 7: Starting, watching and stopping

**Files:** Create `src/BackgroundDesktop.cs`. Test: `tests/BackgroundRegressionTests.cs`.

**Interfaces — Consumes:** Tasks 1–6. **Produces:**
- `enum BackgroundPhase { Off, OpeningDesktop, Preparing, OpeningRoMulti, OpeningRoblox, Ready, Reconnecting, Stopping, Failed, Leftover }`
- `sealed class BackgroundDesktop : IDisposable { BackgroundPhase Phase; string Message; SessionStatus Status; BackgroundView View; bool IsRunning; event Action Changed; event Action<string> Notify; StartCheck CheckStart(); void Start(DesktopCard card); void OpenRoblox(); void ToggleMacroWindow(); void Adopt(DesktopCard card); void Stop(); }`
- `StartCheck { bool Allowed; bool Warn; bool NeedsSetup; bool NeedsRepair; string Text; }`
- `BackgroundRules.StartRam(double freeGb) : RamAnswer { Ok, Warn, Block }`, `BackgroundRules.Reconnect(bool signedInBefore, int code, int attempts) : bool`; `sealed class MemoryGuard { void Grace(DateTime nowUtc); GuardAnswer Check(DateTime nowUtc, double freeGb); }` with `None, Warn, Stop`; `sealed class MacroAlarm { bool Check(DateTime nowUtc, MacroState state); }`

- [ ] **Step 1: Failing tests:** RAM 5.0 Ok, 4.9 Warn, 4.0 Warn, 3.9 Block; code 516 before sign-in retried twice, not a third time; a drop after sign-in three times; guard: 0.3 GB for 29 s none, 30 s stop, one reading above 0.4 GB starts again, no stop during grace, warn once; alarm: once after 3 minutes and only when the macro worked before, again after it worked again.
- [ ] **Step 2:** Run `test.ps1`. Expected: build error. Implement the rules; run again. Expected: exit 0.
- [ ] **Step 3: Implement the sequence:** protection, Roblox and RAM check → connect → 0.5 s after sign-in start the copy (again at 12 s and 30 s, fail at 60 s) → wait for `InputReady` → apply the preset (Task 3) → `roblox` → hold the preset for that process → *Ready*. The phases are the steps shown to the user. Every failure ends the session and keeps one plain sentence in `Message`; a rejected password shows the fix from the design. No sign-in after 150 s: stop.
- [ ] **Step 4:** While running: status every second; memory guard, with a new grace when the background Roblox joins a place (its log, Task 4); `SetThreadExecutionState` while *Keep PC awake* is on; disconnect alerts by the main RoMulti for that Roblox, labelled "Background"; the macro alarm as a tray notification and, if set, a Discord alert. `Stop` signs out only the child session, then finishes the preset hold.
- [ ] **Step 5: Live with stand-in Roblox:** Start → Ready → Stop three times. Expected: no leftover session, task or process; the settings file unchanged. Kill the dev RoMulti while running and start it again. Expected: phase `Leftover`; `Adopt` shows the desktop again, `Stop` ends it. Commit `run and watch the background desktop`.

### Task 8: The Desktops tab

**Files:** Create `src/MainWindow.Desktops.cs`. Modify `src/MainWindow.cs` (tab name in `BuildTopAppBar`, `WndProc` 311, `StateChanged` in the constructor, `HideToTray` 4288, `OnWindowClosing` 4325, `RestartSelf` 4178, update 2239), `src/MainWindow.Windows.cs` (`BuildWindowOverview`).

**Interfaces — Consumes:** Tasks 5 and 7.

- [ ] **Step 1:** Sidebar: *Cards* above *Other Roblox windows* (today's list). Without a card: `+ Add background desktop`. The dialog has the name, the note about one Roblox login. In part 2 there is one card and its type is Desktop AFK.
- [ ] **Step 2:** Card and stage as in the design sketch: status line, RAM, CPU, free RAM, `Macro window`, `Pop out`, `Stop`, extension ticks with `Settings` (= macro window), `Keep PC awake`, start steps, first-time steps for Fisch Macro (join Fisch → Macro window → F8, place the box → F6) until the user closes them, `Set up`, `Repair`, `Remove setup`. Setup explains the three changes and the password or PIN rule before the administrator prompt. Extension ticks change while running through the `extensions` verb. When RoMulti opens it reads the setup status once; an unprotected setup shows the risk and *Repair* on the card and refuses Start.
- [ ] **Step 3:** Ticking Fisch Macro calls `SetRunningOnCard`; it asks first when the general copy is busy.
- [ ] **Step 4: View rules.** Other card, other tab, tray and minimize hide the view first. `WndProc` handles `SC_MINIMIZE`; `StateChanged` handles a minimize from outside as decided in Task 2. Closing the Pop out window puts the view back.
- [ ] **Step 5: Exit rules.** A running background desktop counts as background work, so closing goes to the tray. Exit, restart, restart as administrator and update ask: stop the background desktop, or cancel. Deleting the card is refused while running, asks otherwise.
- [ ] **Step 6:** Run `test.ps1` and build. Expected: exit 0, no warning. Look at the page at 1040×660 and 1280×820 in both themes with screenshots: nothing cut off, the top bar fits. Commit `add the background desktop card to the Desktops tab`.

### Task 9: Docked Roblox stays until released

**Files:** Create `src/StageDocking.cs`. Modify `src/MainWindow.Windows.cs` (stage buttons 387–393, Esc 535, `SelectAndDockWindow`, `FocusDockedStage`, `ReleaseDockedStage`, `PollDockedStageState`, `SyncDockedWindowToStage`, `SuspendWindowsOverview`), `src/MainWindow.cs` (tab switch 1723–1732, `TileAllWindows` 3748, `IsAntiAfkEligible` 4060), `src/MainWindow.Extensions.cs` 75, `src/NativeMethods.cs` (`SetWinEventHook`). Test: `tests/StateRegressionTests.cs` (`CheckStageDocking`).

**Interfaces — Produces:**
- `StageDocking.OnForeground(bool hostInFront, bool onStageInFront, bool outOfSightInFront, bool focusBorrowed) : StageAction { None, RaiseRoblox, PutHostBehind, ShowOnStage }`
- `StageDocking.OutOfSight(RECT window, RECT virtualScreen) : RECT` (same size and x, below the lowest screen)
- `StageDocking.AntiAfkAllowed(bool isDocked, bool isInFront) : bool`
- `DockRecordStore`: held windows with process id, start time and original place, saved **before** a window is moved

- [ ] **Step 1: Failing tests:**

```csharp
Check(StageDocking.OnForeground(false, false, true, false) == StageAction.ShowOnStage, "activating a hidden docked Roblox shows it on the stage");
Check(StageDocking.OnForeground(false, false, true, true) == StageAction.None, "a borrowed focus never brings RoMulti forward");
Check(StageDocking.OnForeground(true, false, false, false) == StageAction.RaiseRoblox, "RoMulti in front brings the docked Roblox along");
Check(StageDocking.OnForeground(false, false, false, false) == StageAction.None, "another app in front changes nothing");
Check(StageDocking.AntiAfkAllowed(true, false), "a docked Roblox that is not in use still gets Anti-AFK");
Check(!StageDocking.AntiAfkAllowed(true, true), "no pulse into the Roblox the user is playing");
```

  plus: `OutOfSight` with two screens touches neither; a dock record of a reused process id is ignored; restoring returns the exact original place.
- [ ] **Step 2:** Run `test.ps1`. Expected: build error. Implement `StageDocking.cs`; run again. Expected: exit 0.
- [ ] **Step 3: Wire it in.** Several windows can be docked, one is on the stage. Only *Pop out*, *Release*, closing that Roblox and exiting RoMulti release. Drag, maximize, minimize, Esc, another tile, another tab, tray and minimize do not. A new window of the same process docks again; a new process is docked by hand (part 3 adds the rest). *Arrange windows* and *Second monitor* skip docked windows and say how many. *Close All* and *Close* still work.
- [ ] **Step 4:** A foreground event hook (`WINEVENT_OUTOFCONTEXT`, no injection) replaces waiting for the 350 ms poll. Own activations carry a short marker so the two windows never answer each other in a loop. `focusBorrowed` is true while the focus lock or an Anti-AFK pulse is held.
- [ ] **Step 5:** Out-of-sight windows count as docked for AFK size and minimize, but are reported to extensions with `IsDocked=false`, so Clover and Anti-AFK reach them as they do today after a release. The Esc hints and tooltips are corrected.
- [ ] **Step 6: Live with two stand-in windows:** Alt+Tab 20 times, drag, maximize, minimize RoMulti, tray, tabs, switch tiles, kill RoMulti and start it again. Expected: always one unit, no activation loop, after the crash every window is on the screen again. Commit `keep docked Roblox windows with RoMulti until released`.

### Task 10: The real test and the records

- [ ] **Step 1:** Full `test.ps1`, build without warnings, `git diff` read once for secrets and leftover test code.
- [ ] **Step 2: Prepare.** Back up the owner's RoMulti data with `lab-data.ps1 -Backup`, the `HKCU\Software\RoMulti` key and the Roblox settings file. The owner closes their RoMulti and opens the dev build. Fisch Macro 1.0.13 or the owner's newer version is installed there.
- [ ] **Step 3: Sitting with the owner, about 90 minutes, mostly playing.**
  - Check 9: main RoMulti open with another Roblox, F6 in the background view → the macro starts in the background only, 0 injected clicks on the main desktop.
  - Check 4: one hour while the owner plays a demanding game → at least 6.7 fish per minute, memory stable, the game smooth; Win+L for 5 minutes in between. If fishing stops while locked, the card says so.
  - Check 8 if the owner has a controller → the background character does not move.
  - Check 10: after Stop, and again after killing the dev RoMulti in between → the Roblox settings file has the owner's values.
  - Friend check: a copy of the data without a card → no administrator prompt, extension settings unchanged.
- [ ] **Step 4:** Check 4 or 9 fails → stop and come back to the owner. Otherwise *Remove setup* once and compare with the values from before (`lab-setup.ps1 -Status`), then set it up again only if the owner wants to keep using it.
- [ ] **Step 5:** Restore the owner's data and compare. Obsidian, written by Haiku and read back: `01`, `02` (child session, dock rules), `03` (new pitfalls), `Macros/Background Fishing.md`. Commit `document the background desktop`.
- [ ] **Step 6:** Tell the owner what passed, what failed and what is untested. Merging, pushing and releasing are the owner's decision.
