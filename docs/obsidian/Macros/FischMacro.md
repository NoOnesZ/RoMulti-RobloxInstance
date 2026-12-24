---
title: FischMacro
tags:
  - romulti
  - macro
  - extension
  - fisch
  - wpf
updated: 2026-12-24
version: 1.1.0
repo: https://github.com/NoOnesZ/FischMacro
path: D:\Roblox\FischMacro
---

# FischMacro

Branch of [[06 - Macros Hub]].

Related research: [[Background Fishing]] (background run in a second Windows session, design approved).

> [!INFO] Summary
> Automated fishing macro for Roblox **Fisch** (Windows x64 WPF, `.NET Framework 4.8`, C# 5) running purely externally (pixel capture + 0ms Win32 `SendInput`, **zero injection**). Runs as a standalone app (`FischMacro.exe`) or installs directly from GitHub as a RoMulti extension (`FischMacro-Extension-1.1.0.zip`, released as `v1.1.0`). Also includes a native Android 8–15 Auto-Reel port (`android/`, latest `android-v1.0.2`, signed R8 APK `103.4 KB` at `v1.0.13` parity).

## Identity & Build Artifacts

| Item | Value |
| :--- | :--- |
| **Extension ID** | `fisch-macro` (`apiVersion: 1`) |
| **Entry Assembly** | `FischMacro.dll` (`FischMacro.FischExtension`) |
| **Project Path** | `D:\Roblox\FischMacro` |
| **GitHub Repo** | `https://github.com/NoOnesZ/FischMacro` (pushed: `v1.1.0` PC Latest, `v1.0.14`, `android-v1.0.2` Android) |
| **Release Status** | **PC `v1.1.0` committed and released on GitHub (2026-12-24).** The owner tried Ultra Fast Catch in the live game and it works well. Still not tested live: Halibut Harpoon, Stellarwave Melody and the calibrated Custom UIs |
| **Standalone App** | `D:\Roblox\FischMacro\build\FischMacro.exe` |
| **RoMulti Extension DLL** | `D:\Roblox\FischMacro\build\FischMacro.dll` |
| **RoMulti Extension ZIP** | `D:\Roblox\FischMacro\build\FischMacro-Extension-1.1.0.zip` |
| **Android Release APK** | `D:\Roblox\FischMacro\build\FischMacro-Android-1.0.2.apk` (`103.4 KB`, signed R8, `v1.0.13` parity, 15/15 `FischMobileChecks`) |
| **1.0.9 baseline** | Git tags `v1.0.9` and `baseline-v1.0.9`. The local zip was removed at the owner's request on 2026-12-24 |
| **Shared Catalog JSON** | `D:\Roblox\FischMacro\data\rod_catalog.json` (`55.6 KB`) |
| **User Local Config** | `D:\Roblox\FischMacro\build\fischmacro-config.json` (**never overwrite during testing**) |
| **Build & Test Status** | 2026-12-24 (1.1.0): `FischMacroTests` **72 passed, 0 failed, 2 skipped** (the two wiki picture tests lack their local fixture files). `video_regression.py` was **not run** on the 2026-12-24 changes. Earlier run (before 2026-12-24): 100% PASS, 0 regressions. |
| **Build of 2026-12-24** | `D:\Roblox\FischMacro\build\` now holds 1.1.0 (`FischMacro.exe` 408.5 KB, `FischMacro.dll` 410.5 KB, zip 159.8 KB). `build\sebelum-1.1.0\` holds the 1.0.14 build and settings. The trial copies were removed on 2026-12-24. |

## Source Layout (`D:\Roblox\FischMacro\src\`)

| File | Primary Responsibility |
| :--- | :--- |
| `Program.cs` | Standalone WPF entry point (`980×770`), minimal window chrome, Always-on-Top & Dark/Light theme toggles. |
| `FischExtension.cs` | `IRoMultiExtension` v1 adapter so FischMacro loads in RoMulti's **Extensions** tab. |
| `FischMacroView.cs` | Clean `v1.0.11` 3-tab UI (**Quick Fish**, **Color Lab**, **Advanced**), control header (`F6`/`F8`/`F7`/`End`), Live Tracking Monitor + Activity Log toggles, Default-UI-first rod filter (`+ Add Rods...`), Auto Zoom-In / Rod Safeguard controls, and interactive Color Lab workflow. |
| `UiTheme.cs` | Dark/Light palettes, custom 6px `ScrollBar`, themed controls, and UI component factories. |
| `AreaOverlayWindow.cs` | Red Fish Box calibration overlay (`F8`), Freeze & Crop (`F7`), 11×11 magnifier Screen Color Picker, and **`ManageCustomRodsWindow`** modal. |
| `MacroEngine.cs` | Main state machine (`IDLE` → `CASTING` → `SHAKING` → `FISHING` → `POST_CATCH`). The loop itself is now in `MacroRun.cs`. Live `CastMeter`, `FishingLivenessGuard` (`2.8s` unproven static exit / `5.5s` post-motion boss-stagger grace), optional `Auto Zoom-In (I/O)`, `RodSafeguard` (Nuke/stuck re-equip), and `EnableRodGimmicks` runtime hooks (Halibut `!` dual-cover live re-clamping + Stellarwave `♪` note target lock & safe Zodiac click pulse). |
| `FishingTracker.cs` | Pure `v1.0.9` PD Controller & `EdgeSave` + active-fight off-target dimming (`0.64x` `ColorCluster` + interior-band `FindAdaptiveContrastSliderBox`), post-catch `"fish caught"`/bait/snow-border immunity, `BossTintContrast` (Apex/boss bar overrides & Dreadfin black), dynamic `-70%` shrink adaptation, `DualEdgeSpan`/`HollowDualEdge`, `AnalyzeOnirifalxGradient`, `AnalyzeHalibutHarpoon` (dual indigo + `Flak Krakenling` emerald skins + edge-groove mask), `AnalyzeStellarwave` (hollow-gap p75 luma + piano-immune fallback), Custom-UI-only bright outer-track luma ceiling (`ComputeOuterTrackMaxLuma`), and `IsForeignSlashVfx`. |
| `RodGimmicks.cs` | Rod-specific gimmick engines: `HalibutHarpoonGimmick` (floating royal-indigo `!` badge detector rejecting cyan harpoon projectiles + safe fish-retaining dual-cover target offset) and `StellarwaveZodiacSolver` (floating white `♪` note head tracker + 12-sign Zodiac Wheel 16×16 blurred silhouette template bank, greedy + 2-opt 1-to-1 permutation solver, and closed-loop star confirmation/blacklist). |
| `BoxAutoFinder.cs` | 2-stage Auto-Find Box engine (`AutoFindBoxOnStart` & `EnableShakeBox`): computes exact Roblox client-relative `FishArea`/`ShakeArea` via `GetClientRect`+`ClientToScreen`, visually snaps `FishArea` onto the live fishing bar once per Start (strict cold-start `FishingTracker` validation + vertical/horizontal edge refinement), expands `ShakeArea` if Click-Shake hits near/outside edges, saves & stays locked for the session, and supplies a silent open-water watchdog rect when Shake Box is closed. |
| `BarImageAnalyzer.cs` | Color Lab screenshot & Burst · Auto analyzer: unquantized median RGB extraction, solid & hollow dual-edge bar detection, full-height + protrusion Fish Line detection, and live normal + 45% dimmed verification. |
| `RodOcrDetector.cs` | WinRT OCR on Roblox hotbar to detect equipped rod name and map it to the Custom UI catalog or `Default UI`. |
| `RodCatalog.cs` & `RodCatalogData.cs` | Catalog of `Default UI` + 80+ Fischipedia Custom UI rods/skins (calibrated true colors across 48 wiki UIs + `Nevermoor`, `Flak Krakenling`, `Pinion's Aria`, `UseContrastFallback = true` across placeholder rods) + JSON exporter (`data/rod_catalog.json`) & fuzzy OCR matchers. |
| `MacroConfig.cs` | JSON persistence (`ConfigVersion = 8`, `AppVersion = "1.1.0"`, `EnableRodGimmicks = true`, `AutoFindBoxOnStart = false` default OFF, `EnableShakeBox = true`, `FirstRunSetupCompleted = false` on fresh downloads with `v6 -> v7 -> v8` auto-migration), safety invariant sanitization (`PdClamp > Deadzone`, factory defaults `MinTargetLinePixelsToStart = 6`, `MinBoxPixelsToStart = 28`, `BoundaryMarginFactor = 0.50`), and Custom UI visibility filter. |
| `NativeMethods.cs` | Win32 screen capture, DPI-aware cursor/screen metrics, and 0ms `SendInput` P/Invoke. |
| `BarLocator.cs` | Finds the tilted, shifted fishing bar in a wider area (Default UI only). |
| `CustomBarCheck.cs` | Refuses letters and scenery before a fight starts (Custom UI). |
| `GameIo.cs` | All Windows calls go through `IGameIo`, so the pretend game can run without Roblox. |
| `MacroRun.cs` | `RunLoop` split into 24 steps. |

## Core Architecture & Technical Methods (`v1.0.13` / `android-v1.0.2`)

### 1. Pure `v1.0.9` PD Controller & Exact `v1.0.9` IDLE Strictness
- **No `NarrowRecovery` Override:** Removed `NarrowRecovery` (`CenterLab`) because overriding tuned `Kp`/`Kd` with hardcoded deceleration on `<= 25%` bars degraded real boss fights compared to `v1.0.9`. Restored exact `v1.0.9` `EdgeSave` (`error * (clampedTgtVel - clampedBoxVel) > -60.0`) and learned asymmetric acceleration (`_estAccelRight` / `_estAccelLeft`).
- **Strict IDLE Cold-Start (`allowContrastFallback == false`):** IDLE detection stays 100% locked to `v1.0.9` strictness (`dimDefaultStart` requires full `TrackCoverage >= 0.28` and `targetTotal >= h / 2`), preventing dark ocean/Atlantis/Olympus backgrounds from blocking Auto-Cast.

### 2. Active-Fight Off-Target Dimming & Boss Gimmick Immunity
- **Post-Catch Fish-Caught & Snow-Border Immunity (`v1.0.13` / `android-v1.0.2`):**
  - Keeps `ColorCluster` strictly at `minScale = 0.64` with per-column solid height `>= h / 4` (prevents `y=0..2, 34..35` top/bottom snow borders from bloating a `286px` bar to `602px`).
  - Neutral-slate `Default UI` `isTrackLike` filter (`sat <= 22` & `R <= B + 8`) + `HasUniformOuterTrack` `maxSat = 28` block warm reddish caught fish + teal/cyan ocean water from spoofing track/boss bars in IDLE or post-catch.
  - Solid-bar horizontal continuity guard (`gapRuns <= 3`, `>= 72%` non-VFX solid columns) in BOTH `ColorCluster` and `FindAdaptiveContrastSliderBox` rejects multi-gap white `"You just caught..."` / `"Luminous Larva"` text banners.
  - Tightened `hasRecentKnownBox` to `0.22s`, IDLE `BossTintContrast` requires both outer track sides & non-edge framing (`cl > 8 && cr < w - 9`), and `TryRecoverBossTintedBarForSpecialRod` rejects off-screen overhang (`< -24px` / `> w + 24px`) and `> 16%` teleports (verified `0` stuck-after-fight on official `video_regression.py` Astraeus + Onirifalx clips).
- **Shadow-Safe Contrast Fallback (`FindAdaptiveContrastSliderBox`):** Keeps the `35%` darkest-column outer track baseline by default (immune to 50–120px dark avatar/rock shadows under Roblox's semi-transparent track) and switches to `15%` ONLY for active wide bars (`>= 58%` track width or `8%..34%` remaining track). Uses `p97` peak tracking during active fights so `-70%` boss-shrunk dimmed bars (`35–50px`) stay locked.
- **Boss & Apex Bar Color Overrides (`BossTintContrast`, active-only):** Catches Apex/boss bar recolors (Apex Leviathan cyan, Mosslurker green, Helios gold, Terrosunder tan, Styx purple, Frostwyrm ice blue, and Dreadfin black) using paired `(colR[x], colG[x], colB[x])` 72%-trimmed spread, full-height bar checks relative to outer track height, and strict Dreadfin outer-track verification (both edges matching `hiBg` or one edge matching exact `TrackColor <= 18` RGB).
- **Dynamic Boss Shrink & Stagger Grace:** `UpdateEstimatedBoxLength` adapts to boss bar shrinks down to `-70%` (3-frame confirmation) and restores when the shrink ends; `FishingLivenessGuard` keeps a `2.8s` exit on unproven static scenes while granting `5.5s` grace after live fight motion (`>= 24px` or `>= 4%` progress) for boss freezes/staggers (Elder Mossjaw, Frostwyrm, Kraken).

### 3. Clean `v1.0.11` UI & Session Safeguards
- Fresh installs show **`Default UI`** only (`+ Add Rods...` opt-in modal for 80+ Custom UI rods; OCR/Color Lab auto-unhides matched rods).
- Optional **`Auto Zoom-In (I/O)`** (`1` step before FPP) and **`Rod Safeguard`** (re-equips user-configured `RodHotbarSlot` after repeated failed casts, e.g. post-Nuke unequip).
- Verified `MinTargetLinePixelsToStart = 6`, `MinBoxPixelsToStart = 28`, `BoundaryMarginFactor = 0.50` as optimal factory defaults.

### 4. Unique Rod Gimmicks & Calibrated Custom UI Library (`v1.0.14` Local PC Build)
- **Halibut Harpoon & `Flak Krakenling` (`src/RodGimmicks.cs` + `AnalyzeHalibutHarpoon`):**
  - Dual-skin tracking: base slate-purple (`#5348A0` on `#2A2675` indigo track) AND mastery `Flak Krakenling` dark forest-green (`#162B24` / `#145039` emerald borders on `#1D324E` navy track), masking the 2px dark vertical inner edge grooves so the jet-black barbed harpoon shaft never snaps to a bar border.
  - Auto `!` Harpoon Landing Zone dual-cover (`EnableRodGimmicks`): scans the narrow floating strip above `FishArea` (`yMid - 0.112*fw .. yMid - 0.028*fw`), detects the circular royal-indigo `!` badge while rejecting flying electric-cyan projectiles (`22/22` offline frames, 100% precision & recall), and shifts the live PD target toward `(fishX + harpoonX) * 0.5` clamped strictly inside `±(halfBox - safeFishMargin)` so BOTH fish and `!` stay inside the control bar without risking fish loss.
- **Stellarwave Melody & 12-Sign Zodiac Wheel (`src/RodGimmicks.cs` + `AnalyzeStellarwave`):**
  - Bridges hollow Zodiac icon gaps inside the pastel cyan-pink-lavender bar via per-column p75 luma and locks the fish via the floating pure-white `♪` note head above `FishArea` (completely immune to the mini piano keyboard attached to the center of the control bar).
  - Solves the stationary 12-slot Zodiac Wheel (`x_rel = -0.3183 + s * 0.14875`) using star-count core-box luma (`> 175`), unified dark-bg + bar-subtracted blurred `16×16` silhouettes, greedy + 2-opt 1-to-1 permutation matching (`64/64` offline symbols across 2 resolutions & unseen Catch #2), closed-loop star confirmation/rejection blacklisting, and a safe press+release `PerformZodiacClick` (fires `MouseButton1Click`/`Activated`, nudges cursor clear before resuming LMB hold, only clicks when fish is safely centered inside `0.36 * boxLen`).
- **Custom UI Library Calibration & Bright-Track Support:**
  - Calibrated true Fischipedia RGB palettes across all 48 wiki Custom UIs (`Lemonade Serenade`, `Polaris Serenade`, `Darkheart`, `Bananade Serenade`, `Berrynade Serenade`, `MiguRod`, `Noctone`, `Requiem`, `Snowman Rod`, etc.), added `Nevermoor`, `Flak Krakenling`, and calibrated `Pinion's Aria`, enabled `UseContrastFallback = true` on all non-Onirifalx Custom UI rods (including 32 placeholder rods), and unlocked bright-track Custom UI rods via `ComputeOuterTrackMaxLuma` strictly for `rod.HasCustomUi` (leaving `Default UI` 100% unchanged).
- **Auto-Find Box, Shake Box Toggle & First-Run Mini-Tutorial (`src/BoxAutoFinder.cs`, `ConfigVersion = 8`):**
  - **`AutoFindBoxOnStart` defaults to `false` (OFF)** so manually aligned boxes remain untouched unless opted in. When enabled, runs once per Start: Stage 1 aligns to Roblox's drawable client rect (`GetClientRect` + `ClientToScreen`), Stage 2 visually snaps `FishArea` pixel-accurately onto the first live fishing bar (verified on real 1080p frames: Onirifalx `776×37+572+912`, Astraeus `776×47+572+901`, Default `776×37+572+907`, Idle `Found=False`), persists to `fischmacro-config.json`, and stays locked for the entire run.
  - **First-Time Quick Setup Mini-Tutorial (`FirstRunSetupCompleted`):** Shown automatically on fresh downloads (skipped for upgrading configs, replayable via `Setup Guide` button) with an interactive 3-step guide (Step 1: Align Rod Box / Find Box Now / opt-in Auto-Find -> Step 2: Choose Rod / OCR -> Step 3: Focus Roblox & press `F6`), plus immediate **`Skip`** and visible **`✕`** dismiss buttons.
  - **Find Box Settings** (top card in **Advanced** tab): **`Auto-Find Box on Start`** toggle (OFF by default), **`Show & Auto-Find Shake Box`** (`EnableShakeBox`, uncheck to close/hide the Blue Shake Box in both Auto-Find and `Align Box (F8)` while Screen-Dimming Watchdog safely samples Roblox center), **`Find Box Now`**, and **`Setup Guide`** replay button.
- **Honest Untested Scope (`v1.0.14`):**
  - Live in-game Roblox verification on Halibut Harpoon `!` timing, Stellarwave Melody Zodiac clicks at live resolution/ping, and non-wiki placeholder rods has not been run yet — pending owner live PC test before GitHub commit/push or Android porting. Dedicated rhythm/ring modes for **Tranquility Rod** (4-lane D/F/J/K) and **Pinion's Aria** (QTE ring) remain future follow-ups after `v1.0.14` PC acceptance.

## Fixes of 2026-12-24 (part of 1.0.14)
Committed by the owner in `cf1faa9`.

**Why the bar was lost**
- Fisch tilts the bar 1-3 degrees, shakes it about 20 px and slides it in from below.
- The old reader looked at one fixed strip. Measured on 1,923 real 1280x720 pictures: it lost the bar in 18-24 % of those that hold one.
- A loss of 0.22 s made the engine think the fight was over, so it cast again in the middle of the fight.
- Auto-Find took white bait text for the bar in 88 pictures, and saved the place of a moving bar in 56 of 873.

**The fix**
- `src/BarLocator.cs` (new) finds the tilted, shifted bar in a wider area. Default UI only.
- Now 99.9-100 % of 928 pictures with a bar are read, with no text misread.
- Auto-Find: 778 of 781 right. It now needs the same place in two scans before it saves.

**Refuted idea: the controller**
- The idea was that the PD controller is weak at 720p or 30 FPS.
- A simulation (240 fights per cell) gave nearly equal results for 120, 60 and 30 FPS, and for all widths. The controller was not changed.

**Other fixes**
- Roblox closed and reopened: the macro stayed "Paused" forever. Now it takes the new window, waits until it is in front, and sees 10 s of real game picture. One flat colour covers 42 % of the Roblox home page, at most 16 % of a game picture; the limit is 28 %. Another Roblox that was already open is never taken. Tested with the pretend game only.
- Failed casts had no limit. Now: 6 at normal speed, then the wait grows to 60 s. After 30 in a row (about 25 minutes) the macro stops and says why in the log.
- Settings: `fischmacro-config.json.bak` holds the last good save. A damaged file is kept as `.damaged`, the backup is used, and the user is told.
- Custom UI rods: `src/CustomBarCheck.cs` (new) refuses letters and scenery before a fight starts. On 184 real pictures without a bar: 483 -> 70 false hits, 63 -> 28 rods. Not zero. The catch progress strip or a moving bar overrules the check.
- `build.ps1` runs the tests before it packages; files in `build\` are replaced only when all pass.
- `RunLoop` (926 lines) is split into 24 steps in `src/MacroRun.cs`. All Windows calls go through `src/GameIo.cs` (`IGameIo`), so `tests/PretendGame.cs` can play whole fishing sessions without Roblox and without real clicks. 30 recorded sessions were identical before and after the split. `FischMacroTests.exe "Custom UI"` runs only the tests with that text in the name.

## Rod Safeguard, Hotbar Watch & Ultra Fast Catch (2026-12-24, version 1.1.0)
- **Status:** version `v1.1.0`, committed and released on GitHub. The owner tried Ultra Fast Catch in the live game: it works well. The rod fix over a long AFK session and the Olympian Devil are not confirmed live. The build from before is in `build\sebelum-1.1.0\`.

**Bug: the macro put the rod away itself**
- The slot key is a toggle in Roblox. Rod Safeguard pressed Slot 1 once after 2 casts without a bite, without knowing whether the rod was in the hand.
- Log evidence: in one episode the press was followed by two failed casts, and the second press by a catch at once.
- After 6 failed casts the wait grows to 60 s, which looks like the macro standing still.

**Discovery: the hotbar hides during a cast and a fight**
- Fisch hides the hotbar while a cast is charged (mouse held) and during the whole fight, and shows it again as soon as the fight is over.
- Measured on 1,230 pictures and 7 recorded casts with 3 rods: at least 56 % of sample points match while shown, at most 52 % while hidden.

**Fix (`src/HotbarWatch.cs`, used in `src/MacroRun.cs`)**
- The hotbar picture is learned from the first cast.
- If the hotbar stays visible while the click is held, the game did not take the cast. The slot key is pressed only after two such casts in a row.
- If the hotbar cannot be read, the old rule applies.
- A fight only ends when the hotbar is back. Before, a bar unreadable for 0.22 s ended the fight, and the next cast could go into the running fight.
- While the bar is hidden: hold it at the fish's last place, for at most 6 s.
- The 90 s catch limit no longer stops a fight while the hotbar is hidden (hard limit 10 minutes). Slowed fish take over two minutes.

**New setting: "Ultra Fast Catch"** (Quick Fish, Step 2, off by default)
- Casts as soon as the hotbar is back, and holds only 0.1 s after the game took the cast. This includes the first cast after Start.
- It sets the cast hold and Auto-Reel itself: Cast Power and Shake Mode are locked while it is on, and come back unchanged when it is turned off.
- The switch saves at once. In the first version it was in Advanced and only worked after pressing Save there.
- In the pretend game the gap from the end of a fight to the next cast went from 2.62 s to 0.54 s.
- After 3 short casts in a row without a bite it goes back to the normal cast until the next Start.

**Log**
- Now says caught / probably caught / lost, the bar length as % of the track, and how long the bar was hidden.

**Olympian Devil**
- The default bar changes colour: pink, magenta, green, blue, brown, dim.
- 13 of 14 drawn states with measured colours are read correctly. A purple warning column across the bar cuts the measured length.
- Attacks show a purple column first, then a beam at the same place. The macro does not dodge attacks.

**Not verified**
- How the companions Smudge (purple fish marker), Terroscuttler (second marker) and Little Meg (slower bar) affect reading. These come from the wiki only.

## FischMacro-Specific Pitfalls & Hard Constraints
- **The fishing bar is not at a fixed place:** never read it from one fixed strip, and never save its place from a single sight.
- **White bait text stands right behind the bar's place:** a colour match alone is not a bar.
- **NEVER re-enable `NarrowRecovery` (`CenterLab`)** over `v1.0.9` PD control.
- **NEVER relax IDLE `dimDefaultStart`** (never drop `targetTotal >= h / 2`, never add `translucentTrackCoverage` or IDLE `BossTintContrast`) — causes false-locks in dark biomes before Auto-Cast.
- **NEVER drop `bgCount` below `35%`** for normal-width bars — dark avatar/rock shadows behind Roblox's semi-transparent track collapse the entire track into one slab.
- **NEVER use single-edge `hiLuma <= 102` dark-bar inversion** — inverts real dimmed white `Default UI` bars resting at the left wall in dark biomes so the macro releases LMB forever.
- **Strict C# 5 + Zero Warnings:** `build.ps1` compiles with `/warn:4 /warnaserror` using `.NET Framework 4.x` `csc.exe`.
- **Process & Protected Files Safety:** Always check `Get-Process -Name FischMacro` before building (never kill user processes without permission); never modify or delete `build\fischmacro-config.json`.

## Open Issue: Lost Fish When the Bar Changes Colour
- **Seen 2026-12-23, version 1.0.13.** The fish left the bar on the right. The white bar then turned see-through green, yellow and red, with green claws over it. It stayed at the far left until the fish was gone, about 11 seconds. The catch streak ended.
- **Likely cause, not tested:** the macro looks for a white bar only.
- Useful for the owner's fish bar auto-detection.
- One such loss in 630 seconds of hidden fishing (see [[Background Fishing]] section L).
- Example picture (local file, not in the vault): removed with the old test folder on 2026-12-24
- **Update 2026-12-24:** tilting and shaking was the measured main cause of lost bars and is fixed. Whether this colour change case is fixed too is not tested live.

## Build & Verification
```powershell
powershell -ExecutionPolicy Bypass -File 'D:\Roblox\FischMacro\build.ps1'
```
Generated outputs:
- `D:\Roblox\FischMacro\build\FischMacro.exe`
- `D:\Roblox\FischMacro\build\FischMacro.dll`
- `D:\Roblox\FischMacro\build\FischMacro-Extension-1.1.0.zip`
- `D:\Roblox\FischMacro\build\FischMacro-Android-1.0.2.apk` (`103.4 KB`, `v1.0.13` parity)
- `D:\Roblox\FischMacro\data\rod_catalog.json` (`55.6 KB`)
- Verified for the owner's 1.0.14 build of 2026-12-23 (the numbers of 2026-12-24 are in the table at the top): `FischMacroTests` **55/55 PASS (0 failed, 0 skipped)** + `video_regression.py` (Onirifalx `432/432` & `388/388`, phantom `0/120`; Astraeus `458/458` & `280/281`, phantom `0/184` & `0/959` — **100% PASS**) + real 1080p `BoxAutoFinder` (Onirifalx/Astraeus/Default exact snap, Idle `0` false positives) + Halibut `!` (`22/22`) + Stellarwave Zodiac (`64/64`).
