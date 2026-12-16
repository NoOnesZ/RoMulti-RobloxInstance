using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace RoMulti
{
    public static class AfkOptimizer
    {
        internal static readonly Guid HighPerformancePowerScheme = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        internal static readonly Guid BestPerformanceOverlayScheme = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
        internal static readonly Guid ProcessorSettingsSubgroup = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        internal static readonly Guid ProcessorPerfBoostMode = new Guid("be337238-0d82-4146-a960-4f3749d470c7");

        private const uint CpuBoostDisabledValue = 0u;
        private const uint CpuBoostAggressiveValue = 2u;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint PowerGetOverlayFn(out Guid overlayGuid);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint PowerSetOverlayFn(ref Guid overlayGuid);

        private static readonly object JobLock = new object();
        private static readonly Dictionary<int, CpuJob> AfkJobsByPid = new Dictionary<int, CpuJob>();
        private static bool _releasingJobs;
        private static Process _cpuGuard;
        private static bool _timerBoostActive;
        private static Guid _savedPowerScheme = Guid.Empty;
        private static bool _powerPlanUnavailable;
        private static bool _hasSavedPowerOverlay;
        private static Guid _savedPowerOverlay = Guid.Empty;
        private static bool _powerOverlayUnavailable;
        private static bool _overlayApiChecked;
        private static PowerGetOverlayFn _powerGetEffectiveOverlay;
        private static PowerSetOverlayFn _powerSetActiveOverlay;

        private static bool _hasSavedCpuBoost;
        private static Guid _savedCpuBoostScheme = Guid.Empty;
        private static uint _savedCpuBoostOrigAc;
        private static uint _savedCpuBoostOrigDc;
        private static uint _appliedCpuBoostValue;
        private static string _lastFailedCpuBoostMode;
        private static volatile string _cpuBoostActiveLabel;
        private static volatile bool _cpuBoostNeedsAdmin;
        private static bool _amdBoostGuardRegistered;
        private static bool _amdBoostUnavailable;

        private static volatile string _lastGpuPrefExePath;
        private static readonly Dictionary<int, AffinityChange> RestrictedAffinity = new Dictionary<int, AffinityChange>();

        public static bool IsTimerBoostActive { get { return _timerBoostActive; } }
        public static bool IsPowerPlanBoostActive { get { return _savedPowerScheme != Guid.Empty || _hasSavedPowerOverlay; } }
        public static string PowerBoostModeLabel
        {
            get
            {
                if (_savedPowerScheme != Guid.Empty) return "High-Perf Power";
                if (_hasSavedPowerOverlay) return "Best Perf Overlay";
                return null;
            }
        }
        public static bool IsCpuBoostOverrideActive { get { return _hasSavedCpuBoost || !string.IsNullOrEmpty(_cpuBoostActiveLabel); } }
        public static string CpuBoostActiveLabel { get { return _cpuBoostActiveLabel; } }
        public static bool CpuBoostNeedsAdmin { get { return _cpuBoostNeedsAdmin; } }
        public static bool IsHighPerfGpuApplied { get { return !string.IsNullOrEmpty(_lastGpuPrefExePath); } }

        private sealed class AffinityChange
        {
            public long Created;
            public ulong Original;
            public ulong Applied;
            public bool IsMainIsolation;
        }

        private sealed class CpuJob
        {
            public string Name;
            public IntPtr Handle;
        }

        public static void GetMemoryStats(out double availableGb, out uint loadPercent)
        {
            availableGb = 0;
            loadPercent = 0;
            var status = new NativeMethods.MEMORYSTATUSEX();
            status.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
            if (!NativeMethods.GlobalMemoryStatusEx(ref status)) return;

            availableGb = status.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            loadPercent = status.dwMemoryLoad;
        }

        internal static bool ShouldTrimBackgroundRam(double availableGb, uint loadPercent)
        {
            return availableGb < 2.0 || loadPercent >= 80;
        }

        internal static List<RobloxInstanceInfo> SelectRamTrimTargets(
            IEnumerable<RobloxInstanceInfo> instances,
            IntPtr foregroundHwnd,
            bool isManual,
            int? preferredPid = null)
        {
            var targets = new List<RobloxInstanceInfo>();
            if (instances == null) return targets;

            var list = new List<RobloxInstanceInfo>();
            foreach (var inst in instances)
            {
                if (inst != null) list.Add(inst);
            }
            if (list.Count == 0) return targets;

            if (!isManual)
            {
                foreach (var inst in list)
                {
                    if (inst.Role != InstanceRole.AfkSaver) continue;
                    if (HasForegroundWindow(inst, foregroundHwnd)) continue;
                    targets.Add(inst);
                }
                return targets;
            }

            // Manual Optimize RAM / Trim RAM: always include every AFK Saver (including docked/minimized),
            // plus any explicitly selected PID from the Instances tab.
            var added = new HashSet<int>();
            foreach (var inst in list)
            {
                if (inst.Role == InstanceRole.AfkSaver || (preferredPid.HasValue && inst.ProcessId == preferredPid.Value))
                {
                    if (added.Add(inst.ProcessId))
                        targets.Add(inst);
                }
            }

            // If no AFK Saver accounts exist and no specific account was chosen, trim non-foreground Main accounts
            // so manual "Optimize RAM" still works for single-account / Main-only setups.
            if (targets.Count == 0 && !preferredPid.HasValue)
            {
                foreach (var inst in list)
                {
                    if (HasForegroundWindow(inst, foregroundHwnd)) continue;
                    if (added.Add(inst.ProcessId))
                        targets.Add(inst);
                }
            }

            return targets;
        }

        private static bool HasForegroundWindow(RobloxInstanceInfo inst, IntPtr foregroundHwnd)
        {
            if (foregroundHwnd == IntPtr.Zero || inst == null || inst.Windows == null) return false;
            for (int i = 0; i < inst.Windows.Count; i++)
            {
                if (inst.Windows[i].Handle == foregroundHwnd) return true;
            }
            return false;
        }

        internal static string BuildHighPerformanceGpuValue(string existing)
        {
            if (string.IsNullOrWhiteSpace(existing))
                return "GpuPreference=2;";

            var parts = new List<string>();
            bool replaced = false;
            foreach (string raw in existing.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string part = raw.Trim();
                if (part.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!replaced)
                    {
                        parts.Add("GpuPreference=2");
                        replaced = true;
                    }
                }
                else if (part.Length > 0)
                {
                    parts.Add(part);
                }
            }
            if (!replaced) parts.Add("GpuPreference=2");
            return string.Join(";", parts) + ";";
        }

        public static bool EnsureHighPerformanceGpuPreference(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return false;
            if (string.Equals(_lastGpuPrefExePath, exePath, StringComparison.OrdinalIgnoreCase)) return true;

            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                {
                    if (key == null) return false;
                    string existing = key.GetValue(exePath) as string;
                    string desired = BuildHighPerformanceGpuValue(existing);
                    if (!string.Equals(existing, desired, StringComparison.OrdinalIgnoreCase))
                        key.SetValue(exePath, desired, RegistryValueKind.String);
                    _lastGpuPrefExePath = exePath;
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }

        public static void SetGamingBoostActive(bool enable)
        {
            lock (JobLock)
            {
                if (_releasingJobs && enable) return;
                if (enable)
                {
                    if (!_timerBoostActive)
                    {
                        if (NativeMethods.timeBeginPeriod(1) == 0)
                            _timerBoostActive = true;
                    }
                    TryEnableHighPerformancePowerPlanLocked();
                }
                else
                {
                    _powerPlanUnavailable = false;
                    _powerOverlayUnavailable = false;
                    RestorePowerPlanLocked();
                    if (_timerBoostActive)
                    {
                        NativeMethods.timeEndPeriod(1);
                        _timerBoostActive = false;
                    }
                }
            }
        }

        private static bool EnsurePowerOverlayApiLoaded()
        {
            if (_overlayApiChecked)
                return _powerGetEffectiveOverlay != null && _powerSetActiveOverlay != null;
            _overlayApiChecked = true;
            try
            {
                IntPtr hPowr = NativeMethods.LoadLibrary("powrprof.dll");
                if (hPowr == IntPtr.Zero) return false;
                IntPtr getPtr = NativeMethods.GetProcAddress(hPowr, "PowerGetActualOverlayScheme");
                if (getPtr == IntPtr.Zero)
                    getPtr = NativeMethods.GetProcAddress(hPowr, "PowerGetEffectiveOverlayScheme");
                IntPtr setPtr = NativeMethods.GetProcAddress(hPowr, "PowerSetActiveOverlayScheme");
                if (getPtr == IntPtr.Zero || setPtr == IntPtr.Zero) return false;
                _powerGetEffectiveOverlay = (PowerGetOverlayFn)Marshal.GetDelegateForFunctionPointer(getPtr, typeof(PowerGetOverlayFn));
                _powerSetActiveOverlay = (PowerSetOverlayFn)Marshal.GetDelegateForFunctionPointer(setPtr, typeof(PowerSetOverlayFn));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void TryEnableHighPerformancePowerPlanLocked()
        {
            if (_savedPowerScheme != Guid.Empty || _hasSavedPowerOverlay) return;

            if (!_powerPlanUnavailable)
            {
                IntPtr activePtr = IntPtr.Zero;
                try
                {
                    if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out activePtr) == 0 && activePtr != IntPtr.Zero)
                    {
                        Guid current = (Guid)Marshal.PtrToStructure(activePtr, typeof(Guid));
                        if (current == HighPerformancePowerScheme) return;

                        string err;
                        if (RegisterGuardChange("W|" + current.ToString("D"), out err))
                        {
                            Guid target = HighPerformancePowerScheme;
                            if (NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target) == 0)
                            {
                                _savedPowerScheme = current;
                                return;
                            }
                            _powerPlanUnavailable = true;
                            ForgetGuardChange("W-");
                        }
                    }
                }
                catch { }
                finally
                {
                    if (activePtr != IntPtr.Zero) NativeMethods.LocalFree(activePtr);
                }
            }

            // Modern Standby / OEM laptops often omit the legacy High Performance scheme;
            // fall back cleanly to the Windows Power Mode overlay ("Best Performance").
            if (_powerPlanUnavailable && !_powerOverlayUnavailable)
                TryEnableBestPerformanceOverlayLocked();
        }

        private static void TryEnableBestPerformanceOverlayLocked()
        {
            if (_hasSavedPowerOverlay || _powerOverlayUnavailable) return;
            if (!EnsurePowerOverlayApiLoaded())
            {
                _powerOverlayUnavailable = true;
                return;
            }

            try
            {
                Guid currentOverlay;
                if (_powerGetEffectiveOverlay(out currentOverlay) != 0)
                {
                    _powerOverlayUnavailable = true;
                    return;
                }
                if (currentOverlay == BestPerformanceOverlayScheme) return;

                string err;
                if (!RegisterGuardChange("O|" + currentOverlay.ToString("D"), out err)) return;

                Guid target = BestPerformanceOverlayScheme;
                if (_powerSetActiveOverlay(ref target) == 0)
                {
                    _savedPowerOverlay = currentOverlay;
                    _hasSavedPowerOverlay = true;
                }
                else
                {
                    _powerOverlayUnavailable = true;
                    ForgetGuardChange("O-");
                }
            }
            catch
            {
                _powerOverlayUnavailable = true;
            }
        }

        private static void RestorePowerPlanLocked()
        {
            if (_savedPowerScheme != Guid.Empty)
            {
                if (TryRestorePowerPlan(_savedPowerScheme))
                {
                    _savedPowerScheme = Guid.Empty;
                    ForgetGuardChange("W-");
                }
            }
            if (_hasSavedPowerOverlay)
            {
                if (TryRestorePowerOverlay(_savedPowerOverlay))
                {
                    _hasSavedPowerOverlay = false;
                    _savedPowerOverlay = Guid.Empty;
                    ForgetGuardChange("O-");
                }
            }
        }

        private static bool TryRestorePowerPlan(Guid saved)
        {
            IntPtr activePtr = IntPtr.Zero;
            try
            {
                if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out activePtr) != 0 || activePtr == IntPtr.Zero)
                    return false;
                Guid current = (Guid)Marshal.PtrToStructure(activePtr, typeof(Guid));
                return RestoreOwnedPowerPlan(current, saved,
                    target => NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target) == 0);
            }
            catch { return false; }
            finally
            {
                if (activePtr != IntPtr.Zero) NativeMethods.LocalFree(activePtr);
            }
        }

        private static bool TryRestorePowerOverlay(Guid saved)
        {
            if (!EnsurePowerOverlayApiLoaded()) return false;
            try
            {
                Guid current;
                if (_powerGetEffectiveOverlay(out current) != 0) return false;
                return RestoreOwnedPowerOverlay(current, saved, target => _powerSetActiveOverlay(ref target) == 0);
            }
            catch { return false; }
        }

        internal static bool RestoreOwnedPowerPlan(Guid current, Guid saved, Func<Guid, bool> apply)
        {
            // Leave a power plan selected after RoMulti's boost in place.
            return current != HighPerformancePowerScheme || apply(saved);
        }

        internal static bool RestoreOwnedPowerOverlay(Guid current, Guid saved, Func<Guid, bool> apply)
        {
            // Leave a Windows Power Mode overlay selected after RoMulti's boost in place.
            return current != BestPerformanceOverlayScheme || apply(saved);
        }

        // --- Hidden Windows CPU Processor Performance Boost Mode (PERFBOOSTMODE) ---

        internal static bool TryMapCpuBoostMode(string mode, out uint targetValue, out string label)
        {
            targetValue = 0u;
            label = null;
            if (string.Equals(mode, "Aggressive", StringComparison.OrdinalIgnoreCase))
            {
                targetValue = CpuBoostAggressiveValue;
                label = "CPU Turbo: Aggressive";
                return true;
            }
            if (string.Equals(mode, "CoolAfk", StringComparison.OrdinalIgnoreCase))
            {
                targetValue = CpuBoostDisabledValue;
                label = "CPU Turbo: Cool AFK";
                return true;
            }
            return false;
        }

        internal static bool RestoreOwnedCpuBoost(uint currentAc, uint appliedVal, uint origAc, Func<uint, bool> writeAc)
        {
            // Respect manual user changes in Windows Power Options if the current value no longer matches ours.
            return currentAc != appliedVal || writeAc(origAc);
        }

        internal static bool TryParseCpuBoostGuardCommand(
            string command,
            out Guid scheme,
            out uint origAc,
            out uint origDc,
            out uint appliedVal)
        {
            scheme = Guid.Empty;
            origAc = 0u;
            origDc = 0u;
            appliedVal = 0u;
            if (string.IsNullOrEmpty(command)) return false;
            string[] parts = command.Split('|');
            if (parts.Length != 5 || parts[0] != "B") return false;
            return Guid.TryParse(parts[1], out scheme) &&
                   scheme != Guid.Empty &&
                   uint.TryParse(parts[2], out origAc) &&
                   uint.TryParse(parts[3], out origDc) &&
                   uint.TryParse(parts[4], out appliedVal);
        }

        public static bool SetCpuBoostMode(string mode, bool active, out string detail, out bool needsAdmin)
        {
            detail = null;
            needsAdmin = false;

            lock (JobLock)
            {
                if (_releasingJobs && active) return false;

                uint targetVal;
                string label;
                if (!active || !TryMapCpuBoostMode(mode, out targetVal, out label))
                {
                    _lastFailedCpuBoostMode = null;
                    _cpuBoostNeedsAdmin = false;
                    RestoreCpuBoostLocked();
                    _cpuBoostActiveLabel = null;
                    return true;
                }

                IntPtr activePtr = IntPtr.Zero;
                try
                {
                    if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out activePtr) != 0 || activePtr == IntPtr.Zero)
                    {
                        _lastFailedCpuBoostMode = mode;
                        _cpuBoostActiveLabel = null;
                        detail = "Could not query active Windows power scheme.";
                        return false;
                    }
                    Guid scheme = (Guid)Marshal.PtrToStructure(activePtr, typeof(Guid));

                    if (_hasSavedCpuBoost && _appliedCpuBoostValue == targetVal && _savedCpuBoostScheme == scheme)
                    {
                        _cpuBoostActiveLabel = label;
                        return true;
                    }

                    if (string.Equals(_lastFailedCpuBoostMode, mode, StringComparison.OrdinalIgnoreCase) &&
                        !_hasSavedCpuBoost)
                    {
                        needsAdmin = _cpuBoostNeedsAdmin;
                        return false;
                    }

                    // If we previously modified another scheme or another value, restore it cleanly before applying.
                    if (_hasSavedCpuBoost)
                    {
                        RestoreCpuBoostLocked();
                        if (_hasSavedCpuBoost)
                        {
                            detail = "Could not restore previous CPU Turbo Boost state before switching schemes.";
                            return false;
                        }
                    }

                    // Clear any stale label from a previous OS-matched mode before applying the new target.
                    _cpuBoostActiveLabel = null;

                    Guid sub = ProcessorSettingsSubgroup;
                    Guid setting = ProcessorPerfBoostMode;

                    uint origAc;
                    uint readAc = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out origAc);
                    if (readAc != 0)
                    {
                        _lastFailedCpuBoostMode = mode;
                        detail = "Processor Performance Boost Mode (PERFBOOSTMODE) is not exposed on this power scheme (error " + readAc + ").";
                        return false;
                    }

                    uint origDc;
                    uint readDc = NativeMethods.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out origDc);
                    if (readDc != 0) origDc = origAc;

                    if (origAc == targetVal && origDc == targetVal)
                    {
                        _cpuBoostActiveLabel = label;
                        _cpuBoostNeedsAdmin = false;
                        _lastFailedCpuBoostMode = null;
                        detail = label + " (already active on current Windows power plan).";
                        return true;
                    }

                    string guardCmd = string.Format("B|{0}|{1}|{2}|{3}", scheme.ToString("D"), origAc, origDc, targetVal);
                    string guardErr;
                    if (!RegisterGuardChange(guardCmd, out guardErr))
                    {
                        detail = guardErr ?? "Could not register CPU boost crash guard.";
                        return false;
                    }

                    uint writeAc = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, targetVal);
                    if (writeAc != 0)
                    {
                        ForgetGuardChange("B-");
                        _lastFailedCpuBoostMode = mode;
                        _cpuBoostNeedsAdmin = (writeAc == 5);
                        needsAdmin = _cpuBoostNeedsAdmin;
                        detail = _cpuBoostNeedsAdmin
                            ? "CPU Turbo Boost (PERFBOOSTMODE) requires Run as Admin."
                            : "Could not update CPU Turbo Boost Mode (Win32 error " + writeAc + ").";
                        return false;
                    }

                    // Best-effort DC update (desktops without battery may not need DC).
                    if (readDc == 0 && origDc != targetVal)
                        NativeMethods.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, targetVal);

                    // Re-apply active scheme so Windows power engine activates the updated PERFBOOSTMODE immediately.
                    NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref scheme);

                    _savedCpuBoostScheme = scheme;
                    _savedCpuBoostOrigAc = origAc;
                    _savedCpuBoostOrigDc = origDc;
                    _appliedCpuBoostValue = targetVal;
                    _hasSavedCpuBoost = true;
                    _lastFailedCpuBoostMode = null;
                    _cpuBoostNeedsAdmin = false;
                    _cpuBoostActiveLabel = label;
                    detail = label + " applied (auto-restores on close or idle).";
                    return true;
                }
                catch (Exception ex)
                {
                    _lastFailedCpuBoostMode = mode;
                    _cpuBoostActiveLabel = null;
                    detail = "CPU Turbo Boost error: " + ex.Message;
                    return false;
                }
                finally
                {
                    if (activePtr != IntPtr.Zero) NativeMethods.LocalFree(activePtr);
                }
            }
        }

        private static void RestoreCpuBoostLocked()
        {
            if (!_hasSavedCpuBoost) return;
            if (TryRestoreCpuBoost(_savedCpuBoostScheme, _savedCpuBoostOrigAc, _savedCpuBoostOrigDc, _appliedCpuBoostValue))
            {
                _hasSavedCpuBoost = false;
                _savedCpuBoostScheme = Guid.Empty;
                _cpuBoostActiveLabel = null;
                ForgetGuardChange("B-");
            }
        }

        private static bool TryRestoreCpuBoost(Guid scheme, uint origAc, uint origDc, uint appliedVal)
        {
            if (scheme == Guid.Empty) return true;
            try
            {
                Guid sub = ProcessorSettingsSubgroup;
                Guid setting = ProcessorPerfBoostMode;
                uint currentAc;
                if (NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out currentAc) != 0)
                    return false;

                bool acOk = RestoreOwnedCpuBoost(currentAc, appliedVal, origAc, target =>
                    NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, target) == 0);
                if (!acOk) return false;

                uint currentDc;
                if (NativeMethods.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out currentDc) == 0 &&
                    currentDc == appliedVal && origDc != appliedVal)
                {
                    NativeMethods.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, origDc);
                }

                // Re-apply if this scheme is currently active so the restored value takes effect immediately.
                IntPtr activePtr = IntPtr.Zero;
                try
                {
                    if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out activePtr) == 0 && activePtr != IntPtr.Zero)
                    {
                        Guid active = (Guid)Marshal.PtrToStructure(activePtr, typeof(Guid));
                        if (active == scheme)
                            NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                    }
                }
                finally
                {
                    if (activePtr != IntPtr.Zero) NativeMethods.LocalFree(activePtr);
                }
                return true;
            }
            catch { return false; }
        }

        public static bool SetAmdGpuBoostActive(bool enable, out string detail)
        {
            detail = null;
            lock (JobLock)
            {
                if (_releasingJobs && enable) return false;

                if (enable)
                {
                    if (GpuBoostEngine.IsAmdBoostActive && _amdBoostGuardRegistered)
                        return true;
                    if (_amdBoostUnavailable)
                        return false;

                    string snap;
                    if (!GpuBoostEngine.ApplyAmd3DBoost(true, out snap, out detail))
                    {
                        _amdBoostUnavailable = true;
                        return false;
                    }

                    if (!string.IsNullOrEmpty(snap) && !_amdBoostGuardRegistered)
                    {
                        string guardErr;
                        if (!RegisterGuardChange("G|" + snap, out guardErr))
                        {
                            string ignored;
                            GpuBoostEngine.ApplyAmd3DBoost(false, out ignored, out ignored);
                            detail = guardErr ?? "Could not register AMD GPU crash guard.";
                            return false;
                        }
                        _amdBoostGuardRegistered = true;
                    }
                    return true;
                }

                _amdBoostUnavailable = false;
                return RestoreAmdGpuBoostLocked(out detail);
            }
        }

        private static bool RestoreAmdGpuBoostLocked(out string detail)
        {
            detail = null;
            if (!GpuBoostEngine.IsAmdBoostActive && !_amdBoostGuardRegistered)
                return true;

            string ignoredSnap;
            bool ok = GpuBoostEngine.ApplyAmd3DBoost(false, out ignoredSnap, out detail);
            if (ok && _amdBoostGuardRegistered)
            {
                _amdBoostGuardRegistered = false;
                ForgetGuardChange("G-");
            }
            return ok;
        }

        public static bool TrimWorkingSet(int pid, out double beforeMb, out double afterMb, out string error)
        {
            beforeMb = 0;
            afterMb = 0;
            error = null;

            IntPtr hProc = IntPtr.Zero;
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (p.HasExited)
                    {
                        error = "Process " + pid + " has already exited.";
                        return false;
                    }
                    beforeMb = p.WorkingSet64 / (1024.0 * 1024.0);
                }

                hProc = NativeMethods.OpenProcess(
                    NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                    false,
                    pid);

                if (hProc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    error = err == 5
                        ? "Access denied trimming PID " + pid + " (try Run as Admin)."
                        : "OpenProcess failed for PID " + pid + " (Win32 error " + err + ").";
                    return false;
                }

                bool ok = NativeMethods.EmptyWorkingSet(hProc);
                if (!ok)
                {
                    var flushSize = new UIntPtr(ulong.MaxValue);
                    ok = NativeMethods.SetProcessWorkingSetSizeEx(hProc, flushSize, flushSize, 0);
                }
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    error = err == 5
                        ? "Access denied trimming PID " + pid + " (try Run as Admin)."
                        : "Working set trim failed for PID " + pid + " (Win32 error " + err + ").";
                    return false;
                }

                try
                {
                    using (var pAfter = Process.GetProcessById(pid))
                    {
                        afterMb = pAfter.WorkingSet64 / (1024.0 * 1024.0);
                    }
                }
                catch
                {
                    afterMb = beforeMb;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (hProc != IntPtr.Zero)
                    NativeMethods.CloseHandle(hProc);
            }
        }

        public static bool TrimSelfWorkingSet()
        {
            try
            {
                return NativeMethods.EmptyWorkingSet(NativeMethods.GetCurrentProcess());
            }
            catch
            {
                return false;
            }
        }

        private static bool TrySetProcessPowerAndMemory(
            int pid,
            uint controlMask,
            uint stateMask,
            uint? memoryPriority,
            out int openErr,
            out bool ecoOk,
            out int ecoErr,
            out bool memOk,
            out int memErr)
        {
            openErr = 0;
            ecoOk = false;
            ecoErr = 0;
            memOk = !memoryPriority.HasValue;
            memErr = 0;

            IntPtr hProc = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                pid);
            if (hProc == IntPtr.Zero)
            {
                openErr = Marshal.GetLastWin32Error();
                return false;
            }

            try
            {
                var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
                {
                    Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask = controlMask,
                    StateMask = stateMask
                };
                ecoOk = NativeMethods.SetProcessInformation(
                    hProc,
                    NativeMethods.ProcessPowerThrottling,
                    ref state,
                    Marshal.SizeOf(typeof(NativeMethods.PROCESS_POWER_THROTTLING_STATE)));
                ecoErr = ecoOk ? 0 : Marshal.GetLastWin32Error();

                if (memoryPriority.HasValue)
                {
                    var memPrio = new NativeMethods.MEMORY_PRIORITY_INFORMATION
                    {
                        MemoryPriority = memoryPriority.Value
                    };
                    memOk = NativeMethods.SetProcessInformation(
                        hProc,
                        NativeMethods.ProcessMemoryPriority,
                        ref memPrio,
                        Marshal.SizeOf(typeof(NativeMethods.MEMORY_PRIORITY_INFORMATION)));
                    memErr = memOk ? 0 : Marshal.GetLastWin32Error();
                }

                return true;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        public static bool SetEfficiencyMode(int pid, bool enable, out string error)
        {
            error = null;
            try
            {
                int openErr, ecoErr, memErr;
                bool ecoOk, memOk;
                if (!TrySetProcessPowerAndMemory(
                    pid,
                    NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    enable ? NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u,
                    enable ? NativeMethods.MEMORY_PRIORITY_VERY_LOW : NativeMethods.MEMORY_PRIORITY_NORMAL,
                    out openErr, out ecoOk, out ecoErr, out memOk, out memErr))
                {
                    error = openErr == 5
                        ? "Access denied setting Efficiency Mode on PID " + pid + "."
                        : "OpenProcess failed for PID " + pid + " (Win32 error " + openErr + ").";
                    return false;
                }

                bool prioOk = false;
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        if (!p.HasExited)
                        {
                            p.PriorityClass = enable ? ProcessPriorityClass.Idle : ProcessPriorityClass.Normal;
                            prioOk = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = "Priority update failed: " + ex.Message;
                }

                bool ecoSupportedOrOk = ecoOk || ecoErr == 87 || ecoErr == 50; // ERROR_INVALID_PARAMETER / ERROR_NOT_SUPPORTED on older OS/VM
                if (!ecoSupportedOrOk || !memOk || !prioOk)
                {
                    error = error ?? string.Format("Efficiency settings incomplete (EcoQoS error {0}, memory priority error {1}).", ecoErr, memErr);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool SetCpuRateCap(int pid, bool enable, int capPercent, out string error)
        {
            error = null;
            lock (JobLock)
            {
                if (_releasingJobs)
                {
                    error = "RoMulti is closing.";
                    return false;
                }

                uint access = NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION;
                if (enable) access |= NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_TERMINATE;
                IntPtr process = NativeMethods.OpenProcess(access, false, pid);
                if (process == IntPtr.Zero)
                {
                    error = "OpenProcess for CPU cap failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                    return false;
                }

                try
                {
                    long created, exited, kernel, user;
                    if (!NativeMethods.GetProcessTimes(process, out created, out exited, out kernel, out user))
                    {
                        error = "Could not read the CPU cap process identity (Win32 error " + Marshal.GetLastWin32Error() + ").";
                        return false;
                    }

                    string name = string.Format(@"Local\RoMulti.CpuCap.{0}.{1:X}", pid, created);
                    CpuJob tracked;
                    if (AfkJobsByPid.TryGetValue(pid, out tracked) && tracked.Name != name)
                    {
                        ForgetGuardChange("-" + tracked.Name);
                        NativeMethods.CloseHandle(tracked.Handle);
                        AfkJobsByPid.Remove(pid);
                        tracked = null;
                    }

                    IntPtr job = tracked != null ? tracked.Handle : OpenCpuJob(name, enable);
                    if (job == IntPtr.Zero)
                    {
                        int code = Marshal.GetLastWin32Error();
                        if (!enable && code == 2) return true;
                        error = "Could not open the RoMulti CPU job (Win32 error " + code + ").";
                        return false;
                    }

                    if (tracked != null)
                    {
                        if (enable && !RegisterGuardChange(name, out error)) return false;
                        bool updated = SetJobCpuRate(job, enable, capPercent, out error);
                        if (updated && !enable)
                        {
                            AfkJobsByPid.Remove(pid);
                            ForgetGuardChange("-" + name);
                            NativeMethods.CloseHandle(job);
                        }
                        return updated;
                    }

                    bool keepHandle = false;
                    try
                    {
                        bool member;
                        if (!NativeMethods.IsProcessInJob(process, job, out member))
                        {
                            error = "Could not verify CPU job membership (Win32 error " + Marshal.GetLastWin32Error() + ").";
                            return false;
                        }

                        if (!member)
                        {
                            if (!enable) return true;
                            if (!NativeMethods.AssignProcessToJobObject(job, process))
                            {
                                error = "Could not assign the CPU job (Win32 error " + Marshal.GetLastWin32Error() + ").";
                                return false;
                            }
                        }

                        if (enable && !RegisterGuardChange(name, out error)) return false;
                        bool ok = SetJobCpuRate(job, enable, capPercent, out error);
                        if (enable && ok)
                        {
                            AfkJobsByPid[pid] = new CpuJob { Name = name, Handle = job };
                            keepHandle = true;
                        }
                        else if (enable)
                        {
                            ForgetGuardChange("-" + name);
                        }
                        else if (ok)
                        {
                            ForgetGuardChange("-" + name);
                        }
                        return ok;
                    }
                    finally
                    {
                        if (!keepHandle) NativeMethods.CloseHandle(job);
                    }
                }
                finally
                {
                    NativeMethods.CloseHandle(process);
                }
            }
        }

        private static IntPtr OpenCpuJob(string name, bool enable)
        {
            const uint jobSetAttributes = 0x0002;
            const uint jobQuery = 0x0004;
            return enable
                ? NativeMethods.CreateJobObject(IntPtr.Zero, name)
                : NativeMethods.OpenJobObject(jobSetAttributes | jobQuery, false, name);
        }

        private static bool SetJobCpuRate(IntPtr job, bool enable, int capPercent, out string error)
        {
            var rate = new NativeMethods.JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = enable
                    ? NativeMethods.JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | NativeMethods.JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP
                    : 0,
                CpuRate = enable ? (uint)(Math.Max(5, Math.Min(50, capPercent)) * 100) : 0
            };

            bool ok = NativeMethods.SetInformationJobObject(
                job, NativeMethods.JobObjectCpuRateControlInformation, ref rate,
                (uint)Marshal.SizeOf(typeof(NativeMethods.JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)));
            error = ok ? null : "Could not update the CPU cap (Win32 error " + Marshal.GetLastWin32Error() + ").";
            return ok;
        }

        private static bool RegisterGuardChange(string command, out string error)
        {
            error = null;
            bool startedFresh = false;
            try
            {
                if (_cpuGuard == null || _cpuGuard.HasExited)
                {
                    if (_cpuGuard != null) _cpuGuard.Dispose();
                    _cpuGuard = Process.Start(new ProcessStartInfo
                    {
                        FileName = typeof(AfkOptimizer).Assembly.Location,
                        Arguments = "--cpu-cap-guard",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true
                    });
                    startedFresh = true;
                }

                _cpuGuard.StandardInput.WriteLine(command);
                _cpuGuard.StandardInput.Flush();
                var reply = _cpuGuard.StandardOutput.ReadLineAsync();
                int timeoutMs = startedFresh ? 5000 : 2500;
                if (!reply.Wait(timeoutMs))
                {
                    error = "CPU cap cleanup monitor timed out.";
                }
                else if (reply.Result == "OK " + command)
                {
                    return true;
                }
                else if (reply.Result == "ERR")
                {
                    // Guard process is healthy and pipe stays in sync; do not kill guard
                    // or revert other instances' active caps, affinity, or boosts.
                    error = "CPU cap cleanup monitor rejected registration.";
                    return false;
                }
                else
                {
                    error = "CPU cap cleanup monitor closed unexpectedly.";
                }
            }
            catch (Exception ex)
            {
                error = "CPU cap cleanup monitoring failed: " + ex.Message;
            }

            // Pipe is broken or desynced: close guard (which reverts its tracked state)
            // and clear local tracking so subsequent profile passes stay consistent.
            CloseCpuGuard();
            foreach (var job in AfkJobsByPid.Values)
                NativeMethods.CloseHandle(job.Handle);
            AfkJobsByPid.Clear();
            RestrictedAffinity.Clear();
            _savedPowerScheme = Guid.Empty;
            _hasSavedPowerOverlay = false;
            _savedPowerOverlay = Guid.Empty;
            _hasSavedCpuBoost = false;
            _savedCpuBoostScheme = Guid.Empty;
            _cpuBoostActiveLabel = null;
            _amdBoostGuardRegistered = false;
            GpuBoostEngine.ResetAmdTrackingAfterGuardRestore();
            return false;
        }

        internal static void RunCpuCapGuard()
        {
            var watched = new Dictionary<string, IntPtr>();
            var affinity = new Dictionary<int, AffinityChange>();
            var boosts = new Dictionary<int, long>();
            Guid savedPowerScheme = Guid.Empty;
            bool hasSavedPowerOverlay = false;
            Guid savedPowerOverlay = Guid.Empty;
            bool hasSavedCpuBoost = false;
            Guid savedCpuBoostScheme = Guid.Empty;
            uint savedCpuBoostAc = 0u;
            uint savedCpuBoostDc = 0u;
            uint savedCpuBoostApplied = 0u;
            string savedAmdSnapshot = null;
            // Release the rates when the controlling RoMulti process closes or loses its pipe.
            try
            {
                string command;
                while ((command = Console.In.ReadLine()) != null)
                {
                    if (command.StartsWith("-", StringComparison.Ordinal))
                    {
                        IntPtr removed;
                        string name = command.Substring(1);
                        if (watched.TryGetValue(name, out removed))
                        {
                            watched.Remove(name);
                            NativeMethods.CloseHandle(removed);
                        }
                        continue;
                    }

                    if (command == "W-")
                    {
                        savedPowerScheme = Guid.Empty;
                        continue;
                    }
                    if (command.StartsWith("W|", StringComparison.Ordinal))
                    {
                        Guid g;
                        if (Guid.TryParse(command.Substring(2), out g))
                        {
                            savedPowerScheme = g;
                            Console.Out.WriteLine("OK " + command);
                            Console.Out.Flush();
                            continue;
                        }
                    }

                    if (command == "O-")
                    {
                        hasSavedPowerOverlay = false;
                        savedPowerOverlay = Guid.Empty;
                        continue;
                    }
                    if (command.StartsWith("O|", StringComparison.Ordinal))
                    {
                        Guid g;
                        if (Guid.TryParse(command.Substring(2), out g))
                        {
                            savedPowerOverlay = g;
                            hasSavedPowerOverlay = true;
                            Console.Out.WriteLine("OK " + command);
                            Console.Out.Flush();
                            continue;
                        }
                    }

                    if (command == "B-")
                    {
                        hasSavedCpuBoost = false;
                        savedCpuBoostScheme = Guid.Empty;
                        continue;
                    }
                    if (command.StartsWith("B|", StringComparison.Ordinal))
                    {
                        Guid bScheme;
                        uint bAc, bDc, bApplied;
                        if (TryParseCpuBoostGuardCommand(command, out bScheme, out bAc, out bDc, out bApplied))
                        {
                            savedCpuBoostScheme = bScheme;
                            savedCpuBoostAc = bAc;
                            savedCpuBoostDc = bDc;
                            savedCpuBoostApplied = bApplied;
                            hasSavedCpuBoost = true;
                            Console.Out.WriteLine("OK " + command);
                            Console.Out.Flush();
                            continue;
                        }
                    }

                    if (command == "G-")
                    {
                        savedAmdSnapshot = null;
                        continue;
                    }
                    if (command.StartsWith("G|", StringComparison.Ordinal))
                    {
                        string payload = command.Substring(2);
                        if (payload.Length > 0 && payload.Length <= 256)
                        {
                            savedAmdSnapshot = payload;
                            Console.Out.WriteLine("OK " + command);
                            Console.Out.Flush();
                            continue;
                        }
                    }

                    if (HandleTuningCommand(command, affinity, boosts)) continue;

                    if (!command.StartsWith(@"Local\RoMulti.CpuCap.", StringComparison.Ordinal) || command.Length > 100)
                    {
                        Console.Out.WriteLine("ERR");
                        Console.Out.Flush();
                        continue;
                    }

                    IntPtr job;
                    if (!watched.TryGetValue(command, out job))
                    {
                        job = OpenCpuJob(command, false);
                        if (job != IntPtr.Zero) watched[command] = job;
                    }
                    Console.Out.WriteLine(job != IntPtr.Zero ? "OK " + command : "ERR");
                    Console.Out.Flush();
                }
            }
            catch (System.IO.IOException) { }
            finally
            {
                foreach (var entry in affinity)
                    RestoreAffinity(entry.Key, entry.Value);
                foreach (var entry in boosts)
                    RestorePriority(entry.Key, entry.Value);
                foreach (var job in watched.Values)
                {
                    string ignored;
                    SetJobCpuRate(job, false, 0, out ignored);
                    NativeMethods.CloseHandle(job);
                }
                if (hasSavedCpuBoost)
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        if (TryRestoreCpuBoost(savedCpuBoostScheme, savedCpuBoostAc, savedCpuBoostDc, savedCpuBoostApplied)) break;
                        if (attempt < 3) System.Threading.Thread.Sleep(250);
                    }
                }
                if (savedPowerScheme != Guid.Empty)
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        if (TryRestorePowerPlan(savedPowerScheme)) break;
                        if (attempt < 3) System.Threading.Thread.Sleep(250);
                    }
                }
                if (hasSavedPowerOverlay)
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        if (TryRestorePowerOverlay(savedPowerOverlay)) break;
                        if (attempt < 3) System.Threading.Thread.Sleep(250);
                    }
                }
                if (!string.IsNullOrEmpty(savedAmdSnapshot))
                {
                    try { GpuBoostEngine.RestoreAmd3DBoostFromSnapshot(savedAmdSnapshot); } catch { }
                }
            }
        }

        private static bool HandleTuningCommand(string command, Dictionary<int, AffinityChange> affinity,
            Dictionary<int, long> boosts)
        {
            string[] parts = command.Split('|');
            if (parts.Length < 2) return false;
            int pid;
            if (!int.TryParse(parts[1], out pid) || pid <= 0) return false;

            if (parts[0] == "A-") { affinity.Remove(pid); return true; }
            if (parts[0] == "P-") { boosts.Remove(pid); return true; }

            long created;
            if (parts.Length < 3 || !long.TryParse(parts[2], out created)) return false;
            if (parts[0] == "A" && parts.Length == 5)
            {
                ulong original, applied;
                if (!ulong.TryParse(parts[3], out original) || !ulong.TryParse(parts[4], out applied)) return false;
                affinity[pid] = new AffinityChange { Created = created, Original = original, Applied = applied };
            }
            else if (parts[0] == "P" && parts.Length == 3)
                boosts[pid] = created;
            else
                return false;

            Console.Out.WriteLine("OK " + command);
            Console.Out.Flush();
            return true;
        }

        private static void RestoreAffinity(int pid, AffinityChange saved)
        {
            IntPtr process = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return;
            try
            {
                long created, exited, kernel, user;
                UIntPtr current, system;
                if (NativeMethods.GetProcessTimes(process, out created, out exited, out kernel, out user) &&
                    created == saved.Created &&
                    NativeMethods.GetProcessAffinityMask(process, out current, out system) &&
                    current.ToUInt64() == saved.Applied)
                    NativeMethods.SetProcessAffinityMask(process, new UIntPtr(saved.Original));
            }
            finally { NativeMethods.CloseHandle(process); }
        }

        public static bool TryBoostMainPriority(int pid, long created, out string error)
        {
            error = null;
            lock (JobLock)
            {
                if (_releasingJobs) return false;
                try
                {
                    using (var process = Process.GetProcessById(pid))
                    {
                        if (process.StartTime.ToFileTimeUtc() != created ||
                            process.PriorityClass != ProcessPriorityClass.Normal) return false;
                        if (!RegisterGuardChange(string.Format("P|{0}|{1}", pid, created), out error)) return false;

                        try
                        {
                            process.PriorityClass = ProcessPriorityClass.AboveNormal;
                            EnsureMainNotThrottled(pid);
                        }
                        catch
                        {
                            ForgetGuardChange("P-|" + pid);
                            throw;
                        }
                        return true;
                    }
                }
                catch (ArgumentException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    error = "Could not boost Roblox priority: " + ex.Message;
                    return false;
                }
            }
        }

        private static void EnsureMainNotThrottled(int pid)
        {
            try
            {
                int openErr, ecoErr, memErr;
                bool ecoOk, memOk;
                TrySetProcessPowerAndMemory(pid, NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED, 0u,
                    NativeMethods.MEMORY_PRIORITY_NORMAL, out openErr, out ecoOk, out ecoErr, out memOk, out memErr);
            }
            catch { }
        }

        internal static bool ShouldIsolateMain(bool performanceEnabled, bool capEnabled,
            IEnumerable<RobloxInstanceInfo> instances, Func<int, DateTime, bool> hasAfkRestriction)
        {
            if (!performanceEnabled || !capEnabled) return false;
            foreach (var instance in instances)
            {
                if (instance.Role == InstanceRole.AfkSaver && hasAfkRestriction(instance.ProcessId, instance.StartTime))
                    return true;
            }
            return false;
        }

        internal static bool HasAfkCoreRestriction(int pid, DateTime startTime)
        {
            if (startTime == DateTime.MinValue) return false;
            lock (JobLock)
            {
                AffinityChange change;
                return AfkJobsByPid.ContainsKey(pid) && RestrictedAffinity.TryGetValue(pid, out change) &&
                    !change.IsMainIsolation && change.Created == startTime.ToFileTimeUtc();
            }
        }

        public static bool SetMainCoreIsolation(int pid, bool isolateFromAfk, out string error)
        {
            lock (JobLock)
            {
                if (_releasingJobs)
                {
                    error = "RoMulti is closing.";
                    return false;
                }
                return UpdateCoreAffinity(pid, isolateFromAfk, true, out error);
            }
        }

        public static void ReleaseMainPriority(int pid, long created)
        {
            lock (JobLock)
            {
                if (RestorePriority(pid, created)) ForgetGuardChange("P-|" + pid);
            }
        }

        private static bool RestorePriority(int pid, long created)
        {
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    if (process.StartTime.ToFileTimeUtc() == created)
                    {
                        if (process.PriorityClass == ProcessPriorityClass.AboveNormal)
                            process.PriorityClass = ProcessPriorityClass.Normal;
                        ResetPowerThrottlingDefault(pid);
                    }
                    return true;
                }
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        private static void ResetPowerThrottlingDefault(int pid)
        {
            try
            {
                int openErr, ecoErr, memErr;
                bool ecoOk, memOk;
                TrySetProcessPowerAndMemory(pid, 0u, 0u, null,
                    out openErr, out ecoOk, out ecoErr, out memOk, out memErr);
            }
            catch { }
        }

        private static void ForgetGuardChange(string command)
        {
            if (_cpuGuard == null) return;
            try
            {
                if (_cpuGuard.HasExited) return;
                _cpuGuard.StandardInput.WriteLine(command);
                _cpuGuard.StandardInput.Flush();
            }
            catch (System.IO.IOException) { }
            catch (InvalidOperationException) { }
        }

        private static void CloseCpuGuard()
        {
            if (_cpuGuard == null) return;
            try
            {
                _cpuGuard.StandardInput.Close();
                if (!_cpuGuard.WaitForExit(2500))
                {
                    try { if (!_cpuGuard.HasExited) _cpuGuard.Kill(); } catch { }
                }
            }
            catch (System.IO.IOException) { }
            catch (InvalidOperationException) { }
            finally
            {
                _cpuGuard.Dispose();
                _cpuGuard = null;
            }
        }

        public static bool SetCoreAffinity(int pid, bool restrictToLastCores, out string error)
        {
            lock (JobLock)
            {
                if (_releasingJobs)
                {
                    error = "RoMulti is closing.";
                    return false;
                }

                return UpdateCoreAffinity(pid, restrictToLastCores, false, out error);
            }
        }

        private static bool UpdateCoreAffinity(int pid, bool restrict, bool isMainIsolation, out string error)
        {
            error = null;
            IntPtr hProc = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_INFORMATION,
                false,
                pid);
            if (hProc == IntPtr.Zero)
            {
                error = "OpenProcess for core affinity failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                return false;
            }

            try
            {
                UIntPtr procMask;
                UIntPtr sysMask;
                if (!NativeMethods.GetProcessAffinityMask(hProc, out procMask, out sysMask))
                {
                    error = "GetProcessAffinityMask failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                    return false;
                }

                long created, exited, kernel, user;
                if (!NativeMethods.GetProcessTimes(hProc, out created, out exited, out kernel, out user))
                {
                    error = "Could not verify the affinity process identity (Win32 error " + Marshal.GetLastWin32Error() + ").";
                    return false;
                }

                AffinityChange saved;
                if (RestrictedAffinity.TryGetValue(pid, out saved) && saved.Created != created)
                {
                    RestrictedAffinity.Remove(pid);
                    ForgetGuardChange("A-|" + pid);
                    saved = null;
                }
                if (!restrict && saved == null) return true;
                if (!restrict && isMainIsolation && !saved.IsMainIsolation) return true;

                ulong currentMask = procMask.ToUInt64();
                ulong sysMaskVal = sysMask.ToUInt64();
                ulong targetMask = isMainIsolation
                    ? ComputeMainAffinityMask(sysMaskVal, restrict)
                    : ComputeAffinityMask(sysMaskVal, restrict);
                if (!restrict && saved != null)
                    targetMask = currentMask == saved.Applied ? saved.Original : currentMask;

                if (restrict && isMainIsolation && targetMask == sysMaskVal)
                    return false;

                if (restrict && currentMask != targetMask)
                {
                    ulong originalMask = saved != null ? saved.Original : currentMask;
                    string command = string.Format("A|{0}|{1}|{2}|{3}", pid, created, originalMask, targetMask);
                    if (!RegisterGuardChange(command, out error)) return false;
                    if (!NativeMethods.SetProcessAffinityMask(hProc, new UIntPtr(targetMask)))
                    {
                        error = "SetProcessAffinityMask failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                        if (saved == null) ForgetGuardChange("A-|" + pid);
                        else
                        {
                            string restoreErr;
                            RegisterGuardChange(string.Format("A|{0}|{1}|{2}|{3}", pid, saved.Created, saved.Original, saved.Applied), out restoreErr);
                        }
                        return false;
                    }
                    RestrictedAffinity[pid] = new AffinityChange
                    {
                        Created = created,
                        Original = originalMask,
                        Applied = targetMask,
                        IsMainIsolation = isMainIsolation
                    };
                }
                else if (restrict && saved == null && targetMask != sysMaskVal)
                {
                    string command = string.Format("A|{0}|{1}|{2}|{3}", pid, created, sysMaskVal, targetMask);
                    if (!RegisterGuardChange(command, out error))
                        return false;

                    RestrictedAffinity[pid] = new AffinityChange
                    {
                        Created = created,
                        Original = sysMaskVal,
                        Applied = targetMask,
                        IsMainIsolation = isMainIsolation
                    };
                }
                else if (!restrict)
                {
                    if (currentMask != targetMask && !NativeMethods.SetProcessAffinityMask(hProc, new UIntPtr(targetMask)))
                    {
                        error = "Could not restore CPU affinity (Win32 error " + Marshal.GetLastWin32Error() + ").";
                        return false;
                    }
                    RestrictedAffinity.Remove(pid);
                    ForgetGuardChange("A-|" + pid);
                }
                return true;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        internal static ulong ComputeMainAffinityMask(ulong systemMask, bool isolateFromAfk)
        {
            if (!isolateFromAfk || systemMask == 0) return systemMask;

            int bitCount = 0;
            for (int bit = 0; bit < 64; bit++)
            {
                if ((systemMask & (1UL << bit)) != 0) bitCount++;
            }

            // Only isolate Main away from AFK cores on 6+ thread CPUs so quad-core Main never loses cores.
            if (bitCount < 6) return systemMask;
            ulong afkCores = ComputeAffinityMask(systemMask, true);
            ulong mainCores = systemMask & ~afkCores;
            return mainCores != 0 ? mainCores : systemMask;
        }

        internal static ulong ComputeAffinityMask(ulong systemMask, bool restrictToLastCores)
        {
            if (!restrictToLastCores || systemMask == 0) return systemMask;

            var setBits = new List<int>();
            for (int bit = 0; bit < 64; bit++)
            {
                if ((systemMask & (1UL << bit)) != 0)
                    setBits.Add(bit);
            }

            // Only restrict on CPUs with 4+ logical processors (keep last 2 logical cores for AFK).
            if (setBits.Count < 4) return systemMask;
            int keepCount = setBits.Count >= 6 ? 2 : 1;
            ulong mask = 0;
            for (int i = setBits.Count - keepCount; i < setBits.Count; i++)
                mask |= (1UL << setBits[i]);
            return mask;
        }

        public static void ReleaseJobForDeadPid(int pid)
        {
            lock (JobLock)
            {
                RestrictedAffinity.Remove(pid);
                ForgetGuardChange("A-|" + pid);
                ForgetGuardChange("P-|" + pid);
                CpuJob job;
                if (AfkJobsByPid.TryGetValue(pid, out job))
                {
                    AfkJobsByPid.Remove(pid);
                    ForgetGuardChange("-" + job.Name);
                    NativeMethods.CloseHandle(job.Handle);
                }
            }
        }

        public static void ReleaseAllJobs()
        {
            lock (JobLock)
            {
                _releasingJobs = true;
                foreach (var job in AfkJobsByPid.Values)
                {
                    string error;
                    SetJobCpuRate(job.Handle, false, 0, out error);
                    NativeMethods.CloseHandle(job.Handle);
                }
                AfkJobsByPid.Clear();
                foreach (int pid in new List<int>(RestrictedAffinity.Keys))
                {
                    string error;
                    UpdateCoreAffinity(pid, false, false, out error);
                }
                RestrictedAffinity.Clear();
                RestoreCpuBoostLocked();
                RestorePowerPlanLocked();
                string amdRestoreIgnored;
                RestoreAmdGpuBoostLocked(out amdRestoreIgnored);
                if (_timerBoostActive)
                {
                    NativeMethods.timeEndPeriod(1);
                    _timerBoostActive = false;
                }
                CloseCpuGuard();
            }
        }

        public static bool MinimizeWindowNoActivate(int pid, IntPtr hwnd)
        {
            uint ownerPid;
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd) ||
                NativeMethods.GetWindowThreadProcessId(hwnd, out ownerPid) == 0 ||
                ownerPid != (uint)pid || NativeMethods.IsIconic(hwnd))
                return false;

            return NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
        }

        public static bool ResizeCompactNoActivate(int pid, IntPtr hwnd, int width, int height)
        {
            uint ownerPid;
            if (hwnd == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(hwnd, out ownerPid) == 0 ||
                ownerPid != (uint)pid || NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd))
                return false;

            return NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                0,
                0,
                width,
                height,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        public static AfkApplyResult ApplyRoleProfile(
            int pid,
            InstanceRole role,
            bool enableCpuCap = true,
            int cpuCapPercent = 8,
            bool trimWorkingSet = false)
        {
            var res = new AfkApplyResult { Role = role, CpuCapRequested = role == InstanceRole.AfkSaver && enableCpuCap };

            bool isAfk = (role == InstanceRole.AfkSaver);

            // 1. EcoQoS + Idle Priority + Very Low Memory Priority
            string ecoErr;
            res.EfficiencyApplied = SetEfficiencyMode(pid, isAfk, out ecoErr);
            if (ecoErr != null) res.Warnings.Add(ecoErr);

            // 2. Hard CPU Cap (Job Object) + Core Affinity
            string capErr;
            res.CpuCapApplied = SetCpuRateCap(pid, isAfk && enableCpuCap, cpuCapPercent, out capErr);
            if (!res.CpuCapApplied && !string.IsNullOrEmpty(capErr))
                res.Warnings.Add(capErr);

            string affErr;
            res.AffinityApplied = SetCoreAffinity(pid, isAfk && enableCpuCap, out affErr);
            if (affErr != null) res.Warnings.Add(affErr);

            // 3. Audio Mute (mute for AFK, unmute for Main)
            string audioErr;
            res.AudioMuteUpdated = SetProcessAudioMute(pid, isAfk, out audioErr);
            if (!res.AudioMuteUpdated && !string.IsNullOrEmpty(audioErr))
                res.Warnings.Add(audioErr);

            // 4. Trim working set once when entering AFK Saver
            if (isAfk && trimWorkingSet)
            {
                double beforeMb, afterMb;
                string trimErr;
                res.RamTrimmed = TrimWorkingSet(pid, out beforeMb, out afterMb, out trimErr);
                res.BeforeWorkingSetMB = beforeMb;
                res.AfterWorkingSetMB = afterMb;
                if (!res.RamTrimmed && !string.IsNullOrEmpty(trimErr))
                    res.Warnings.Add(trimErr);
            }

            return res;
        }

        // --- Windows Core Audio COM Interop (Per-Process Mute, Zero External Dependencies) ---

        private const int eRender = 0;
        private const int eMultimedia = 1;
        private const int CLSCTX_ALL = 23;

        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        public static HashSet<int> GetMutedPids()
        {
            var muted = new HashSet<int>();
            EnumerateAudioSessions((sessionPid, volume) =>
            {
                bool isMuted;
                if (volume.GetMute(out isMuted) == 0 && isMuted)
                {
                    muted.Add((int)sessionPid);
                }
            });
            return muted;
        }

        public static bool SetProcessAudioMute(int pid, bool mute, out string error)
        {
            error = null;
            int updatedCount = 0;

            bool enumOk = EnumerateAudioSessions((sessionPid, volume) =>
            {
                if ((int)sessionPid == pid)
                {
                    Guid ctx = Guid.Empty;
                    if (volume.SetMute(mute, ref ctx) == 0)
                        updatedCount++;
                }
            });

            if (!enumOk)
            {
                error = "Default audio output device not available.";
                return false;
            }

            if (updatedCount == 0)
            {
                error = "No active audio session for PID " + pid + " yet.";
                return false;
            }

            return true;
        }

        private static bool EnumerateAudioSessions(Action<uint, ISimpleAudioVolume> visitor)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioSessionManager2 manager = null;
            IAudioSessionEnumerator sessionEnum = null;

            try
            {
                Type enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                if (enumType == null) return false;
                enumerator = Activator.CreateInstance(enumType) as IMMDeviceEnumerator;
                if (enumerator == null) return false;

                if (enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out device) != 0 || device == null)
                    return false;

                Guid iid = IID_IAudioSessionManager2;
                object managerObj;
                if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out managerObj) != 0 || managerObj == null)
                    return false;

                manager = managerObj as IAudioSessionManager2;
                if (manager == null) return false;

                if (manager.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                    return false;

                int count;
                if (sessionEnum.GetCount(out count) != 0)
                    return false;

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctrl = null;
                    try
                    {
                        if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null)
                            continue;

                        var ctrl2 = ctrl as IAudioSessionControl2;
                        var vol = ctrl as ISimpleAudioVolume;
                        if (ctrl2 == null || vol == null)
                            continue;

                        uint sessionPid;
                        if (ctrl2.GetProcessId(out sessionPid) == 0 && sessionPid != 0)
                        {
                            visitor(sessionPid, vol);
                        }
                    }
                    finally
                    {
                        if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
                if (manager != null) Marshal.ReleaseComObject(manager);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport]
        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig]
            int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            [PreserveSig]
            int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [ComImport]
        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int SessionCount);
            [PreserveSig]
            int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [ComImport]
        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        }

        [ComImport]
        [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            // Inherited from IAudioSessionControl (9 vtable slots)
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            // Own methods
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetProcessId(out uint pRetVal);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [ComImport]
        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
            [PreserveSig] int GetMasterVolume(out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }
}
