---
title: FischMacro
tags:
  - romulti
  - macro
  - extension
  - fisch
  - wpf
updated: 2026-12-14
version: 1.0.2
repo: https://github.com/NoOnesZ/FischMacro
path: D:\Roblox\FischMacro
---

# FischMacro

Branch of [[06 - Macros Hub]].

> [!INFO] Summary
> Automated fishing macro for Roblox **Fisch** (Windows x64 WPF, `.NET Framework 4.8`, C# 5) running purely externally (pixel capture + 0ms Win32 `SendInput`, **zero injection**). Runs as a standalone app (`FischMacro.exe`) or installs directly from GitHub as a RoMulti extension (`FischMacro-Extension-1.0.2.zip`).

## Identity & Build Artifacts

| Item | Value |
| :--- | :--- |
| **Extension ID** | `fisch-macro` (`apiVersion: 1`) |
| **Entry Assembly** | `FischMacro.dll` (`FischMacro.FischExtension`) |
| **Project Path** | `D:\Roblox\FischMacro` |
| **GitHub Repo** | `https://github.com/NoOnesZ/FischMacro` (`v1.0.2`) |
| **Standalone App** | `D:\Roblox\FischMacro\build\FischMacro.exe` (~346 KB) |
| **RoMulti Extension DLL** | `D:\Roblox\FischMacro\build\FischMacro.dll` (~346 KB) |
| **RoMulti Extension ZIP** | `D:\Roblox\FischMacro\build\FischMacro-Extension-1.0.2.zip` (~124 KB) |
| **User Local Config** | `D:\Roblox\FischMacro\build\fischmacro-config.json` (**never overwrite during testing**) |
| **Build & Test Status** | `/warn:4 /warnaserror` **0 warnings**, `FischMacroTests` **32/32 PASS** |

## Source Layout (`D:\Roblox\FischMacro\src\`)

| File | Primary Responsibility |
| :--- | :--- |
| `Program.cs` | Standalone WPF entry point (`980×770`), minimal window chrome, Always-on-Top & Dark/Light theme toggles. |
| `FischExtension.cs` | `IRoMultiExtension` v1 adapter so FischMacro loads in RoMulti's **Extensions** tab. |
| `FischMacroView.cs` | Main 3-tab UI (**Quick Fish**, **Color Lab**, **Advanced**), control header (`F6`/`F8`/`F9`), Live Tracking Monitor + Activity Log toggles, rod filter, and interactive Color Lab workflow. |
| `UiTheme.cs` | Dark/Light palettes, custom 6px `ScrollBar` (`XamlReader.Parse`), themed `ComboBox`, `Expander`, `MakeSearchInput`, `MakeSectionEyebrow`, and UI component factories. |
| `AreaOverlayWindow.cs` | Red Fish Box calibration overlay (`F8`), Freeze & Crop (`F9`), 11×11 magnifier Screen Color Picker, and **`ManageCustomRodsWindow`** (`Choose Visible Custom UI Rods`) modal. |
| `MacroEngine.cs` | Main state machine loop (`IDLE` → `CASTING` → `SHAKING` → `FISHING` → `POST_CATCH`), natural hold-cast, shake (`Auto-Reel` / `Nav (\ + Enter)` / `Click Shake`), anti-stall recast watchdog, and emergency stop. |
| `FishingTracker.cs` | Bar tracker & PD braking physics (`ColorCluster`, `DualEdgeSpan`, `HollowDualEdge`, `HollowContrast`, `FindAdaptiveContrastSliderBox`, `IsForeignSlashVfx`, `ComputePdControl`, `DetectShakeCircle`). |
| `BarImageAnalyzer.cs` | Color Lab screenshot analyzer: unquantized median RGB extraction, solid & hollow dual-edge bar detection, full-height + protrusion Fish Line detection, auto-tolerance calibration, `TestWithLiveTracker` (100% normal + simulated 45% dimmed), and annotated preview. |
| `RodOcrDetector.cs` | WinRT OCR on Roblox hotbar to detect equipped rod name and map it to the Custom UI catalog or `Default UI`. |
| `RodCatalog.cs` & `RodCatalogData.cs` | Catalog of `Default UI` + ~84 Fischipedia Custom UI rods/skins (calibrated colors including `Fabulous Rod`, `Astraeus Serenade`, `Onirifalx`, `Polaris Serenade`, etc.) + color & fuzzy OCR matchers. |
| `MacroConfig.cs` | JSON persistence (`fischmacro-config.json`), safety invariant sanitization (`PdClamp > Deadzone`), and Custom UI visibility filtering (`FilterCustomUiRods`, `VisibleCustomRodNames`, `IsCustomUiRodVisible`, `EnsureCustomUiRodVisible`). |
| `NativeMethods.cs` | Win32 screen capture, DPI-aware cursor/screen metrics, and 0ms `SendInput` P/Invoke. |

## Core Architecture & Technical Methods

### 1. Dim-Proof, Aura-Proof & Slash-VFX-Proof Bar Tracking (`FishingTracker.cs`)
- **Foreign Slash VFX Immunity (`ComputeRodHueEnvelope` + `IsForeignSlashVfx`):** Filters out vivid foreign-hue slash flashes (Rage/Peppermint **RED**, Piercing/Trident **DARK BLUE**, Spooky **GREEN**) before bar & target tracking, with VFX gap bridging up to `42px`.
- **Self-Calibrating Median Contrast Box (`FindAdaptiveContrastSliderBox`):** Computes per-column vertical median RGB (naturally erasing diagonal `\` / `/` slashes) against a live darkest-35% outer track baseline so semi-transparent dimmed bars (`#4F4D47`, `#5A4638`, `#4F6B4E`) and 3-slash lilac buff halos (`Fabulous Rod`) stay locked with **0 `ArrowFallback` teleports** (verified across all 254 frames of `Fabulous Rod Ability.gif`).
- **Hollow & Dual-Edge Bar Support:** Supports two-color hollow bars (`DualEdgeSpan`, e.g. `Astraeus Serenade`), single-color hollow bars (`HollowDualEdge`), and dimmed contrast fallback (`HollowContrast`) down to 45% brightness.
- **Universal Global Tracking (Applies to Default UI + ALL 84+ Custom UIs):**
  - **RGB-Segment Gradient Matching (`MatchColorGradientSegment`):** Tracks smooth multi-color gradients (`B1→B2`, `B2→B3`) for all gradient Custom UIs (`Castbound`, `Masterline Rod`, `Rainbow Cluster Rod`, `Chrysalis`, `Fabulous`, etc.) without breaking hollow dark interiors (`Astraeus Serenade`).
  - **Edge-Clipping Compensation & Anti-Teleport Guard:** Infers unclipped center from `_estimatedBoxLength` when any rod hugs the FishArea wall and requires 2-frame confirmation for >18% 1-frame teleports.
  - **Vertical Straightness + Slash-Split Target Recovery + Temporal Continuity:** Enforces top+bottom third verticality (rejecting middle-only distractors), recovers slash-tilted Fish Lines across adjacent columns, and biases toward `_lastKnownTargetX`.
  - **Global Config Controls (`MacroConfig` + Advanced UI):** `GlobalOverrideFps` (lifts legacy 60 FPS cap on all Custom UIs to global `TargetFps`), `GlobalEnhancedTracking`, and `GlobalToleranceBoost` (`+0..18 RGB` active-fishing headroom across all rods).
- **Target vs Control Bar Disambiguation:** Chromaticity competition (`targetCloseToBox`), `maxScale = 1.08` cap on TargetLine, wide-run rejection (`rejectRunWiderThan = 26`), and empty-screen guard clearing ghost TargetLines after catch.

### 2. Kinetic-Energy-Budgeted PD Physics & Perfect-Catch Edge Shield
- **Online Asymmetric Acceleration Learning (`_estAccelRight` / `_estAccelLeft`):** Continuously measures real rightward thrust and leftward gravity away from walls so every rod & display resolution stops dead-center without hardcoded guessing.
- **Pure Box-Inertia Braking + Kinetic-Energy Speed Governor (`SpeedBrake`):** Uses true box stopping distance (`v_box * |v_box| / (2 * 0.85 * learnedAccel)`) without squaring opposing fish velocity (eliminates phantom mid-chase brakes) and softly caps excess bar momentum while the fish is safely inside the bar so sudden Mythic/Exotic reversals reverse cleanly without slingshotting off (`StepOv = +2.9px`, `RealCSV Onirifalx` **6/6 Perfect**, `maxErr` cut from `204px → 136px`).
- **Perfect-Catch Edge Shield (`EdgeSave`) & Brief-Occlusion Grace:** Projects 75ms ahead and drops artificial dwell to `0ms` on edge escape threats; holds mouse steady across `<36ms` 1–3 frame slash occlusions while the fishing bar remains on screen (instant release if the bar disappears).
- **Onirifalx Dedicated Gradient + Slash/Dimming Hardening:** `AnalyzeOnirifalxGradient` bridges foreign RED/GREEN slash VFX up to `42px` and recovers dimmed blue bars (`OnirifalxDimmed`) with `0` post-catch phantom frames; `Onirifalx`, `Castbound`, and `Masterline Rod` default to **90 FPS** scan speed.
- **Charge Meter & Catch Confirmation (`MacroEngine.cs`):** Live `CastMeter`, `ReadCatchProgress`, and `ReadCatchBannerAsync` confirm real catches and full-charge releases cleanly.

### 3. Focused UI & Custom UI Visibility Filter (`FischMacroView.cs` + `AreaOverlayWindow.cs`)
- **Choose Visible Custom UI Rods (`Choose UIs...` / `Shown X/84`):** 2-column checklist modal with color swatches, search, `Select All` / `Clear All` / `Active Only` / `Show All`. `Default UI` & `[Mine]` always remain visible; hidden rods automatically unhide if selected via OCR or Color Lab.
- **Supercharged Color Lab (Tab 2):**
  - **Quick Input:** `Freeze & Crop (F9)`, **`Snap Red Box`** (1-click capture of calibrated `F8` Red Fish Box), `Paste (Ctrl+V)`, `Open PNG...`, `OCR Name`, and **`Re-Auto`**.
  - **Smart Detection:** Extracts Fish Line (via full vertical span + top/bottom protrusion so outer track borders and `<`/`>` arrows never steal it) before sampling bar colors.
  - **Live Tracker Verification:** Every loaded image or color/tolerance edit immediately runs `FishingTracker` at **100% normal** and **simulated 45% dimmed** brightness (`Simulate 45% Dimmed Bar` toggle + green/accent/amber live status banner).
  - **Tuning & Save:** Inline `Line Tol`, `Bar Tol`, `FPS`, `Contrast` controls, plus **`Apply to Active`** (updates active rod directly) and **`Save New`**.

## FischMacro-Specific Pitfalls & Hard Constraints
- **Strict C# 5 + Zero Warnings:** `build.ps1` compiles with `/warn:4 /warnaserror` using `.NET Framework 4.x` `csc.exe`. All core files are explicitly listed in `$coreSources` inside `build.ps1`.
- **Pure Black (`#000000`) Swatch Handling:** Rods such as `Onirifalx`, `Chrysalis`, `Duskwire`, and `Sword of Darkness` have `TargetLineColor = 0` (`#000000`). `RodProfile.ToHex(0)` returns `"None"`, so Color Lab, eyedropper, and Quick Fish legends must explicitly render `#000000` as solid black.
- **Default `ArrowColor = 0` in Color Lab:** Newly extracted Color Lab profiles default `ArrowColor = 0` to prevent dimmed-bar `ArrowFallback` collisions.
- **Process & Config Safety:** Always check `Get-Process -Name FischMacro` before building (never kill user processes without permission), and never overwrite `D:\Roblox\FischMacro\build\fischmacro-config.json` during UI tests.

## Build & Verification
```powershell
powershell -ExecutionPolicy Bypass -File 'D:\Roblox\FischMacro\build.ps1'
```
Generated outputs:
- `D:\Roblox\FischMacro\build\FischMacro.exe`
- `D:\Roblox\FischMacro\build\FischMacro.dll`
- `D:\Roblox\FischMacro\build\FischMacro-Extension-1.0.2.zip`
- Automatically runs `FischMacroTests.exe` (**32/32 PASS**).
