using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace RoMulti
{
    public enum SingletonState
    {
        Unlocked,
        Locked,
        AccessDenied
    }

    public enum InstanceRole
    {
        Main,
        AfkSaver
    }

    internal sealed class AfkWindowSize
    {
        public static readonly AfkWindowSize[] Options =
        {
            new AfkWindowSize("Standard", 520, 320),
            new AfkWindowSize("Small", 400, 250),
            new AfkWindowSize("Mini", 320, 200)
        };

        public string Name { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }

        private AfkWindowSize(string name, int width, int height)
        {
            Name = name;
            Width = width;
            Height = height;
        }

        public override string ToString()
        {
            return string.Format("{0} ({1} × {2})", Name, Width, Height);
        }
    }

    public sealed class RobloxWindowInfo
    {
        public IntPtr Handle { get; set; }
        public string Title { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool IsMinimized { get; set; }
        public bool IsMaximized { get; set; }
        public bool IsCloaked { get; set; }

        public string DisplaySize
        {
            get
            {
                if (IsMinimized) return "Minimized";
                if (Width <= 0 || Height <= 0) return "Size unavailable";
                return string.Format("{0} × {1}", Width, Height);
            }
        }
    }

    public enum TileLayout
    {
        AutoGrid,
        SideBySide,
        MainAndAfkStrip,
        AfkToSecondMonitor
    }

    public sealed class AfkApplyResult
    {
        public InstanceRole Role { get; set; }
        public bool RamTrimmed { get; set; }
        public double BeforeWorkingSetMB { get; set; }
        public double AfterWorkingSetMB { get; set; }
        public bool CpuCapRequested { get; set; }
        public bool CpuCapApplied { get; set; }
        public bool AffinityApplied { get; set; }
        public bool EfficiencyApplied { get; set; }
        public bool AudioMuteUpdated { get; set; }
        public List<string> Warnings { get; set; }

        public AfkApplyResult()
        {
            Warnings = new List<string>();
        }
    }

    public sealed class RobloxHandleInfo
    {
        public int ProcessId { get; set; }
        public ulong HandleValue { get; set; }
        public string HandleHex { get { return "0x" + HandleValue.ToString("X"); } }
        public string TypeName { get; set; }
        public string FullObjectName { get; set; }
        public string ShortName { get; set; }
        public uint GrantedAccess { get; set; }
        public string AccessHex { get { return "0x" + GrantedAccess.ToString("X6"); } }
        public bool IsSingletonEvent { get; set; }
        public bool IsSingletonMutex { get; set; }
        public bool IsPrimaryTarget { get { return IsSingletonEvent || IsSingletonMutex; } }
        public string RoleTag
        {
            get
            {
                if (IsSingletonEvent) return "PRIMARY LOCK";
                if (IsSingletonMutex) return "LEGACY LOCK";
                return "INFO";
            }
        }

        internal bool Matches(RobloxHandleInfo other)
        {
            return ProcessId == other.ProcessId && HandleValue == other.HandleValue &&
                GrantedAccess == other.GrantedAccess && TypeName == other.TypeName &&
                FullObjectName == other.FullObjectName && RoleTag == other.RoleTag;
        }
    }

    public sealed class RobloxInstanceInfo : INotifyPropertyChanged
    {
        private string _lastUptime;
        public event PropertyChangedEventHandler PropertyChanged;
        public int ProcessId { get; set; }
        public int SessionId { get; set; } // Windows session, -1 = unknown
        public string Label { get; set; }
        public InstanceRole Role { get; set; }
        public bool IsAudioMuted { get; set; }
        public bool IsEcoMode { get; set; }
        public InstanceAntiAfkMode AntiAfkModeOverride { get; set; }
        public string AntiAfkDisplay
        {
            get
            {
                switch (AntiAfkModeOverride)
                {
                    case InstanceAntiAfkMode.ClickOnly: return "Click Only";
                    case InstanceAntiAfkMode.Movement: return "Movement";
                    case InstanceAntiAfkMode.Off: return "Off";
                    default: return "Default";
                }
            }
        }
        public string ProfileDisplay { get; set; }
        public string ProfileDetail { get; set; }
        public string PlaceId { get; set; }
        public bool IsDisconnected { get; set; }
        public string DisconnectReason { get; set; }
        public string WindowTitle { get; set; }
        public IntPtr WindowHandle { get; set; }
        public List<RobloxWindowInfo> Windows { get; private set; }
        public double MemoryMB { get; set; }
        public double CpuPercent { get; set; }
        public DateTime StartTime { get; set; }
        public SingletonState State { get; set; }
        public List<RobloxHandleInfo> Handles { get; set; }

        public RobloxInstanceInfo()
        {
            Handles = new List<RobloxHandleInfo>();
            Windows = new List<RobloxWindowInfo>();
            Role = InstanceRole.Main;
            SessionId = -1;
        }

        internal void UpdateDisplay(RobloxInstanceInfo next)
        {
            if (Label != next.Label)
            {
                Label = next.Label;
                Notify("Label");
            }

            if (Role != next.Role)
            {
                Role = next.Role;
                Notify("Role");
                Notify("RoleDisplay");
            }

            if (State != next.State)
            {
                State = next.State;
                Notify("State");
                Notify("StateDisplay");
            }

            if (IsAudioMuted != next.IsAudioMuted)
            {
                IsAudioMuted = next.IsAudioMuted;
                Notify("IsAudioMuted");
                Notify("AudioDisplay");
            }

            if (ProfileDisplay != next.ProfileDisplay)
            {
                ProfileDisplay = next.ProfileDisplay;
                Notify("ProfileDisplay");
            }
            ProfileDetail = next.ProfileDetail;
            if (AntiAfkModeOverride != next.AntiAfkModeOverride)
            {
                AntiAfkModeOverride = next.AntiAfkModeOverride;
                Notify("AntiAfkDisplay");
            }

            string memoryText = MemoryDisplay;
            MemoryMB = next.MemoryMB;
            if (memoryText != MemoryDisplay) Notify("MemoryDisplay");

            string cpuText = CpuDisplay;
            CpuPercent = next.CpuPercent;
            if (cpuText != CpuDisplay) Notify("CpuDisplay");

            PlaceId = next.PlaceId;
            IsDisconnected = next.IsDisconnected;
            DisconnectReason = next.DisconnectReason;

            if (WindowHandle != next.WindowHandle || WindowTitle != next.WindowTitle)
            {
                WindowHandle = next.WindowHandle;
                WindowTitle = next.WindowTitle;
                Notify("WindowDisplay");
            }

            Windows = next.Windows;
            Handles = next.Handles;
            IsEcoMode = next.IsEcoMode;
            StartTime = next.StartTime;
            string uptime = UptimeDisplay;
            if (_lastUptime != uptime)
            {
                _lastUptime = uptime;
                Notify("UptimeDisplay");
            }
        }

        private void Notify(string property)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(property));
        }

        public string RoleDisplay
        {
            get { return Role == InstanceRole.AfkSaver ? "AFK SAVER" : "MAIN"; }
        }

        public string AudioDisplay
        {
            get { return IsAudioMuted ? "MUTE" : "ON"; }
        }

        public string MemoryDisplay
        {
            get
            {
                if (MemoryMB >= 1024.0)
                    return (MemoryMB / 1024.0).ToString("0.00") + " GB";
                return MemoryMB.ToString("0") + " MB";
            }
        }

        public string CpuDisplay
        {
            get { return CpuPercent.ToString("0.0") + "%"; }
        }

        public string UptimeDisplay
        {
            get
            {
                if (StartTime == DateTime.MinValue) return "-";
                TimeSpan span = DateTime.Now - StartTime;
                if (span.TotalDays >= 1)
                    return string.Format("{0}d {1}h {2}m", (int)span.TotalDays, span.Hours, span.Minutes);
                if (span.TotalHours >= 1)
                    return string.Format("{0}h {1}m", (int)span.TotalHours, span.Minutes);
                if (span.TotalMinutes >= 1)
                    return string.Format("{0}m {1}s", span.Minutes, span.Seconds);
                return string.Format("{0}s", Math.Max(0, span.Seconds));
            }
        }

        public string StateDisplay
        {
            get
            {
                switch (State)
                {
                    case SingletonState.Unlocked: return "Unlocked";
                    case SingletonState.Locked: return "Locked";
                    case SingletonState.AccessDenied: return "Admin Needed";
                    default: return "Unknown";
                }
            }
        }

        public string WindowDisplay
        {
            get
            {
                if (WindowHandle == IntPtr.Zero) return "(No visible window)";
                return string.IsNullOrWhiteSpace(WindowTitle) ? "(Untitled)" : WindowTitle;
            }
        }

        public int SingletonHandleCount
        {
            get
            {
                int count = 0;
                foreach (var h in Handles)
                {
                    if (h.IsPrimaryTarget) count++;
                }
                return count;
            }
        }
    }

    public sealed class UnlockResult
    {
        public int ClosedCount { get; set; }
        public List<string> ClosedHandleNames { get; set; }
        public string ErrorMessage { get; set; }

        public UnlockResult()
        {
            ClosedHandleNames = new List<string>();
        }
    }
}
