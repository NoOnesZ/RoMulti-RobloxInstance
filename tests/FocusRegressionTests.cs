using System;
using System.Diagnostics;

namespace RoMulti
{
    internal static class NativeMethods
    {
        public const uint INPUT_KEYBOARD=1, INPUT_MOUSE=0, KEYEVENTF_SCANCODE=8, KEYEVENTF_KEYUP=2;
        public const uint MOUSEEVENTF_LEFTDOWN=2, MOUSEEVENTF_LEFTUP=4, MOUSEEVENTF_RIGHTDOWN=8, MOUSEEVENTF_RIGHTUP=16, MOUSEEVENTF_MOVE=1;
        public const int SW_RESTORE=9, SW_SHOW=5, SW_MINIMIZE=6, SW_SHOWMINNOACTIVE=7, SW_SHOWNOACTIVATE=4, PM_NOREMOVE=0;
        public struct POINT { public int X,Y; }
        public struct RECT { public int Left,Top,Right,Bottom; }
        public struct MSG { }
        public struct LASTINPUTINFO { public uint cbSize, dwTime; }
        public struct KEYBDINPUT { public ushort wVk,wScan; public uint dwFlags,time; public UIntPtr dwExtraInfo; }
        public struct MOUSEINPUT { public int dx,dy; public uint mouseData,dwFlags,time; public UIntPtr dwExtraInfo; }
        public struct InputUnion { public KEYBDINPUT ki; public MOUSEINPUT mi; }
        public struct INPUT { public uint type; public InputUnion U; }
        internal static int Scenario;
        public const uint ASFW_ANY=0xffffffff;
        public static void AllowSetForegroundWindow(uint id){}
        public static uint GetCurrentThreadId(){return 2;}
        public static bool AttachThreadInput(uint a,uint b,bool state){return true;}
        public static void BringWindowToTop(IntPtr hwnd){}
        public static bool Switched, UserMoved;
        internal static int CursorChanges;
        internal static int FocusRestores;
        internal static int InputsSent;
        internal static int KeyDowns;
        internal static int KeyUps;
        private static POINT cursor;
        private static IntPtr foreground;
        private static Stopwatch activated, keyStarted;
        private static bool minimized;

        internal static uint FakeIdleMs = 5000;
        internal static uint? FixedLastInputTick;
        public static void Reset(int testCase)
        {
            Scenario=testCase;
            FakeIdleMs = 5000;
            FixedLastInputTick = null;
            Switched = UserMoved = false;
            foreground = new IntPtr(20);
            activated = null; keyStarted = null; cursor = new POINT(); minimized = false;
            CursorChanges = FocusRestores = InputsSent = KeyDowns = KeyUps = 0;
        }
        public static IntPtr GetForegroundWindow()
        {
            if (Scenario==1 && activated!=null && activated.ElapsedMilliseconds>=45) return new IntPtr(30);
            if (Scenario==2 && keyStarted!=null && keyStarted.ElapsedMilliseconds>=30) return new IntPtr(30);
            return foreground;
        }
        public static bool SetForegroundWindow(IntPtr hwnd)
        {
            if (hwnd==new IntPtr(20) && Scenario==9)
            {
                if(Switched){foreground=hwnd; return true;}
                if (++FocusRestores==2){foreground=new IntPtr(30); Switched=true;}
                return false;
            }
            if (hwnd==new IntPtr(20) && (Scenario==5 || Scenario==6))
                return false;
            foreground=hwnd;
            if(hwnd==new IntPtr(10)) activated=Stopwatch.StartNew();
            else FocusRestores++;
            return true;
        }
        public static uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid){pid=(uint)hwnd.ToInt32(); return pid==0?0:1u;}
        public const uint GW_HWNDNEXT=2;
        public static IntPtr GetTopWindow(IntPtr hwnd){return foreground==new IntPtr(10)&&((Scenario>=4&&Scenario<=6)||Scenario==8)?new IntPtr(40):foreground;}
        public static IntPtr GetWindow(IntPtr hwnd,uint action){return hwnd==new IntPtr(40)?foreground:IntPtr.Zero;}
        public static bool IsWindowVisible(IntPtr hwnd){return true;}
        public static bool IsWindowCloaked(IntPtr hwnd){return false;}
        public static bool IsMouseTransparentLayeredWindow(IntPtr hwnd){return Scenario==8 && hwnd==new IntPtr(40);}

