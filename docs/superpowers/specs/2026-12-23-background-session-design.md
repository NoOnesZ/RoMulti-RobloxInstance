# Desktops and Background Session — Design

Status: approved by the owner (2026-12-23), and revised the same day after the tests, at the owner's request (see *Changed after the tests*). Local only: nothing is pushed, released or opened as a PR until the owner says so.

This replaces the first draft, which had a Background Session page inside the Extensions tab. The owner chose the Desktops shape on 2026-12-23, and asked the same day for a separate **Desktop AFK** mode built for the lowest possible resource use.

Words used here: a **Desktop AFK card** is the card type the user sees. The **background desktop** is the Windows child session behind it.

Evidence for every "measured" claim: `docs/obsidian/Macros/Background Fishing.md`, sections G, H and J, and `D:\Roblox\ChildSessionProbe\lab\results.md`. Working throwaway code: `D:\Roblox\ChildSessionProbe` (`Probe.cs`, `Manual.cs`, `setelan-sementara.ps1`). Use it as reference, not as product code.

## Changed after the tests

| Before | Now | Why |
|---|---|---|
| Cards first, background desktop last | **Background desktop first**, cards for other accounts after it | It is what the owner wants most, and hidden fishing is now proven |
| `StartProgram` for a Roblox-only session | Start our copy by task, then ask the session's own desktop to exit | `StartProgram` is ignored in a child session; the other way works |
| "Sign out and in once" removes the password question | Only a sign-in **with the password** does; with a PIN Windows asks at Start | Measured, one test each |
| Hide instead of minimize | Also undo a minimize that comes from outside (Win+D) and hide | That minimize stopped the picture and the clicks |
| FPS limits 60, 45, 30 | 30 only | The session shows about 33 pictures per second |
| *Maximum* and *Balanced* levels, optional core limit | **One level**: Graphics 1, 30 FPS, below normal priority, no core limit | 7.4 to 7.6 fish per minute in the four settings tested, all with Graphics 1 and 30 FPS; a core limit did not lower CPU use |
| Card shows RAM and CPU | Card also shows whether the macro is still working, and tells the user when it stops | A stopped macro was invisible |
| A second full RoMulti in the session, with many features switched off | **A small dedicated window** of the same exe, with only what the session needs | Nothing to switch off, and it never writes the user's RoMulti settings |

## Intent and why

The owner wants one account to fish with FischMacro **while they keep using and playing on the same PC**, and a second account to watch Clover Retribution events. Setting this up should be easy: Roblox sits inside RoMulti, each Roblox has its own extensions and settings, and everything comes back next time.

On one Windows desktop a macro and a player cannot work at the same time, because there is one mouse and one foreground window. A Windows *child session* gives a second desktop with its own mouse, keyboard and foreground window. A test on this PC (Windows 11 Home, build 26300) fished for about 5 minutes with zero clicks leaking to the main desktop.

Friends of the owner also use RoMulti. For them the tab gets a new name and docked windows stay with RoMulti; everything else works as before unless they add a card.

## The owner's example

- Card **Main – Fisch**, of type Desktop AFK, with Fisch Macro on.
- Card **Alt – Clover**, on the main desktop, with Clover Event Watcher on.
- The owner plays or works meanwhile. Next time, both cards are still there with the same extensions and settings.

## Goals

1. The Windows tab becomes **Desktops**: a list of saved cards on the left, the selected card's Roblox on the right.
2. Roblox stays with RoMulti: Alt+Tab, moving, resizing and minimizing act on both together.
3. Each card has its own choice of extensions and its own settings for each, saved until the card is deleted.
4. One card can be a **Desktop AFK** card: it keeps running without being touched while the user uses the PC. No PowerShell, no third-party app.
5. The background desktop looks like **only Roblox**: no taskbar, desktop icons or other apps.
6. Desktop AFK uses as little RAM, CPU and GPU as possible **while fishing stays reliable**. It has its own settings and does not use the existing AFK Saver.
7. Installed extensions work on every card without being changed.
8. Settings of one card never overwrite another card's, or the settings the user has today. Roblox's own settings file is shared by both desktops and cannot be separated; see Desktop AFK mode for the one temporary change.
9. No administrator prompt until the user sets up, repairs or removes a background desktop. Removing it puts every changed Windows setting back.

