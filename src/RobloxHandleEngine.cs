using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace RoMulti
{
    public sealed class RobloxHandleEngine : IDisposable
    {
        public const string SingletonEventToken = "ROBLOX_singletonEvent";
        public const string SingletonMutexToken = "ROBLOX_singletonMutex";

        internal const string TargetProcessName = "RobloxPlayerBeta";

        // Reuse the handle snapshot buffer during active scans.
        private static readonly int UniquePidFieldOffset =
            Marshal.OffsetOf(typeof(NativeMethods.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX), "UniqueProcessId").ToInt32();
        private static readonly int ObjectTypeIndexFieldOffset =
            Marshal.OffsetOf(typeof(NativeMethods.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX), "ObjectTypeIndex").ToInt32();

        private readonly object _bufferLock = new object();
        private readonly Dictionary<ushort, string> _objectTypeCache = new Dictionary<ushort, string>();
        private readonly Dictionary<int, CpuSample> _cpuSamples = new Dictionary<int, CpuSample>();
        private IntPtr _handleSnapshotBuffer = IntPtr.Zero;
        private int _handleSnapshotCapacity = 0;
        private bool _disposed;

        private sealed class CpuSample
        {
            public long StartTimeUtcTicks;
            public double TotalCpuMs;
            public DateTime SampledUtc;
            public double LastPercent;
        }

        public void Dispose()
        {
            lock (_bufferLock)
            {
                if (_disposed) return;
                _disposed = true;
                FreeScanBuffer();
            }
        }

        internal void ReleaseScanBuffer()
        {
            lock (_bufferLock) FreeScanBuffer();
        }

        private void FreeScanBuffer()
        {
            if (_handleSnapshotBuffer == IntPtr.Zero) return;
            Marshal.FreeHGlobal(_handleSnapshotBuffer);
            _handleSnapshotBuffer = IntPtr.Zero;
            _handleSnapshotCapacity = 0;
        }

        public static bool IsRunningAsAdmin()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public List<RobloxInstanceInfo> ScanRobloxInstances(
            IDictionary<int, string> customLabels,
            IDictionary<int, InstanceRole> roleMap,
            bool queryAudioMute = true,
            List<RobloxInstanceInfo> otherSessions = null)
        {
            var result = new List<RobloxInstanceInfo>();
            var procMap = new Dictionary<ulong, RobloxInstanceInfo>();

            Process[] procs;
            try { procs = Process.GetProcessesByName(TargetProcessName); }
            catch { procs = new Process[0]; }

            foreach (Process p in procs)
            {
                    try
                    {
                        if (p.HasExited) continue;

                        int pid = p.Id;
                        DateTime startTime = DateTime.MinValue;
                        try { startTime = p.StartTime; } catch { }

                        int session = -1;
                        try { session = p.SessionId; } catch { }

                        double memMb = 0;
                        try { memMb = p.WorkingSet64 / (1024.0 * 1024.0); } catch { }

                        double cpuPct = ComputeCpuPercent(pid, p, startTime);

                        bool isLowPriority = false;
                        try
                        {
                            var prio = p.PriorityClass;
                            isLowPriority = (prio == ProcessPriorityClass.BelowNormal || prio == ProcessPriorityClass.Idle);
                        }
                        catch { }

                        string label = null;
                        if (customLabels != null)
                            customLabels.TryGetValue(pid, out label);

                        InstanceRole role = InstanceRole.Main;
                        if (roleMap != null)
                            roleMap.TryGetValue(pid, out role);

                        var info = new RobloxInstanceInfo
                        {
                            ProcessId = pid,
                            SessionId = session,
                            Label = string.IsNullOrWhiteSpace(label) ? ("PID " + pid) : label,
                            Role = role,
                            IsEcoMode = isLowPriority,
                            MemoryMB = memMb,
                            CpuPercent = cpuPct,
                            StartTime = startTime,
                            State = SingletonState.Unlocked
                        };

                        procMap[(ulong)pid] = info;
                        result.Add(info);
                    }
                    catch
                    {
                        // Process exited mid-scan
                    }
                finally
                {
                    p.Dispose();
                }
            }

            if (result.Count == 0)
            {
                lock (_cpuSamples) _cpuSamples.Clear();
                return result;
            }

            lock (_cpuSamples)
            {
                var deadPids = _cpuSamples.Keys.Where(pid => !procMap.ContainsKey((ulong)pid)).ToList();
                foreach (int dead in deadPids) _cpuSamples.Remove(dead);
            }

            var ordered = result.OrderBy(x => x.StartTime == DateTime.MinValue ? DateTime.MaxValue : x.StartTime)
                                .ThenBy(x => x.ProcessId)
                                .ToList();

            // Roblox in another Windows session (the background desktop) belongs to the copy that runs there.
            ordered = SplitBySession(ordered, ChildSession.OwnId(), otherSessions);

            for (int i = 0; i < ordered.Count; i++)
            {
                if (customLabels == null || !customLabels.ContainsKey(ordered[i].ProcessId))
                {
                    ordered[i].Label = "Instance #" + (i + 1);
                }
            }

            // Populate window handles & titles
            CollectRobloxWindows(procMap);
            // Only enumerate Windows Core Audio COM sessions when needed
            HashSet<int> mutedPids = queryAudioMute ? AfkOptimizer.GetMutedPids() : null;

            foreach (var info in ordered)
            {
                var primary = info.Windows
                    .OrderBy(w => w.IsMinimized)
                    .ThenByDescending(w => (long)w.Width * w.Height)
                    .ThenBy(w => w.Handle.ToInt64())
                    .FirstOrDefault();
                if (primary != null)
                {
                    info.WindowHandle = primary.Handle;
                    info.WindowTitle = primary.Title;
                }
                if (mutedPids != null)
                    info.IsAudioMuted = mutedPids.Contains(info.ProcessId);
            }

            return ordered;
        }

        internal static List<RobloxInstanceInfo> SplitBySession(
            IList<RobloxInstanceInfo> all,
            int ownSession,
            List<RobloxInstanceInfo> others)
        {
            var own = new List<RobloxInstanceInfo>();
            foreach (var instance in all)
            {
                if (instance.SessionId == ownSession) own.Add(instance);
                else if (others != null) others.Add(instance);
            }
            return own;
        }

        // For the Roblox log folder, which every session of the user shares: matching a log to
        // a client is only right when all clients are known.
        internal static List<RobloxInstanceInfo> WithOtherSessions(
            List<RobloxInstanceInfo> own,
            List<RobloxInstanceInfo> others)
        {
            var all = new List<RobloxInstanceInfo>(own);
            all.AddRange(others);
            return all;
        }

        public void PopulateHandleDetails(
            List<RobloxInstanceInfo> instances,
            ISet<int> restrictHandleScanPids,
            bool includeMutexInLockState)
        {
            if (instances == null || instances.Count == 0) return;

            var pidSet = new HashSet<ulong>();
            foreach (var info in instances)
            {
                if (restrictHandleScanPids == null || restrictHandleScanPids.Contains(info.ProcessId))
                    pidSet.Add((ulong)info.ProcessId);
            }
            if (pidSet.Count == 0) return;

            Dictionary<ulong, bool> accessDeniedMap;
            var handlesByPid = QueryHandlesForPids(pidSet, out accessDeniedMap);

            foreach (var info in instances)
            {
                ulong pidKey = (ulong)info.ProcessId;
                if (!pidSet.Contains(pidKey)) continue;

                bool denied;
                if (accessDeniedMap.TryGetValue(pidKey, out denied) && denied)
                {
                    info.State = SingletonState.AccessDenied;
                    continue;
                }

                List<RobloxHandleInfo> handles;
                if (handlesByPid.TryGetValue(pidKey, out handles))
                {
                    handles.Sort((a, b) =>
                    {
                        int scoreA = a.IsSingletonEvent ? 0 : (a.IsSingletonMutex ? 1 : 2);
                        int scoreB = b.IsSingletonEvent ? 0 : (b.IsSingletonMutex ? 1 : 2);
                        int cmp = scoreA.CompareTo(scoreB);
                        return cmp != 0 ? cmp : string.CompareOrdinal(a.ShortName, b.ShortName);
                    });

                    info.Handles = handles;
                    bool hasEvent = handles.Any(h => h.IsSingletonEvent);
                    bool hasMutex = handles.Any(h => h.IsSingletonMutex);
                    info.State = (hasEvent || (includeMutexInLockState && hasMutex))
                        ? SingletonState.Locked
                        : SingletonState.Unlocked;
                }
            }
        }

        public UnlockResult UnlockInstance(int pid, bool closeSingletonMutex = true)
        {
            var res = new UnlockResult();

            IntPtr hProc = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_DUP_HANDLE | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                pid);

            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                res.ErrorMessage = err == 5
                    ? "Access denied opening PID " + pid + ". Try running RoMulti as Administrator."
                    : "OpenProcess failed (Win32 error " + err + ").";
                return res;
            }

            try
            {
                var pids = new HashSet<ulong> { (ulong)pid };
                Dictionary<ulong, bool> deniedMap;
                var handlesMap = QueryHandlesForPids(pids, out deniedMap);

                List<RobloxHandleInfo> handles;
                if (!handlesMap.TryGetValue((ulong)pid, out handles) || handles.Count == 0)
                    return res;

                IntPtr curProc = NativeMethods.GetCurrentProcess();

                foreach (var h in handles)
                {
                    bool matches = !string.IsNullOrEmpty(h.FullObjectName) && (
                        h.FullObjectName.IndexOf(SingletonEventToken, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (closeSingletonMutex && h.FullObjectName.IndexOf(SingletonMutexToken, StringComparison.OrdinalIgnoreCase) >= 0));
                    if (!matches) continue;

                    if (!VerifyAndCloseSingleHandle(hProc, curProc, h.HandleValue, h.FullObjectName))
                        continue;

                    res.ClosedCount++;
                    res.ClosedHandleNames.Add(h.ShortName + " (" + h.HandleHex + ")");
                }
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.Message;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }

            return res;
        }

        public bool CloseSpecificHandle(int pid, ulong handleValue, string expectedFullName, out string error)
        {
            error = null;
            IntPtr hProc = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_DUP_HANDLE | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                pid);

            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                error = err == 5
                    ? "Access denied. Run RoMulti as Administrator to close this handle."
                    : "OpenProcess failed (Win32 error " + err + ").";
                return false;
            }

            try
            {
                bool ok = VerifyAndCloseSingleHandle(hProc, NativeMethods.GetCurrentProcess(), handleValue, expectedFullName);
                if (!ok)
                {
                    error = "Handle no longer matches or could not be closed (Win32 error " + Marshal.GetLastWin32Error() + ").";
                }
                return ok;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        private static bool VerifyAndCloseSingleHandle(IntPtr hProc, IntPtr curProc, ulong handleValue, string expectedFullName)
        {
            IntPtr srcHandle = new IntPtr((long)handleValue);

            IntPtr verifyDup;
            if (!NativeMethods.DuplicateHandle(hProc, srcHandle, curProc, out verifyDup, 0, false, 0))
                return false;

            bool nameMatches = false;
            try
            {
                string typeName = QueryObjectString(verifyDup, NativeMethods.ObjectTypeInformation);
                if (typeName == "Event" || typeName == "Mutant" || typeName == "Semaphore")
                {
                    string objName = QueryObjectString(verifyDup, NativeMethods.ObjectNameInformation);
                    nameMatches = string.Equals(objName, expectedFullName, StringComparison.OrdinalIgnoreCase);
                }
            }
            finally
            {
                NativeMethods.CloseHandle(verifyDup);
            }

            if (!nameMatches) return false;

            IntPtr closeDup;
            if (!NativeMethods.DuplicateHandle(
                hProc,
                srcHandle,
                curProc,
                out closeDup,
                0,
                false,
                NativeMethods.DUPLICATE_CLOSE_SOURCE))
            {
                return false;
            }

            if (closeDup != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(closeDup);
            }

            return true;
        }

        private Dictionary<ulong, List<RobloxHandleInfo>> QueryHandlesForPids(
            HashSet<ulong> targetPids,
            out Dictionary<ulong, bool> accessDeniedMap)
        {
            var result = new Dictionary<ulong, List<RobloxHandleInfo>>();
            accessDeniedMap = new Dictionary<ulong, bool>();

            if (targetPids == null || targetPids.Count == 0)
                return result;

            lock (_bufferLock)
            {
                if (_disposed) return result;

                if (_handleSnapshotBuffer == IntPtr.Zero)
                {
                    _handleSnapshotCapacity = 4 * 1024 * 1024;
                    _handleSnapshotBuffer = Marshal.AllocHGlobal(_handleSnapshotCapacity);
                }

                int returnLength;
                uint status;
                int attempts = 0;

                while ((status = NativeMethods.NtQuerySystemInformation(
                    NativeMethods.SystemExtendedHandleInformation,
                    _handleSnapshotBuffer,
                    _handleSnapshotCapacity,
                    out returnLength)) == NativeMethods.STATUS_INFO_LENGTH_MISMATCH)
                {
                    attempts++;
                    if (attempts > 8) break;
                    int capacity = Math.Max(_handleSnapshotCapacity * 2, returnLength + 131072);
                    FreeScanBuffer();
                    _handleSnapshotCapacity = capacity;
                    _handleSnapshotBuffer = Marshal.AllocHGlobal(_handleSnapshotCapacity);
                }

                if (status != NativeMethods.STATUS_SUCCESS)
                    return result;

                long handleCount = Marshal.ReadIntPtr(_handleSnapshotBuffer).ToInt64();
                IntPtr entriesBase = new IntPtr(_handleSnapshotBuffer.ToInt64() + IntPtr.Size * 2);
                int entrySize = Marshal.SizeOf(typeof(NativeMethods.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX));

                var procHandles = new Dictionary<ulong, IntPtr>();
                foreach (ulong pid in targetPids)
                {
                    IntPtr h = NativeMethods.OpenProcess(
                        NativeMethods.PROCESS_DUP_HANDLE | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                        false,
                        (int)pid);

                    if (h == IntPtr.Zero)
                    {
                        accessDeniedMap[pid] = (Marshal.GetLastWin32Error() == 5);
                    }
                    else
                    {
                        procHandles[pid] = h;
                        result[pid] = new List<RobloxHandleInfo>();
                    }
                }

                IntPtr curProc = NativeMethods.GetCurrentProcess();
                int scratchLen = 2048;
                IntPtr scratchBuf = Marshal.AllocHGlobal(scratchLen);
                try
                {
                    long baseAddr = entriesBase.ToInt64();
                    for (long i = 0; i < handleCount; i++)
                    {
                        IntPtr entryPtr = new IntPtr(baseAddr + i * entrySize);

                        // Fast PID check before full struct marshalling skips >99% of OS handles
                        ulong pid = (ulong)Marshal.ReadIntPtr(entryPtr, UniquePidFieldOffset).ToInt64();
                        IntPtr hProc;
                        if (!procHandles.TryGetValue(pid, out hProc))
                            continue;

                        // Fast cached kernel ObjectTypeIndex check skips >95% of non-sync handles before DuplicateHandle
                        ushort typeIdx = (ushort)Marshal.ReadInt16(entryPtr, ObjectTypeIndexFieldOffset);
                        string cachedType;
                        bool hasCachedType = _objectTypeCache.TryGetValue(typeIdx, out cachedType);
                        if (hasCachedType && !IsTargetSyncType(cachedType))
                            continue;

                        var entry = Marshal.PtrToStructure<NativeMethods.SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(entryPtr);

                        IntPtr dup;
                        if (!NativeMethods.DuplicateHandle(
                            hProc,
                            new IntPtr((long)entry.HandleValue.ToUInt64()),
                            curProc,
                            out dup,
                            0,
                            false,
                            0))
                        {
                            continue;
                        }

                        try
                        {
                            string typeName;
                            if (hasCachedType)
                            {
                                typeName = cachedType;
                            }
                            else
                            {
                                typeName = QueryObjectString(dup, NativeMethods.ObjectTypeInformation, ref scratchBuf, ref scratchLen);
                                if (!string.IsNullOrEmpty(typeName))
                                    _objectTypeCache[typeIdx] = typeName;
                            }

                            if (!IsTargetSyncType(typeName))
                                continue;

                            string fullName = QueryObjectString(dup, NativeMethods.ObjectNameInformation, ref scratchBuf, ref scratchLen);
                            if (string.IsNullOrEmpty(fullName))
                                continue;

                            bool isEvent = fullName.IndexOf(SingletonEventToken, StringComparison.OrdinalIgnoreCase) >= 0;
                            bool isMutex = fullName.IndexOf(SingletonMutexToken, StringComparison.OrdinalIgnoreCase) >= 0;
                            bool isRobloxRelated = isEvent || isMutex ||
                                fullName.IndexOf("roblox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                fullName.IndexOf("singleton", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!isRobloxRelated)
                                continue;

                            string shortName = fullName;
                            int lastSlash = fullName.LastIndexOf('\\');
                            if (lastSlash >= 0 && lastSlash + 1 < fullName.Length)
                                shortName = fullName.Substring(lastSlash + 1);

                            result[pid].Add(new RobloxHandleInfo
                            {
                                ProcessId = (int)pid,
                                HandleValue = entry.HandleValue.ToUInt64(),
                                TypeName = typeName,
                                FullObjectName = fullName,
                                ShortName = shortName,
                                GrantedAccess = entry.GrantedAccess,
                                IsSingletonEvent = isEvent,
                                IsSingletonMutex = isMutex
                            });
                        }
                        finally
                        {
                            NativeMethods.CloseHandle(dup);
                        }
                    }
                }
                finally
                {
                    if (scratchBuf != IntPtr.Zero)
                        Marshal.FreeHGlobal(scratchBuf);
                    foreach (var kv in procHandles)
                    {
                        NativeMethods.CloseHandle(kv.Value);
                    }
                }
            }

            return result;
        }

        private static bool IsTargetSyncType(string typeName)
        {
            return typeName == "Event" || typeName == "Mutant" || typeName == "Semaphore";
        }

        private static string QueryObjectString(IntPtr handle, int infoClass)
        {
            int len = 1024;
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                return QueryObjectString(handle, infoClass, ref buf, ref len);
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            }
        }

        private static string QueryObjectString(IntPtr handle, int infoClass, ref IntPtr buf, ref int len)
        {
            int retLen;
            uint status = NativeMethods.NtQueryObject(handle, infoClass, buf, len, out retLen);
            if ((status == NativeMethods.STATUS_INFO_LENGTH_MISMATCH || status == 0x80000005u) && retLen > 0)
            {
                Marshal.FreeHGlobal(buf);
                buf = IntPtr.Zero;
                len = retLen + 256;
                buf = Marshal.AllocHGlobal(len);
                status = NativeMethods.NtQueryObject(handle, infoClass, buf, len, out retLen);
            }

            if (status != NativeMethods.STATUS_SUCCESS)
                return null;

            var us = Marshal.PtrToStructure<NativeMethods.UNICODE_STRING>(buf);
            if (us.Length == 0 || us.Buffer == IntPtr.Zero)
                return string.Empty;

            return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
        }

        private static void CollectRobloxWindows(Dictionary<ulong, RobloxInstanceInfo> processes)
        {
            var titleBuffer = new StringBuilder(256);
            var classBuffer = new StringBuilder(128);

            NativeMethods.EnumWindows((hwnd, lParam) =>
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                RobloxInstanceInfo info;
                if (!processes.TryGetValue(pid, out info) || !NativeMethods.IsWindowVisible(hwnd) ||
                    NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
                    return true;

                titleBuffer.Clear();
                classBuffer.Clear();
                NativeMethods.GetWindowText(hwnd, titleBuffer, titleBuffer.Capacity);
                NativeMethods.GetClassName(hwnd, classBuffer, classBuffer.Capacity);
                string title = titleBuffer.ToString();
                if (!string.Equals(classBuffer.ToString(), "WINDOWSCLIENT", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(title, "Roblox", StringComparison.OrdinalIgnoreCase))
                    return true;

                bool minimized = NativeMethods.IsIconic(hwnd);
                var rect = new NativeMethods.RECT();
                if (!minimized) NativeMethods.GetWindowRect(hwnd, out rect);
                info.Windows.Add(new RobloxWindowInfo
                {
                    Handle = hwnd,
                    Title = title,
                    Width = rect.Right - rect.Left,
                    Height = rect.Bottom - rect.Top,
                    IsMinimized = minimized,
                    IsMaximized = NativeMethods.IsZoomed(hwnd),
                    IsCloaked = NativeMethods.IsWindowCloaked(hwnd)
                });
                return true;
            }, IntPtr.Zero);
        }

        public static bool FocusWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
            if (NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            else
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);

            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            NativeMethods.BringWindowToTop(hwnd);
            return NativeMethods.GetForegroundWindow() == hwnd || NativeMethods.SetForegroundWindow(hwnd);
        }

        public static bool RestoreIfMinimizedOrMaximized(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
            if (NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd))
                return NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            return true;
        }

        public static bool TuckBehindWindow(IntPtr hwnd, IntPtr hostHwnd)
        {
            if (hwnd == IntPtr.Zero || hostHwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
            return NativeMethods.SetWindowPos(
                hwnd,
                hostHwnd,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);
        }

        public static bool RenameWindow(IntPtr hwnd, string newTitle)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(newTitle)) return false;
            return NativeMethods.SetWindowText(hwnd, newTitle.Trim());
        }

        public static int TileWindows(IList<IntPtr> hwnds, TileLayout layout)
        {
            var valid = hwnds.Where(h => h != IntPtr.Zero && NativeMethods.IsWindow(h)).ToList();
            if (valid.Count == 0) return 0;

            var area = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var workRect = new NativeMethods.RECT { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
            NativeMethods.RECT[] rects;
            if (layout == TileLayout.SideBySide)
            {
                NativeMethods.RECT[] unused;
                WindowStageLayout.ComputeMainAndAfkStripRects(workRect, valid.Count, 0, out rects, out unused);
            }
            else
            {
                rects = WindowStageLayout.ComputeGridRects(workRect, valid.Count);
            }

            int moved = 0;
            for (int i = 0; i < valid.Count; i++)
                if (MoveWindowToRect(valid[i], rects[i])) moved++;
            return moved;
        }

        private double ComputeCpuPercent(int pid, Process p, DateTime startTime)
        {
            try
            {
                double totalMs = p.TotalProcessorTime.TotalMilliseconds;
                long startTicks = startTime == DateTime.MinValue ? 0 : startTime.ToUniversalTime().Ticks;
                DateTime now = DateTime.UtcNow;
                lock (_cpuSamples)
                {
                    CpuSample prev;
                    if (_cpuSamples.TryGetValue(pid, out prev) &&
                        (startTicks == 0 || prev.StartTimeUtcTicks == 0 || Math.Abs(prev.StartTimeUtcTicks - startTicks) <= 20000000L))
                    {
                        double wallMs = (now - prev.SampledUtc).TotalMilliseconds;
                        if (wallMs >= 250.0)
                        {
                            double deltaCpu = Math.Max(0.0, totalMs - prev.TotalCpuMs);
                            double pct = (deltaCpu / (wallMs * Math.Max(1, Environment.ProcessorCount))) * 100.0;
                            prev.TotalCpuMs = totalMs;
                            prev.SampledUtc = now;
                            prev.LastPercent = Math.Max(0.0, Math.Min(100.0, pct));
                        }
                        return prev.LastPercent;
                    }

                    _cpuSamples[pid] = new CpuSample
                    {
                        StartTimeUtcTicks = startTicks,
                        TotalCpuMs = totalMs,
                        SampledUtc = now,
                        LastPercent = 0.0
                    };
                    return 0.0;
                }
            }
            catch
            {
                return 0.0;
            }
        }

        public static int ArrangeMainAndAfkStrip(IList<IntPtr> mainHwnds, IList<IntPtr> afkHwnds)
        {
            var validMain = (mainHwnds ?? new List<IntPtr>()).Where(h => h != IntPtr.Zero && NativeMethods.IsWindow(h)).ToList();
            var validAfk = (afkHwnds ?? new List<IntPtr>()).Where(h => h != IntPtr.Zero && NativeMethods.IsWindow(h)).ToList();
            if (validMain.Count == 0 && validAfk.Count == 0) return 0;

            var area = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var workRect = new NativeMethods.RECT { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
            NativeMethods.RECT[] mainRects;
            NativeMethods.RECT[] afkRects;
            WindowStageLayout.ComputeMainAndAfkStripRects(workRect, validMain.Count, validAfk.Count, out mainRects, out afkRects);

            int moved = 0;
            for (int i = 0; i < validMain.Count; i++)
                if (MoveWindowToRect(validMain[i], mainRects[i])) moved++;
            for (int i = 0; i < validAfk.Count; i++)
                if (MoveWindowToRect(validAfk[i], afkRects[i])) moved++;
            return moved;
        }

        public static int MoveAfkToSecondMonitor(IList<IntPtr> afkHwnds, out string note)
        {
            note = null;
            var secondary = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => !s.Primary);
            if (secondary == null)
            {
                note = "No secondary monitor detected.";
                return 0;
            }

            var validAfk = (afkHwnds ?? new List<IntPtr>()).Where(h => h != IntPtr.Zero && NativeMethods.IsWindow(h)).ToList();
            if (validAfk.Count == 0)
            {
                note = "No visible AFK Saver windows to move.";
                return 0;
            }

            var area = secondary.WorkingArea;
            var workRect = new NativeMethods.RECT { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
            var rects = WindowStageLayout.ComputeGridRects(workRect, validAfk.Count);

            int moved = 0;
            for (int i = 0; i < validAfk.Count; i++)
                if (MoveWindowToRect(validAfk[i], rects[i])) moved++;
            return moved;
        }

        private static bool MoveWindowToRect(IntPtr hwnd, NativeMethods.RECT rect)
        {
            if (NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            int w = Math.Max(160, rect.Right - rect.Left);
            int h = Math.Max(120, rect.Bottom - rect.Top);
            return NativeMethods.MoveWindow(hwnd, rect.Left, rect.Top, w, h, true);
        }

        public static bool LaunchRobloxUri(string uri, out string message, out int pid, out DateTime startTime)
        {
            pid = 0;
            startTime = DateTime.MinValue;
            DateTime requestedAt = DateTime.UtcNow;
            try
            {
                using (var process = Process.Start(new ProcessStartInfo
                {
                    FileName = uri,
                    UseShellExecute = true
                }))
                {
                    if (uri.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase) && process != null)
                    {
                        try
                        {
                            DateTime created = process.StartTime.ToUniversalTime();
                            if (created >= requestedAt &&
                                string.Equals(process.ProcessName, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase))
                            {
                                pid = process.Id;
                                startTime = created;
                            }
                        }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                }
                message = "Opened Roblox target.";
                return true;
            }
            catch (Exception ex)
            {
                message = "Failed to launch Roblox URI: " + ex.Message;
                return false;
            }
        }

        public static string FindLatestRobloxPlayerExe()
        {
            // Priority 1: Match an already-running RobloxPlayerBeta.exe path so multi-instance
            // never triggers a Roblox channel/version mismatch installer loop.
            string runningPath = TryFindRunningRobloxExePath();
            if (!string.IsNullOrEmpty(runningPath))
                return runningPath;

            // Priority 2: Use the active Roblox protocol handler registered in Windows Registry.
            string registeredPath = TryFindRegisteredRobloxExePath();
            if (!string.IsNullOrEmpty(registeredPath))
                return registeredPath;

            // Priority 3: Fallback to newest version-* folder on disk.
            var searchRoots = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Roblox", "Versions"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Roblox", "Versions")
            };

            string bestPath = null;
            DateTime bestTime = DateTime.MinValue;

            foreach (string root in searchRoots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string dir in Directory.GetDirectories(root, "version-*"))
                    {
                        string candidate = Path.Combine(dir, "RobloxPlayerBeta.exe");
                        if (!File.Exists(candidate)) continue;
                        DateTime wt = File.GetLastWriteTimeUtc(candidate);
                        if (wt > bestTime)
                        {
                            bestTime = wt;
                            bestPath = candidate;
                        }
                    }
                }
                catch { }
            }

            return bestPath;
        }

        private static string TryFindRunningRobloxExePath()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("RobloxPlayerBeta");
                try
                {
                    foreach (Process p in procs)
                    {
                        try
                        {
                            if (p.HasExited) continue;
                            string exe = TryGetProcessPath(p);
                            if (!string.IsNullOrEmpty(exe) &&
                                exe.EndsWith("RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase) &&
                                File.Exists(exe))
                            {
                                return exe;
                            }
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (Process p in procs) p.Dispose();
                }
            }
            catch { }
            return null;
        }

        private static string TryFindRegisteredRobloxExePath()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\roblox-player\shell\open\command"))
                {
                    string cmd = key == null ? null : key.GetValue(null) as string;
                    string exe = ParseRegisteredCommandPath(cmd);
                    if (!string.IsNullOrEmpty(exe) &&
                        exe.EndsWith("RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(exe))
                    {
                        return exe;
                    }
                }
            }
            catch { }
            return null;
        }

        internal static string ParseRegisteredCommandPath(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string trimmed = command.Trim();
            if (trimmed.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = trimmed.IndexOf('"', 1);
                if (endQuote > 1)
                    return trimmed.Substring(1, endQuote - 1);
            }
            int space = trimmed.IndexOf(' ');
            return space > 0 ? trimmed.Substring(0, space) : trimmed;
        }

        public static bool LaunchNewRobloxClient(out string message, out int pid, out DateTime startTime)
        {
            pid = 0;
            startTime = DateTime.MinValue;
            string exe = FindLatestRobloxPlayerExe();
            if (string.IsNullOrEmpty(exe))
            {
                message = "RobloxPlayerBeta.exe not found in LocalAppData or Program Files.";
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--app",
                    WorkingDirectory = Path.GetDirectoryName(exe),
                    UseShellExecute = true
                };
                using (var process = Process.Start(psi))
                {
                    if (process != null)
                    {
                        pid = process.Id;
                        try { startTime = process.StartTime.ToUniversalTime(); }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                }
                message = "Launched " + Path.GetFileName(Path.GetDirectoryName(exe)) + "\\RobloxPlayerBeta.exe";
                return true;
            }
            catch (Exception ex)
            {
                message = "Failed to launch Roblox: " + ex.Message;
                return false;
            }
        }

        // Every Roblox client on this PC, also in the background session: they share one settings file.
        public static List<KeyValuePair<int, DateTime>> GetRunningClients()
        {
            var clients = new List<KeyValuePair<int, DateTime>>();
            foreach (Process p in Process.GetProcessesByName(TargetProcessName))
                using (p)
                {
                    try { clients.Add(new KeyValuePair<int, DateTime>(p.Id, p.StartTime.ToUniversalTime())); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            return clients;
        }

        public static bool CloseOrKillProcess(int pid, out string error)
        {
            error = null;
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (p.HasExited) return true;

                    // Verify process identity to guard against PID reuse, then terminate directly.
                    // Never send WM_CLOSE to RobloxPlayerBeta: Roblox's Systray handler spawns a
                    // new tray process on WM_CLOSE that signals ROBLOX_singletonEvent and closes
                    // sibling Roblox instances.
                    if (!string.Equals(p.ProcessName, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase))
                    {
                        error = "PID " + pid + " is no longer a RobloxPlayerBeta process.";
                        return false;
                    }

                    p.Kill();
                    p.WaitForExit(1500);
                    return true;
                }
            }
            catch (ArgumentException)
            {
                // Process already exited
                return true;
            }
            catch (InvalidOperationException)
            {
                // Process exited between lookup and Kill
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string TryGetProcessPath(Process p)
        {
            IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero) return string.Empty;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (NativeMethods.QueryFullProcessImageName(h, 0, sb, ref size))
                    return sb.ToString();
                return string.Empty;
            }
            finally
            {
                NativeMethods.CloseHandle(h);
            }
        }
    }
}