        public static short GetAsyncKeyState(int vk){return 0;}
        public static bool GetLastInputInfo(ref LASTINPUTINFO info)
        {
            info.dwTime = FixedLastInputTick.HasValue
                ? FixedLastInputTick.Value
                : unchecked((uint)Environment.TickCount - FakeIdleMs);
            return true;
        }
        public static bool PeekMessage(out MSG msg, IntPtr window, uint min, uint max, uint remove){msg=new MSG(); return false;}
        public static bool GetCursorPos(out POINT point){point=cursor;return true;}
        public static bool UserMovedDuringPulse()
        {
            if (Scenario == 10 && !UserMoved && keyStarted != null && keyStarted.ElapsedMilliseconds >= 30)
            {
                UserMoved = true;
                cursor = new POINT { X = 71, Y = 42 };
            }
            return UserMoved;
        }
        public static bool GetWindowRect(IntPtr hwnd,out RECT rect){rect=new RECT { Left = 0, Top = 0, Right = 800, Bottom = 480 };return true;}
        public static bool IsWindow(IntPtr hwnd){return hwnd!=IntPtr.Zero;}
        public static bool IsIconic(IntPtr hwnd){return minimized && hwnd==new IntPtr(10);}
        public static bool ShowWindowAsync(IntPtr hwnd, int how)
        {
            if (Scenario==5) return false;
            if (Scenario==9 && how==SW_SHOW) return SetForegroundWindow(hwnd);
            if (how==SW_SHOW && hwnd==new IntPtr(20) && Scenario!=6) return SetForegroundWindow(hwnd);
            minimized = how==SW_MINIMIZE || how==SW_SHOWMINNOACTIVE;
            if (minimized && GetForegroundWindow()==hwnd) foreground = (Scenario==6) ? IntPtr.Zero : new IntPtr(20);
            return true;
        }
        public static uint SendInput(uint count, INPUT[] inputs, int size)
        {
            InputsSent+=(int)count;
            foreach(var input in inputs)
            {
                if (input.type == INPUT_MOUSE && (input.U.mi.dwFlags & 0x8000) != 0)
                {
                    var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
                    cursor = new POINT
                    {
                        X = screen.Left + (int)((long)input.U.mi.dx * screen.Width / 65536),
                        Y = screen.Top + (int)((long)input.U.mi.dy * screen.Height / 65536)
                    };
                    CursorChanges++;
                }
                if (input.type != INPUT_KEYBOARD) continue;
                if((input.U.ki.dwFlags & KEYEVENTF_KEYUP)!=0) KeyUps++;
                else { KeyDowns++; keyStarted=Stopwatch.StartNew(); }
            }
            return count;
        }
    }

    internal sealed class PhysicalInputMonitor : IDisposable
    {
        public static int CreatedCount;
        public PhysicalInputMonitor() { CreatedCount++; }
        public bool IsAvailable { get { return true; } }
        public bool HasPhysicalInput() { return NativeMethods.UserMovedDuringPulse(); }
        public void Dispose() { }
    }

    internal static class FocusRegressionTests
    {
        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }

        private sealed class Step : IDisposable
        {
            private readonly Action _end;
            public Step(Action end) { _end = end; }
            public void Dispose() { _end(); }
        }

        public static void Main()
        {
            var first = new RobloxInstanceInfo { ProcessId = 10, WindowHandle = new IntPtr(10), Role = InstanceRole.AfkSaver };
            var second = new RobloxInstanceInfo { ProcessId = 11, WindowHandle = new IntPtr(11), Role = InstanceRole.AfkSaver };

            NativeMethods.Reset(0);
            var regular = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.ClickOnly, false, false);
            Check(regular.PulsedCount == 2 && NativeMethods.GetForegroundWindow() == new IntPtr(20),
                "Click pulses reach both clients and return focus normally");

            // Docked windows wait outside every screen, where the real mouse cannot reach them.
            NativeMethods.Reset(0);
            string steps = "";
            AntiAfkKeeper.BringIntoReach = hwnd =>
            {
                steps += "in" + hwnd + (NativeMethods.InputsSent == 0 ? " before click, " : ", ");
                return new Step(() => steps += "out" + (NativeMethods.GetForegroundWindow() == hwnd ? " before focus returns" : " too late"));
            };
            var reached = AntiAfkKeeper.ExecutePulse(new[] { first }, AntiAfkMode.ClickOnly, false, false);
            AntiAfkKeeper.BringIntoReach = null;
            Check(reached.PulsedCount == 1 && steps == "in10 before click, out before focus returns", "A window outside every screen is brought into reach for the click only");

            NativeMethods.Reset(1);
            var fgSettle = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.ClickOnly, false, false);
            Check(fgSettle.Interrupted && fgSettle.PulsedCount == 0 && NativeMethods.InputsSent == 0,
                "Foreground change during settle cancels pulse without input");

            NativeMethods.Reset(2);
            var fgKey = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.MovementPattern, false, false);
            Check(fgKey.Interrupted && NativeMethods.KeyDowns == 1 && NativeMethods.KeyUps == 1 && fgKey.PulsedCount == 0,
                "Foreground change during key hold releases key and stops");

            NativeMethods.Reset(4);
            var covered = AntiAfkKeeper.ExecutePulse(new[] { first }, AntiAfkMode.ClickOnly, false, false);
            Check(covered.PulsedCount == 0 && covered.InputFailedCount == 1,
                "Covered viewport skips click safely");

            NativeMethods.Reset(8);
            var transparent = AntiAfkKeeper.ExecutePulse(new[] { first }, AntiAfkMode.ClickOnly, false, false);
            Check(transparent.PulsedCount == 1,
                "Mouse-transparent layered overlay allows click");

            NativeMethods.Reset(5);
            var restoreBlocked = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.ClickOnly, false, false);
            Check(restoreBlocked.FocusRestoreFailed && restoreBlocked.Interrupted,
                "Blocked focus restore reports FocusRestoreFailed");

            NativeMethods.Reset(6);
            var restoreLost = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.ClickOnly, false, false);
            Check(restoreLost.FocusRestoreFailed && restoreLost.Interrupted,
                "Minimizing to null foreground reports FocusRestoreFailed instead of masking");

            NativeMethods.Reset(9);
            var focus = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.ClickOnly, false, false);
            Check(focus.Interrupted && !focus.FocusRestoreFailed && focus.PulsedCount == 1 &&
                NativeMethods.GetForegroundWindow() == new IntPtr(30),
                "Changing apps during focus recovery preserves the new foreground");

            NativeMethods.Reset(10);
            var moved = AntiAfkKeeper.ExecutePulse(new[] { first, second }, AntiAfkMode.MovementPattern, false, false);
            NativeMethods.POINT cursor;
            NativeMethods.GetCursorPos(out cursor);
            Check(moved.Interrupted && NativeMethods.KeyDowns == 1 && NativeMethods.KeyUps == 1 &&
                moved.PulsedCount == 0 && cursor.X == 71 && cursor.Y == 42,
                "Mouse activity releases movement key, preserves cursor, and cancels remaining pulses");

            NativeMethods.Reset(0);
            PhysicalInputMonitor.CreatedCount = 0;
            first.IsDisconnected = true;
            var dc = AntiAfkKeeper.ExecutePulse(new[] { first }, AntiAfkMode.ClickOnly, false, false);
            Check(dc.PulsedCount == 0 && NativeMethods.InputsSent == 0 && NativeMethods.FocusRestores == 0 &&
                PhysicalInputMonitor.CreatedCount == 0,
                "A disconnected client never receives a pulse or installs OS hooks");

            first.IsDisconnected = false;
            NativeMethods.Reset(0);
            IntPtr fgInsideHook = IntPtr.Zero;
            int hookPid = 0;
            var hooked = AntiAfkKeeper.ExecutePulse(new[] { first }, AntiAfkMode.ClickOnly, false, false,
                default(System.Threading.CancellationToken),
                (pid, canContinue) =>
                {
                    hookPid = pid;
                    fgInsideHook = NativeMethods.GetForegroundWindow();
                    throw new InvalidOperationException("extension-hook-boom");
                });
            Check(hooked.PulsedCount == 1 && !hooked.FocusRestoreFailed &&
                hookPid == 10 && fgInsideHook == new IntPtr(10) &&
                NativeMethods.GetForegroundWindow() == new IntPtr(20),
                "Throwing onInstanceFocused hook runs in-focus and still restores original foreground");

            NativeMethods.Reset(0);
            AntiAfkKeeper.ResetSyntheticIdleTrackingForTest();
            NativeMethods.FakeIdleMs = 30000;
            IntPtr fgDuringBorrow = IntPtr.Zero;
            bool borrowed = AntiAfkKeeper.BorrowWindowFocus(new IntPtr(10), 10, 15000, canContinue =>
            {
                fgDuringBorrow = NativeMethods.GetForegroundWindow();
                NativeMethods.FakeIdleMs = 0; // simulate SendInput resetting Windows GetLastInputInfo
                return canContinue();
            });
            Check(borrowed && fgDuringBorrow == new IntPtr(10) &&
                NativeMethods.GetForegroundWindow() == new IntPtr(20) &&
                AntiAfkKeeper.GetSystemIdleMs() >= 25000,
                "BorrowWindowFocus activates target, restores foreground, and preserves pre-borrow idle across synthetic SendInput");

            // Second scout right after first borrow must NOT be starved by synthetic SendInput
            AntiAfkKeeper.ResetSyntheticIdleTrackingForTest();
            uint baseTick = unchecked((uint)Environment.TickCount);
            NativeMethods.FixedLastInputTick = unchecked(baseTick - 30000u);
            bool borrowedExact = AntiAfkKeeper.BorrowWindowFocus(new IntPtr(10), 10, 15000, canContinue =>
            {
                NativeMethods.FixedLastInputTick = unchecked(baseTick - 150u);
                return canContinue();
            });
            bool secondBorrowed = borrowedExact && AntiAfkKeeper.BorrowWindowFocus(new IntPtr(11), 11, 15000, canContinue => canContinue());
            Check(secondBorrowed, "Second consecutive BorrowWindowFocus is not starved by first borrow's synthetic input");

            // Real physical user input 100ms after BorrowWindowFocus must NOT stay misclassified as idle
            NativeMethods.FixedLastInputTick = unchecked(baseTick - 50u);
            Check(AntiAfkKeeper.GetSystemIdleMs() < 15000,
                "Real user input 100ms after BorrowWindowFocus clears synthetic idle preservation");

            // ExecutePulse preserves pre-pulse idle across synthetic SendInput so a subsequent Main pulse is not starved
            NativeMethods.Reset(0);
            AntiAfkKeeper.ResetSyntheticIdleTrackingForTest();
            NativeMethods.FixedLastInputTick = unchecked((uint)Environment.TickCount - 150000u);
            var afkPulse = AntiAfkKeeper.ExecutePulse(new[] { first }, AntiAfkMode.ClickOnly, false, false,
                default(System.Threading.CancellationToken),
                (pid, canContinue) => { NativeMethods.FixedLastInputTick = unchecked((uint)Environment.TickCount); });
            var mainClient = new RobloxInstanceInfo { ProcessId = 11, WindowHandle = new IntPtr(11), Role = InstanceRole.Main };
            var mainPulse = AntiAfkKeeper.ExecutePulse(new[] { mainClient }, AntiAfkMode.ClickOnly, true, true);
            Check(afkPulse.PulsedCount == 1 && !mainPulse.DeferredBecauseUserBusy && mainPulse.PulsedCount == 1,
                "ExecutePulse preserves real idle origin so follow-up Main Anti-AFK is not deferred");
        }
    }
}
