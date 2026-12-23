using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace RoMulti
{
    public enum AntiAfkMode
    {
        ClickOnly,
        MovementPattern
    }

    public enum InstanceAntiAfkMode
    {
        Default,
        ClickOnly,
        Movement,
        Off
    }

    public sealed class AntiAfkPulseResult
    {
        public int PulsedCount { get; set; }
        public int FocusFailedCount { get; set; }
        public int InputFailedCount { get; set; }
        public bool FocusRestoreFailed { get; set; }
        public bool Interrupted { get; set; }
        public bool DeferredBecauseUserBusy { get; set; }
        public string Summary { get; set; }
    }

    public static class AntiAfkKeeper
    {
        // Puts a window that is outside every screen where the mouse can reach it, until it is disposed. May return null.
        internal static Func<IntPtr, IDisposable> BringIntoReach;

        private static IDisposable InReach(IntPtr hwnd)
        {
            var bring = BringIntoReach;
            return bring == null ? null : bring(hwnd);
        }

        internal const int MainIdleMs = 120000;

        private static readonly Random Rng = new Random();
        private static readonly Dictionary<int, int> PatrolStepByPid = new Dictionary<int, int>();
        private static readonly string FocusTracePath = Environment.GetEnvironmentVariable("ROMULTI_FOCUS_TRACE");
        private static readonly object SyntheticIdleLock = new object();
        private static bool _hasSyntheticBorrowTick;
        private static uint _lastSyntheticBorrowInputTick;
        private static DateTime _preservedIdleOriginUtc;

        private const ushort VK_W = 0x57;
        private const ushort VK_A = 0x41;
        private const ushort VK_S = 0x53;
        private const ushort VK_D = 0x44;
        private const ushort VK_SPACE = 0x20;

        private const ushort SCAN_W = 0x11;
        private const ushort SCAN_A = 0x1E;
        private const ushort SCAN_S = 0x1F;
        private const ushort SCAN_D = 0x20;
        private const ushort SCAN_SPACE = 0x39;

        private static readonly int[] WatchedActiveKeys = new[]
        {
            0x01, 0x02,             // LMB, RMB
            0x57, 0x41, 0x53, 0x44, // W A S D
            0x20,                   // Space
            0x51, 0x45, 0x52, 0x46, // Q E R F
            0x10                    // Shift
        };

        public static TimeSpan GetRandomizedNextDelay(int baseMinutes)
        {
            int clampedMin = Math.Max(3, Math.Min(18, baseMinutes));
            int jitterSec;
            lock (Rng)
            {
                jitterSec = Rng.Next(-40, 41);
            }
            int totalSec = Math.Max(90, clampedMin * 60 + jitterSec);
            return TimeSpan.FromSeconds(totalSec);
        }

        private static bool TryReadLastInputTick(out uint tick)
        {
            var lii = new NativeMethods.LASTINPUTINFO();
            lii.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.LASTINPUTINFO));
            if (NativeMethods.GetLastInputInfo(ref lii))
            {
                tick = lii.dwTime;
                return true;
            }
            tick = 0;
            return false;
        }

        private static void PreserveSyntheticIdleOrigin(DateTime idleOriginBefore, bool hadPreTick, uint preTick, bool hadPhysicalInput)
        {
            if (hadPhysicalInput) return;
            uint postTick;
            if (!TryReadLastInputTick(out postTick)) return;
            if (hadPreTick && postTick == preTick) return;

            lock (SyntheticIdleLock)
            {
                _preservedIdleOriginUtc = idleOriginBefore;
                _lastSyntheticBorrowInputTick = postTick;
                _hasSyntheticBorrowTick = true;
            }
        }

        public static uint GetSystemIdleMs()
        {
            uint tick;
            if (TryReadLastInputTick(out tick))
            {
                uint rawIdle = unchecked((uint)Environment.TickCount - tick);
                lock (SyntheticIdleLock)
                {
                    if (_hasSyntheticBorrowTick)
                    {
                        uint deltaFromBorrow = unchecked(tick - _lastSyntheticBorrowInputTick);
                        if (deltaFromBorrow <= 32u)
                        {
                            double preservedMs = (DateTime.UtcNow - _preservedIdleOriginUtc).TotalMilliseconds;
                            if (preservedMs >= rawIdle)
                                return preservedMs >= uint.MaxValue ? uint.MaxValue : (uint)preservedMs;
                        }
                        else
                        {
                            _hasSyntheticBorrowTick = false;
                        }
                    }
                }
                return rawIdle;
            }
            return 0;
        }

        internal static void ResetSyntheticIdleTrackingForTest()
        {
            lock (SyntheticIdleLock)
                _hasSyntheticBorrowTick = false;
        }

        public static bool IsUserActivelyHoldingInput(int minIdleMs)
        {
            foreach (int vk in WatchedActiveKeys)
            {
                if ((NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0)
                    return true;
            }

            if (minIdleMs > 0)
            {
                uint idleMs = GetSystemIdleMs();
                if (idleMs < (uint)minIdleMs)
                    return true;
            }

            return false;
        }

        public static void PruneDeadPids(HashSet<int> activePids)
        {
            if (activePids == null) return;
            lock (PatrolStepByPid)
            {
                var toRemove = new List<int>();
                foreach (int pid in PatrolStepByPid.Keys)
                {
                    if (!activePids.Contains(pid)) toRemove.Add(pid);
                }
                foreach (int dead in toRemove) PatrolStepByPid.Remove(dead);
            }
        }

        public static AntiAfkPulseResult ExecutePulse(
            IList<RobloxInstanceInfo> targetInstances,
            AntiAfkMode mode,
            bool respectActiveUser,
            bool allowMainRole,
            CancellationToken cancellation = default(CancellationToken),
            Action<int, Func<bool>> onInstanceFocused = null)
        {
            var result = new AntiAfkPulseResult();
            if (targetInstances == null || targetInstances.Count == 0)
            {
                result.Summary = "No open Roblox windows to pulse.";
                return result;
            }

            if (respectActiveUser && IsUserActivelyHoldingInput(MainIdleMs))
            {
                result.DeferredBecauseUserBusy = true;
                result.Summary = "Waiting for idle.";
                return result;
            }

            bool anyEligible = false;
            foreach (var candidate in targetInstances)
            {
                if (candidate == null || candidate.IsDisconnected ||
                    candidate.AntiAfkModeOverride == InstanceAntiAfkMode.Off ||
                    (!allowMainRole && candidate.Role != InstanceRole.AfkSaver)) continue;
                uint candidateOwner;
                if (candidate.WindowHandle != IntPtr.Zero &&
                    NativeMethods.GetWindowThreadProcessId(candidate.WindowHandle, out candidateOwner) != 0 &&
                    candidateOwner == (uint)candidate.ProcessId)
                {
                    anyEligible = true;
                    break;
                }
            }
            if (!anyEligible)
            {
                result.Summary = "No eligible Roblox windows to pulse.";
                return result;
            }

            IntPtr expectedForeground = NativeMethods.GetForegroundWindow();
            uint originalOwner;
            if (expectedForeground == IntPtr.Zero ||
                NativeMethods.GetWindowThreadProcessId(expectedForeground, out originalOwner) == 0)
            {
                result.FocusFailedCount++;
                result.Summary = "Anti-AFK skipped because there is no foreground window to restore.";
                return result;
            }

            uint preIdleMs = GetSystemIdleMs();
            DateTime idleOriginBeforePulse = DateTime.UtcNow.AddMilliseconds(-preIdleMs);
            uint preTick;
            bool hadPreTick = TryReadLastInputTick(out preTick);

            using (var activity = new PhysicalInputMonitor())
            {
                if (!activity.IsAvailable)
                {
                    result.InputFailedCount++;
                    result.Summary = "Anti-AFK skipped because Windows input monitoring is unavailable.";
                    return result;
                }

                try
                {
                    return ExecutePulseCore(targetInstances, mode, allowMainRole, cancellation,
                        activity, expectedForeground, originalOwner, result, onInstanceFocused);
                }
                finally
                {
                    PreserveSyntheticIdleOrigin(idleOriginBeforePulse, hadPreTick, preTick, activity.HasPhysicalInput());
                }
            }
        }

        public static bool BorrowWindowFocus(
            IntPtr hwnd,
            int pid,
            int minIdleMs,
            Func<Func<bool>, bool> onFocused,
            CancellationToken cancellation = default(CancellationToken),
            Action<Exception> onError = null)
        {
            if (hwnd == IntPtr.Zero || pid <= 0 || onFocused == null || cancellation.IsCancellationRequested)
                return false;
            if (minIdleMs > 0 && IsUserActivelyHoldingInput(minIdleMs))
                return false;

            uint preIdleMs = GetSystemIdleMs();
            DateTime idleOriginBeforeBorrow = DateTime.UtcNow.AddMilliseconds(-preIdleMs);
            uint preTick;
            bool hadPreTick = TryReadLastInputTick(out preTick);

            uint targetOwner;
            if (NativeMethods.GetWindowThreadProcessId(hwnd, out targetOwner) == 0 || targetOwner != (uint)pid)
                return false;

            IntPtr expectedForeground = NativeMethods.GetForegroundWindow();
            uint originalOwner;
            if (expectedForeground == IntPtr.Zero ||
                NativeMethods.GetWindowThreadProcessId(expectedForeground, out originalOwner) == 0)
                return false;

            using (var activity = new PhysicalInputMonitor())
            {
                if (!activity.IsAvailable || cancellation.IsCancellationRequested || activity.HasPhysicalInput())
                    return false;

                bool minimized = NativeMethods.IsIconic(hwnd);
                NativeMethods.POINT cursor;
                bool hadCursor = NativeMethods.GetCursorPos(out cursor);
                Func<bool> canBorrow = () => !cancellation.IsCancellationRequested && !activity.HasPhysicalInput();

                if (!EnsureWindowFocused(hwnd, expectedForeground, canBorrow))
                {
                    if (OwnsForeground(hwnd, pid) && expectedForeground != hwnd)
                        RestoreBorrowedFocus(hwnd, pid, expectedForeground, originalOwner, minimized);
                    uint checkOwner;
                    if (minimized && !NativeMethods.IsIconic(hwnd) && !OwnsForeground(hwnd, pid) &&
                        NativeMethods.GetWindowThreadProcessId(hwnd, out checkOwner) != 0 && checkOwner == (uint)pid)
                        NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
                    return false;
                }

                Func<bool> canContinue = () => !cancellation.IsCancellationRequested &&
                    !activity.HasPhysicalInput() && OwnsForeground(hwnd, pid);
                bool settled = false;
                bool completed = false;
                try
                {
                    settled = WaitForFocus(minimized ? 260 : 90, canContinue);
                    if (settled)
                    {
                        try { using (InReach(hwnd)) completed = onFocused(canContinue); }
                        catch (Exception ex)
                        {
                            completed = false;
                            if (onError != null) { try { onError(ex); } catch { } }
                        }
                    }
                }
                finally
                {
                    if (OwnsForeground(hwnd, pid))
                    {
                        if (settled && canContinue() && hadCursor)
                            MoveCursor(cursor);
                        if (expectedForeground != hwnd)
                        {
                            RestoreBorrowedFocus(hwnd, pid, expectedForeground, originalOwner, minimized);
                            if (minimized && NativeMethods.GetForegroundWindow() == expectedForeground)
                                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
                        }
                    }

                    // Preserve the user's real idle origin across synthetic SendInput calls made inside
                    // BorrowWindowFocus so periodic extension peeks do not starve Anti-AFK or sibling scouts.
                    PreserveSyntheticIdleOrigin(idleOriginBeforeBorrow, hadPreTick, preTick, activity.HasPhysicalInput());
                }
                return completed;
            }
        }

        private static AntiAfkPulseResult ExecutePulseCore(
            IList<RobloxInstanceInfo> targetInstances, AntiAfkMode mode, bool allowMainRole,
            CancellationToken cancellation, PhysicalInputMonitor activity,
            IntPtr expectedForeground, uint originalOwner, AntiAfkPulseResult result,
            Action<int, Func<bool>> onInstanceFocused)
        {
            foreach (var inst in targetInstances)
            {
                if (cancellation.IsCancellationRequested || activity.HasPhysicalInput() ||
                    NativeMethods.GetForegroundWindow() != expectedForeground)
                {
                    result.Interrupted = true;
                    break;
                }
                if (inst == null || inst.IsDisconnected || inst.AntiAfkModeOverride == InstanceAntiAfkMode.Off ||
                    (!allowMainRole && inst.Role != InstanceRole.AfkSaver)) continue;

                IntPtr hwnd = inst.WindowHandle;
                uint owner;
                if (hwnd == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(hwnd, out owner) == 0 ||
                    owner != (uint)inst.ProcessId) continue;

                bool minimized = NativeMethods.IsIconic(hwnd);
                NativeMethods.POINT cursor;
                bool hadCursor = NativeMethods.GetCursorPos(out cursor);
                Func<bool> canBorrow = () => !cancellation.IsCancellationRequested && !activity.HasPhysicalInput();
                TraceFocus(inst.ProcessId, "borrow requested");
                if (!EnsureWindowFocused(hwnd, expectedForeground, canBorrow))
                {
                    TraceFocus(inst.ProcessId, "borrow blocked");
                    // Clean up if SW_RESTORE un-minimized the window or late activation landed right on abort.
                    if (OwnsForeground(hwnd, inst.ProcessId) && expectedForeground != hwnd)
                    {
                        result.FocusRestoreFailed = !RestoreBorrowedFocus(hwnd, inst.ProcessId,
                            expectedForeground, originalOwner, minimized);
                    }
                    if (minimized && !NativeMethods.IsIconic(hwnd) && !OwnsForeground(hwnd, inst.ProcessId) &&
                        NativeMethods.GetWindowThreadProcessId(hwnd, out owner) != 0 && owner == (uint)inst.ProcessId)
                    {
                        NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
                    }

                    bool abortedByUserOrCancel = cancellation.IsCancellationRequested || activity.HasPhysicalInput() ||
                        NativeMethods.GetForegroundWindow() != expectedForeground;
                    if (abortedByUserOrCancel || result.FocusRestoreFailed)
                    {
                        result.Interrupted = true;
                        break;
                    }
                    result.FocusFailedCount++;
                    continue;
                }

                TraceFocus(inst.ProcessId, "borrowed");
                Func<bool> canContinue = () => !cancellation.IsCancellationRequested &&
                    !activity.HasPhysicalInput() && OwnsForeground(hwnd, inst.ProcessId);
                bool settled = false;
                bool completed = false;
                try
                {
                    settled = WaitForFocus(minimized ? 340 : RandInt(110, 155), canContinue);
                    if (settled)
                    {
                        AntiAfkMode effectiveMode = inst.AntiAfkModeOverride == InstanceAntiAfkMode.ClickOnly
                            ? AntiAfkMode.ClickOnly : inst.AntiAfkModeOverride == InstanceAntiAfkMode.Movement
                            ? AntiAfkMode.MovementPattern : mode;
                        TraceFocus(inst.ProcessId, "input " + effectiveMode);
                        using (InReach(hwnd))
                        {
                            completed = PulseFocusedWindow(hwnd, effectiveMode, inst.ProcessId, canContinue);
                            TraceFocus(inst.ProcessId, completed ? "input completed" : "input stopped");
                            if (completed && onInstanceFocused != null && canContinue())
                            {
                                try { onInstanceFocused(inst.ProcessId, canContinue); }
                                catch { }
                            }
                        }
                    }
                }
                finally
                {
                    // Undo a borrowed foreground even when sending input failed. Never move
                    // the foreground back after a different window has already taken it.
                    if (OwnsForeground(hwnd, inst.ProcessId))
                    {
                        if (settled && canContinue() && hadCursor)
                            MoveCursor(cursor);
                        if (expectedForeground != hwnd)
                        {
                            TraceFocus(inst.ProcessId, "return requested");
                            result.FocusRestoreFailed = !RestoreBorrowedFocus(hwnd, inst.ProcessId,
                                expectedForeground, originalOwner, minimized);
                            TraceFocus(inst.ProcessId, result.FocusRestoreFailed ? "return blocked" : "returned");
                            if (minimized && NativeMethods.GetForegroundWindow() == expectedForeground)
                                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
                        }
                    }
                }

                if (completed) result.PulsedCount++;
                if (result.FocusRestoreFailed || cancellation.IsCancellationRequested ||
                    NativeMethods.GetForegroundWindow() != expectedForeground || !settled ||
                    activity.HasPhysicalInput())
                {
                    result.Interrupted = true;
                    break;
                }

                if (!completed) result.InputFailedCount++;
            }

            result.Summary = result.FocusRestoreFailed ? "Windows did not return focus to the previous app."
                : result.Interrupted ? "Pulse stopped after an input or foreground change, or cancellation."
                : string.Format("{0} account(s) pulsed, {1} focus blocked, {2} input failed.",
                    result.PulsedCount, result.FocusFailedCount, result.InputFailedCount);
            return result;
        }

        private static bool OwnsForeground(IntPtr hwnd, int pid)
        {
            uint owner;
            return NativeMethods.GetForegroundWindow() == hwnd &&
                NativeMethods.GetWindowThreadProcessId(hwnd, out owner) != 0 && owner == (uint)pid;
        }

        private static bool MoveCursor(NativeMethods.POINT point)
        {
            var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (!bounds.Contains(point.X, point.Y)) return false;
            int x = (int)(((2L * (point.X - bounds.Left) + 1) * 32768) / bounds.Width);
            int y = (int)(((2L * (point.Y - bounds.Top) + 1) * 32768) / bounds.Height);
            const uint absoluteOnVirtualDesktop = 0x8000 | 0x4000;
            return TrySend(CreateMouseInput(x, y, NativeMethods.MOUSEEVENTF_MOVE | absoluteOnVirtualDesktop));
        }

        private static bool WaitForFocus(int delay, Func<bool> canContinue)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (canContinue())
            {
                int remaining = delay - (int)timer.ElapsedMilliseconds;
                if (remaining <= 0) return true;
                Thread.Sleep(Math.Min(remaining, 20));
            }
            return false;
        }

        private static bool PulseFocusedWindow(IntPtr hwnd, AntiAfkMode mode, int pid, Func<bool> canContinue)
        {
            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(hwnd, out rect) ||
                !SendViewportClick(hwnd, rect, canContinue) ||
                !WaitForFocus(RandInt(35, 65), canContinue)) return false;

            if (mode == AntiAfkMode.ClickOnly)
            {
                int dx = RandInt(0, 2) == 0 ? 3 : -3;
                return SendMousePair(
                    CreateMouseInput(dx, 0, NativeMethods.MOUSEEVENTF_MOVE),
                    CreateMouseInput(-dx, 0, NativeMethods.MOUSEEVENTF_MOVE),
                    canContinue);
            }

            int step;
            lock (PatrolStepByPid)
            {
                PatrolStepByPid.TryGetValue(pid, out step);
                PatrolStepByPid[pid] = (step + 1) % 4;
            }
            if (!SendCameraNudge(step, canContinue)) return false;
            ushort[] keys = { VK_W, VK_S, VK_D, VK_A };
            ushort[] scans = { SCAN_W, SCAN_S, SCAN_D, SCAN_A };
            return HoldKey(keys[step], scans[step], RandInt(950, 1200), canContinue) &&
                WaitForFocus(RandInt(50, 90), canContinue) &&
                HoldKey(VK_SPACE, SCAN_SPACE, RandInt(80, 125), canContinue);
        }

        private static bool EnsureWindowFocused(IntPtr target, IntPtr previous, Func<bool> canBorrow)
        {
            if (!canBorrow() || !NativeMethods.IsWindow(target)) return false;
            if (NativeMethods.GetForegroundWindow() == target) return true;
            if (NativeMethods.GetForegroundWindow() != previous) return false;

            if (NativeMethods.IsIconic(target) &&
                NativeMethods.ShowWindowAsync(target, NativeMethods.SW_RESTORE) &&
                WaitForActivation(target, previous, 220, canBorrow)) return true;

            if (!canBorrow() || NativeMethods.GetForegroundWindow() != previous) return false;
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            bool requested = NativeMethods.SetForegroundWindow(target);
            if (requested && WaitForActivation(target, previous, 260, canBorrow)) return true;
            if (NativeMethods.GetForegroundWindow() == target) return true;
            if (!canBorrow() || NativeMethods.GetForegroundWindow() != previous) return false;

            // Background foreground-lock handoff: briefly attach to foreground thread without sending fake keys.
            TryActivateViaThreadAttach(target, previous, canBorrow);
            return WaitForActivation(target, previous, 260, canBorrow);
        }

        private static bool RestoreBorrowedFocus(IntPtr borrowed, int borrowedPid, IntPtr original,
            uint originalPid, bool wasMinimized)
        {
            uint owner;
            if (NativeMethods.GetWindowThreadProcessId(original, out owner) == 0 ||
                owner != originalPid || NativeMethods.IsIconic(original))
                return !OwnsForeground(borrowed, borrowedPid);

            if (!OwnsForeground(borrowed, borrowedPid)) return true;

            // First try direct explicit activation back to the original window.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            if (NativeMethods.SetForegroundWindow(original) && WaitForActivation(original, borrowed, 220, null))
                return true;

            if (!OwnsForeground(borrowed, borrowedPid)) return true;
            TryActivateViaThreadAttach(original, borrowed, null);
            if (WaitForActivation(original, borrowed, 220, null)) return true;

            // Windows chooses the next window when the borrowed window is minimized.
            if (!OwnsForeground(borrowed, borrowedPid)) return true;
            if (!NativeMethods.ShowWindowAsync(borrowed, NativeMethods.SW_MINIMIZE))
                return !OwnsForeground(borrowed, borrowedPid);

            WaitForFocus(200, () => OwnsForeground(borrowed, borrowedPid));
            bool returned = NativeMethods.GetForegroundWindow() == original;
            if (!wasMinimized && !OwnsForeground(borrowed, borrowedPid) && NativeMethods.IsIconic(borrowed) &&
                NativeMethods.GetWindowThreadProcessId(borrowed, out owner) != 0 && owner == (uint)borrowedPid)
                NativeMethods.ShowWindowAsync(borrowed, NativeMethods.SW_SHOWNOACTIVATE);

            return returned;
        }

        private static void TryActivateViaThreadAttach(IntPtr target, IntPtr expectedForeground, Func<bool> canContinue)
        {
            NativeMethods.MSG msg;
            NativeMethods.PeekMessage(out msg, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);

            if (canContinue != null && !canContinue()) return;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != expectedForeground) return;

            uint fgPid;
            uint targetPid;
            uint fgTid = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out fgPid) : 0;
            uint targetTid = NativeMethods.GetWindowThreadProcessId(target, out targetPid);
            uint curTid = NativeMethods.GetCurrentThreadId();

            bool attachedFg = false;
            bool attachedTarget = false;
            try
            {
                if (fgTid != 0 && fgTid != curTid)
                    attachedFg = NativeMethods.AttachThreadInput(curTid, fgTid, true);
                if (targetTid != 0 && targetTid != curTid && targetTid != fgTid)
                    attachedTarget = NativeMethods.AttachThreadInput(curTid, targetTid, true);

                if ((canContinue != null && !canContinue()) || NativeMethods.GetForegroundWindow() != expectedForeground) return;
                NativeMethods.BringWindowToTop(target);
                IntPtr current = NativeMethods.GetForegroundWindow();
                if ((canContinue == null || canContinue()) && (current == target || current == expectedForeground))
                    NativeMethods.SetForegroundWindow(target);
            }
            finally
            {
                if (attachedTarget) NativeMethods.AttachThreadInput(curTid, targetTid, false);
                if (attachedFg) NativeMethods.AttachThreadInput(curTid, fgTid, false);
            }
        }

        private static bool WaitForActivation(IntPtr target, IntPtr previous, int timeoutMs, Func<bool> canContinue)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                if (foreground == target) return true;
                if (foreground != previous && foreground != IntPtr.Zero) return false;
                if (canContinue != null && !canContinue()) return false;
                Thread.Sleep(15);
            }
            while (clock.ElapsedMilliseconds < timeoutMs);
            return NativeMethods.GetForegroundWindow() == target;
        }

        private static void TraceFocus(int pid, string phase)
        {
            if (string.IsNullOrEmpty(FocusTracePath)) return;
            try
            {
                System.IO.File.AppendAllText(FocusTracePath,
                    string.Format("{0:o},{1},{2}{3}", DateTime.UtcNow, pid, phase, Environment.NewLine));
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }

        private static bool IsUncoveredViewportPoint(IntPtr target, NativeMethods.POINT point)
        {
            // Inspect window bounds without sending a hit-test message to a foreign GUI thread.
            IntPtr window = NativeMethods.GetTopWindow(IntPtr.Zero);
            for (int i = 0; window != IntPtr.Zero && i < 150; i++)
            {
                if (window == target) return true;
                if (NativeMethods.IsWindowVisible(window) && !NativeMethods.IsIconic(window) &&
                    !NativeMethods.IsWindowCloaked(window) && !NativeMethods.IsMouseTransparentLayeredWindow(window))
                {
                    NativeMethods.RECT bounds;
                    if (NativeMethods.GetWindowRect(window, out bounds) &&
                        point.X >= bounds.Left && point.X < bounds.Right &&
                        point.Y >= bounds.Top && point.Y < bounds.Bottom) return false;
                }
                window = NativeMethods.GetWindow(window, NativeMethods.GW_HWNDNEXT);
            }
            return false;
        }

        private static bool SendViewportClick(IntPtr hwnd, NativeMethods.RECT rect, Func<bool> canContinue)
        {
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width < 100 || height < 100 || !canContinue()) return false;

            var point = new NativeMethods.POINT
            {
                X = rect.Left + (int)(width * 0.62) + RandInt(-8, 9),
                Y = rect.Top + (int)(height * 0.46) + RandInt(-8, 9)
            };
            if (!MoveCursor(point) || !WaitForFocus(20, canContinue)) return false;

            NativeMethods.POINT actual;
            if (!NativeMethods.GetCursorPos(out actual) || Math.Abs(actual.X - point.X) > 1 ||
                Math.Abs(actual.Y - point.Y) > 1 || !IsUncoveredViewportPoint(hwnd, actual)) return false;

            return SendMousePair(
                CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_LEFTDOWN),
                CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_LEFTUP), canContinue, releaseIfPartial: true);
        }

        private static bool SendMousePair(NativeMethods.INPUT first, NativeMethods.INPUT second,
            Func<bool> canContinue, bool releaseIfPartial = false)
        {
            if (!canContinue()) return false;
            uint sent = NativeMethods.SendInput(2, new[] { first, second }, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
            if (sent == 1 && releaseIfPartial) TrySend(second);
            return sent == 2;
        }

        private static bool SendCameraNudge(int step, Func<bool> canContinue)
        {
            int direction = step % 2 == 0 ? 1 : -1;
            int perChunk = direction * RandInt(26, 48) / 4;
            if (!canContinue() || !TrySend(CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_RIGHTDOWN)))
                return false;
            try
            {
                if (!WaitForFocus(25, canContinue)) return false;
                for (int i = 0; i < 4; i++)
                {
                    if (!canContinue() || !TrySend(CreateMouseInput(perChunk, 0, NativeMethods.MOUSEEVENTF_MOVE)) ||
                        !WaitForFocus(18, canContinue)) return false;
                }
                return true;
            }
            finally
            {
                TrySend(CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_RIGHTUP));
            }
        }

        private static bool HoldKey(ushort vk, ushort scan, int durationMs, Func<bool> canContinue)
        {
            if (!canContinue() || !SendKey(vk, scan, keyUp: false)) return false;
            try
            {
                return WaitForFocus(durationMs, canContinue);
            }
            finally
            {
                SendKey(vk, scan, keyUp: true);
            }
        }

        private static bool TrySend(NativeMethods.INPUT input)
        {
            return NativeMethods.SendInput(1, new[] { input }, Marshal.SizeOf(typeof(NativeMethods.INPUT))) == 1;
        }

        private static bool SendKey(ushort vk, ushort scan, bool keyUp)
        {
            uint flags = NativeMethods.KEYEVENTF_SCANCODE | (keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0u);
            var input = new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = scan,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            };
            return TrySend(input);
        }

        private static NativeMethods.INPUT CreateMouseInput(int dx, int dy, uint flags)
        {
            return new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_MOUSE,
                U = new NativeMethods.InputUnion
                {
                    mi = new NativeMethods.MOUSEINPUT
                    {
                        dx = dx,
                        dy = dy,
                        mouseData = 0,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            };
        }

        private static int RandInt(int minInclusive, int maxExclusive)
        {
            lock (Rng)
            {
                return Rng.Next(minInclusive, maxExclusive);
            }
        }
    }
}
