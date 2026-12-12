using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using RoMulti.Extensions;

namespace RoMulti
{
    internal interface IExtensionHostEvents
    {
        void RaiseInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot);
        void RaiseThemeChanged(ExtensionThemePalette palette);
        void RaiseAntiAfkInstanceFocused(int pid, Func<bool> canContinue);
    }

    public enum ExtensionRuntimeStatus
    {
        Disabled,
        Active,
        PendingRestart,
        Error
    }

    public sealed class ManagedExtension
    {
        public InstalledExtensionRecord Record { get; set; }
        public ExtensionRuntimeStatus Status { get; set; }
        public string ErrorMessage { get; set; }
        public IRoMultiExtension Instance { get; set; }
        public IRoMultiHost Host { get; set; }
        public UIElement CachedView { get; set; }
        public bool LoadedInCurrentSession { get; set; }
    }

    public sealed class ExtensionManager : IDisposable
    {
        private readonly string _extensionsRoot;
        private readonly Func<InstalledExtensionRecord, string, IRoMultiHost> _hostFactory;
        private readonly Action<string, string> _log;
        private readonly List<ManagedExtension> _extensions = new List<ManagedExtension>();
        private readonly object _listLock = new object();
        private readonly HashSet<string> _previouslyLoadedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Assembly> _loadedAssembliesById = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Assembly> _companionAssemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private readonly object _resolveLock = new object();
        private bool _disposed;

        public event Action<ManagedExtension> ExtensionFaulted;

        public ExtensionManager(
            string extensionsRoot,
            Func<InstalledExtensionRecord, string, IRoMultiHost> hostFactory,
            Action<string, string> log)
        {
            _extensionsRoot = extensionsRoot ?? ExtensionInstaller.GetDefaultExtensionsRoot();
            _hostFactory = hostFactory;
            _log = log ?? ((l, m) => { });
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private List<ManagedExtension> SnapshotExtensions()
        {
            lock (_listLock)
                return _extensions.ToList();
        }

        public IReadOnlyList<ManagedExtension> Extensions
        {
            get { return SnapshotExtensions().AsReadOnly(); }
        }

        public bool HasAnyPendingRestart
        {
            get { return SnapshotExtensions().Any(e => e.Status == ExtensionRuntimeStatus.PendingRestart || (e.Record != null && e.Record.PendingRestart)); }
        }

        public bool HasActiveBackgroundWork
        {
            get
            {
                foreach (var entry in SnapshotExtensions())
                {
                    if (entry.Status != ExtensionRuntimeStatus.Active || entry.Instance == null) continue;
                    try
                    {
                        if (entry.Instance.HasActiveBackgroundWork) return true;
                    }
                    catch (Exception ex)
                    {
                        MarkFaulted(entry, "Background check failed: " + ex.Message);
                    }
                }
                return false;
            }
        }

        public ManagedExtension Find(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (_listLock)
                return _extensions.FirstOrDefault(e => e.Record != null && string.Equals(e.Record.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public void LoadInstalledRegistry()
        {
            var records = ExtensionInstaller.LoadRegistry(_extensionsRoot);
            bool clearedRestart = false;
            var loaded = new List<ManagedExtension>();
            foreach (var rec in records)
            {
                if (rec == null || string.IsNullOrWhiteSpace(rec.Id)) continue;
                if (rec.PendingRestart)
                {
                    rec.PendingRestart = false;
                    clearedRestart = true;
                }
                loaded.Add(new ManagedExtension
                {
                    Record = rec,
                    Status = ExtensionRuntimeStatus.Disabled
                });
            }
            lock (_listLock)
            {
                _extensions.Clear();
                _extensions.AddRange(loaded);
            }
            if (clearedRestart)
            {
                ExtensionInstaller.SaveRegistry(_extensionsRoot, loaded.Select(e => e.Record).ToList());
            }
        }

        public void InitializeAllEnabled()
        {
            foreach (var entry in SnapshotExtensions())
            {
                if (entry.Record == null || !entry.Record.Enabled)
                {
                    entry.Status = ExtensionRuntimeStatus.Disabled;
                    continue;
                }
                if (entry.Status == ExtensionRuntimeStatus.Active || entry.Status == ExtensionRuntimeStatus.PendingRestart)
                    continue;

                LoadAndInitialize(entry);
            }
        }

        public ManagedExtension InstallOrUpdate(StagedExtensionPackage staged, out string error)
        {
            error = null;
            if (staged == null || staged.Manifest == null)
            {
                error = "No staged package provided.";
                return null;
            }

            string id = staged.Manifest.Id;
            var existing = Find(id);
            bool wasLoadedInSession = _previouslyLoadedIds.Contains(id) ||
                (existing != null && existing.LoadedInCurrentSession);

            if (existing != null)
            {
                DisposeInstanceSafely(existing);
            }

            string commitErr;
            var record = ExtensionInstaller.CommitStagedPackage(_extensionsRoot, staged, wasLoadedInSession, out commitErr);
            if (record == null)
            {
                error = commitErr;
                return null;
            }

            if (existing == null)
            {
                existing = new ManagedExtension { Record = record };
                lock (_listLock) _extensions.Add(existing);
            }
            else
            {
                existing.Record = record;
                existing.ErrorMessage = null;
                existing.CachedView = null;
            }

            if (wasLoadedInSession)
            {
                existing.LoadedInCurrentSession = true;
                existing.Status = ExtensionRuntimeStatus.PendingRestart;
                _log("INFO", string.Format("Extension '{0}' v{1} staged. Restart RoMulti to activate the new version.", record.Name, record.Version));
                return existing;
            }

            if (record.Enabled)
            {
                LoadAndInitialize(existing);
            }
            else
            {
                existing.Status = ExtensionRuntimeStatus.Disabled;
            }

            return existing;
        }

        public bool SetEnabled(string id, bool enabled, out string error)
        {
            error = null;
            var entry = Find(id);
            if (entry == null)
            {
                error = "Extension not found.";
                return false;
            }

            entry.Record.Enabled = enabled;
            SaveAllRecords();

            if (!enabled)
            {
                DisposeInstanceSafely(entry);
                entry.ErrorMessage = null;
                entry.Status = entry.Record.PendingRestart
                    ? ExtensionRuntimeStatus.PendingRestart
                    : ExtensionRuntimeStatus.Disabled;
                return true;
            }

            if (entry.Record.PendingRestart)
            {
                entry.Status = ExtensionRuntimeStatus.PendingRestart;
                return true;
            }

            LoadAndInitialize(entry);
            if (entry.Status == ExtensionRuntimeStatus.Error)
            {
                error = entry.ErrorMessage;
                return false;
            }
            return true;
        }

        public bool Uninstall(string id, out string error)
        {
            error = null;
            var entry = Find(id);
            if (entry != null)
            {
                if (entry.LoadedInCurrentSession)
                    _previouslyLoadedIds.Add(entry.Record.Id);
                DisposeInstanceSafely(entry);
                _loadedAssembliesById.Remove(entry.Record.Id);
            }

            if (!ExtensionInstaller.UninstallPackage(_extensionsRoot, id, out error))
                return false;

            if (entry != null)
            {
                lock (_listLock) _extensions.Remove(entry);
            }
            _log("INFO", "Uninstalled extension '" + id + "'.");
            return true;
        }

        public UIElement EnsureViewCreated(string id)
        {
            var entry = Find(id);
            if (entry == null || entry.Status != ExtensionRuntimeStatus.Active || entry.Instance == null)
                return null;
            if (entry.CachedView != null)
                return entry.CachedView;

            try
            {
                entry.CachedView = entry.Instance.CreateView();
                return entry.CachedView;
            }
            catch (Exception ex)
            {
                MarkFaulted(entry, "Failed to build extension UI: " + ex.Message);
                return null;
            }
        }

        public void NotifyActiveSelection(string selectedId)
        {
            foreach (var entry in SnapshotExtensions())
            {
                if (entry.Status != ExtensionRuntimeStatus.Active || entry.Instance == null) continue;
                bool isSelected = !string.IsNullOrEmpty(selectedId) &&
                    string.Equals(entry.Record.Id, selectedId, StringComparison.OrdinalIgnoreCase);
                try
                {
                    entry.Instance.OnActiveChanged(isSelected);
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Selection callback failed: " + ex.Message);
                }
            }
        }

        public void NotifyInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)
        {
            var safeList = snapshot ?? new List<ExtensionInstanceSnapshot>().AsReadOnly();
            foreach (var entry in SnapshotExtensions())
            {
                if (entry.Status != ExtensionRuntimeStatus.Active) continue;
                var events = entry.Host as IExtensionHostEvents;
                if (events == null) continue;
                try
                {
                    events.RaiseInstancesUpdated(safeList);
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Instance update failed: " + ex.Message);
                }
            }
        }

        public void NotifyThemeChanged(ExtensionThemePalette palette)
        {
            if (palette == null) return;
            foreach (var entry in SnapshotExtensions())
            {
                if (entry.Status != ExtensionRuntimeStatus.Active) continue;
                var events = entry.Host as IExtensionHostEvents;
                if (events == null) continue;
                try
                {
                    events.RaiseThemeChanged(palette);
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Theme update failed: " + ex.Message);
                }
            }
        }

        public void NotifyAntiAfkInstanceFocused(int pid, Func<bool> canContinue)
        {
            foreach (var entry in SnapshotExtensions())
            {
                if (canContinue != null && !canContinue()) break;
                if (entry.Status != ExtensionRuntimeStatus.Active) continue;
                var events = entry.Host as IExtensionHostEvents;
                if (events == null) continue;
                try
                {
                    events.RaiseAntiAfkInstanceFocused(pid, canContinue ?? (() => true));
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Anti-AFK focus hook failed: " + ex.Message);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var entry in SnapshotExtensions())
            {
                DisposeInstanceSafely(entry);
            }
            AppDomain.CurrentDomain.AssemblyResolve -= OnAssemblyResolve;
        }

        private void LoadAndInitialize(ManagedExtension entry)
        {
            try
            {
                string extDir = Path.Combine(_extensionsRoot, entry.Record.Id);
                string appDir = Path.Combine(extDir, "app");
                string dataDir = Path.Combine(extDir, "data");
                Directory.CreateDirectory(dataDir);

                string dllPath = Path.Combine(appDir, entry.Record.EntryAssembly);
                if (!File.Exists(dllPath))
                {
                    MarkFaulted(entry, "Missing entry assembly: " + entry.Record.EntryAssembly);
                    return;
                }

                Assembly asm;
                if (!_loadedAssembliesById.TryGetValue(entry.Record.Id, out asm))
                {
                    byte[] bytes = File.ReadAllBytes(dllPath);
                    asm = Assembly.Load(bytes);
                    _loadedAssembliesById[entry.Record.Id] = asm;
                }

                entry.LoadedInCurrentSession = true;
                _previouslyLoadedIds.Add(entry.Record.Id);

                Type entryType = asm.GetType(entry.Record.EntryType, throwOnError: false, ignoreCase: false);
                if (entryType == null)
                {
                    MarkFaulted(entry, "Entry type not found: " + entry.Record.EntryType);
                    return;
                }
                if (!typeof(IRoMultiExtension).IsAssignableFrom(entryType))
                {
                    MarkFaulted(entry, "Entry type does not implement IRoMultiExtension.");
                    return;
                }

                var instance = (IRoMultiExtension)Activator.CreateInstance(entryType);
                var host = _hostFactory != null ? _hostFactory(entry.Record, dataDir) : null;
                entry.Host = host;
                entry.Instance = instance;

                instance.Initialize(host);

                entry.ErrorMessage = null;
                entry.Status = ExtensionRuntimeStatus.Active;
                _log("OK", string.Format("Loaded extension '{0}' v{1}.", entry.Record.Name, entry.Record.Version));
            }
            catch (Exception ex)
            {
                Exception root = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                DisposeInstanceSafely(entry);
                MarkFaulted(entry, root.Message);
            }
        }

        private void MarkFaulted(ManagedExtension entry, string reason)
        {
            entry.ErrorMessage = string.IsNullOrWhiteSpace(reason) ? "Unknown extension error." : reason;
            entry.Status = ExtensionRuntimeStatus.Error;
            DisposeInstanceSafely(entry);
            string name = entry.Record != null ? entry.Record.Name : "Extension";
            _log("ERR", string.Format("[{0}] {1}", name, entry.ErrorMessage));
            var faulted = ExtensionFaulted;
            if (faulted != null)
            {
                try { faulted(entry); } catch { }
            }
        }

        private void DisposeInstanceSafely(ManagedExtension entry)
        {
            if (entry == null) return;
            var inst = entry.Instance;
            entry.Instance = null;
            entry.CachedView = null;
            entry.Host = null;
            if (inst == null) return;
            try { inst.Dispose(); }
            catch (Exception ex)
            {
                string name = entry.Record != null ? entry.Record.Name : "Extension";
                _log("WARN", string.Format("[{0}] Dispose warning: {1}", name, ex.Message));
            }
        }

        private void SaveAllRecords()
        {
            try
            {
                ExtensionInstaller.SaveRegistry(_extensionsRoot, SnapshotExtensions().Select(e => e.Record).ToList());
            }
            catch (Exception ex)
            {
                _log("WARN", "Failed to save extensions registry: " + ex.Message);
            }
        }

        private Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            if (args == null || string.IsNullOrWhiteSpace(args.Name)) return null;
            string simpleName;
            try { simpleName = new AssemblyName(args.Name).Name; }
            catch { return null; }

            var hostAsm = Assembly.GetExecutingAssembly();
            string hostSimple = hostAsm.GetName().Name;
            if (string.Equals(simpleName, "RoMulti", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(simpleName, hostSimple, StringComparison.OrdinalIgnoreCase))
            {
                return hostAsm;
            }

            lock (_resolveLock)
            {
                Assembly cached;
                if (_companionAssemblies.TryGetValue(simpleName, out cached))
                    return cached;

                foreach (var entry in SnapshotExtensions())
                {
                    if (entry.Record == null || string.IsNullOrWhiteSpace(entry.Record.Id)) continue;
                    string candidate = Path.Combine(_extensionsRoot, entry.Record.Id, "app", simpleName + ".dll");
                    if (File.Exists(candidate))
                    {
                        try
                        {
                            var loaded = Assembly.Load(File.ReadAllBytes(candidate));
                            _companionAssemblies[simpleName] = loaded;
                            return loaded;
                        }
                        catch { return null; }
                    }
                }
            }
            return null;
        }
    }
}