## Non-goals (first version)

- More than one background desktop. Windows allows one child session, so one macro account in the background per PC.
- Fishing on both desktops at the same time. It would take the mouse on the main desktop and needs a different start key per card in FischMacro. Possible later.
- Choosing or switching the Roblox account from a card. A card's name is only a label.
- A session without a Windows user. Windows has no such thing; the child session runs as the current user, which is also why it can use the Roblox that is already installed and signed in.
- Changes to FischMacro or Clover. The owner is building fish bar auto-detection in FischMacro separately.
- Starting cards automatically with Windows, or a background desktop that survives sleep, sign-out or restart.
- Automatic rejoin after a disconnect, and starting the macro by itself. The user joins the game and starts the macro once per session.
- Desktop AFK for more than one card. Other accounts stay on the main desktop with the existing AFK Saver and Anti-AFK.

## Anti-goals

- Friends see an administrator prompt or changed Windows settings without choosing this feature.
- An update loses or resets the extension settings a user already has.
- The PC becomes reachable by Remote Desktop from outside because of it.
- RoMulti asks for, reads or stores the Windows password.
- Any Windows system file is patched or replaced (`termsrv.dll`, RDP Wrapper and the like).
- The user's normal desktop loses a program because the cleanup ran in the wrong session.

## Constraints

- All rules in `AGENTS.md`: C# 5, `csc.exe`, PowerShell 5.1, no injection, no `WM_CLOSE` to Roblox, never kill the user's Roblox or RoMulti during build or tests.
- Never `SetParent` a Roblox window: it breaks Roblox's graphics and Shift Lock (`03 - Pitfalls & Hard Constraints.md`). Do not make RoMulti its owner window either; that ties the two programs' input together.
- `RoMulti.exe` stays a single file that runs without administrator rights.
- UI text is English, Dark and Light theme. The top bar has about 17 px of slack at 1040 px width; "Desktops" replaces "Windows", no tab is added.
- Both Windows desktops run as the same Windows user. They share `HKCU`, `%LOCALAPPDATA%` and the Roblox login.

## Approaches

**Overall shape**

| | How | Trade-off |
|---|---|---|
| **Cards in a Desktops tab (chosen by the owner)** | Each card is one Roblox with its own extensions; one card may be a background desktop | Everything in one place; the larger change |
| Background Session page in the Extensions tab | First draft | Smaller, but settings stay shared and Roblox stays loose |
| Separate extension in a private repo, or ExoPanda | Outside RoMulti | RoMulti would still need the separate settings; ExoPanda adds a third party and stored logins |

**Keeping Roblox inside RoMulti**

| | Trade-off |
|---|---|
| **Main desktop: move and raise both windows together (chosen)** | Two windows that act as one. A very fast switch may show a short flicker |
| Truly embed Roblox with `SetParent` | Rejected: breaks Roblox |
| **Background desktop: truly embedded (chosen)** | Possible because that view belongs to RoMulti, not to Roblox |

**Settings per card**

| | Trade-off |
|---|---|
| **RoMulti runs one copy of the extension per card, each with its own window list and data folder (chosen)** | Works with extensions as they are; a little more memory per card |
| A new extension API with settings per window | Every extension has to be rewritten |

## What the user sees

```
┌─ Desktops ─────────────┬──────────────────────────────────────┐
│ CARDS                  │  Main – Fisch                        │
│ ▣ Main – Fisch         │  ● Macro working · last click 2 s ago│
│   ● Macro working      │  Roblox 1.2 GB · CPU 4% · free 5.1 GB│
│ ▣ Alt – Clover         │  [Macro window] [Pop out] [Stop]     │
│   Main desktop · Clover│ ┌──────────────────────────────────┐ │
│ [ + Add card ]         │ │        Roblox is shown here      │ │
│                        │ │                                  │ │
│ OTHER ROBLOX WINDOWS   │ └──────────────────────────────────┘ │
│ ▢ Roblox 3             │  Extensions on this card:            │
│                        │  [x] Fisch Macro [Settings]          │
└────────────────────────┴──────────────────────────────────────┘
```

