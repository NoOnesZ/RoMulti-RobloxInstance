---
title: Background Fishing
tags:
  - romulti
  - macro
  - fisch
  - research
updated: 2026-12-24
status: "works in the RoMulti working copy, tested live 2026-12-24, not released"
---

# Background Fishing

Branch of [[06 - Macros Hub]].

> [!WARNING] Implemented in the working copy and tested live
> Implemented in the RoMulti working copy and tested live on 2026-12-24. Not committed or released. Items marked **vendor claim**, **untested**, or **estimate** are still not verified.

## A. Goal
- [[FischMacro]] fishes in the background while the owner keeps using and playing on the same PC.
- One main account fishes in the background while an alt watches Clover events (narrowed by the owner on 2026-12-23 from several Fisch accounts at once; Windows allows one background session per PC).
- [[Clover Event Watcher]] events are still watched.

## B. Root Cause Findings (from source)
- One Windows desktop session has one mouse cursor and one foreground window. FischMacro uses `SendInput` / `mouse_event` and pauses when its Roblox window loses focus (`MacroEngine.RunLoop`, `IsWindowFocusedAndAlive`). Two Fisch windows on one desktop cannot reel at once, and the owner cannot use the mouse meanwhile.
- `FischExtension.OnEngineRunningStateChanged` holds the host `ExtensionFocusLock` for the whole run. Two separate effects follow: Clover `TryBorrowInstanceFocus` returns false, and scheduled Anti-AFK pulses cannot acquire the lock, so they retry every 15 s without running.
- Clover Auto-Peek also requires 15 s idle (`IsUserPhysicallyActive(15000)`). FischMacro's synthetic clicks reset that idle time.
- `FishArea` / `ShakeArea` are one absolute screen rectangle and one selected rod for all accounts. The resolver prefers non-AFK-Saver accounts.
- "Auto AFK Saver for new accounts" turns later accounts into AFK Saver. AFK Saver's 8% hard CPU cap may make the reel bar stutter (**untested**). Multiple Main roles are allowed.

## C. Options

| Option | How | Verdict |
| :--- | :--- | :--- |
| Turn-taking in RoMulti on one desktop | Fisch releases the focus lock between catches (post-catch delay, `1.6 s` in the installed config) so Clover peeks (**estimate**: 0.5-1 s per account, from code, not measured) and Anti-AFK get a turn. | **Not chosen.** Only one account fishes at a time and it occupies the mouse. Still the correct fix if Fisch and Clover ever share one desktop. |
| Window messages | `PostMessage` clicks to an unfocused Roblox window. | **Untested**, skipped by owner. Roblox is believed to often ignore them. |
| Android emulator (MuMu) + FischMacro Android | Emulated Android runtime. | **Rejected.** Roblox announced on 2025-08-07 that players without creator permissions are kicked if detected on an emulator (MuMu not named). Source: https://devforum.roblox.com/t/an-update-on-using-third-party-emulators/3867040. Do not build detection evasion. |
| Real Android phones + FischMacro Android | One phone per account. | Works by design in parallel, but the owner wants the PC. **Not chosen.** |
| Hidden Windows session, each with its own mouse, keyboard and desktop | See section D. | **CHOSEN DIRECTION** (owner, 2026-12-23). |

