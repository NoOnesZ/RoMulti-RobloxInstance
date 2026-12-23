using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace RoMulti
{
    // Docked Roblox windows stay with RoMulti until the user chooses Pop Out or Release.
    public sealed partial class MainWindow
    {
        private const int VkLeftButton = 0x01;
        private bool _stageAway;    // other tab, card page, minimized or in the tray
        private DateTime _stageAwaySince;
        private int _snapBacks;     // tries in a row to bring the window back to the stage
        private NativeMethods.WinEventProc _foregroundProc; // kept, or it is collected while Windows calls it
        private IntPtr _foregroundHook;

        private bool IsDocked(IntPtr hwnd)
        {
            return _savedWindowStates.ContainsKey(hwnd);
        }

        private bool IsStageShown { get { return IsWindowsTabActive && !_cardSelected; } }

        private bool IsFocusBorrowed
        {
            get { return _antiAfkPulseCancellation != null || _extensionFocusLock.CurrentOwner != null; }
        }

        private static NativeMethods.RECT AllScreens()
        {
            var all = System.Windows.Forms.SystemInformation.VirtualScreen;
            return new NativeMethods.RECT { Left = all.Left, Top = all.Top, Right = all.Right, Bottom = all.Bottom };
        }

        private void StartDocking()
        {
            AntiAfkKeeper.BringIntoReach = BringIntoReach;
            _foregroundProc = (hook, evt, hwnd, idObject, idChild, thread, time) =>
            {
                if (!_closed && idObject == 0) OnForegroundChanged(hwnd);
            };
            _foregroundHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _foregroundProc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
            PutBackAfterCrash();
        }

        private void StopDocking()
        {
            AntiAfkKeeper.BringIntoReach = null;
            if (_foregroundHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
            foreach (IntPtr hwnd in _savedWindowStates.Keys.ToList()) ReleaseDocked(hwnd, restoreBounds: true);
        }

        private void OnForegroundChanged(IntPtr hwnd)
        {
            IntPtr host = new WindowInteropHelper(this).Handle;
            bool onStage = hwnd == _dockedHwnd && !_stageAway && IsStageShown;
            const uint keep = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS;
            switch (StageDocking.OnForeground(hwnd == host, onStage, IsDocked(hwnd) && !onStage, IsFocusBorrowed))
            {
                case StageAction.RaiseRoblox:
                    if (_dockedHwnd != IntPtr.Zero && !_stageAway && IsStageShown)
                        NativeMethods.SetWindowPos(_dockedHwnd, NativeMethods.HWND_TOP, 0, 0, 0, 0, keep);
                    break;
                case StageAction.PutHostBehind:
                    NativeMethods.SetWindowPos(host, hwnd, 0, 0, 0, 0, keep);
                    break;
                case StageAction.ShowOnStage:
                    // Right after RoMulti steps back, Windows picks the next window itself. That is not the user.
                    if (_stageAway && (DateTime.UtcNow - _stageAwaySince).TotalSeconds < 1) break;
                    // Not inside the event: Windows is still switching.
                    Dispatcher.BeginInvoke(new Action(() => ShowOnStage(hwnd)));
                    break;
            }
        }

        private void ShowOnStage(IntPtr hwnd)
        {
            if (_closed || !IsDocked(hwnd) || NativeMethods.GetForegroundWindow() != hwnd) return;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = _shownState;
            _windowsTab.IsChecked = true;
            SelectAndDockWindow(hwnd);
            NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, hwnd, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        // --- Out of sight and back ---

        private void SuspendStage()
        {
            if (_stageAway) return;
            _stageAway = true;
            _stageAwaySince = DateTime.UtcNow;
            if (_stageWatchTimer != null) _stageWatchTimer.Stop();
            UnregisterStageBackdropThumbnail();
            if (_dockedHwnd != IntPtr.Zero) MoveOutOfSight(_dockedHwnd);
        }

        private void ResumeStage()
        {
            if (!_stageAway || !IsStageShown) return;
            _stageAway = false;
            if (_dockedHwnd == IntPtr.Zero) return;
            // After the layout, so the stage has its place.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_closed || _stageAway || _dockedHwnd == IntPtr.Zero) return;
                RestoreWithoutFocus(_dockedHwnd);
                RegisterStageBackdropThumbnail(_dockedHwnd);
                SyncDockedWindowToStage(activate: false, asyncMove: false);
                UpdateStageToolbarState();
                _stageWatchTimer.Start();
                QueueThumbnailPositionRefresh();
            }));
        }

        private static void RestoreWithoutFocus(IntPtr hwnd)
        {
            if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            if (NativeMethods.IsZoomed(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        }

        private static void MoveOutOfSight(IntPtr hwnd)
        {
            RestoreWithoutFocus(hwnd);
            NativeMethods.RECT now;
            if (!NativeMethods.GetWindowRect(hwnd, out now)) return;
            MoveTo(hwnd, StageDocking.OutOfSight(now, AllScreens()), NativeMethods.SWP_ASYNCWINDOWPOS);
        }

        private static void MoveTo(IntPtr hwnd, NativeMethods.RECT place, uint flags)
        {
            // To the bottom: when another window closes, Windows brings the next one in the order to the front.
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_BOTTOM, place.Left, place.Top, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | flags);
        }

        // Windows brings windows back when a screen is added or removed.
        private void KeepDockedOutOfSight()
        {
            if (IsFocusBorrowed) return;
            var screens = AllScreens();
            foreach (IntPtr hwnd in _savedWindowStates.Keys)
            {
                NativeMethods.RECT now;
                if ((hwnd == _dockedHwnd && !_stageAway) || !NativeMethods.GetWindowRect(hwnd, out now)) continue;
                if (NativeMethods.IsIconic(hwnd) || StageDocking.IsInSight(now, screens)) MoveOutOfSight(hwnd);
            }
        }

        // Anti-AFK and Clover use the real mouse, which cannot reach a window outside every screen.
        private static IDisposable BringIntoReach(IntPtr hwnd)
        {
            NativeMethods.RECT away;
            if (!NativeMethods.GetWindowRect(hwnd, out away) || NativeMethods.IsIconic(hwnd) || StageDocking.IsInSight(away, AllScreens())) return null;
            var area = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, area.Left, area.Top, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            return new PutAway { Window = hwnd, Place = away };
        }

        private sealed class PutAway : IDisposable
        {
            public IntPtr Window;
            public NativeMethods.RECT Place;
            public void Dispose() { MoveTo(Window, Place, 0); }
        }

        // --- Same Roblox, new window ---

        // After every scan, also while RoMulti is minimized or in the tray.
        private void CareForDocked(List<RobloxInstanceInfo> scanned)
        {
            var seen = new HashSet<IntPtr>(scanned.SelectMany(x => x.Windows).Select(x => x.Handle));
            foreach (IntPtr hwnd in _savedWindowStates.Keys.Where(x => !seen.Contains(x)).ToList()) ReplaceClosedDocked(hwnd, scanned);
            KeepDockedOutOfSight();
        }

        private void ReplaceClosedDocked(IntPtr closed, List<RobloxInstanceInfo> scanned)
        {
            SavedWindowState saved = _savedWindowStates[closed];
            var same = scanned.FirstOrDefault(x => x.ProcessId == saved.ProcessId);
            IntPtr next = same == null ? IntPtr.Zero : same.Windows.Select(x => x.Handle).FirstOrDefault(x => !IsDocked(x) && NativeMethods.IsWindow(x));
            bool onStage = closed == _dockedHwnd;
            if (next == IntPtr.Zero)
            {
                // One scan can miss a window that is still there; it stays docked.
                if (!IsWindowOwnedBy(closed, saved.ProcessId)) ReleaseDocked(closed, restoreBounds: false);
                return;
            }
            _savedWindowStates.Remove(closed);
            _savedWindowStates[next] = saved;
            SaveDockRecords();
            if (!onStage) return; // KeepDockedOutOfSight moves it
            _dockedHwnd = next;
            _dockedPid = saved.ProcessId;
            _stageAway = true;
            ResumeStage();
        }

        // --- After a crash ---

        private void SaveDockRecords()
        {
            SaveStringSetting(DockRecord.SettingName, DockRecord.Format(_savedWindowStates.Select(x => new DockRecord
            {
                Handle = x.Key.ToInt64(),
                ProcessId = x.Value.ProcessId,
                StartTicks = x.Value.StartTicks,
                Bounds = x.Value.Bounds,
                WasMaximized = x.Value.WasMaximized
            })));
        }

        private void PutBackAfterCrash()
        {
            var left = DockRecord.Parse(ReadStringSetting(DockRecord.SettingName, ""));
            if (left.Count == 0) return;
            foreach (var record in left)
            {
                var hwnd = new IntPtr(record.Handle);
                uint owner;
                if (NativeMethods.GetWindowThreadProcessId(hwnd, out owner) == 0 || !record.Matches((int)owner, StartTicks((int)owner))) continue;
                PutBack(hwnd, new SavedWindowState { Bounds = record.Bounds, WasMaximized = record.WasMaximized });
            }
            SaveDockRecords();
            Log("INFO", "Put docked Roblox windows back, because RoMulti did not close normally.");
        }

        private static long StartTicks(int pid)
        {
            try
            {
                using (var process = Process.GetProcessById(pid)) return process.StartTime.ToUniversalTime().Ticks;
            }
            catch (ArgumentException) { return 0; }
            catch (InvalidOperationException) { return 0; }
            catch (System.ComponentModel.Win32Exception) { return 0; }
        }
    }
}
