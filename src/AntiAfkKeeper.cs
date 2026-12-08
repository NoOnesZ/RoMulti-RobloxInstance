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

    public sealed class AntiAfkPulseResult
    {
        public int PulsedCount { get; set; }
        public int FocusFailedCount { get; set; }
        public bool DeferredBecauseUserBusy { get; set; }
        public string PatternUsed { get; set; }
        public string Summary { get; set; }
    }

    public static class AntiAfkKeeper
    {
        internal const int MainIdleMs = 120000;

        private static readonly Random Rng = new Random();
        private static readonly Dictionary<int, int> PatrolStepByPid = new Dictionary<int, int>();

        private const ushort VK_MENU = 0x12;
        private const ushort VK_W = 0x57;
        private const ushort VK_A = 0x41;
        private const ushort VK_S = 0x53;
        private const ushort VK_D = 0x44;
        private const ushort VK_SPACE = 0x20;

        private const ushort SCAN_ALT = 0x38;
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

        public static uint GetSystemIdleMs()
        {
            var lii = new NativeMethods.LASTINPUTINFO();
            lii.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.LASTINPUTINFO));
            if (NativeMethods.GetLastInputInfo(ref lii))
            {
                return unchecked((uint)Environment.TickCount - lii.dwTime);
            }
            return 0;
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
            bool allowMainRole)
        {
            var res = new AntiAfkPulseResult();
            if (targetInstances == null || targetInstances.Count == 0)
            {
                res.Summary = "No open Roblox windows to pulse.";
                return res;
            }

            if (respectActiveUser && IsUserActivelyHoldingInput(allowMainRole ? MainIdleMs : 1200))
            {
                res.DeferredBecauseUserBusy = true;
                res.Summary = "User actively pressing controls — deferring Anti-AFK pulse briefly.";
                return res;
            }

            NativeMethods.MSG dummyMsg;
            NativeMethods.PeekMessage(out dummyMsg, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);

            IntPtr prevForeground = NativeMethods.GetForegroundWindow();
            NativeMethods.POINT prevCursor;
            bool hadCursor = NativeMethods.GetCursorPos(out prevCursor);

            int pulsed = 0;
            int failedFocus = 0;
            string lastPattern = "";

            try
            {
                foreach (var inst in targetInstances)
                {
                    if (inst == null || inst.WindowHandle == IntPtr.Zero) continue;
                    if (!allowMainRole && inst.Role != InstanceRole.AfkSaver) continue;
                    if (!NativeMethods.IsWindow(inst.WindowHandle)) continue;

                    IntPtr hwnd = inst.WindowHandle;
                    bool wasMinimized = NativeMethods.IsIconic(hwnd);
                    bool wasForeground = (hwnd == prevForeground);

                    if (!EnsureWindowFocused(hwnd))
                    {
                        failedFocus++;
                        continue;
                    }

                    // Minimized + Idle/EcoQoS Roblox needs ~340ms after restore so D3D/input loop wakes cleanly.
                    Thread.Sleep(wasMinimized ? 340 : RandInt(110, 155));

                    NativeMethods.RECT rect;
                    bool hasRect = NativeMethods.GetWindowRect(hwnd, out rect);

                    if (mode == AntiAfkMode.ClickOnly)
                    {
                        lastPattern = "Click Only";
                        if (hasRect)
                        {
                            SendSafeViewportClick(rect);
                            Thread.Sleep(RandInt(35, 65));
                            SendMicroMouseWiggle();
                        }
                    }
                    else
                    {
                        int step;
                        lock (PatrolStepByPid)
                        {
                            if (!PatrolStepByPid.TryGetValue(inst.ProcessId, out step)) step = 0;
                            PatrolStepByPid[inst.ProcessId] = (step + 1) % 4;
                        }

                        if (hasRect)
                        {
                            SendSafeViewportClick(rect);
                            Thread.Sleep(RandInt(35, 65));
                            SendCameraNudge(step);
                        }

                        int holdMs = RandInt(950, 1200);
                        switch (step)
                        {
                            case 0:
                                lastPattern = "Move W + Jump";
                                HoldKey(VK_W, SCAN_W, holdMs);
                                break;
                            case 1:
                                lastPattern = "Move S + Jump";
                                HoldKey(VK_S, SCAN_S, holdMs);
                                break;
                            case 2:
                                lastPattern = "Move D + Jump";
                                HoldKey(VK_D, SCAN_D, holdMs);
                                break;
                            default:
                                lastPattern = "Move A + Jump";
                                HoldKey(VK_A, SCAN_A, holdMs);
                                break;
                        }

                        Thread.Sleep(RandInt(50, 90));
                        HoldKey(VK_SPACE, SCAN_SPACE, RandInt(80, 125));
                        Thread.Sleep(RandInt(45, 80));
                    }

                    if (wasMinimized && !wasForeground)
                    {
                        Thread.Sleep(45);
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
                    }

                    pulsed++;
                }
            }
            finally
            {
                if (prevForeground != IntPtr.Zero && NativeMethods.IsWindow(prevForeground))
                    EnsureWindowFocused(prevForeground);
                if (hadCursor)
                    NativeMethods.SetCursorPos(prevCursor.X, prevCursor.Y);
            }

            res.PulsedCount = pulsed;
            res.FocusFailedCount = failedFocus;
            res.PatternUsed = lastPattern;
            res.Summary = failedFocus > 0
                ? string.Format("Anti-AFK ({0}): {1} OK, {2} focus blocked.", lastPattern, pulsed, failedFocus)
                : string.Format("Anti-AFK ({0}) pulsed {1} account(s).", lastPattern, pulsed);
            return res;
        }

        private static bool EnsureWindowFocused(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;

            if (NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            else
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);

            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            NativeMethods.BringWindowToTop(hwnd);
            if (NativeMethods.SetForegroundWindow(hwnd) && NativeMethods.GetForegroundWindow() == hwnd)
                return true;

            // Alt key tap unlocks Windows foreground lock safely without triggering menu activation
            SendKey(VK_MENU, SCAN_ALT, keyUp: false);
            SendKey(VK_MENU, SCAN_ALT, keyUp: true);

            IntPtr fg = NativeMethods.GetForegroundWindow();
            uint fgPid;
            uint targetPid;
            uint fgTid = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out fgPid) : 0;
            uint targetTid = NativeMethods.GetWindowThreadProcessId(hwnd, out targetPid);
            uint curTid = NativeMethods.GetCurrentThreadId();

            bool attachedFg = false;
            bool attachedTarget = false;
            try
            {
                if (fgTid != 0 && fgTid != curTid)
                    attachedFg = NativeMethods.AttachThreadInput(curTid, fgTid, true);
                if (targetTid != 0 && targetTid != curTid)
                    attachedTarget = NativeMethods.AttachThreadInput(curTid, targetTid, true);

                NativeMethods.BringWindowToTop(hwnd);
                NativeMethods.SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedTarget) NativeMethods.AttachThreadInput(curTid, targetTid, false);
                if (attachedFg) NativeMethods.AttachThreadInput(curTid, fgTid, false);
            }

            return NativeMethods.GetForegroundWindow() == hwnd;
        }

        private static void SendSafeViewportClick(NativeMethods.RECT r)
        {
            int w = Math.Max(100, r.Right - r.Left);
            int h = Math.Max(100, r.Bottom - r.Top);
            // Safe center-right neutral spot avoids Roblox topbar, left chat, and bottom hotbar.
            int x = r.Left + (int)(w * 0.62) + RandInt(-8, 9);
            int y = r.Top + (int)(h * 0.46) + RandInt(-8, 9);
            NativeMethods.SetCursorPos(x, y);
            Thread.Sleep(20);

            var inputs = new[]
            {
                CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_LEFTDOWN),
                CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_LEFTUP)
            };
            NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static void SendMicroMouseWiggle()
        {
            int dx = RandInt(0, 2) == 0 ? 3 : -3;
            var inputs = new[]
            {
                CreateMouseInput(dx, 0, NativeMethods.MOUSEEVENTF_MOVE),
                CreateMouseInput(-dx, 0, NativeMethods.MOUSEEVENTF_MOVE)
            };
            NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static void SendCameraNudge(int step)
        {
            int dir = (step % 2 == 0) ? 1 : -1;
            int totalDrag = dir * RandInt(26, 48);
            int chunks = 4;
            int perChunk = totalDrag / chunks;

            var down = new[] { CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_RIGHTDOWN) };
            NativeMethods.SendInput(1, down, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
            Thread.Sleep(25);

            for (int i = 0; i < chunks; i++)
            {
                var move = new[] { CreateMouseInput(perChunk, 0, NativeMethods.MOUSEEVENTF_MOVE) };
                NativeMethods.SendInput(1, move, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
                Thread.Sleep(18);
            }

            var up = new[] { CreateMouseInput(0, 0, NativeMethods.MOUSEEVENTF_RIGHTUP) };
            NativeMethods.SendInput(1, up, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
            Thread.Sleep(30);
        }

        private static void HoldKey(ushort vk, ushort scan, int durationMs)
        {
            SendKey(vk, scan, keyUp: false);
            Thread.Sleep(Math.Max(30, durationMs));
            SendKey(vk, scan, keyUp: true);
        }

        private static void SendKey(ushort vk, ushort scan, bool keyUp)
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
            NativeMethods.SendInput(1, new[] { input }, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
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