## D. Hidden Session Research
- **Host PC (read-only check):** Windows 11 Home Single Language (`CoreSingleLanguage`) build 26300, 15.7 GB RAM, i7-11800H (8 cores / 16 threads), RTX 3050 Laptop. `TermService` stopped/manual, `fDenyTSConnections=1`, `fSingleSessionPerUser=1`, child sessions disabled, no RDP Wrapper.
- **Windows child sessions:** `WTSEnableChildSessions` + RDP ActiveX `ConnectToChildSession` is the official API: a loopback session tied to the user's session, with only one active and connected child session at a time. Source: https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions. Microsoft's page does not mention Home. UiPath's docs list Windows Home as unsupported for Child Session (https://docs.uipath.com/assistant/standalone/2024.10/user-guide/technology-comparison). **Works on this PC, see section G.**
- **Child sessions on Windows Home: online reports conflict, but it works on this PC (measured, section G).** Reports found before the test:
  - Reported working (author claims, no logs): https://github.com/zentring/DesktopSimulator says Home is included and was tested on Windows 11 Home build 26300, the same build as this PC; https://github.com/batvbs/DesktopTwin says most Home editions work, unsupported by Microsoft.
  - Reported not working: UiPath docs, https://github.com/sinpoce/ParaDesk and https://github.com/mattxslv/childstream say Home lacks child sessions; none of them show a Home test.
  - The working projects say they use only the official API and do not modify system files (no `termsrv.dll` patch, no RDP Wrapper).
  - Requirements reported: administrator approval, `fDenyTSConnections=0` (this PC has 1), a Windows account password (not a PIN), sign out and in after enabling. Measured here: signing out was not needed to connect. A PIN sign-in gives a password prompt; a password sign-in gives none (see section J).
  - Same Windows user as the main desktop, so both share RoMulti's settings, extensions and the Roblox login (measured, section H).
  - Limit: one child session per user, so one Fisch account in the background. More accounts need another method.
  - Minimizing the viewer window can break screen capture or input in some tools (reported in https://github.com/MaaEnd/MaaEnd/issues/7087: `BitBlt failed`, error 6). Hide it instead of minimizing, or handle it explicitly.
- **Correction (2026-12-23):** Windows Pro is not required; the probe passed on this Home PC (section G).
- One session still has one mouse, so N accounts fishing at once need N sessions.
- **ExoPanda Multi Background Mode** (beta since v1.2.0, 2026-12-21). **Vendor claims, not verified:**
  - supports Windows 11 Home
  - one hidden non-admin Windows user per slot via loopback Remote Desktop
  - setup enables Remote Desktop, blocks other devices in the firewall and adds a "session component"; "Remove everything" undoes it
  - can import `.exe` macros
  - free tier 1 slot; Pro/Max up to 20
  - measured 3.7 GB RAM for one Fisch slot at 30 FPS
  - Sources: https://exopanda.com/guides/how-to-run-macros-in-the-background and https://exopanda.com/guides/multi
- **ExoPanda Multi 1.2.2, read from its installed files on 2026-12-23 (static only, never run by us; what it does at run time is not observed):**
  - The "session component" is RDP Wrapper style: the program contains the patch names for `termsrv.dll` (`SingleUserPatch`, `LocalOnlyPatch`, `DefPolicyPatch`, `NonRDPPatch`) and a setup script that changes the Remote Desktop service. This is the approach RoMulti rejects.
  - Each slot is a separate local Windows user, connected through `127.0.0.2`. That is how it gets more than one background account, and why each slot needs its own Roblox login.
  - No desktop in a slot: it sets that user's own Winlogon `Shell` to its slot program. RoMulti cannot copy this, because the child session uses the owner's user and the setting would also change the main desktop. `StartProgram` was tested and is ignored in a child session (see section J), so RoMulti would use a scheduled task and an explorer exit instead.
  - Its Roblox settings contain an FPS limit of 30 and the lowest graphics level.
  - Its setup comments say that Remote Desktop must start with Windows (a normal program cannot start the service), and that the Remote Desktop switch must not be changed while the service runs, or later sessions fail at sign-in. RoMulti's setup should change the switch before it starts the service.
  - Its background setup had not been applied on this PC. Do not apply it while the child-session tests run.
- Roblox averaged 1.56 GB while fishing without AFK mode (measured, section H); the owner had expected about 1.5 GB with AFK mode.
- Building an own multi-session host on Windows Home would require modifying or replacing Remote Desktop components (RDP Wrapper style). It can break on Windows Update and raises license and security concerns. **Not recommended.**
- **Inference:** RoMulti running in the main session may not be able to manage (AFK Saver, CPU cap) Roblox processes owned by another Windows user without elevation.

## E. Open Questions / Next Tests
- **Child-session probe: done, PASS (2026-12-23), see section G.** The ExoPanda test below is on hold.
- **ExoPanda slot test: dropped (2026-12-23).** The Fisch test ran in the official child session instead (section H).
- RoMulti's single-instance mutex has no `Global\` prefix, so one RoMulti per Windows session should be possible (**confirmed**: RoMulti v1.6.0 ran in session 3). Running RoMulti inside the slot should also let its AFK mode reach that slot's Roblox (**untested**).
- Pass criteria: cast and reel work while the owner uses the main desktop; the owner's mouse never moves; the reel bar is tracked at the slot resolution.
- Measure RAM and CPU per session with `ukur-sesi.ps1` in the test folder, with AFK mode off and on.

## F. Safety
- Use only unmodified Roblox. No injection.
- Macros may break a game's own rules, so account risk remains.
- Test with a spare account.

## G. Child Session Probe Results (2026-12-23, measured on this PC)
Throwaway probe in `D:\Roblox\ChildSessionProbe` (test folder and recordings removed on 2026-12-24 after the tests were done; `Probe.cs`, `setelan-sementara.ps1`), official API only, no system file changes.
- **Works on Windows 11 Home build 26300.** `WTSEnableChildSessions` + `fDenyTSConnections=0` + `TermService` started, then the RDP ActiveX control (`MsRdpClient10`) with `Server=localhost`, `ConnectToChildSession=true`, CredSSP on. No sign out was needed. No listener on TCP 3389 was seen.
- **Input is isolated:** `SendInput` clicks with a ~150 ms hold worked inside session 2 and 0 injected mouse events reached the main desktop.
- **Screen capture works** while the viewer is visible, off-screen, hidden, or hidden then minimized. Minimizing it while the view is visible breaks capture (see section J). About 32-34 captures per second with the probe's slow capture code; FischMacro targets 90, so tracking quality at this rate is untested.
- **One glitch of about 1-2 s** ("The handle is invalid", clicks lost) when the viewer went from hidden to shown-and-minimized. Hiding alone was clean. Fix to use: hide the viewer, never minimize it, and pause input while capture fails.
- **RAM: free memory dropped from about 2.5-2.9 GB to 0.1 GB during the test, without Roblox.** Likely cause (inference, not measured): startup apps launching a second time in the new session.
- Problems and fixes: first connect right after starting the service failed with reason 516 (retry once the service has warmed up); the Microsoft account password was rejected until the owner signed in once with the password at the lock screen instead of the PIN (likely refreshed the cached password).
- All Windows settings were restored and verified after the test; inbound port 3389 was blocked during it.
- **Not tested yet:** see section H for what was tested next.

## H. Fisch in the Child Session (2026-12-23, measured on this PC)
Owner-driven test with `RoMulti.exe` v1.6.0 + FischMacro extension v1.0.13 inside a 1280x720 child session (`Manual.cs`, `tes-fisch.ps1` in `D:\Roblox\ChildSessionProbe`).
- **PASS: auto-cast and auto-reel worked.** About 5 minutes of fishing; screenshots every 20 s show repeated catches, several marked Perfect. Roughly one catch every 9 s (estimate from the in-game reward counter).
- **Main desktop unaffected:** 0 injected mouse events reached it while the macro ran.
- **GPU:** Roblox used the NVIDIA RTX 3050 through D3D11 in the session (from the Roblox log).
- **RAM/CPU:** Roblox averaged 1.56 GB (peak 3.3 GB while loading) and about 15% total CPU. Lowest free RAM was 0.37 GB, briefly.
- **Startup apps do open again in the session.** The probe closed StarDesk, Gemini and the Opera assistant; ChatGPT was missed and used about 0.9 GB. Fix to use: an allowlist (Roblox, RoMulti, Windows components) instead of a denylist.
- **Shared settings are overwritten:** both sessions use the same Windows user, so the fish bar position 573,906 776x36 (native 1080p) was replaced by 376,559 527x29. The smaller box is still valid on the big screen, so no warning appears. Fix to use: separate data for the session, and store the bar position per Roblox window size.
- Everything was restored afterwards (Windows settings, extension files, RoMulti registry).
- **Not tested yet:** a one hour run (hidden fishing passed for 10.5 minutes, see section L), RoMulti AFK mode in the session (its 8% CPU cap is below the measured 15%). Sign-in and starting without taskbar/desktop were tested later (see section J).
- **Sign-in (Microsoft docs; tested in section J):** a child session signs in by itself, except with a smart card or when the user signed in to Windows before child sessions were enabled. All tests so far were in that second case. PIN is not mentioned. Tested in section J: a PIN sign-in gives a password prompt. Source: https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions
- **No session without a Windows user:** the child session is tied to the current user's session, so it uses the Roblox already installed and signed in.

## I. Shape (design approved 2026-12-23, implemented in the working copy 2026-12-24)
- **Desktops tab** (owner's choice, 2026-12-23) replaces the Windows tab. Saved cards on the left, the selected card's Roblox on the right. Each card has its own extensions and settings, saved on the card because Roblox windows change identity every launch.
- **Desktop AFK card:** one per PC, runs in the child session and shows only Roblox. The small RoMulti copy stays hidden behind a "Macro window" button. Start first checks that Roblox is installed, with the same search as Launch Roblox. `StartProgram` was tested and ignored (section J), so the way used is a scheduled task plus an explorer exit (section J).
- **Desktop AFK is separate from AFK Saver.** Savings: no Windows desktop, Graphics 1, an FPS limit and lower CPU priority. The values come from a test that counts catches. No hard CPU cap.
- **Main-desktop cards:** Roblox and RoMulti move, rise and hide together. No `SetParent`. Roblox is moved out of sight instead of minimized, because Clover cannot read a minimized window.
- **Extensions per card:** RoMulti runs one copy of an extension per card with its own window list and data folder; from the code this needs no extension change (not tested). Fisch Macro may run on one card only, because F6 is read whichever window is focused.
- **Found in the code:** Clover watches only AFK Saver accounts unless "watch Main too" is on, and Auto-Peek skips docked windows.
- Fish bar auto-detection in FischMacro was added in the working copy on 2026-12-24 (see [[FischMacro]]).
- **Found while planning:** `TermService` is Manual with no start trigger and a normal user may not start it, so setup must set it to Automatic. RoMulti restores a pending low-graphics preset when it opens, so in the session it must be open before the preset is applied and Roblox starts.
- Design: `docs/superpowers/specs/2026-12-23-background-session-design.md` (approved); plan for the checks: `docs/superpowers/plans/2026-12-23-background-session-part1-checks.md`.

## J. Sitting 1: sign-in, Roblox only, hiding (tested 2026-12-23)
- After a restart the background session is ready without administrator (service Automatic, block rules in place).
- Sign-in: after signing in to Windows with a PIN, Windows tried by itself, failed and asked for the password. After signing in with the Microsoft account password there was no prompt and the session was open in 1.8 s. Each was measured once.
- The RDP setting `StartProgram` is ignored in a child session: the normal desktop and all startup apps ran. Do not use it.
- What works for "Roblox only": start our own host in the session by scheduled task 0.5 s after sign-in, and post message `0x5B4` to that session's `Shell_TrayWnd` so explorer exits by itself. The desktop stayed closed for the whole run (checked at 20 s and 70 s). Never do this on the main desktop: check the session id first.
- Memory of the empty session: 1974 MB with the normal desktop, 1212 MB at 20 s and 1065 MB at 70 s without it.
- With the desktop closed right at sign-in, input and screen capture did not work for the first 30 s (`OpenInputDesktop` gave access denied). Rule: start the macro only when the input desktop is "Default". The cause is not tested.
- Hiding: hide the RDP view first, or hide the whole window: 0 lost clicks, 0 failed captures, 33 frames per second. Minimizing the window while the view is visible stops all clicks and captures. Rule: always hide the view before minimizing (a minimize from outside, such as Win+D, is different: see section L). After such a break, restoring the window brought it back within about 1 s in one run. In another run (minimized, then hidden, then visible) it had not come back after 20 s.
- The session shows about 33 frames per second, so a Roblox FPS limit above 30 gives the macro nothing extra.
- 0 clicks injected on the main desktop in every run.
- Setup lesson: PowerShell `New-Item` under `HKLM:\SOFTWARE` failed with "Requested registry access is not allowed" even as administrator, although it did create the key. Use the .NET call `Registry.LocalMachine.CreateSubKey`. Write a "complete" marker last, so a half written record is never used to restore.

## K. How ExoPanda Multi 1.2.2 runs several desktops (read with REA, 2026-12-23)
Static reading only (names, texts and CIL of the main logic). Never run. Run-time behaviour not observed. For understanding only; do not copy its code.

**How it gets several desktops**
- Three programs: the main window (Rust, Tauri), `ExoHost.exe` (.NET, the viewer) and `ExoSlot.exe` (.NET, runs inside each slot).
- Every slot is its own local Windows user (`exoslot1`, `exoslot2`, ...). ExoHost opens one normal Remote Desktop connection per slot to `127.0.0.2` with that user's name and password. The passwords are in `slots.json`, encrypted with Windows DPAPI.
- Several sessions at once need the changed Remote Desktop part (section D). A child session has a limit of one per PC, and no way around that limit was found in ExoPanda: it does not use child sessions.

**Inside a slot**
- ExoSlot replaces the desktop, starts Roblox, writes its state to `status\status.txt` and takes orders from files in an inbox folder.
- Orders seen: launch, close, signout, macro, macrostop, and bring Roblox or the macro to the front.
- All slots share one Roblox copy in `C:\ProgramData` through folder links, and it checks that the file is signed by Roblox.
- Settings per slot: FPS limit (default file says 30) and lowest graphics.
- It closes Roblox and signs the slot out after the viewer has been disconnected for a while.
- Optional keep-awake: presses the I and O keys when there was no input for 15 minutes.

**Viewer**
- Never minimizes: a minimize request or closing the window moves it off the visible screen instead. Same rule as section J.
- The small live pictures in its main window are made with `PrintWindow` on the viewer window, at most 480 pixels wide.
- It can change the session's size without reconnecting (`UpdateSessionDisplaySettings`).

**Roblox accounts**
- Each account's Roblox login cookie is saved on the PC, encrypted with DPAPI. It exchanges the cookie for a one-time ticket at `auth.roblox.com` and starts Roblox in the slot with that ticket.

**Ideas for RoMulti (none tested yet)**
- Live preview on a Desktops card with `PrintWindow`.
- Tell the background Roblox to ignore game controllers. ExoPanda sets `SDL_XINPUT_ENABLED=0`, `SDL_JOYSTICK_HIDAPI=0` and similar variables before it starts Roblox. Without this a controller used on the main desktop might also move the background character.
- Sign the session out when the viewer has been gone for a while, so nothing keeps running unseen.

## L. Hidden fishing and lowest cost (tested 2026-12-23)
- **Hidden fishing passed:** 74 catches in 10.5 minutes with the view hidden while the owner used the PC. 0 injected clicks on the main desktop. The session showed only Roblox, without the Windows desktop.
- **Memory:** whole session 2.1 GB on average while fishing. Joining the game needs much more for a short time: up to 4.9 GB (own graphics, under 2 minutes) and 5.3 GB (Graphics 1, about 10 to 30 seconds), and free RAM once fell to 0.56 GB. Joining used about 4 GB of free RAM both times, so start with at least 4 GB free, better 5 GB. The first fishing test needed 4.2 GB.
- **Sitting 3 table** (same rod and account, view hidden, 300 s per row):

| Setting | Fish per minute | Roblox CPU | GPU |
| :--- | :--- | :--- | :--- |
| A, owner's own settings | 7.0 | 13.6 % | 27 % |
| 4, Graphics 1, 30 FPS | 7.6 | 3.2 % | 14 % |
| 5, + below normal priority | 7.4 | 3.6 % | 14 % |
| 6, + 8 cores | 7.4 | 3.1 % | 15 % |
| 7, + 4 cores | 7.4 | 3.4 % | 14 % |

Row A was at another fishing spot, so the exact saving is not measured under equal conditions.

- **Chosen for Desktop AFK:** Graphics 1, 30 FPS, below normal priority, no core limit (it did not lower CPU use), one level only.
- **Minimize from outside:** Win+D and similar stop the session's picture, even when the view is hidden at that same moment. Fix that works: restore the window at once, then hide it.
- **Stuck session:** if the program that holds the view dies, the session and the programs in it stay behind and use memory. Sign it out: from the main desktop, or by the copy inside after some minutes without a view.
- **Counting catches:** the on-screen number did not change per catch, so one picture per second was used. The level number disappears while reeling and comes back at each catch.
- **Roblox writes its settings file back.** The owner's graphics settings were put back 15 seconds after the start, but the background Roblox overwrote them with FPS 30 and quality 1 about a minute later, when it joined the game. One restore after the start is not enough: keep the originals until Roblox has ended and check again. RoMulti's *Launch AFK* restores after 6 seconds and very likely has the same fault (not tested).
- **Put back:** Windows settings and RoMulti data were restored and verified on 2026-12-23 at 22:49. The Roblox settings file was found changed in the final review and was then put back, identical to the copy from before the tests.
- **Still untested:** a demanding game at the same time, RoMulti open on the main desktop with Fisch Macro installed while F6 is pressed in the session, screen locked with Win+L, game controller, Clover on a docked card.

## M. Live in RoMulti (2026-12-24)
Tested live on the owner's PC with the RoMulti working copy (`D:\Roblox\Romulti\RoMulti`) and the FischMacro trial package. Not committed or released. Built into `D:\Roblox\Romulti\RoMulti\build\RoMulti.exe` on 2026-12-24.

- **First try (00:12-00:55, plain 1.0.14):** Start, sign-in, low graphics, joining Fisch, F6 and Stop worked. Fishing was poor: about 1.4 real fights per minute, and 57 of 89 bars were "cleared" in under 0.3 s.
- **With the fixes, one hour (01:59-02:55), owner using the PC:** about 350 fights, 6.1 per minute, steady (57-64 per 10 minutes), no pause. 2 of 360 bars were under 0.3 s. The log counts fights, not caught fish. This is another rod than the lab table in section L, so do not compare the numbers directly with 7.0-7.6.
- **Main desktop:** 0 injected clicks on the main desktop during the background run.
- **Memory:** background Roblox 1.25-1.54 GB. Both RoMulti processes together about 75 MB, no growth. Free RAM 1.6-4.9 GB during the hour. The lowest value, 476 MB, came while joining a game, for a few seconds.
- **Graphics settings:** the owner's values were back in the shared Roblox file within 15 s each time.
- **Sticky docking:** tried by the owner, "work". No measurements.

**Not tested:** closing and reopening a real Roblox while the macro runs (the owner chose to only note this); screen locked with Win+L; game controller; Clover on a docked card at the same time; a real bar of a Custom UI rod; a PC with a changed Remote Desktop port.

**Windows setup still on:** Remote Desktop is on, other devices are blocked by firewall rules, and the service is set to automatic. This is kept on purpose while the feature is used. *Remove setup* in RoMulti undoes it. A full RoMulti placed by hand in the Windows Startup folder also starts in the background desktop.

**Why fishing was poor at first:** the fishing bar tilts and shakes, and the old reader looked at one fixed strip. It lost the bar in 18-24 % of the pictures that hold one. A loss of 0.22 s made the macro cast again in the middle of a fight. Details and the fix: [[FischMacro]].

See also: [[FischMacro]] · [[Clover Event Watcher]] · [[03 - Pitfalls & Hard Constraints]]
