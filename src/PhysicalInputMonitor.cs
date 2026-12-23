using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RoMulti
{
    // Hosts WH_KEYBOARD_LL / WH_MOUSE_LL on a dedicated message-pump thread so desktop input
    // and SendInput never stall waiting on a sleeping worker thread.
    internal sealed class PhysicalInputMonitor : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const uint WM_QUIT = 0x0012;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYUP = 0x0105;
        private const int KeyboardInjectedMask = 0x10 | 0x02; // LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED
        private const int MouseInjectedMask = 0x01 | 0x02;    // LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED

        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private readonly Thread _thread;
        private volatile uint _hookThreadId;
        private volatile bool _available;
        private volatile bool _active;
        private int _disposed;

        private readonly Action<bool> _onInput; // argument: sent by a program (a macro), not by the user

        public PhysicalInputMonitor(Action<bool> onInput = null)
        {
            _onInput = onInput;
            _thread = new Thread(RunMessageLoop)
            {
                IsBackground = true,
                Name = "RoMulti.PhysicalInputMonitor"
            };
            _thread.Start();
            _ready.Wait(1500);
        }

        public bool IsAvailable { get { return _available; } }

        public bool HasPhysicalInput()
        {
            return _active;
        }

        private void RunMessageLoop()
        {
            HookProc keyboardCallback = (code, message, data) =>
                Observe(code, message, data, 8, KeyboardInjectedMask, true);
            HookProc mouseCallback = (code, message, data) =>
                Observe(code, message, data, 12, MouseInjectedMask, false);

            IntPtr keyboard = IntPtr.Zero;
            IntPtr mouse = IntPtr.Zero;
            try
            {
                // Ensure the thread message queue exists before PostThreadMessage can target it.
                NativeMethods.MSG initMsg;
                NativeMethods.PeekMessage(out initMsg, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);
                _hookThreadId = NativeMethods.GetCurrentThreadId();

                IntPtr module = GetModuleHandle(null);
                keyboard = SetWindowsHookEx(WH_KEYBOARD_LL, keyboardCallback, module, 0);
                mouse = SetWindowsHookEx(WH_MOUSE_LL, mouseCallback, module, 0);
                _available = keyboard != IntPtr.Zero && mouse != IntPtr.Zero;
                SafeSetReady();

                if (!_available || Thread.VolatileRead(ref _disposed) != 0) return;

                NativeMethods.MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                }
            }
            catch
            {
                _available = false;
                SafeSetReady();
            }
            finally
            {
                if (mouse != IntPtr.Zero) UnhookWindowsHookEx(mouse);
                if (keyboard != IntPtr.Zero) UnhookWindowsHookEx(keyboard);
                GC.KeepAlive(mouseCallback);
                GC.KeepAlive(keyboardCallback);
            }
        }

        internal static bool ShouldTreatAsPhysicalEvent(int code, int msgId, int flags, int injectedMask, bool isKeyboard)
        {
            if (code != 0) return false;
            if (isKeyboard && (msgId == WM_KEYUP || msgId == WM_SYSKEYUP)) return false;
            return (flags & injectedMask) == 0;
        }

        private IntPtr Observe(int code, IntPtr message, IntPtr data, int flagsOffset, int injectedMask, bool isKeyboard)
        {
            try
            {
                if (code == 0 && data != IntPtr.Zero)
                {
                    int flags = Marshal.ReadInt32(data, flagsOffset);
                    if (ShouldTreatAsPhysicalEvent(code, message.ToInt32(), flags, injectedMask, isKeyboard))
                        _active = true;
                    if (_onInput != null) _onInput((flags & injectedMask) != 0);
                }
            }
            catch { }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private void SafeSetReady()
        {
            try { _ready.Set(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            uint tid = _hookThreadId;
            if (tid != 0)
                PostThreadMessage(tid, WM_QUIT, UIntPtr.Zero, IntPtr.Zero);

            bool joined = true;
            if (_thread.IsAlive && Thread.CurrentThread != _thread)
                joined = _thread.Join(1500);

            if (joined)
            {
                try { _ready.Dispose(); }
                catch (ObjectDisposedException) { }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        private static extern int GetMessage(out NativeMethods.MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessage(uint threadId, uint msg, UIntPtr wParam, IntPtr lParam);
    }
}
