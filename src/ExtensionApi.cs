using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace RoMulti.Extensions
{
    public static class ExtensionApi
    {
        public const int CurrentApiVersion = 1;
    }

    public interface IRoMultiExtension : IDisposable
    {
        string Id { get; }
        string DisplayName { get; }
        string Version { get; }
        bool HasActiveBackgroundWork { get; }

        void Initialize(IRoMultiHost host);
        UIElement CreateView();
        void OnActiveChanged(bool isSelectedInUi);
    }

    public sealed class ExtensionInstanceSnapshot
    {
        public int ProcessId { get; set; }
        public IntPtr WindowHandle { get; set; }
        public string Label { get; set; }
        public bool IsMain { get; set; }
        public bool IsAfkSaver { get; set; }
        public bool IsDocked { get; set; }
        public string PlaceId { get; set; }
        public bool IsDisconnected { get; set; }
        public DateTime StartTimeUtc { get; set; }
    }

    public sealed class ExtensionThemePalette
    {
        public bool IsDark { get; set; }
        public SolidColorBrush BgCanvas { get; set; }
        public SolidColorBrush BgSurface { get; set; }
        public SolidColorBrush BgElevated { get; set; }
        public SolidColorBrush BgHover { get; set; }
        public SolidColorBrush BorderSubtle { get; set; }
        public SolidColorBrush TextPrimary { get; set; }
        public SolidColorBrush TextSecondary { get; set; }
        public SolidColorBrush AccentBlue { get; set; }
        public SolidColorBrush AccentBlueBg { get; set; }
        public SolidColorBrush TealAccent { get; set; }
        public SolidColorBrush TealBg { get; set; }
        public SolidColorBrush StatusGreen { get; set; }
        public SolidColorBrush StatusGreenBg { get; set; }
        public SolidColorBrush StatusAmber { get; set; }
        public SolidColorBrush StatusAmberBg { get; set; }
        public SolidColorBrush StatusRed { get; set; }
        public SolidColorBrush StatusRedBg { get; set; }
    }

    public interface IRoMultiHost
    {
        int ApiVersion { get; }
        string HostVersion { get; }
        string ExtensionDataDir { get; }
        ExtensionThemePalette CurrentTheme { get; }

        IReadOnlyList<ExtensionInstanceSnapshot> GetInstances();
        bool TryAcquireFocusLock(string ownerId, string reason, out IDisposable lease);
        bool TryBorrowInstanceFocus(int processId, string reason, int minIdleMs, Func<Func<bool>, bool> onFocused);
        bool IsUserPhysicallyActive(int minIdleMs);
        bool FocusInstanceWindow(int processId);
        string GetSharedDiscordWebhookUrl();
        void Log(string level, string message);
        void ShowNotification(string title, string message, bool isWarning);

        event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesUpdated;
        event Action<ExtensionThemePalette> ThemeChanged;
        event Action<int, Func<bool>> AntiAfkInstanceFocused;
    }

    public sealed class ExtensionManifest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public int ApiVersion { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string EntryAssembly { get; set; }
        public string EntryType { get; set; }
        public string RepoUrl { get; set; }
    }

    public sealed class InstalledExtensionRecord
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string EntryAssembly { get; set; }
        public string EntryType { get; set; }
        public string RepoUrl { get; set; }
        public string SourceUrl { get; set; }
        public bool Enabled { get; set; }
        public bool PendingRestart { get; set; }
        public string InstalledUtc { get; set; }
    }
}