While a Desktop AFK card starts, the stage shows the step it is at instead of an empty screen, because it takes about 45 seconds: *Opening desktop → Preparing → Opening RoMulti → Opening Roblox → Ready*.

**Add card.** Name, then *Main desktop* or *Desktop AFK*. Desktop AFK is disabled with a reason when such a card already exists.

**Start (or Open Roblox).** Checks that Roblox is installed first, with the same search as the existing Launch Roblox button (running client, registered Roblox link, newest version folder). Not found: say so and stop. Otherwise Roblox opens and lands on that card.

**Other Roblox windows** are the ones opened outside a card. They look and work as they do today. *Use in card…* puts one on a card.

**Extensions on this card.** A tick turns the extension on for this card only. Settings opens that extension's own page for this card.

**Extensions tab** stays for installing, updating and removing, and for the settings that apply to all other Roblox windows, exactly as today.

**Roblox account note** on the Add card page: all cards share one Roblox login, and one account cannot play in two places. Start the background account first, then switch account for the next card.

## Cards

- One card holds at most one Roblox. Roblox windows change identity every time they open, so everything is saved on the card, never on the window.
- A Roblox opened from a card is recognized by its process and start time, the way launched AFK clients and bookmarks are recognized today. If Windows does not report the process, say so and offer *Use in card…*.
- Joining a game from a browser may open a new Roblox process. It appears under Other Roblox windows; the user puts it on the card.
- After a RoMulti restart, a Roblox that is still running returns to its card.
- When Roblox closes, the card stays, marked Not running. RoMulti does not reopen it by itself.
- Deleting a card asks first and deletes only that card's settings. It never closes Roblox on the main desktop; a Desktop AFK card must be stopped first.
- Roles, AFK Saver, rename and Anti-AFK keep working on main-desktop cards as on any window today.

### Extensions per card

- Each ticked extension runs as its own copy for that card. It sees only that card's Roblox and stores its data in a folder of that card.
- A card's copy is told that its Roblox is the one to watch, whatever its role. Today Clover reads only AFK Saver accounts unless *watch Main too* is on, so without this a ticked Clover could silently do nothing.
- The first time an extension is ticked on a card, its current settings from the Extensions tab are copied once. After that the two are independent. Screen positions such as the fish bar box are not copied to a Desktop AFK card, because its screen has another size and no taskbar. Until the user closes them, the card shows the first-time steps: join Fisch, open *Macro window*, press F8 and place the box, press F6.
- The general copy from the Extensions tab keeps running for all windows that are not on a card with that extension. So one Clover setup can still watch several accounts, as today, and no window is watched twice.
- **Extensions that take the mouse run in one place only.** FischMacro reacts to F6 whichever window is focused, so two running copies would start together (from the code, not tested). RoMulti keeps a short built-in list, now only Fisch Macro. Ticking it on a card switches off its other copies, after asking if one is busy. The Extensions tab then shows "Running on card *name*". Unticking or deleting the card brings the general copy back.
- Installing an update or removing an extension applies to all cards. Removal asks, and names the cards that use it.
- A failing copy shows its error on its card and does not stop the others.

### Roblox stays with RoMulti (main desktop)

Docking exists today, but the two windows separate on Alt+Tab. New rules while a Roblox is shown on the stage:
- RoMulti comes to the front: Roblox comes with it, directly above. Roblox comes to the front: RoMulti is placed directly behind it. Neither may start a loop of activations.
- Another app comes to the front: both stay behind it.
- Minimizing RoMulti, hiding it to the tray or opening another tab moves Roblox out of sight **without minimizing it**, because Clover cannot read a minimized window. Showing RoMulti again brings it back to the stage. While out of sight it still counts as docked, so AFK Saver's automatic minimize and resize leave it alone. Anti-AFK and Clover reach it as they reach a released window today; borrowing its focus this way never brings RoMulti forward.
- The window's original place is saved first. After a RoMulti crash, the next start puts a Roblox that was left out of sight back on the screen.
- **Owner's rule (2026-12-23): Roblox and the desktop stay stuck in RoMulti until the user releases them.** Only the *Pop out* and *Release* buttons do that. This replaces today's behaviour in these cases:
  - Dragging Roblox by its title bar, maximizing it or pressing Esc no longer releases it: it goes back to its place on the stage.
  - Opening another card keeps the previous Roblox docked, out of sight, instead of putting it back on the desktop.
  - When the same Roblox process gets a new window, it docks again by itself. A new process that RoMulti started for a card does too. A Roblox opened by a browser is the exception: it appears under Other Roblox windows (see *Cards*).
  - When a docked Roblox that is out of sight is activated (Alt+Tab, taskbar), RoMulti comes forward with it on the stage, so the user never types into a game they cannot see.
  - *Arrange windows* leaves docked windows alone and says so.
  - Anti-AFK skips a docked Roblox only while it is the window in use. Today it skips every docked one, which would now get an idle account kicked.
