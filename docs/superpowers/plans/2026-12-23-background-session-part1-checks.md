# Background Session Part 1 (Checks) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Answer checks 1, 2, 3, 5 and 7 of the design with a throwaway lab, so parts 2 and 3 are built on measured facts.

**Architecture:** Extend the existing probe in `D:\Roblox\ChildSessionProbe` with a *lab*: an elevated setup script that can stay on across a restart, a test window with the child session embedded in it, and a small host program inside the session. Synthetic runs need no Roblox; fishing runs use the frozen RoMulti copy. No RoMulti or extension source is changed.

**Tech Stack:** C# 5 with `csc.exe` (.NET Framework 4.x, WinForms), Windows PowerShell 5.1, Remote Desktop ActiveX control, Task Scheduler.

**Spec:** `docs/superpowers/specs/2026-12-23-background-session-design.md` (section "Order of work", Part 1)

## Global Constraints

- **No commit, no push, no release.** `ChildSessionProbe` is not a git repository. Tasks end with a passing check, not a commit.
- Never touch the FischMacro source, `FischMacro\build`, or `D:\Roblox\Romulti\RoMulti\RoMulti.exe`. Use `D:\Roblox\FischSlotTest\RoMulti.exe` (v1.6.0) and `FischMacro-Extension-1.0.13.zip` there.
- Never send input, close programs or start RoMulti in the main session. Never send `WM_CLOSE` to Roblox. Only a Roblox that the lab started in the child session may be ended.
- Remote Desktop may only be on while inbound TCP and UDP 3389 are blocked and Windows Firewall is on for all profiles.
- The owner types the Windows password only into Windows' own prompt. It is never asked in chat, logged or stored.
- Backups can contain a Discord webhook: never print or share them; delete them once the restore is verified.
- Ask the owner right before: the administrator prompt, the restart, the sign-out, and each sitting.
- Text the owner sees in the lab is Indonesian. Compile with `/warn:4 /warnaserror`.
- The desktop is 1280×720. Start limit 3.5 GB free RAM; stop below 0.4 GB for 30 s, not during the first 3 minutes after Roblox starts.

## Facts found while planning

- `TermService` is Manual, has no start trigger, and its permissions do not let a normal user start it. After a restart it would be off, so setup must set it to Automatic. Check 2 becomes: does that work?
- RoMulti restores a pending low-graphics preset when it opens. In the session, RoMulti must therefore be open **before** the preset is applied and Roblox is started. This also holds for part 3.
- FischMacro keeps no catch count. In the last test the in-game money rose by 10 per catch (estimate), about 34 catches in 5 minutes. That is few enough for luck to move a result by about 10%, so close results are repeated.
- Without a taskbar Roblox gets the full 1280×720, so the fish bar box must be placed once again (F8).

## Review Focus

1. The PC restarts or signs out in the middle of a fishing run: the owner's RoMulti data must still come back. → Task 4, Step 1
2. RoMulti is open on the main desktop when a fishing run starts: refuse, change nothing. → Task 4, Step 1
3. The lab crashes after lowering Roblox's graphics: the owner's own settings must come back at the next lab start. → Task 4, Step 3
4. Windows ignores the request to start without a desktop: detect it and use the fallback, do not report success. → Task 2, Step 4
5. The password prompt is cancelled: end cleanly with nothing left running. → Task 2, Step 4

## Files (all in `D:\Roblox\ChildSessionProbe`)

