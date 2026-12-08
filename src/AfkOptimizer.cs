using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RoMulti
{
    public static class AfkOptimizer
    {
        private static readonly object JobLock = new object();
        private static readonly Dictionary<int, IntPtr> AfkJobsByPid = new Dictionary<int, IntPtr>();

        public static SystemMemoryStats GetSystemMemoryStats()
        {
            var status = new NativeMethods.MEMORYSTATUSEX();
            status.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
            if (!NativeMethods.GlobalMemoryStatusEx(ref status))
            {
                return new SystemMemoryStats();
            }

            const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
            return new SystemMemoryStats
            {
                TotalPhysicalGB = status.ullTotalPhys / bytesPerGb,
                AvailablePhysicalGB = status.ullAvailPhys / bytesPerGb,
                MemoryLoadPercent = status.dwMemoryLoad
            };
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
                    error = "EmptyWorkingSet failed for PID " + pid + " (Win32 error " + Marshal.GetLastWin32Error() + ").";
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

        public static bool SetEfficiencyMode(int pid, bool enable, out string error)
        {
            error = null;
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = NativeMethods.OpenProcess(
                    NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                    false,
                    pid);

                if (hProc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    error = err == 5
                        ? "Access denied setting Efficiency Mode on PID " + pid + "."
                        : "OpenProcess failed for PID " + pid + " (Win32 error " + err + ").";
                    return false;
                }

                var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
                {
                    Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    StateMask = enable ? NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
                };

                bool ecoOk = NativeMethods.SetProcessInformation(
                    hProc,
                    NativeMethods.ProcessPowerThrottling,
                    ref state,
                    Marshal.SizeOf(typeof(NativeMethods.PROCESS_POWER_THROTTLING_STATE)));

                int ecoErr = ecoOk ? 0 : Marshal.GetLastWin32Error();

                // Lower Windows memory priority for AFK accounts so OS reclaims their idle pages first.
                var memPrio = new NativeMethods.MEMORY_PRIORITY_INFORMATION
                {
                    MemoryPriority = enable ? NativeMethods.MEMORY_PRIORITY_VERY_LOW : NativeMethods.MEMORY_PRIORITY_NORMAL
                };
                NativeMethods.SetProcessInformation(
                    hProc,
                    NativeMethods.ProcessMemoryPriority,
                    ref memPrio,
                    Marshal.SizeOf(typeof(NativeMethods.MEMORY_PRIORITY_INFORMATION)));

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

                if (!ecoOk && !prioOk)
                {
                    error = error ?? ("SetProcessInformation failed (Win32 error " + ecoErr + ").");
                    return false;
                }

                return prioOk;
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

        public static bool SetCpuRateCap(int pid, bool enable, int capPercent, out string error)
        {
            error = null;
            int clampedPct = Math.Max(5, Math.Min(50, capPercent));

            lock (JobLock)
            {
                IntPtr hJob;
                bool hadJob = AfkJobsByPid.TryGetValue(pid, out hJob) && hJob != IntPtr.Zero;

                if (!enable)
                {
                    if (!hadJob) return true;
                    var lift = new NativeMethods.JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
                    {
                        ControlFlags = 0,
                        CpuRate = 0
                    };
                    bool lifted = NativeMethods.SetInformationJobObject(
                        hJob,
                        NativeMethods.JobObjectCpuRateControlInformation,
                        ref lift,
                        (uint)Marshal.SizeOf(typeof(NativeMethods.JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)));
                    if (!lifted) error = "Could not lift CPU cap (Win32 error " + Marshal.GetLastWin32Error() + ").";
                    return lifted;
                }

                if (!hadJob)
                {
                    IntPtr hProc = NativeMethods.OpenProcess(
                        NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_TERMINATE,
                        false,
                        pid);
                    if (hProc == IntPtr.Zero)
                    {
                        error = "OpenProcess for CPU cap failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                        return false;
                    }

                    try
                    {
                        // Anonymous Job Object WITHOUT JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE so closing RoMulti never kills Roblox.
                        hJob = NativeMethods.CreateJobObject(IntPtr.Zero, null);
                        if (hJob == IntPtr.Zero)
                        {
                            error = "CreateJobObject failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                            return false;
                        }

                        if (!NativeMethods.AssignProcessToJobObject(hJob, hProc))
                        {
                            int err = Marshal.GetLastWin32Error();
                            NativeMethods.CloseHandle(hJob);
                            error = "AssignProcessToJobObject failed (Win32 error " + err + ").";
                            return false;
                        }

                        AfkJobsByPid[pid] = hJob;
                    }
                    finally
                    {
                        NativeMethods.CloseHandle(hProc);
                    }
                }

                var rate = new NativeMethods.JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
                {
                    ControlFlags = NativeMethods.JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | NativeMethods.JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP,
                    CpuRate = (uint)(clampedPct * 100)
                };

                bool ok = NativeMethods.SetInformationJobObject(
                    hJob,
                    NativeMethods.JobObjectCpuRateControlInformation,
                    ref rate,
                    (uint)Marshal.SizeOf(typeof(NativeMethods.JOBOBJECT_CPU_RATE_CONTROL_INFORMATION)));
                if (!ok)
                {
                    error = "SetInformationJobObject CPU cap failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                }
                return ok;
            }
        }

        public static bool SetCoreAffinity(int pid, bool restrictToLastCores, out string error)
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

                ulong targetMask = ComputeAffinityMask(sysMask.ToUInt64(), restrictToLastCores);
                if (targetMask == 0) targetMask = sysMask.ToUInt64();
                if (procMask.ToUInt64() == targetMask) return true;

                bool ok = NativeMethods.SetProcessAffinityMask(hProc, new UIntPtr(targetMask));
                if (!ok)
                    error = "SetProcessAffinityMask failed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                return ok;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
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
                IntPtr hJob;
                if (AfkJobsByPid.TryGetValue(pid, out hJob))
                {
                    AfkJobsByPid.Remove(pid);
                    if (hJob != IntPtr.Zero) NativeMethods.CloseHandle(hJob);
                }
            }
        }

        public static void ReleaseAllJobs()
        {
            lock (JobLock)
            {
                foreach (var kv in AfkJobsByPid)
                {
                    if (kv.Value != IntPtr.Zero) NativeMethods.CloseHandle(kv.Value);
                }
                AfkJobsByPid.Clear();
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
            int cpuCapPercent = 8)
        {
            var res = new AfkApplyResult
            {
                ProcessId = pid,
                Role = role
            };

            bool isAfk = (role == InstanceRole.AfkSaver);

            // 1. EcoQoS + Idle Priority + Very Low Memory Priority
            string ecoErr;
            res.EcoQoSApplied = SetEfficiencyMode(pid, isAfk, out ecoErr);
            if (!res.EcoQoSApplied && !string.IsNullOrEmpty(ecoErr))
                res.Warnings.Add(ecoErr);

            // 2. Hard CPU Cap (Job Object) + Core Affinity
            string capErr;
            res.CpuCapApplied = SetCpuRateCap(pid, isAfk && enableCpuCap, cpuCapPercent, out capErr);
            if (!res.CpuCapApplied && isAfk && enableCpuCap && !string.IsNullOrEmpty(capErr))
                res.Warnings.Add(capErr);

            string affErr;
            res.CoreAffinityApplied = SetCoreAffinity(pid, isAfk && enableCpuCap, out affErr);
            if (!res.CoreAffinityApplied && isAfk && enableCpuCap && !string.IsNullOrEmpty(affErr))
                res.Warnings.Add(affErr);

            // 3. Audio Mute (mute for AFK, unmute for Main)
            string audioErr;
            res.AudioMuteUpdated = SetProcessAudioMute(pid, isAfk, out audioErr);
            if (!res.AudioMuteUpdated && !string.IsNullOrEmpty(audioErr))
                res.Warnings.Add(audioErr);

            // 4. Trim working set once when entering AFK Saver
            if (isAfk)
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