- After *Pop out* a card stays out, also after a Roblox restart, until the user docks it again. This choice is saved with the card.
- The background desktop follows the same rule. *Pop out* shows it in its own window; closing or minimizing that window puts it back in RoMulti and never ends the session.
- Only exceptions: closing that Roblox, and closing RoMulti itself, which puts Roblox back at its original place so no window is left out of sight.

Known limit: RoMulti does not borrow focus from a docked window, so Clover's Auto-Peek skips it. Normal chat reading does not need focus. Whether faded chat makes Clover miss events on a docked card must be tested (check 6). If it does, the fix is discussed with the owner before building it.

## Background desktop

**First use: Set up.** A dialog says in plain words what will change: child sessions on, Remote Desktop on, connections from other devices blocked. Then one Windows administrator prompt. Afterwards it explains the sign-in rule: after signing in to Windows with the account **password** the desktop opens by itself (1–2 seconds); after a **PIN** sign-in Windows asks for the password at Start. Both work, so the user chooses. No restart is needed for the setup itself.

**Start.** After the Roblox check, free RAM is checked: a warning below 5.0 GB, blocked below 4.0 GB. The session settles at about 2.1 GB, but joining the game used about 4 GB of free RAM for a short time (measured: 7.4 to 3.2 GB, and 4.4 to 0.56 GB). The card tells the user to close heavy programs before joining, not only before Start. The desktop appears on the stage and Roblox starts in it by itself, from the same installation and login. The user joins the game and starts the macro as usual. If Windows asks for the account password, the user types it into Windows' own prompt.

**Using it.** Nothing needs to stay visible: other cards, other tabs, the tray and other apps can be used while it runs. *Macro window* shows or hides the small RoMulti copy inside, where the macro's own page is. For this card the Settings button does the same.

**Stop** asks for confirmation, then signs out the session, which closes Roblox there.

### Desktop AFK mode

The existing AFK Saver cannot be used here: its 8% CPU cap is below the peaks Roblox needs (15% while fishing with normal graphics, and more while a place loads), and it can shrink or minimize windows, which stops the macro. Desktop AFK is a separate mode that applies only to this card.

**Where the savings come from**

| Saves | How | Status |
|---|---|---|
| RAM | No Windows desktop, taskbar or startup apps in the session | Measured 20 seconds after the start: an empty session needs 1.21 GB instead of 1.97 GB |
| GPU, CPU | Roblox starts with Graphics 1 and a 30 FPS limit | Measured: CPU 3% instead of 14%, GPU 14% instead of 27%, same catches (another fishing spot, so the exact saving may differ) |
| CPU for the user's game | Roblox in the background gets lower priority, so the user's game wins when both want the CPU. The RoMulti copy with the macro stays at normal priority | No fish lost, but measured without a heavy game running; check 4 tests that |
| CPU, GPU | The view has no sound, wallpaper, animations, clipboard or printer sharing | Simple switches of the Remote Desktop control |
| CPU, RAM | The RoMulti copy stays hidden and refreshes only what it needs | By design |

**Not used:** a CPU core limit, because it saved nothing. **Not used, because it would hurt fishing:** a hard CPU cap; a screen smaller than 1280×720 (the fish bar gets too small to read well); forcing Roblox's memory out to disk (it stutters when the memory is needed again); minimizing.