| File | Responsibility |
|---|---|
| `LabRules.cs` (new) | Decisions without side effects: session guard, which programs to close, verdict on catches |
| `Lab.cs` (new) | `LabForm` (test window on the main desktop) and `ShellHost` (inside the session) |
| `Probe.cs` (modify `Main`) | Adds modes `selftest`, `lab`, `shell` |
| `lab-setup.ps1` (new) | Turn the Windows settings on, off, or show them |
| `lab-data.ps1` (new) | Back up and restore RoMulti data around fishing runs |
| `lab-tests.ps1`, `build-lab.ps1` (new) | Tests and build (`Lab.exe`; the old exe stays) |
| `lab\` (new) | Run folders, `results.md`, `LANJUT.md` (what to do next after a restart) |

---

### Task 1: Rules and Windows setup

**Interfaces — produces:**
- `static bool LabRules.MayRunInSession(int mySession, int parentSession)`
- `static bool LabRules.ShouldClose(int procSession, int childSession, int mainSession, string exePath, string[] allowedDirs)`
- `static string LabRules.Verdict(double baselineMean, double[] runs)` → `"pass"`, `"repeat"` or `"fail"`
- `lab-setup.ps1 -Enable | -Restore | -Status`; functions `Get-EnablePlan $state` and `Get-RestorePlan $saved` returning action names

- [ ] **Step 1: Write `selftest` in `LabRules.cs`.** Exit code is the number of failures.

```csharp
Check(!LabRules.MayRunInSession(1, 1));
Check(!LabRules.MayRunInSession(0, 1));
Check(LabRules.MayRunInSession(3, 1));
var ok = new[] { @"C:\Windows", @"C:\Users\x\AppData\Local\Roblox", @"D:\Roblox\FischSlotTest" };
Check(!LabRules.ShouldClose(1, 3, 1, @"C:\Apps\StarDesk.exe", ok));          // main session
Check(!LabRules.ShouldClose(3, 1, 1, @"C:\Apps\StarDesk.exe", ok));          // child id is the main session
Check(LabRules.ShouldClose(3, 3, 1, @"C:\Apps\StarDesk.exe", ok));
Check(!LabRules.ShouldClose(3, 3, 1, @"c:\windows\explorer.exe", ok));
Check(LabRules.ShouldClose(3, 3, 1, @"C:\WindowsFake\a.exe", ok));           // prefix must end at a folder
Check(!LabRules.ShouldClose(3, 3, 1, null, ok));                             // unknown path: leave it
Check(LabRules.Verdict(30, new double[] { 29 }) == "pass");                  // >= 95%
Check(LabRules.Verdict(30, new double[] { 27 }) == "repeat");                // 80-95%
Check(LabRules.Verdict(30, new double[] { 23 }) == "fail");                  // < 80%
Check(LabRules.Verdict(30, new double[] { 26, 28 }) == "pass");              // two runs: mean >= 90%
Check(LabRules.Verdict(30, new double[] { 25, 27 }) == "fail");
```

- [ ] **Step 2: Write `lab-tests.ps1`** (dot-sources `lab-setup.ps1`, which does nothing without a switch; needs no administrator).
  - Remote Desktop originally off (`fDeny=1`): plan is exactly `SaveOriginal, CheckFirewall, AddBlockRules, EnableChild, AllowRdp, ServiceAutomatic, StartService`.
  - Remote Desktop originally on (`fDeny=0`): no `AddBlockRules`, no `AllowRdp`.
  - Original already saved: no `SaveOriginal`.
  - Restore plan for `fDeny=1`: `DenyRdp` before `RemoveBlockRules`; service start type back to `Manual`; services that were Stopped are stopped.
  - Restore plan for `fDeny=0`: Remote Desktop and firewall rules untouched.
- [ ] **Step 3: Run both; they fail** because nothing is implemented.
- [ ] **Step 4: Implement `LabRules.cs`, `lab-setup.ps1` and `build-lab.ps1`.** Reuse the registry, child-session and firewall code of `setelan-sementara.ps1`. Save originals in `HKLM\Software\RoMultiProbe` (administrators only), including the service start type. Any failure during Enable runs Restore. `-Status` works without administrator rights and prints one line per setting plus `SAFE=True|False` (True when Remote Desktop is off, or on with both block rules active and the firewall on).
- [ ] **Step 5: Run `build-lab.ps1`, `Lab.exe selftest`, `lab-tests.ps1`.** Expected: 0 warnings, exit 0, all tests PASS. `lab-setup.ps1 -Status` prints the untouched state and `SAFE=True`.

### Task 2: Lab window and session host (no Roblox)

**Interfaces:**
- Consumes: `LabRules.*`; `RdpHost`, `AgentForm`, `Native`, `Log`, `Mem` from the existing probe
- Produces: `Lab.exe lab <runDir> auto|fish only|desktop`; `Lab.exe shell <parentPid> <runDir>`; files in `runDir`: `lab.log`, `shell.json` (session id, whether `explorer` runs, list of processes), `phases.csv`, `lab.done`

- [ ] **Step 1: `LabForm`.** The session view sits in a panel inside a normal, resizable window and is scaled to fit (`SmartSizing`), at 1280×720. Remote Desktop options: no sound, clipboard, printers, drives, wallpaper, animations or window-drag contents. Retry code 516 twice. Log the seconds from Connect to LoginComplete and whether `CredentialUIBroker` showed a window.
- [ ] **Step 2: Start without a desktop.** With `only`, set `SecuredSettings.StartProgram` to `Lab.exe shell …`. With `desktop`, start the host by scheduled task as `ManualForm.Launch` does, delete the task afterwards, then run the allowlist cleanup for 90 s.
- [ ] **Step 3: `ShellHost`.** Exit with code 2 unless `MayRunInSession` is true. Write `shell.json` after 20 s. In `auto` mode run `AgentForm`, extended with a moving bar redrawn as fast as possible and a fast capture (`LockBits`), and report distinct frames per second.
- [ ] **Step 4: `auto` sequence, about 2 minutes, then sign out the session and write `lab.done`.** If `explorer` runs although `only` was asked, or the host did not start within 45 s, log `ROBLOX-ONLY NOT HONOURED` and continue once with `desktop`. If login fails or is cancelled, log it, end the session if one exists, and close. Ten seconds per phase, recording clicks lost, captures failed and frames per second in `phases.csv`:
  `visible`, `scaled-half`, `panel-hidden`, `panel-hidden+window-minimized`, `window-minimized`, `window-hidden`, `visible-again`.
- [ ] **Step 5: Verify without a session.** `Lab.exe shell <own pid> <dir>` in the main session exits 2 and sends no input; `Lab.exe lab <dir> auto only` with the settings off ends by itself within 60 s with a logged error and no leftover process or task.

### Task 3: Sitting 1 — checks 1, 2 and the first half of 5

Owner's time: about 15 minutes, no Roblox. The Claude app closes at the restart and the sign-out, so write `lab\LANJUT.md` first with the exact next step and the restore command.

- [ ] **Step 1:** Ask, then run `lab-setup.ps1 -Enable` (one administrator prompt). Verify `-Status`: child sessions on, service Automatic and Running, `SAFE=True`.
- [ ] **Step 2:** Ask the owner to save their work, **restart**, sign in **with PIN**, open Claude and write "lanjut".
- [ ] **Step 3: Check 2.** Before anything else record `-Status`. Pass: service Running without administrator, `SAFE=True`.
- [ ] **Step 4: Checks 1 (PIN), 5 and the phases.** Run `auto only`. Pass for check 1: LoginComplete, and the owner confirms no password prompt. Pass for the first half of check 5: `explorer` absent and clicks and captures work.
- [ ] **Step 5: Check 1 (password).** Ask the owner to **sign out**, sign in with the **password** and write "lanjut". Run `auto only` again.
- [ ] **Step 6:** Write the results to `lab\results.md`: prompts, frames per second, and the hidden phase with zero lost clicks and captures, which `fish` mode must use. If no minimized phase is clean, `fish` mode moves the view to a separate hidden window before minimizing; test that as an extra phase.

### Task 4: Fishing mode

**Interfaces — produces:** `lab-data.ps1 -Backup | -Restore | -Status`; buttons in `LabForm` fish mode; `marks.csv` (setting, start/end time, screenshot names), `samples.csv` (free RAM, Roblox RAM/CPU/GPU, session total)

- [ ] **Step 1: `lab-data.ps1`,** from the backup code of `tes-fisch.ps1`. Tests in `lab-tests.ps1` use a temporary folder and a throwaway registry key:
  - Backup, change files and values, Restore: identical hashes and values.
  - Backup while an unrestored backup exists: refuses and keeps the first one.
  - RoMulti running on the main desktop: Backup and Restore refuse and change nothing.
  - After a verified Restore the backup copies are gone.

  Version 1.0.13 is unpacked only if the installed Fisch Macro is older. The fish bar settings of the lab are kept in `lab\fisch-data` and reused. `LabForm` runs `-Status` at start and restores an old backup first.
- [ ] **Step 2: Session start order in `ShellHost`:** RoMulti copy → wait until its window is ready plus 10 s → apply the preset → start Roblox with `--app` → restore the preset 15 s later. Roblox is found with the same three-step search as RoMulti; if it is missing, say so before anything opens.
- [ ] **Step 3: Presets.** Compile RoMulti's `src\RobloxGraphicsSettings.cs` unchanged into `Lab.exe` and use `BeginTemporaryLowSpecLaunch(fps, out note)` and `RestorePendingPreset()`. `LabForm` calls `RestorePendingPreset()` at start and at exit. Test: note the hash of `GlobalBasicSettings_13.xml`, begin at 45 FPS, end `Lab.exe` by force, start it again, hash is unchanged. Run this only while no Roblox is open.
- [ ] **Step 4: Buttons (Indonesian labels).** *Jendela macro* brings the RoMulti copy to the front or sends it to the back and returns focus to Roblox. *Sembunyikan* uses the clean phase from Task 3 and a tray icon. *Mulai ukur / Berhenti ukur* writes a mark and a full screenshot. *Buka ulang Roblox* ends only the Roblox started by the lab and starts it with the chosen preset. *Selesai* ends the session. Lists for FPS (baseline, 60, 45, 30), priority (normal, below normal) and cores (16, 8, 4), applied to that Roblox only.
- [ ] **Step 5: Sampler** every 10 s on the main desktop, plus the RAM guard and the injected-click counter of `ManualForm`. GPU comes from the `GPU Engine` counters of the Roblox process (3D engines, summed); reading them took 4.7 s, so use a background thread.
- [ ] **Step 6: Verify.** Build with 0 warnings; `selftest` and `lab-tests.ps1` pass; the refuse cases leave files, registry and processes unchanged.

### Task 5: Sitting 2 — checks 3 and 5 with Roblox

Owner's time: about 25 minutes. RoMulti closed on the main desktop; at least 3.5 GB free RAM.

- [ ] **Step 1:** Ask, then run `lab-data.ps1 -Backup` and `Lab.exe lab <dir> fish only`. The owner joins Fisch, places the fish bar box (F8) and starts the macro (F6).
- [ ] **Step 2:** Confirm how money relates to catches: one screenshot per second for 60 s, count catches by eye, compare with the money.
- [ ] **Step 3: Check 3.** *Mulai ukur*, *Sembunyikan*, and the owner plays another game for at least 10 minutes with the lab window minimized. *Berhenti ukur*.
- [ ] **Step 4:** Pass for check 3: catches continue for the whole time, 0 injected clicks on the main desktop, and the owner reports no stolen mouse or focus. Pass for check 5: all of this without `explorer` in the session. Record session RAM against the 4.2 GB of the last test.
- [ ] **Step 5:** `lab-data.ps1 -Restore`, verified. **If check 3 fails, stop here, go to Task 7 and report to the owner.**

### Task 6: Sitting 3 — check 7, lowest cost that still fishes

Owner's time: about 75 minutes, mostly waiting; it can be split between settings. Same rod, place and account; the view hidden; 5 minutes per row.

| # | Graphics / FPS | Priority | Cores |
|---|---|---|---|
| 1 | Owner's own settings (baseline A) | normal | 16 |
| 2 | Graphics 1 / 60 | normal | 16 |
| 3 | Graphics 1 / 45 | normal | 16 |
| 4 | Graphics 1 / 30 | normal | 16 |
| 5 | Best of 2–4 | below normal | 16 |
| 6 | Best of 2–4 | best of 4–5 | 8 |
| 7 | Best of 2–4 | best of 4–5 | 4 (only if row 6 passes) |
| 8 | Baseline again (B) | normal | 16 |

- [ ] **Step 1:** Run the rows in order; rows 5–7 need no Roblox restart. Skip an FPS row above the frame rate measured in Task 3, because the macro cannot see more frames than the session shows.
- [ ] **Step 2:** Compute each verdict with `LabRules.Verdict(mean of A and B, runs)`. Run every "repeat" row once more. If A and B differ by more than 15%, the comparison is too noisy: tell the owner and repeat both.
- [ ] **Step 3:** *Maximum* is the passing row with the lowest CPU + GPU + RAM; *Balanced* is the next step up. A core limit counts only if it also lowers CPU use. Run *Maximum* for 10 more minutes while the owner plays a game; it must still reach 90% of the baseline rate.
- [ ] **Step 4:** If nothing passes, keep the baseline and tell the owner. `lab-data.ps1 -Restore`, verified.

### Task 7: Put everything back and record

- [ ] **Step 1:** Ask, then `lab-setup.ps1 -Restore` (administrator). Verify against the state before Task 3: `fDeny=1`, child sessions off, three services Stopped and Manual, no `RoMultiProbe-*` rules or tasks, `HKLM\Software\RoMultiProbe` gone.
- [ ] **Step 2:** Verify RoMulti data is the owner's, no lab process or child session is left, and no backup copy remains in `lab\`. Delete `lab\LANJUT.md`.
- [ ] **Step 3:** Complete `lab\results.md`: one line per check with PASS or FAIL and its numbers; the values of *Maximum* and *Balanced*; what stays unproven.
- [ ] **Step 4:** Have Haiku record the results in `docs/obsidian/Macros/Background Fishing.md`, then read the edit back. Update the design where a result changes it.
- [ ] **Step 5:** Report to the owner and ask whether to plan part 2. Checks 4 and 6 belong to parts 3 and 2.

## Differences from the design, for the owner to see

- The service is set to Automatic from the start instead of only if check 2 fails, because the permissions already show that a normal user cannot start it.
- "Graphics 1" is tested together with 60 FPS instead of alone, which saves one Roblox restart.
- Close results are repeated, because 5 minutes gives only about 34 catches.
