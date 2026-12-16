using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace RoMulti
{
    public sealed class GpuBoostCapability
    {
        public bool HasNvidiaDrs { get; set; }
        public bool HasAmdAdlx { get; set; }
        public string ShortTag { get; set; }
        public string Summary { get; set; }
    }

    /// <summary>
    /// Official driver-API GPU performance boost engine (zero injection, zero overclocking, zero external DLLs).
    /// - NVIDIA: Dynamic P/Invoke into system nvapi64.dll Driver Settings (DRS) for a RobloxPlayerBeta.exe profile.
    /// - AMD: Dynamic P/Invoke + C Vtbl interop into system amdadlx64.dll (ADLX) for Radeon Anti-Lag and Radeon Boost.
    /// </summary>
    public static class GpuBoostEngine
    {
        private const string RoMultiRegPath = @"Software\RoMulti";
        private const string NvidiaBackupRegValue = "NvidiaDrsBackup";
        private const string RobloxExeName = "RobloxPlayerBeta.exe";
        private const string CustomNvidiaProfileName = "RoMulti - Roblox";

        // Official NVIDIA NVAPI Driver Setting IDs & values (NVIDIA/nvapi NvApiDriverSettings.h)
        internal const uint NvidiaPreferredPStateId = 0x1057EB71u;
        internal const uint NvidiaPreferredPStateMax = 0x00000001u; // PREFERRED_PSTATE_PREFER_MAX
        internal const uint NvidiaPreRenderLimitId = 0x007BA09Eu;
        internal const uint NvidiaPreRenderLimitOne = 0x00000001u; // Low Latency Mode = On (1 frame)
        internal const uint NvidiaQualityEnhancementsId = 0x00CE2691u;
        internal const uint NvidiaQualityHighPerf = 0x00000014u; // QUALITY_ENHANCEMENTS_HIGHPERFORMANCE

        private const int NVAPI_OK = 0;
        private const int NVAPI_INVALID_USER_PRIVILEGE = -137;
        private const int NVAPI_SETTING_NOT_FOUND = -160;
        private const int NVAPI_PROFILE_NOT_FOUND = -163;
        private const int NVAPI_EXECUTABLE_NOT_FOUND = -166;
        private const int NVAPI_ACCESS_DENIED = -175;

        private static bool IsNvAccessDenied(int status)
        {
            return status == NVAPI_ACCESS_DENIED || status == NVAPI_INVALID_USER_PRIVILEGE;
        }

        private const int NVAPI_UNICODE_STRING_MAX = 2048;
        private const int NVDRS_DWORD_TYPE = 0;
        private const int NVDRS_CURRENT_PROFILE_LOCATION = 0;

        private static readonly object NvLock = new object();
        private static readonly object AmdLock = new object();
        private static readonly object CapLock = new object();

        private static GpuBoostCapability _cachedCapability;
        private static bool _nvAttemptedInit;
        private static bool _nvInitialized;
        private static volatile bool _nvidiaBoostActive;
        private static volatile bool _amdBoostActive;
        private static volatile string _amdActiveLabel;
        private static List<AmdGpu3DSnapshot> _savedAmdSnapshots;

        // Cached NVAPI function delegates (keep nvapi64.dll loaded for process lifetime — safe alongside WPF D3D9)
        private static NvQueryInterfaceFn _nvQueryInterface;
        private static NvNoArgFn _nvInitialize;
        private static NvCreateSessionFn _nvDrsCreateSession;
        private static NvDestroySessionFn _nvDrsDestroySession;
        private static NvSessionOnlyFn _nvDrsLoadSettings;
        private static NvSessionOnlyFn _nvDrsSaveSettings;
        private static NvCreateProfileFn _nvDrsCreateProfile;
        private static NvFindProfileByNameFn _nvDrsFindProfileByName;
        private static NvFindApplicationByNameFn _nvDrsFindApplicationByName;
        private static NvCreateApplicationFn _nvDrsCreateApplication;
        private static NvSetSettingFn _nvDrsSetSetting;
        private static NvGetSettingFn _nvDrsGetSetting;
        private static NvProfileSettingIdFn _nvDrsDeleteProfileSetting;
        private static NvProfileSettingIdFn _nvDrsRestoreProfileDefaultSetting;

        public static bool IsNvidiaBoostActive
        {
            get { return _nvidiaBoostActive || !string.IsNullOrEmpty(ReadNvidiaBackupString()); }
        }

        public static bool IsAmdBoostActive
        {
            get { return _amdBoostActive; }
        }

        public static string ActiveBoostLabel
        {
            get
            {
                bool nv = IsNvidiaBoostActive;
                bool amd = _amdBoostActive;
                if (nv && amd) return "NVIDIA DRS · " + (_amdActiveLabel ?? "AMD ADLX");
                if (nv) return "NVIDIA DRS";
                if (amd) return _amdActiveLabel ?? "AMD ADLX";
                return null;
            }
        }

        // --- NVAPI Structs (exact ABI match with NVIDIA/nvapi & nvidiaProfileInspector) ---

        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode, Size = 4100)]
        internal struct NVDRS_SETTING_UNION
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4100)]
            public byte[] rawData;

            public uint DwordValue
            {
                get
                {
                    if (rawData == null || rawData.Length < 4) return 0u;
                    return BitConverter.ToUInt32(rawData, 0);
                }
                set
                {
                    rawData = new byte[4100];
                    Buffer.BlockCopy(BitConverter.GetBytes(value), 0, rawData, 0, 4);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        internal struct NVDRS_SETTING
        {
            public uint version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string settingName;
            public uint settingId;
            public int settingType;
            public int settingLocation;
            public uint isCurrentPredefined;
            public uint isPredefinedValid;
            public NVDRS_SETTING_UNION predefinedValue;
            public NVDRS_SETTING_UNION currentValue;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        internal struct NVDRS_PROFILE
        {
            public uint version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string profileName;
            public uint gpuSupport;
            public uint isPredefined;
            public uint numOfApps;
            public uint numOfSettings;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        internal struct NVDRS_APPLICATION_V4
        {
            public uint version;
            public uint isPredefined;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string appName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string userFriendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string launcher;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string fileInFolder;
            public uint bitvector1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NVAPI_UNICODE_STRING_MAX)]
            public string commandLine;
        }

        private static uint MakeNvApiVersion(Type structType, int version)
        {
            return (uint)(Marshal.SizeOf(structType) | (version << 16));
        }

        internal static int GetNvDrsSettingSize() { return Marshal.SizeOf(typeof(NVDRS_SETTING)); }
        internal static int GetNvDrsProfileSize() { return Marshal.SizeOf(typeof(NVDRS_PROFILE)); }
        internal static int GetNvDrsApplicationV4Size() { return Marshal.SizeOf(typeof(NVDRS_APPLICATION_V4)); }

        private static readonly uint NVDRS_SETTING_VER = MakeNvApiVersion(typeof(NVDRS_SETTING), 1);
        private static readonly uint NVDRS_PROFILE_VER = MakeNvApiVersion(typeof(NVDRS_PROFILE), 1);
        private static readonly uint NVDRS_APPLICATION_VER_V4 = MakeNvApiVersion(typeof(NVDRS_APPLICATION_V4), 4);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr NvQueryInterfaceFn(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvNoArgFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvCreateSessionFn(ref IntPtr phSession);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvDestroySessionFn(IntPtr hSession);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvSessionOnlyFn(IntPtr hSession);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvCreateProfileFn(IntPtr hSession, ref NVDRS_PROFILE pProfileInfo, ref IntPtr phProfile);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvFindProfileByNameFn(
            IntPtr hSession,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder profileName,
            ref IntPtr phProfile);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvFindApplicationByNameFn(
            IntPtr hSession,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder appName,
            ref IntPtr phProfile,
            ref NVDRS_APPLICATION_V4 pApplication);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvCreateApplicationFn(IntPtr hSession, IntPtr hProfile, ref NVDRS_APPLICATION_V4 pApplication);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvSetSettingFn(IntPtr hSession, IntPtr hProfile, ref NVDRS_SETTING pSetting, uint x, uint y);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvGetSettingFn(IntPtr hSession, IntPtr hProfile, uint settingId, ref NVDRS_SETTING pSetting, ref uint x);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvProfileSettingIdFn(IntPtr hSession, IntPtr hProfile, uint settingId);

        // --- AMD ADLX Delegates (exact ABI match with GPUOpen-LibrariesAndSDKs/ADLX) ---

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlxQueryFullVersionFn(out ulong fullVersion);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlxInitializeFn(ulong version, out IntPtr ppSystem);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlxInitialize2Fn(ulong version, out IntPtr ppSystem, out IntPtr ppAdlMapping);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlxTerminateFn();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AdlxReleaseFn(IntPtr pThis);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AdlxGetOutPtrFn(IntPtr pThis, out IntPtr ppOut);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint AdlxListSizeFn(IntPtr pThis);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AdlxListAtFn(IntPtr pThis, uint location, out IntPtr ppItem);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AdlxGetGpuFeatureFn(IntPtr pThis, IntPtr pGpu, out IntPtr ppFeature);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AdlxGetBoolFn(IntPtr pThis, out byte value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AdlxSetBoolFn(IntPtr pThis, byte enable);

        // --- Snapshot Data Models ---

        internal sealed class NvidiaSettingTarget
        {
            public uint SettingId;
            public uint BoostValue;
        }

        private static readonly NvidiaSettingTarget[] NvidiaBoostTargets = new[]
        {
            new NvidiaSettingTarget { SettingId = NvidiaPreferredPStateId, BoostValue = NvidiaPreferredPStateMax },
            new NvidiaSettingTarget { SettingId = NvidiaPreRenderLimitId, BoostValue = NvidiaPreRenderLimitOne },
            new NvidiaSettingTarget { SettingId = NvidiaQualityEnhancementsId, BoostValue = NvidiaQualityHighPerf }
        };

        internal sealed class NvidiaSettingSnapshot
        {
            public uint SettingId;
            public char Origin; // 'U' = user override in current profile, 'P' = predefined default, 'N' = absent
            public uint Value;
        }

        internal sealed class AmdGpu3DSnapshot
        {
            public int GpuIndex;
            public bool AntiLagChanged;
            public bool OriginalAntiLag;
            public bool BoostChanged;
            public bool OriginalBoost;
        }

        // --- Capability Detection ---

        public static GpuBoostCapability DetectCapability()
        {
            lock (CapLock)
            {
                if (_cachedCapability != null) return _cachedCapability;

                bool hasNv = EnsureNvidiaInitialized();
                bool hasAmd = ProbeAmdAdlxAvailable();

                string shortTag;
                string summary;
                if (hasNv && hasAmd)
                {
                    shortTag = "NVIDIA DRS + AMD ADLX";
                    summary = "NVIDIA DRS per-app Roblox profile + AMD Radeon Anti-Lag & Boost detected";
                }
                else if (hasNv)
                {
                    shortTag = "NVIDIA DRS";
                    summary = "NVIDIA driver detected (per-app RobloxPlayerBeta.exe Max Perf, Low Latency & Fast Textures)";
                }
                else if (hasAmd)
                {
                    shortTag = "AMD ADLX";
                    summary = "AMD Radeon driver detected (live Radeon Anti-Lag & Boost while Roblox runs)";
                }
                else
                {
                    shortTag = "DirectX GPU";
                    summary = "No NVIDIA NVAPI or AMD ADLX driver DLL detected (uses Windows DirectX High-Perf GPU preference)";
                }

                _cachedCapability = new GpuBoostCapability
                {
                    HasNvidiaDrs = hasNv,
                    HasAmdAdlx = hasAmd,
                    ShortTag = shortTag,
                    Summary = summary
                };
                return _cachedCapability;
            }
        }

        // --- NVIDIA DRS Implementation ---

        private static T ResolveNvDelegate<T>(uint id, uint fallbackId) where T : class
        {
            IntPtr ptr = _nvQueryInterface(id);
            if (ptr == IntPtr.Zero && fallbackId != 0)
                ptr = _nvQueryInterface(fallbackId);
            if (ptr == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T;
        }

        private static bool EnsureNvidiaInitialized()
        {
            lock (NvLock)
            {
                if (_nvAttemptedInit) return _nvInitialized;
                _nvAttemptedInit = true;

                try
                {
                    IntPtr lib = NativeMethods.LoadLibrary("nvapi64.dll");
                    if (lib == IntPtr.Zero) return false;

                    IntPtr qiPtr = NativeMethods.GetProcAddress(lib, "nvapi_QueryInterface");
                    if (qiPtr == IntPtr.Zero) return false;

                    _nvQueryInterface = (NvQueryInterfaceFn)Marshal.GetDelegateForFunctionPointer(qiPtr, typeof(NvQueryInterfaceFn));
                    _nvInitialize = ResolveNvDelegate<NvNoArgFn>(0x0150E828u, 0u);
                    if (_nvInitialize == null || _nvInitialize() != NVAPI_OK)
                        return false;

                    _nvDrsCreateSession = ResolveNvDelegate<NvCreateSessionFn>(0x0694D52Eu, 0u);
                    _nvDrsDestroySession = ResolveNvDelegate<NvDestroySessionFn>(0xDAD9CFF8u, 0u);
                    _nvDrsLoadSettings = ResolveNvDelegate<NvSessionOnlyFn>(0x375DBD6Bu, 0u);
                    _nvDrsSaveSettings = ResolveNvDelegate<NvSessionOnlyFn>(0xFCBC7E14u, 0u);
                    _nvDrsCreateProfile = ResolveNvDelegate<NvCreateProfileFn>(0xCC176068u, 0u);
                    _nvDrsFindProfileByName = ResolveNvDelegate<NvFindProfileByNameFn>(0x7E4A9A0Bu, 0u);
                    _nvDrsFindApplicationByName = ResolveNvDelegate<NvFindApplicationByNameFn>(0xEEE566B2u, 0u);
                    _nvDrsCreateApplication = ResolveNvDelegate<NvCreateApplicationFn>(0x4347A9DEu, 0u);
                    _nvDrsSetSetting = ResolveNvDelegate<NvSetSettingFn>(0x8A2CF5F5u, 0x577DD202u);
                    _nvDrsGetSetting = ResolveNvDelegate<NvGetSettingFn>(0xEA99498Du, 0x73BF8338u);
                    _nvDrsDeleteProfileSetting = ResolveNvDelegate<NvProfileSettingIdFn>(0xD20D29DFu, 0xE4A26362u);
                    _nvDrsRestoreProfileDefaultSetting = ResolveNvDelegate<NvProfileSettingIdFn>(0x7DD5B261u, 0x53F0381Eu);

                    _nvInitialized =
                        _nvDrsCreateSession != null &&
                        _nvDrsDestroySession != null &&
                        _nvDrsLoadSettings != null &&
                        _nvDrsSaveSettings != null &&
                        _nvDrsFindApplicationByName != null &&
                        _nvDrsSetSetting != null &&
                        _nvDrsGetSetting != null &&
                        _nvDrsDeleteProfileSetting != null;
                    return _nvInitialized;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static NVDRS_SETTING CreateNvSetting()
        {
            var s = new NVDRS_SETTING();
            s.version = NVDRS_SETTING_VER;
            s.settingName = "";
            s.settingType = NVDRS_DWORD_TYPE;
            s.settingLocation = NVDRS_CURRENT_PROFILE_LOCATION;
            s.predefinedValue = new NVDRS_SETTING_UNION { rawData = new byte[4100] };
            s.currentValue = new NVDRS_SETTING_UNION { rawData = new byte[4100] };
            return s;
        }

        private static NVDRS_APPLICATION_V4 CreateNvApplication(string appName, string friendlyName)
        {
            var app = new NVDRS_APPLICATION_V4();
            app.version = NVDRS_APPLICATION_VER_V4;
            app.appName = appName ?? "";
            app.userFriendlyName = friendlyName ?? "";
            app.launcher = "";
            app.fileInFolder = "";
            app.commandLine = "";
            return app;
        }

        /// <summary>
        /// Read-only live probe of NVIDIA DRS session & RobloxPlayerBeta.exe profile (never writes to DRS).
        /// </summary>
        internal static bool TryProbeNvidiaRobloxProfileReadOnly(out bool profileFound, out string detail)
        {
            profileFound = false;
            detail = null;
            if (!EnsureNvidiaInitialized())
            {
                detail = "NVIDIA NVAPI not available.";
                return false;
            }

            lock (NvLock)
            {
                IntPtr hSession = IntPtr.Zero;
                try
                {
                    int st = _nvDrsCreateSession(ref hSession);
                    if (st != NVAPI_OK || hSession == IntPtr.Zero)
                    {
                        detail = "DRS_CreateSession failed (" + st + ").";
                        return false;
                    }

                    st = _nvDrsLoadSettings(hSession);
                    if (st != NVAPI_OK)
                    {
                        detail = "DRS_LoadSettings failed (" + st + ").";
                        return false;
                    }

                    IntPtr hProfile = IntPtr.Zero;
                    var app = CreateNvApplication(RobloxExeName, "");
                    int findStatus = _nvDrsFindApplicationByName(hSession, new StringBuilder(RobloxExeName, NVAPI_UNICODE_STRING_MAX), ref hProfile, ref app);
                    if (findStatus == NVAPI_OK && hProfile != IntPtr.Zero)
                    {
                        profileFound = true;
                        var setting = CreateNvSetting();
                        uint x = 0;
                        int getSt = _nvDrsGetSetting(hSession, hProfile, NvidiaPreferredPStateId, ref setting, ref x);
                        detail = getSt == NVAPI_OK
                            ? "Roblox profile found (PState=0x" + setting.currentValue.DwordValue.ToString("X", CultureInfo.InvariantCulture) + ")."
                            : "Roblox profile found (PState default/unset, status=" + getSt + ").";
                        return true;
                    }

                    if (findStatus == NVAPI_EXECUTABLE_NOT_FOUND || findStatus == NVAPI_PROFILE_NOT_FOUND)
                    {
                        detail = "No existing Roblox profile in NVIDIA DRS (would create '" + CustomNvidiaProfileName + "').";
                        return true;
                    }

                    detail = "DRS_FindApplicationByName returned " + findStatus + ".";
                    return false;
                }
                catch (Exception ex)
                {
                    detail = ex.Message;
                    return false;
                }
                finally
                {
                    if (hSession != IntPtr.Zero)
                    {
                        try { _nvDrsDestroySession(hSession); } catch { }
                    }
                }
            }
        }

        public static bool ApplyNvidiaRobloxBoost(bool enable, out string detail, out bool needsAdmin)
        {
            detail = null;
            needsAdmin = false;

            if (!EnsureNvidiaInitialized())
            {
                detail = "NVIDIA driver API (nvapi64.dll) not available.";
                return false;
            }

            lock (NvLock)
            {
                IntPtr hSession = IntPtr.Zero;
                try
                {
                    int st = _nvDrsCreateSession(ref hSession);
                    if (st != NVAPI_OK || hSession == IntPtr.Zero)
                    {
                        detail = "NVIDIA DRS_CreateSession failed (" + st + ").";
                        return false;
                    }

                    st = _nvDrsLoadSettings(hSession);
                    if (st != NVAPI_OK)
                    {
                        detail = "NVIDIA DRS_LoadSettings failed (" + st + ").";
                        return false;
                    }

                    if (enable)
                        return EnableNvidiaBoostLocked(hSession, out detail, out needsAdmin);
                    else
                        return RestoreNvidiaBoostLocked(hSession, out detail, out needsAdmin);
                }
                catch (Exception ex)
                {
                    detail = "NVIDIA DRS error: " + ex.Message;
                    return false;
                }
                finally
                {
                    if (hSession != IntPtr.Zero)
                    {
                        try { _nvDrsDestroySession(hSession); } catch { }
                    }
                }
            }
        }

        private static IntPtr FindRobloxProfileLocked(IntPtr hSession, bool createIfMissing, out string error)
        {
            error = null;
            IntPtr hProfile = IntPtr.Zero;
            var app = CreateNvApplication(RobloxExeName, "");
            int st = _nvDrsFindApplicationByName(
                hSession,
                new StringBuilder(RobloxExeName, NVAPI_UNICODE_STRING_MAX),
                ref hProfile,
                ref app);
            if (st == NVAPI_OK && hProfile != IntPtr.Zero)
                return hProfile;

            if (_nvDrsFindProfileByName != null)
            {
                st = _nvDrsFindProfileByName(
                    hSession,
                    new StringBuilder(CustomNvidiaProfileName, NVAPI_UNICODE_STRING_MAX),
                    ref hProfile);
                if (st == NVAPI_OK && hProfile != IntPtr.Zero)
                {
                    if (createIfMissing && _nvDrsCreateApplication != null)
                    {
                        var attachApp = CreateNvApplication(RobloxExeName, "Roblox Player");
                        _nvDrsCreateApplication(hSession, hProfile, ref attachApp);
                    }
                    return hProfile;
                }
            }

            if (!createIfMissing) return IntPtr.Zero;

            if (_nvDrsCreateProfile == null || _nvDrsCreateApplication == null)
            {
                error = "NVIDIA DRS profile creation API unavailable.";
                return IntPtr.Zero;
            }

            var profileInfo = new NVDRS_PROFILE();
            profileInfo.version = NVDRS_PROFILE_VER;
            profileInfo.profileName = CustomNvidiaProfileName;
            profileInfo.gpuSupport = 1u; // Geforce

            st = _nvDrsCreateProfile(hSession, ref profileInfo, ref hProfile);
            if (st != NVAPI_OK || hProfile == IntPtr.Zero)
            {
                error = "NVIDIA DRS_CreateProfile failed (" + st + ").";
                return IntPtr.Zero;
            }

            var newApp = CreateNvApplication(RobloxExeName, "Roblox Player");
            st = _nvDrsCreateApplication(hSession, hProfile, ref newApp);
            if (st != NVAPI_OK)
            {
                error = "NVIDIA DRS_CreateApplication failed (" + st + ").";
                return IntPtr.Zero;
            }

            return hProfile;
        }

        private static bool EnableNvidiaBoostLocked(IntPtr hSession, out string detail, out bool needsAdmin)
        {
            detail = null;
            needsAdmin = false;

            string findErr;
            IntPtr hProfile = FindRobloxProfileLocked(hSession, true, out findErr);
            if (hProfile == IntPtr.Zero)
            {
                detail = findErr ?? "Could not locate or create NVIDIA profile for RobloxPlayerBeta.exe.";
                return false;
            }

            string existingBackup = ReadNvidiaBackupString();
            bool wroteNewBackup = false;
            if (string.IsNullOrEmpty(existingBackup))
            {
                var snapshots = new List<NvidiaSettingSnapshot>();
                for (int i = 0; i < NvidiaBoostTargets.Length; i++)
                {
                    uint id = NvidiaBoostTargets[i].SettingId;
                    var cur = CreateNvSetting();
                    uint x = 0;
                    int getSt = _nvDrsGetSetting(hSession, hProfile, id, ref cur, ref x);
                    if (getSt == NVAPI_OK)
                    {
                        char origin = ClassifyNvidiaSettingOrigin(cur.settingLocation, cur.isCurrentPredefined, cur.isPredefinedValid);
                        snapshots.Add(new NvidiaSettingSnapshot
                        {
                            SettingId = id,
                            Origin = origin,
                            Value = cur.currentValue.DwordValue
                        });
                    }
                    else
                    {
                        snapshots.Add(new NvidiaSettingSnapshot
                        {
                            SettingId = id,
                            Origin = 'N',
                            Value = 0u
                        });
                    }
                }
                SaveNvidiaBackupString(SerializeNvidiaSnapshot(snapshots));
                wroteNewBackup = true;
            }

            for (int i = 0; i < NvidiaBoostTargets.Length; i++)
            {
                var target = NvidiaBoostTargets[i];
                var setting = CreateNvSetting();
                setting.settingId = target.SettingId;
                setting.settingType = NVDRS_DWORD_TYPE;
                setting.settingLocation = NVDRS_CURRENT_PROFILE_LOCATION;
                setting.currentValue.DwordValue = target.BoostValue;

                int setSt = _nvDrsSetSetting(hSession, hProfile, ref setting, 0u, 0u);
                if (setSt != NVAPI_OK)
                {
                    if (wroteNewBackup) DeleteNvidiaBackupString();
                    needsAdmin = IsNvAccessDenied(setSt);
                    detail = needsAdmin
                        ? "NVIDIA driver profile requires Run as Admin."
                        : "NVIDIA DRS_SetSetting failed (" + setSt + ").";
                    return false;
                }
            }

            int saveSt = _nvDrsSaveSettings(hSession);
            if (saveSt != NVAPI_OK)
            {
                if (wroteNewBackup) DeleteNvidiaBackupString();
                needsAdmin = IsNvAccessDenied(saveSt);
                detail = needsAdmin
                    ? "Saving NVIDIA driver profile requires Run as Admin."
                    : "NVIDIA DRS_SaveSettings failed (" + saveSt + ").";
                return false;
            }

            _nvidiaBoostActive = true;
            detail = "NVIDIA DRS profile applied for RobloxPlayerBeta.exe (Max Perf · Low Latency · Fast Textures). Applies on next Roblox launch.";
            return true;
        }

        private static bool RestoreNvidiaBoostLocked(IntPtr hSession, out string detail, out bool needsAdmin)
        {
            detail = null;
            needsAdmin = false;

            string rawBackup = ReadNvidiaBackupString();
            if (string.IsNullOrEmpty(rawBackup))
            {
                _nvidiaBoostActive = false;
                detail = "NVIDIA DRS profile already at user default.";
                return true;
            }

            var snapshots = DeserializeNvidiaSnapshot(rawBackup);
            string findErr;
            IntPtr hProfile = FindRobloxProfileLocked(hSession, false, out findErr);
            if (hProfile == IntPtr.Zero)
            {
                DeleteNvidiaBackupString();
                _nvidiaBoostActive = false;
                detail = "NVIDIA Roblox profile not present; cleared saved backup.";
                return true;
            }

            for (int i = 0; i < snapshots.Count; i++)
            {
                var snap = snapshots[i];
                uint expectedBoost = GetBoostValueForSetting(snap.SettingId);

                // Do not overwrite if user manually changed this setting in NVIDIA Control Panel.
                var cur = CreateNvSetting();
                uint x = 0;
                int curSt = _nvDrsGetSetting(hSession, hProfile, snap.SettingId, ref cur, ref x);
                if (curSt == NVAPI_OK && expectedBoost != 0 && cur.currentValue.DwordValue != expectedBoost)
                    continue;

                if (snap.Origin == 'U')
                {
                    var restore = CreateNvSetting();
                    restore.settingId = snap.SettingId;
                    restore.settingType = NVDRS_DWORD_TYPE;
                    restore.settingLocation = NVDRS_CURRENT_PROFILE_LOCATION;
                    restore.currentValue.DwordValue = snap.Value;
                    _nvDrsSetSetting(hSession, hProfile, ref restore, 0u, 0u);
                }
                else if (snap.Origin == 'P' && _nvDrsRestoreProfileDefaultSetting != null)
                {
                    int rSt = _nvDrsRestoreProfileDefaultSetting(hSession, hProfile, snap.SettingId);
                    if (rSt != NVAPI_OK)
                        _nvDrsDeleteProfileSetting(hSession, hProfile, snap.SettingId);
                }
                else
                {
                    _nvDrsDeleteProfileSetting(hSession, hProfile, snap.SettingId);
                }
            }

            int saveSt = _nvDrsSaveSettings(hSession);
            if (saveSt != NVAPI_OK)
            {
                needsAdmin = IsNvAccessDenied(saveSt);
                detail = needsAdmin
                    ? "Restoring NVIDIA driver profile requires Run as Admin."
                    : "NVIDIA DRS_SaveSettings failed during restore (" + saveSt + ").";
                return false;
            }

            DeleteNvidiaBackupString();
            _nvidiaBoostActive = false;
            detail = "NVIDIA DRS Roblox profile restored to previous settings.";
            return true;
        }

        internal static char ClassifyNvidiaSettingOrigin(int settingLocation, uint isCurrentPredefined, uint isPredefinedValid)
        {
            if (settingLocation != NVDRS_CURRENT_PROFILE_LOCATION)
                return 'N'; // Inherited from Global/Base profile; deleting current-profile override restores inheritance.
            if (isCurrentPredefined == 0)
                return 'U';
            return isPredefinedValid != 0 ? 'P' : 'N';
        }

        private static uint GetBoostValueForSetting(uint settingId)
        {
            for (int i = 0; i < NvidiaBoostTargets.Length; i++)
            {
                if (NvidiaBoostTargets[i].SettingId == settingId)
                    return NvidiaBoostTargets[i].BoostValue;
            }
            return 0u;
        }

        internal static string SerializeNvidiaSnapshot(IList<NvidiaSettingSnapshot> entries)
        {
            if (entries == null || entries.Count == 0) return "";
            var sb = new StringBuilder("v1");
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                sb.Append(';');
                sb.Append(e.SettingId.ToString("X8", CultureInfo.InvariantCulture));
                sb.Append(':');
                sb.Append(e.Origin);
                sb.Append(':');
                sb.Append(e.Value.ToString("X", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        internal static List<NvidiaSettingSnapshot> DeserializeNvidiaSnapshot(string raw)
        {
            var list = new List<NvidiaSettingSnapshot>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            string[] parts = raw.Split(';');
            int start = (parts.Length > 0 && parts[0] == "v1") ? 1 : 0;
            for (int i = start; i < parts.Length; i++)
            {
                string[] f = parts[i].Split(':');
                if (f.Length != 3 || f[0].Length != 8 || f[1].Length != 1) continue;
                uint id, val;
                if (!uint.TryParse(f[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id)) continue;
                if (!uint.TryParse(f[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val)) continue;
                char origin = f[1][0];
                if (origin != 'U' && origin != 'P' && origin != 'N') continue;
                list.Add(new NvidiaSettingSnapshot { SettingId = id, Origin = origin, Value = val });
            }
            return list;
        }

        private static string ReadNvidiaBackupString()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RoMultiRegPath))
                {
                    return key != null ? (key.GetValue(NvidiaBackupRegValue) as string) : null;
                }
            }
            catch { return null; }
        }

        private static void SaveNvidiaBackupString(string value)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RoMultiRegPath))
                {
                    if (key != null) key.SetValue(NvidiaBackupRegValue, value ?? "", RegistryValueKind.String);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        private static void DeleteNvidiaBackupString()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RoMultiRegPath, writable: true))
                {
                    if (key != null) key.DeleteValue(NvidiaBackupRegValue, throwOnMissingValue: false);
                }
            }
            catch { }
        }

        // --- AMD ADLX Implementation (Anti-Lag + Radeon Boost, Zero Overclocking) ---

        internal static bool IsAdlxSuccess(int result)
        {
            return result == 0 || result == 1 || result == 2; // ADLX_OK, ADLX_ALREADY_ENABLED, ADLX_ALREADY_INITIALIZED
        }

        private static bool ProbeAmdAdlxAvailable()
        {
            IntPtr hMod = IntPtr.Zero;
            try
            {
                hMod = NativeMethods.LoadLibrary("amdadlx64.dll");
                if (hMod == IntPtr.Zero) return false;
                bool hasVer = NativeMethods.GetProcAddress(hMod, "ADLXQueryFullVersion") != IntPtr.Zero;
                bool hasInit = NativeMethods.GetProcAddress(hMod, "ADLXInitialize2") != IntPtr.Zero ||
                               NativeMethods.GetProcAddress(hMod, "ADLXInitialize") != IntPtr.Zero;
                bool hasTerm = NativeMethods.GetProcAddress(hMod, "ADLXTerminate") != IntPtr.Zero;
                return hasVer && hasInit && hasTerm;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hMod != IntPtr.Zero)
                {
                    try { NativeMethods.FreeLibrary(hMod); } catch { }
                }
            }
        }

        private static T GetVtblSlot<T>(IntPtr pObj, int slotIndex) where T : class
        {
            IntPtr pVtbl = Marshal.ReadIntPtr(pObj);
            IntPtr fnPtr = Marshal.ReadIntPtr(pVtbl, slotIndex * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(T)) as T;
        }

        private static void ReleaseAdlxInterface(ref IntPtr pObj)
        {
            if (pObj == IntPtr.Zero) return;
            try
            {
                var rel = GetVtblSlot<AdlxReleaseFn>(pObj, 1); // IADLXInterface::Release = slot 1
                if (rel != null) rel(pObj);
            }
            catch { }
            finally { pObj = IntPtr.Zero; }
        }

        private static bool RunAdlxSession(Action<IntPtr, IntPtr, IntPtr> action, out string error)
        {
            error = null;
            IntPtr hMod = IntPtr.Zero;
            AdlxTerminateFn terminateFn = null;
            bool initialized = false;
            IntPtr pSystem = IntPtr.Zero;
            IntPtr pGpuList = IntPtr.Zero;
            IntPtr p3DServices = IntPtr.Zero;

            try
            {
                hMod = NativeMethods.LoadLibrary("amdadlx64.dll");
                if (hMod == IntPtr.Zero)
                {
                    error = "AMD ADLX driver (amdadlx64.dll) not found.";
                    return false;
                }

                IntPtr verPtr = NativeMethods.GetProcAddress(hMod, "ADLXQueryFullVersion");
                IntPtr init2Ptr = NativeMethods.GetProcAddress(hMod, "ADLXInitialize2");
                IntPtr initPtr = NativeMethods.GetProcAddress(hMod, "ADLXInitialize");
                IntPtr termPtr = NativeMethods.GetProcAddress(hMod, "ADLXTerminate");
                if (termPtr == IntPtr.Zero || (init2Ptr == IntPtr.Zero && initPtr == IntPtr.Zero))
                {
                    error = "AMD ADLX exports incomplete.";
                    return false;
                }

                terminateFn = (AdlxTerminateFn)Marshal.GetDelegateForFunctionPointer(termPtr, typeof(AdlxTerminateFn));
                ulong adlxVersion = (1UL << 48); // ADLX 1.0.0.0 fallback
                if (verPtr != IntPtr.Zero)
                {
                    var queryVer = (AdlxQueryFullVersionFn)Marshal.GetDelegateForFunctionPointer(verPtr, typeof(AdlxQueryFullVersionFn));
                    ulong queried;
                    if (IsAdlxSuccess(queryVer(out queried)) && queried != 0)
                        adlxVersion = queried;
                }

                int initRes = -1;
                if (init2Ptr != IntPtr.Zero)
                {
                    var init2 = (AdlxInitialize2Fn)Marshal.GetDelegateForFunctionPointer(init2Ptr, typeof(AdlxInitialize2Fn));
                    IntPtr pAdlMapping;
                    initRes = init2(adlxVersion, out pSystem, out pAdlMapping);
                }
                if ((!IsAdlxSuccess(initRes) || pSystem == IntPtr.Zero) && initPtr != IntPtr.Zero)
                {
                    var init1 = (AdlxInitializeFn)Marshal.GetDelegateForFunctionPointer(initPtr, typeof(AdlxInitializeFn));
                    initRes = init1(adlxVersion, out pSystem);
                }

                if (!IsAdlxSuccess(initRes) || pSystem == IntPtr.Zero)
                {
                    error = "ADLX initialize failed (" + initRes + ").";
                    return false;
                }
                initialized = true;

                // IADLXSystemVtbl: Slot 1 = GetGPUs, Slot 7 = Get3DSettingsServices (no Acquire/Release prefix)
                var getGpus = GetVtblSlot<AdlxGetOutPtrFn>(pSystem, 1);
                var get3D = GetVtblSlot<AdlxGetOutPtrFn>(pSystem, 7);
                if (!IsAdlxSuccess(getGpus(pSystem, out pGpuList)) || pGpuList == IntPtr.Zero)
                {
                    error = "ADLX GetGPUs failed.";
                    return false;
                }
                if (!IsAdlxSuccess(get3D(pSystem, out p3DServices)) || p3DServices == IntPtr.Zero)
                {
                    error = "ADLX Get3DSettingsServices failed.";
                    return false;
                }

                action(pSystem, pGpuList, p3DServices);
                return true;
            }
            catch (Exception ex)
            {
                error = "AMD ADLX error: " + ex.Message;
                return false;
            }
            finally
            {
                ReleaseAdlxInterface(ref p3DServices);
                ReleaseAdlxInterface(ref pGpuList);
                if (initialized && terminateFn != null)
                {
                    try { terminateFn(); } catch { }
                }
                if (hMod != IntPtr.Zero)
                {
                    try { NativeMethods.FreeLibrary(hMod); } catch { }
                }
            }
        }

        public static bool ApplyAmd3DBoost(bool enable, out string guardSnapshot, out string detail)
        {
            guardSnapshot = null;
            detail = null;

            lock (AmdLock)
            {
                if (!enable)
                {
                    if (_savedAmdSnapshots == null || _savedAmdSnapshots.Count == 0)
                    {
                        _amdBoostActive = false;
                        _amdActiveLabel = null;
                        detail = "AMD ADLX boost already inactive.";
                        return true;
                    }

                    string serialized = SerializeAmdSnapshot(_savedAmdSnapshots);
                    bool restored = RestoreAmd3DBoostFromSnapshotInternal(serialized, out detail);
                    if (restored)
                    {
                        _savedAmdSnapshots = null;
                        _amdBoostActive = false;
                        _amdActiveLabel = null;
                    }
                    return restored;
                }

                if (_amdBoostActive && _savedAmdSnapshots != null)
                {
                    guardSnapshot = SerializeAmdSnapshot(_savedAmdSnapshots);
                    detail = null;
                    return true;
                }

                var snapshots = new List<AmdGpu3DSnapshot>();
                bool anyAntiLag = false;
                bool anyBoost = false;

                string sessionErr;
                bool ok = RunAdlxSession((pSystem, pGpuList, p3DServices) =>
                {
                    // IADLXGPUListVtbl: Slot 3 = Size, Slot 11 = At_GPUList
                    var sizeFn = GetVtblSlot<AdlxListSizeFn>(pGpuList, 3);
                    var atFn = GetVtblSlot<AdlxListAtFn>(pGpuList, 11);
                    // IADLX3DSettingsServicesVtbl: Slot 3 = GetAntiLag, Slot 5 = GetBoost
                    var getAntiLag = GetVtblSlot<AdlxGetGpuFeatureFn>(p3DServices, 3);
                    var getBoost = GetVtblSlot<AdlxGetGpuFeatureFn>(p3DServices, 5);

                    uint count = sizeFn(pGpuList);
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr pGpu = IntPtr.Zero;
                        IntPtr pAntiLag = IntPtr.Zero;
                        IntPtr pBoost = IntPtr.Zero;
                        try
                        {
                            if (!IsAdlxSuccess(atFn(pGpuList, i, out pGpu)) || pGpu == IntPtr.Zero)
                                continue;

                            var snap = new AmdGpu3DSnapshot { GpuIndex = (int)i };

                            // 1. Radeon Anti-Lag (IADLX3DAntiLagVtbl: 3=IsSupported, 4=IsEnabled, 5=SetEnabled)
                            if (IsAdlxSuccess(getAntiLag(p3DServices, pGpu, out pAntiLag)) && pAntiLag != IntPtr.Zero)
                            {
                                byte supported, enabledNow;
                                var isSup = GetVtblSlot<AdlxGetBoolFn>(pAntiLag, 3);
                                var isEn = GetVtblSlot<AdlxGetBoolFn>(pAntiLag, 4);
                                var setEn = GetVtblSlot<AdlxSetBoolFn>(pAntiLag, 5);
                                if (IsAdlxSuccess(isSup(pAntiLag, out supported)) && supported != 0 &&
                                    IsAdlxSuccess(isEn(pAntiLag, out enabledNow)))
                                {
                                    if (enabledNow != 0)
                                    {
                                        anyAntiLag = true;
                                    }
                                    else if (IsAdlxSuccess(setEn(pAntiLag, 1)))
                                    {
                                        snap.AntiLagChanged = true;
                                        snap.OriginalAntiLag = false;
                                        anyAntiLag = true;
                                    }
                                }
                            }

                            // 2. Radeon Boost (IADLX3DBoostVtbl: 3=IsSupported, 4=IsEnabled, 7=SetEnabled)
                            if (IsAdlxSuccess(getBoost(p3DServices, pGpu, out pBoost)) && pBoost != IntPtr.Zero)
                            {
                                byte supported, enabledNow;
                                var isSup = GetVtblSlot<AdlxGetBoolFn>(pBoost, 3);
                                var isEn = GetVtblSlot<AdlxGetBoolFn>(pBoost, 4);
                                var setEn = GetVtblSlot<AdlxSetBoolFn>(pBoost, 7);
                                if (IsAdlxSuccess(isSup(pBoost, out supported)) && supported != 0 &&
                                    IsAdlxSuccess(isEn(pBoost, out enabledNow)))
                                {
                                    if (enabledNow != 0)
                                    {
                                        anyBoost = true;
                                    }
                                    else if (IsAdlxSuccess(setEn(pBoost, 1)))
                                    {
                                        snap.BoostChanged = true;
                                        snap.OriginalBoost = false;
                                        anyBoost = true;
                                    }
                                }
                            }

                            if (snap.AntiLagChanged || snap.BoostChanged)
                                snapshots.Add(snap);
                        }
                        finally
                        {
                            ReleaseAdlxInterface(ref pBoost);
                            ReleaseAdlxInterface(ref pAntiLag);
                            ReleaseAdlxInterface(ref pGpu);
                        }
                    }
                }, out sessionErr);

                if (!ok)
                {
                    detail = sessionErr ?? "AMD ADLX failed.";
                    return false;
                }

                _savedAmdSnapshots = snapshots;
                _amdBoostActive = anyAntiLag || anyBoost;
                if (anyAntiLag && anyBoost) _amdActiveLabel = "AMD Anti-Lag + Boost";
                else if (anyAntiLag) _amdActiveLabel = "AMD Anti-Lag";
                else if (anyBoost) _amdActiveLabel = "AMD Radeon Boost";
                else _amdActiveLabel = null;

                guardSnapshot = SerializeAmdSnapshot(snapshots);
                detail = _amdBoostActive
                    ? (_amdActiveLabel + " active via AMD ADLX.")
                    : "AMD GPU does not report Anti-Lag or Radeon Boost support.";
                return _amdBoostActive;
            }
        }

        internal static void ResetAmdTrackingAfterGuardRestore()
        {
            lock (AmdLock)
            {
                _savedAmdSnapshots = null;
                _amdBoostActive = false;
                _amdActiveLabel = null;
            }
        }

        internal static bool RestoreAmd3DBoostFromSnapshot(string snapshot)
        {
            lock (AmdLock)
            {
                string ignored;
                return RestoreAmd3DBoostFromSnapshotInternal(snapshot, out ignored);
            }
        }

        private static bool RestoreAmd3DBoostFromSnapshotInternal(string snapshot, out string detail)
        {
            detail = null;
            var entries = DeserializeAmdSnapshot(snapshot);
            if (entries.Count == 0)
            {
                detail = "No AMD ADLX changes to restore.";
                return true;
            }

            string sessionErr;
            bool ok = RunAdlxSession((pSystem, pGpuList, p3DServices) =>
            {
                var sizeFn = GetVtblSlot<AdlxListSizeFn>(pGpuList, 3);
                var atFn = GetVtblSlot<AdlxListAtFn>(pGpuList, 11);
                var getAntiLag = GetVtblSlot<AdlxGetGpuFeatureFn>(p3DServices, 3);
                var getBoost = GetVtblSlot<AdlxGetGpuFeatureFn>(p3DServices, 5);
                uint count = sizeFn(pGpuList);

                for (int idx = 0; idx < entries.Count; idx++)
                {
                    var snap = entries[idx];
                    if (snap.GpuIndex < 0 || (uint)snap.GpuIndex >= count) continue;

                    IntPtr pGpu = IntPtr.Zero;
                    IntPtr pAntiLag = IntPtr.Zero;
                    IntPtr pBoost = IntPtr.Zero;
                    try
                    {
                        if (!IsAdlxSuccess(atFn(pGpuList, (uint)snap.GpuIndex, out pGpu)) || pGpu == IntPtr.Zero)
                            continue;

                        if (snap.AntiLagChanged &&
                            IsAdlxSuccess(getAntiLag(p3DServices, pGpu, out pAntiLag)) && pAntiLag != IntPtr.Zero)
                        {
                            var setEn = GetVtblSlot<AdlxSetBoolFn>(pAntiLag, 5);
                            setEn(pAntiLag, snap.OriginalAntiLag ? (byte)1 : (byte)0);
                        }

                        if (snap.BoostChanged &&
                            IsAdlxSuccess(getBoost(p3DServices, pGpu, out pBoost)) && pBoost != IntPtr.Zero)
                        {
                            var setEn = GetVtblSlot<AdlxSetBoolFn>(pBoost, 7);
                            setEn(pBoost, snap.OriginalBoost ? (byte)1 : (byte)0);
                        }
                    }
                    finally
                    {
                        ReleaseAdlxInterface(ref pBoost);
                        ReleaseAdlxInterface(ref pAntiLag);
                        ReleaseAdlxInterface(ref pGpu);
                    }
                }
            }, out sessionErr);

            detail = ok ? "AMD ADLX 3D settings restored." : (sessionErr ?? "AMD ADLX restore failed.");
            return ok;
        }

        internal static string SerializeAmdSnapshot(IList<AmdGpu3DSnapshot> items)
        {
            if (items == null || items.Count == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var s = items[i];
                sb.Append(s.GpuIndex.ToString(CultureInfo.InvariantCulture));
                sb.Append(':');
                sb.Append(s.AntiLagChanged ? '1' : '0');
                sb.Append(':');
                sb.Append(s.OriginalAntiLag ? '1' : '0');
                sb.Append(':');
                sb.Append(s.BoostChanged ? '1' : '0');
                sb.Append(':');
                sb.Append(s.OriginalBoost ? '1' : '0');
            }
            return sb.ToString();
        }

        internal static List<AmdGpu3DSnapshot> DeserializeAmdSnapshot(string raw)
        {
            var list = new List<AmdGpu3DSnapshot>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            string[] items = raw.Split(',');
            for (int i = 0; i < items.Length; i++)
            {
                string[] f = items[i].Split(':');
                if (f.Length != 5) continue;
                int gpuIdx;
                if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out gpuIdx) || gpuIdx < 0)
                    continue;
                list.Add(new AmdGpu3DSnapshot
                {
                    GpuIndex = gpuIdx,
                    AntiLagChanged = f[1] == "1",
                    OriginalAntiLag = f[2] == "1",
                    BoostChanged = f[3] == "1",
                    OriginalBoost = f[4] == "1"
                });
            }
            return list;
        }
    }
}