**Graphics and FPS limit.** Roblox reads them from its shared settings file at start **and writes its own values back later**. Measured: after the user's settings had been put back 15 seconds after the start, the background Roblox overwrote them with the low values about a minute later, when it joined the game. So a single restore, as *Launch AFK* does today after 6 seconds, is not enough:
- The user's original values are saved before the start and kept until the background Roblox has ended.
- While it runs, and once after it ends, RoMulti puts back each of the preset's properties that holds the preset value again. A value the user changed meanwhile is left alone and becomes the new original.
- After a crash the saved originals are still there and are put back at the next start of RoMulti.
- *Launch AFK* uses the same code and very likely has the same fault; it gets the same fix.
- **Order at Start and at Open Roblox:** the copy in the session is open and ready → the main RoMulti applies the preset → the main RoMulti tells the copy to start Roblox. The copy never writes the file, and in child mode it also skips putting back a pending preset when it opens or closes.

**Settings on the card**
- **Keep PC awake while running:** on by default, because sleep ends the session. The screen may still turn off.

**Staying connected.** While the macro fishes, its clicks count as activity. If the macro stops, Anti-AFK in the background takes over at the user's usual interval, whatever its setting on the main desktop. It never runs while the macro is active, meaning while it really clicks: a macro that is on but has not clicked for 3 minutes no longer holds Anti-AFK back, although it still holds the focus lock.

**What the card shows:** RAM and CPU of the background Roblox, free RAM, and whether the macro is working. The copy in the session reads how long ago the last input there was: under 60 seconds is *Macro working*, longer is *No clicks for N min*. RoMulti's own Anti-AFK pulses and what the user does in the view do not count as the macro. After 3 minutes without macro input, when it was working before, the user gets one notification (and the Discord alert, if set). This works for any macro and needs no change in FischMacro. It says that the macro clicks, not that it catches fish.

**Game controller.** The background Roblox is started with the settings that tell it to ignore controllers, so a controller used for the owner's own game should not move the background character. Idea seen in ExoPanda, **not tested here** (check 8).

### Windows setup (elevated)

The same exe is started with administrator approval and a private argument (enable or disable), does its work and exits with a result code. No elevated process stays running.

Enable, in this order. On the first failure it stops and undoes with the same guarded routine as *Remove setup*: block rules and the saved originals go only after Remote Desktop is confirmed off.
1. Save the original values where only administrators can write (`HKLM\Software\RoMulti\BackgroundSession`), with .NET's `CreateSubKey` (PowerShell's `New-Item` fails there), and write a *complete* marker last. Never overwrite a complete saved original, never restore from an incomplete one.
2. If Remote Desktop was **off** before: add inbound firewall block rules for TCP and UDP on the port Remote Desktop is configured for (3389 unless changed) on all profiles and confirm they are active. If Windows Firewall is off for any profile, stop and explain. If Remote Desktop was already **on**, the user relies on it: add no block rule and leave that setting alone.
3. Enable child sessions with the official API.
4. Set `fDenyTSConnections` to 0 if it was 1, **before** the service starts.
5. Set the Remote Desktop service to start automatically and start it. It is manual by default and a normal user may not start it; with this it was ready after a restart without administrator rights (measured).

**Protection is checked again** when RoMulti opens and at every Start: Remote Desktop on, but the firewall off or the block rules missing (when RoMulti added them), means Start is refused and the card explains the risk with a Repair button (administrator) and Remove setup. Repair decides whether Remote Desktop was off before from the saved originals, never from the live value, which is on by then. Known remaining risk: between those checks RoMulti cannot stop someone from turning the firewall off. Keeping Remote Desktop on only while a session runs would close that gap but would ask for administrator approval every time.

**Remove setup** restores the saved values, removes the firewall rules only after Remote Desktop is confirmed off again, verifies, and deletes the saved record. It refuses while a session is running.

### The view on the stage

