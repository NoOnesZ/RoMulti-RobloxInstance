using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RoMulti.Extensions;

namespace RoMulti
{
    public sealed class ExtensionFocusLock
    {
        private int _held;
        private volatile string _ownerId;

        public bool IsLocked
        {
            get { return Volatile.Read(ref _held) != 0; }
        }

        public string CurrentOwner { get { return _ownerId; } }

        public bool TryAcquire(string ownerId, string reason, out IDisposable lease)
        {
            lease = null;
            if (Interlocked.CompareExchange(ref _held, 1, 0) != 0)
                return false;
            _ownerId = ownerId ?? "unknown";
            lease = new FocusLease(this);
            return true;
        }

        private void Release()
        {
            _ownerId = null;
            Volatile.Write(ref _held, 0);
        }

        private sealed class FocusLease : IDisposable
        {
            private ExtensionFocusLock _owner;

            public FocusLease(ExtensionFocusLock owner)
            {
                _owner = owner;
            }

            public void Dispose()
            {
                var owner = Interlocked.Exchange(ref _owner, null);
                if (owner != null) owner.Release();
            }
        }
    }

    public sealed class ExtensionHostContext : IRoMultiHost, IExtensionHostEvents
    {
        private readonly string _extensionId;
        private readonly string _extensionName;
        private readonly string _dataDir;
        private readonly ExtensionFocusLock _focusLock;
        private readonly Func<IReadOnlyList<ExtensionInstanceSnapshot>> _getInstances;
        private readonly Func<ExtensionThemePalette> _getTheme;
        private readonly Func<string> _getSharedWebhook;
        private readonly Func<int, bool> _focusInstance;
        private readonly Action<string, string> _log;
        private readonly Action<string, string, bool> _notify;
        private readonly CancellationToken _shutdownToken;

        public ExtensionHostContext(
            string extensionId,
            string extensionName,
            string dataDir,
            ExtensionFocusLock focusLock,
            Func<IReadOnlyList<ExtensionInstanceSnapshot>> getInstances,
            Func<ExtensionThemePalette> getTheme,
            Func<string> getSharedWebhook,
            Func<int, bool> focusInstance,
            Action<string, string> log,
            Action<string, string, bool> notify,
            CancellationToken shutdownToken = default(CancellationToken))
        {
            _extensionId = extensionId ?? "extension";
            _extensionName = string.IsNullOrWhiteSpace(extensionName) ? _extensionId : extensionName;
            _dataDir = dataDir ?? "";
            _focusLock = focusLock ?? new ExtensionFocusLock();
            _getInstances = getInstances ?? (() => new List<ExtensionInstanceSnapshot>().AsReadOnly());
            _getTheme = getTheme ?? (() => new ExtensionThemePalette { IsDark = true });
            _getSharedWebhook = getSharedWebhook ?? (() => "");
            _focusInstance = focusInstance ?? (pid => false);
            _log = log ?? ((l, m) => { });
            _notify = notify ?? ((t, m, w) => { });
            _shutdownToken = shutdownToken;
        }

        public int ApiVersion { get { return ExtensionApi.CurrentApiVersion; } }
        public string HostVersion { get { return Program.Version; } }
        public string ExtensionDataDir { get { return _dataDir; } }
        public ExtensionThemePalette CurrentTheme { get { return _getTheme(); } }

        public event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesUpdated;
        public event Action<ExtensionThemePalette> ThemeChanged;
        public event Action<int, Func<bool>> AntiAfkInstanceFocused;

        public IReadOnlyList<ExtensionInstanceSnapshot> GetInstances()
        {
            return _getInstances() ?? new List<ExtensionInstanceSnapshot>().AsReadOnly();
        }

        public bool TryAcquireFocusLock(string ownerId, string reason, out IDisposable lease)
        {
            string tag = string.IsNullOrWhiteSpace(ownerId) ? _extensionId : ownerId;
            return _focusLock.TryAcquire(tag, reason, out lease);
        }

        public bool TryBorrowInstanceFocus(int processId, string reason, int minIdleMs, Func<Func<bool>, bool> onFocused)
        {
            if (processId <= 0 || onFocused == null || _shutdownToken.IsCancellationRequested) return false;
            var instances = GetInstances();
            var target = instances.FirstOrDefault(x => x != null && x.ProcessId == processId);
            if (target == null || target.IsDocked || target.IsDisconnected || target.WindowHandle == IntPtr.Zero)
                return false;

            IDisposable lease;
            if (!_focusLock.TryAcquire(_extensionId, reason ?? "extension focus borrow", out lease))
                return false;

            try
            {
                return AntiAfkKeeper.BorrowWindowFocus(
                    target.WindowHandle,
                    target.ProcessId,
                    minIdleMs,
                    onFocused,
                    _shutdownToken,
                    ex => Log("WARN", "Focus borrow callback error: " + ex.Message));
            }
            finally
            {
                lease.Dispose();
            }
        }

        public bool IsUserPhysicallyActive(int minIdleMs)
        {
            return AntiAfkKeeper.IsUserActivelyHoldingInput(minIdleMs);
        }

        public bool FocusInstanceWindow(int processId)
        {
            return _focusInstance(processId);
        }

        public string GetSharedDiscordWebhookUrl()
        {
            return _getSharedWebhook() ?? "";
        }

        public void Log(string level, string message)
        {
            string safeLevel = string.IsNullOrWhiteSpace(level) ? "INFO" : level;
            _log(safeLevel, "[" + _extensionName + "] " + (message ?? ""));
        }

        public void ShowNotification(string title, string message, bool isWarning)
        {
            _notify(string.IsNullOrWhiteSpace(title) ? _extensionName : title, message ?? "", isWarning);
        }

        void IExtensionHostEvents.RaiseInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)
        {
            var handler = InstancesUpdated;
            if (handler != null) handler(snapshot);
        }

        void IExtensionHostEvents.RaiseThemeChanged(ExtensionThemePalette palette)
        {
            var handler = ThemeChanged;
            if (handler != null) handler(palette);
        }

        void IExtensionHostEvents.RaiseAntiAfkInstanceFocused(int pid, Func<bool> canContinue)
        {
            var handler = AntiAfkInstanceFocused;
            if (handler != null) handler(pid, canContinue);
        }
    }
}