- Uses the Remote Desktop control built into Windows, connected to `localhost` with `ConnectToChildSession`, as in the probe, placed inside RoMulti's own window.
- The desktop is always 1280×720 and is scaled to fit, so resizing RoMulti never moves the fish bar.
- Minimizing RoMulti while the view is visible stops input and capture in the session until the window is restored. Hiding the view first is clean (measured, 74 fish in 10.5 minutes). So the view is always hidden before RoMulti minimizes, goes to the tray or shows something else.
- Win+D and similar minimize without asking first, and hiding at that moment is too late. RoMulti then restores its window at once, hides the view, and minimizes again (restore and hide is measured; the second minimize is not).
- The first connection right after the service starts can fail with code 516: retry twice before reporting an error.
- If the connection drops, try to reconnect up to three times, then notify the user. A dropped connection stops input and capture in the session.
- If the password is rejected, show the fix found in testing: lock the PC and sign in once with the account password instead of the PIN.
- Exiting, restarting or updating RoMulti while a session runs asks first: stop the session or stay. Today closing the window exits RoMulti unless certain features are on; a running session must count as one of them, so closing goes to the tray and the session keeps running.
- After a RoMulti crash the session may still exist. On the next start RoMulti detects it and offers Show (reconnect) or Stop. Seen in the tests: when the program with the view was killed, the session and RoMulti stayed behind unseen. So the copy in the session signs it out by itself after 10 minutes without a connected view: without a view the macro cannot work, so it would only use memory.

### Roblox-only session

Measured and working: the session opens with the normal desktop, and 0.5 seconds after sign-in our copy is started in it by a temporary scheduled task. The copy asks the desktop shell **of its own session** to exit (message `0x5B4` to `Shell_TrayWnd`), after checking that it is not in the main session. Windows does not start it again. `StartProgram` is not used: a child session ignores it.

For about 30 seconds after sign-in, input and screen capture do not work yet. The copy waits until the input desktop is named `Default` before it opens anything. If that takes longer than 90 seconds, for example after a Windows update changed something, the session is stopped and the card says so and offers Repair.

### RoMulti copy in the session (child mode)

- Started through a temporary scheduled task that is deleted right after launch, at normal priority (the default task priority would make Roblox slower).
- Before doing anything it confirms that it runs in a different session from its parent. If not, it exits.
- It starts hidden and launches Roblox once. If Roblox closes, it does not relaunch by itself; the card offers **Open Roblox**.
- Closing its window always hides it; it does not end the session. There is no tray in the session, so *Macro window* is the way back.
- **Extensions.** It loads the program files of the ticked extensions from the normal installation and never changes them. Their data comes from the card's folder. Updates installed meanwhile apply at the next Start. Tested with FischMacro 1.0.13; with an older version the card recommends updating first.
- **RoMulti's own settings** (theme, saved games and private servers, Discord webhook, Anti-AFK) are read from the normal desktop's settings. The copy never writes them.
- **Not part of the copy**, because they affect the whole PC or duplicate the main copy: self-update, Performance/Boost features, power plan, GPU driver settings, writing the Roblox settings file, AFK Saver with its CPU cap, installing and removing extensions, and cards.
- **Disconnect alerts** for the background Roblox come from the main RoMulti, labelled "Background". It already reads the shared log folder and has the tray icon.

### Each copy only manages its own session

Today RoMulti lists every `RobloxPlayerBeta` process on the PC. Both copies must ignore Roblox processes from the other session for listing, roles, AFK Saver, Anti-AFK, layouts, unlocking and closing. Otherwise the main copy would put the background Roblox into AFK Saver and slow it down. The main copy shows the background Roblox only on its card.

One exception: matching Roblox log files to processes must still see **all** Roblox processes, because the log folder is shared. Filter by session after the matching, or two launches close together get each other's log.

### Closing extra startup apps

Windows starts the user's startup apps again in the new session. In the test this cost more than 1 GB. The cleanup is still needed without the desktop: services and scheduled tasks open apps too (5 were closed in the test).
- Only the child-mode copy does this, only for processes in its own session, checked again immediately before closing each one.
- Active during the first 90 seconds after the session starts. Apps the user opens there later are left alone.
- Allowed: anything under the Windows folder, Roblox, RoMulti and its extensions, and graphics driver and security software. Everything else is closed and written to the log by name.

### Memory guard

In the test, free RAM started at 4.2 GB and dipped to 0.4–0.7 GB while Roblox loaded, then settled around 2.5–3.4 GB. A strict limit would stop a healthy session, so:
- Below 1.0 GB: warn once, do not stop.
- Below 0.4 GB for 30 seconds without a break: stop the session and say why.
- No automatic stop during the first 3 minutes after Roblox starts in the session, and again for 3 minutes after each time it joins a game (seen in its log): the peak comes at the join, once 7.5 minutes after the start.

## Order of work

**Part 1 — checks with the lab** (throwaway code, owner present).

| Check | Result |
|---|---|
| 1 Password question | Password sign-in: none. PIN sign-in: asked at Start |
| 2 Service after a restart | Ready, no administrator needed |
| 3 Hidden fishing | **Passed**: 74 fish in 10.5 minutes while the owner used the PC, 0 clicks on the main desktop. RoMulti was closed on the main desktop, so check 9 is still needed |
| 5 Roblox only | **Passed** with the task and the desktop's own exit |
| 7 Lowest cost that still fishes | **Done**: Graphics 1, 30 FPS, below normal priority. The comparison with the owner's own settings at the same spot was skipped with the owner's consent |

**Part 2 — the background desktop.** The Desktops tab with one Desktop AFK card: setup, start, view, Desktop AFK mode, its own extension settings, and the owner's rule that everything stays in RoMulti until released. Windows docked as today follow it for the same Roblox process; a new process is docked again by hand until cards for the other accounts exist (part 3). Part 2 also includes *Extensions that take the mouse run in one place only* and *Each copy only manages its own session*, without which the macro could start on the main desktop too. It ends with:

- **Check 4 — Long run.** One hour in the background with these settings, while the owner plays a demanding game: catches stay within 10% of 7.4 per minute, memory stays stable, the game stays smooth. Also lock the PC for 5 minutes (Win+L) and see whether fishing continues; if not, the card says so.
- **Check 9 — F6 reaches one macro only.** The tests so far had RoMulti closed on the main desktop. With the main RoMulti open, Fisch Macro installed and another Roblox open there, press F6 in the background view: the macro starts in the background only, with 0 injected clicks on the main desktop.
- **Check 10 — The user's Roblox settings.** Join a game in the background, fish, stop: the shared settings file has the user's values, also after killing RoMulti in between.
- **Check 8 — Controller.** Only if the owner has one: it must not move the background character.

**Part 3 — cards for the other accounts.** Several saved cards on the main desktop, each with its own extensions, for the alt that watches Clover. Nothing in it needs administrator rights. It ends with:

- **Check 6 — Clover on a docked card.** The owner compares a docked card with today's behaviour while playing, watching for missed events.

If check 4 fails, stop and come back to the owner. Each part gets its own implementation plan.

## How we know it works

- Existing `test.ps1` suite still passes; build has zero warnings.
- Automated tests: cards saved and restored; Roblox matched to its card, including after a restart; the window list each extension copy receives, with no window in two copies; settings copied once and then independent; one place only for Fisch Macro; AFK Saver never applied to the background Roblox; the user's Roblox settings put back after a low-preset start, including after a crash; data locations in normal and child mode; session filtering; the closing rules (including "never in the wrong session"); setup and restore decisions for Remote Desktop originally on and originally off.
- Live check by the owner, using the example above: both cards run, Fisch fishes in the background for an hour while the owner plays, Clover alerts arrive from the alt, Alt+Tab keeps the alt with RoMulti. After a RoMulti restart both cards still have their extensions and settings, and the fish bar position from before this feature is unchanged. Remove setup returns the original Windows settings.
- A friend-like check: an existing install updated to this version keeps its extension settings, shows no administrator prompt, and works as before without adding a card.

## Left to the builder

File and class layout, where and how cards are stored, exact argument names, how Roblox is moved out of sight, how status is refreshed, log wording.

## Calls made here, not by the owner

The single saving level and Keep PC awake; the "Other Roblox windows" list and the general copy of each extension; one Roblox per card; telling a card's extensions that its Roblox is the one to watch; copying today's settings once into a card; moving Roblox out of sight instead of minimizing it; the built-in list for mouse-taking extensions; a card for the background instead of a live preview thumbnail; 1280×720; the RAM limits; the 90-second window; stopping being a full sign-out; button names; the order of the three parts; the macro status and its 3-minute notification; the 10-minute sign-out without a view.
