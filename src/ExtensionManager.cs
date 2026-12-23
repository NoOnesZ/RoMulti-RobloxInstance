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
        Error,
        RunningOnCard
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
        public string CardName { get; set; } // set while it runs on a desktop card instead of here
    }

    // For the copy inside the background desktop: it uses the installed extensions but never changes them.
    public sealed class ExtensionManagerOptions
    {
        public Func<string, string> DataDirFor { get; set; }
        public Func<string, bool> EnabledFor { get; set; }
        public bool ReadOnly { get; set; }
    }

    public sealed class ExtensionManager : IDisposable
    {
        private readonly string _extensionsRoot;
        private readonly Func<InstalledExtensionRecord, string, IRoMultiHost> _hostFactory;
        private readonly Action<string, string> _log;
        private readonly Action<Action> _marshalToUi;
        private readonly List<ManagedExtension> _extensions = new List<ManagedExtension>();
        private readonly object _listLock = new object();
        private readonly HashSet<string> _previouslyLoadedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Assembly> _loadedAssembliesById = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Assembly> _companionAssemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private readonly object _resolveLock = new object();
        private readonly Dictionary<string, string> _cardNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly ExtensionManagerOptions _options;
        private const string ReadOnlyError = "Extensions are installed and removed in the main RoMulti.";
        private volatile string _currentlyLoadingId;
        private bool _disposed;

        public event Action<ManagedExtension> ExtensionFaulted;

        public ExtensionManager(
            string extensionsRoot,
            Func<InstalledExtensionRecord, string, IRoMultiHost> hostFactory,
            Action<string, string> log,
            Action<Action> marshalToUi = null,
            ExtensionManagerOptions options = null)
        {
            _options = options ?? new ExtensionManagerOptions();
            _extensionsRoot = extensionsRoot ?? ExtensionInstaller.GetDefaultExtensionsRoot();
            _hostFactory = hostFactory;
            _log = log ?? ((l, m) => { });
            _marshalToUi = marshalToUi;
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
            get
            {
                return SnapshotExtensions().Any(e =>
                    e.Record != null && e.Record.Enabled &&
                    (e.Status == ExtensionRuntimeStatus.PendingRestart || e.Record.PendingRestart));
            }
        }

        public bool HasActiveBackgroundWork
        {
            get
            {
                foreach (var entry in SnapshotExtensions())
                {
                    IRoMultiExtension inst;
                    lock (_listLock)
                    {
                        if (entry.Status != ExtensionRuntimeStatus.Active || entry.Instance == null) continue;
                        inst = entry.Instance;
                    }
                    try
                    {
                        if (inst.HasActiveBackgroundWork) return true;
                    }
                    catch (Exception ex)
                    {
                        MarkFaulted(entry, "Background check failed: " + ex.Message, fromBackgroundThread: false);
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
                if (_options.EnabledFor != null) rec.Enabled = _options.EnabledFor(rec.Id);
                string cardName;
                bool onCard = _cardNames.TryGetValue(rec.Id, out cardName);
                loaded.Add(new ManagedExtension
                {
                    Record = rec,
                    CardName = cardName,
                    Status = onCard ? ExtensionRuntimeStatus.RunningOnCard : ExtensionRuntimeStatus.Disabled
                });
            }
            lock (_listLock)
            {
                _extensions.Clear();
                _extensions.AddRange(loaded);
            }
            if (clearedRestart && !_options.ReadOnly)
            {
                ExtensionInstaller.SaveRegistry(_extensionsRoot, loaded.Select(e => e.Record).ToList());
            }
        }

        public void InitializeAllEnabled()
        {
            foreach (var entry in SnapshotExtensions())
            {
                if (entry.CardName != null) continue;
                if (entry.Record == null || !entry.Record.Enabled)
                {
                    lock (_listLock) entry.Status = ExtensionRuntimeStatus.Disabled;
                    continue;
                }
                lock (_listLock)
                {
                    if (entry.Status == ExtensionRuntimeStatus.Active || entry.Status == ExtensionRuntimeStatus.PendingRestart)
                        continue;
                }

                LoadAndInitialize(entry);
            }
        }

        public ManagedExtension InstallOrUpdate(StagedExtensionPackage staged, out string error)
        {
            error = null;
            if (_options.ReadOnly)
            {
                error = ReadOnlyError;
                return null;
            }
            if (staged == null || staged.Manifest == null)
            {
                error = "No staged package provided.";
                return null;
            }

            string id = staged.Manifest.Id;
            var existing = Find(id);
            bool wasLoadedInSession;
            lock (_listLock)
            {
                wasLoadedInSession = _previouslyLoadedIds.Contains(id) ||
                    (existing != null && existing.LoadedInCurrentSession);
            }

            if (existing != null)
            {
                DisposeInstanceSafely(existing, fromBackgroundThread: false);
            }

            string commitErr;
            var record = ExtensionInstaller.CommitStagedPackage(_extensionsRoot, staged, wasLoadedInSession, out commitErr);
            if (record == null)
            {
                error = commitErr;
                if (existing != null)
                {
                    lock (_listLock)
                    {
                        existing.Status = existing.Record != null && existing.Record.Enabled
                            ? ExtensionRuntimeStatus.Error
                            : ExtensionRuntimeStatus.Disabled;
                        existing.ErrorMessage = commitErr;
                    }
                }
                return null;
            }

            lock (_listLock)
            {
                if (existing == null)
                {
                    existing = new ManagedExtension { Record = record };
                    _extensions.Add(existing);
                }
                else
                {
                    existing.Record = record;
                    existing.ErrorMessage = null;
                    existing.CachedView = null;
                }
            }

            if (existing.CardName != null)
            {
                lock (_listLock) existing.Status = ExtensionRuntimeStatus.RunningOnCard;
                return existing;
            }

            if (!record.Enabled)
            {
                lock (_listLock)
                {
                    existing.LoadedInCurrentSession = wasLoadedInSession;
                    existing.Status = ExtensionRuntimeStatus.Disabled;
                }
                return existing;
            }

            if (wasLoadedInSession)
            {
                lock (_listLock)
                {
                    existing.LoadedInCurrentSession = true;
                    existing.Status = ExtensionRuntimeStatus.PendingRestart;
                }
                _log("INFO", string.Format("Extension '{0}' v{1} staged. Restart RoMulti to activate the new version.", record.Name, record.Version));
                return existing;
            }

            LoadAndInitialize(existing);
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
            if (entry.CardName != null) return true; // only remembered until the card gives it back

            if (!enabled)
            {
                DisposeInstanceSafely(entry, fromBackgroundThread: false);
                lock (_listLock)
                {
                    entry.ErrorMessage = null;
                    entry.Status = ExtensionRuntimeStatus.Disabled;
                }
                return true;
            }

            if (entry.Record.PendingRestart)
            {
                lock (_listLock) entry.Status = ExtensionRuntimeStatus.PendingRestart;
                return true;
            }

            LoadAndInitialize(entry);
            lock (_listLock)
            {
                if (entry.Status == ExtensionRuntimeStatus.Error)
                {
                    error = entry.ErrorMessage;
                    return false;
                }
            }
            return true;
        }

        // An extension that takes the mouse runs in one place only. Null brings the copy of this window back.
        public void SetRunningOnCard(string id, string cardName)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            var entry = Find(id);
            lock (_listLock)
            {
                if (cardName == null) _cardNames.Remove(id);
                else _cardNames[id] = cardName;
                if (entry == null) return;
                if (cardName == null && entry.CardName == null) return;
                entry.CardName = cardName;
                if (cardName != null)
                {
                    entry.ErrorMessage = null;
                    entry.Status = ExtensionRuntimeStatus.RunningOnCard;
                }
            }
            if (cardName != null)
            {
                DisposeInstanceSafely(entry, fromBackgroundThread: false);
                return;
            }
            if (!entry.Record.Enabled)
            {
                lock (_listLock) entry.Status = ExtensionRuntimeStatus.Disabled;
            }
            else if (entry.Record.PendingRestart)
            {
                lock (_listLock) entry.Status = ExtensionRuntimeStatus.PendingRestart;
            }
            else LoadAndInitialize(entry);
        }

        public bool Uninstall(string id, out string error)
        {
            error = null;
            if (_options.ReadOnly)
            {
                error = ReadOnlyError;
                return false;
            }
            var entry = Find(id);
            if (entry != null)
            {
                lock (_listLock)
                {
                    if (entry.LoadedInCurrentSession)
                        _previouslyLoadedIds.Add(entry.Record.Id);
                }
                DisposeInstanceSafely(entry, fromBackgroundThread: false);
            }

            if (!ExtensionInstaller.UninstallPackage(_extensionsRoot, id, out error))
            {
                if (entry != null)
                {
                    lock (_listLock)
                    {
                        entry.Status = ExtensionRuntimeStatus.Error;
                        entry.ErrorMessage = "Uninstall failed: " + error;
                    }
                    RaiseFaulted(entry);
                }
                return false;
            }

            if (entry != null)
            {
                lock (_listLock)
                {
                    _loadedAssembliesById.Remove(entry.Record.Id);
                    _extensions.Remove(entry);
                }
            }
            _log("INFO", "Uninstalled extension '" + id + "'.");
            return true;
        }

        public UIElement EnsureViewCreated(string id)
        {
            var entry = Find(id);
            IRoMultiExtension inst;
            lock (_listLock)
            {
                if (entry == null || entry.Status != ExtensionRuntimeStatus.Active || entry.Instance == null)
                    return null;
                if (entry.CachedView != null)
                    return entry.CachedView;
                inst = entry.Instance;
            }

            try
            {
                UIElement view = inst.CreateView();
                lock (_listLock)
                {
                    if (entry.Instance == inst && entry.Status == ExtensionRuntimeStatus.Active)
                        entry.CachedView = view;
                }
                return view;
            }
            catch (Exception ex)
            {
                MarkFaulted(entry, "Failed to build extension UI: " + ex.Message, fromBackgroundThread: false);
                return null;
            }
        }

        public void NotifyActiveSelection(string selectedId)
        {
            foreach (var entry in SnapshotExtensions())
            {
                IRoMultiExtension inst;
                lock (_listLock)
                {
                    if (entry.Status != ExtensionRuntimeStatus.Active || entry.Instance == null) continue;
                    inst = entry.Instance;
                }
                bool isSelected = !string.IsNullOrEmpty(selectedId) &&
                    string.Equals(entry.Record.Id, selectedId, StringComparison.OrdinalIgnoreCase);
                try
                {
                    inst.OnActiveChanged(isSelected);
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Selection callback failed: " + ex.Message, fromBackgroundThread: false);
                }
            }
        }

        public void NotifyInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)
        {
            var safeList = snapshot ?? new List<ExtensionInstanceSnapshot>().AsReadOnly();
            foreach (var entry in SnapshotExtensions())
            {
                IExtensionHostEvents events;
                lock (_listLock)
                {
                    if (entry.Status != ExtensionRuntimeStatus.Active) continue;
                    events = entry.Host as IExtensionHostEvents;
                }
                if (events == null) continue;
                try
                {
                    events.RaiseInstancesUpdated(safeList);
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Instance update failed: " + ex.Message, fromBackgroundThread: false);
                }
            }
        }

        public void NotifyThemeChanged(ExtensionThemePalette palette)
        {
            if (palette == null) return;
            foreach (var entry in SnapshotExtensions())
            {
                IExtensionHostEvents events;
                lock (_listLock)
                {
                    if (entry.Status != ExtensionRuntimeStatus.Active) continue;
                    events = entry.Host as IExtensionHostEvents;
                }
                if (events == null) continue;
                try
                {
                    events.RaiseThemeChanged(palette);
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Theme update failed: " + ex.Message, fromBackgroundThread: false);
                }
            }
        }

        public void NotifyAntiAfkInstanceFocused(int pid, Func<bool> canContinue)
        {
            foreach (var entry in SnapshotExtensions())
            {
                if (canContinue != null && !canContinue()) break;
                IExtensionHostEvents events;
                lock (_listLock)
                {
                    if (entry.Status != ExtensionRuntimeStatus.Active) continue;
                    events = entry.Host as IExtensionHostEvents;
                }
                if (events == null) continue;
                try
                {
                    events.RaiseAntiAfkInstanceFocused(pid, canContinue ?? (() => true));
                }
                catch (Exception ex)
                {
                    MarkFaulted(entry, "Anti-AFK focus hook failed: " + ex.Message, fromBackgroundThread: true);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var entry in SnapshotExtensions())
            {
                DisposeInstanceSafely(entry, fromBackgroundThread: false);
            }
            AppDomain.CurrentDomain.AssemblyResolve -= OnAssemblyResolve;
        }

        private void LoadAndInitialize(ManagedExtension entry)
        {
            if (entry == null || entry.Record == null ||
                !ExtensionInstaller.IsValidExtensionId(entry.Record.Id) ||
                !ExtensionInstaller.IsValidEntryAssemblyName(entry.Record.EntryAssembly))
            {
                ForceMarkError(entry, "Invalid extension id or entryAssembly in installed registry.");
                return;
            }

            _currentlyLoadingId = entry.Record.Id;
            try
            {
                string extDir = Path.Combine(_extensionsRoot, entry.Record.Id);
                string appDir = Path.Combine(extDir, "app");
                string dataDir = _options.DataDirFor != null
                    ? _options.DataDirFor(entry.Record.Id)
                    : Path.Combine(extDir, "data");
                Directory.CreateDirectory(dataDir);

                string dllPath = Path.Combine(appDir, entry.Record.EntryAssembly.Trim());
                if (!File.Exists(dllPath))
                {
                    ForceMarkError(entry, "Missing entry assembly: " + entry.Record.EntryAssembly);
                    return;
                }

                Assembly asm;
                lock (_listLock)
                {
                    _loadedAssembliesById.TryGetValue(entry.Record.Id, out asm);
                }
                if (asm == null)
                {
                    // Load outside _listLock to avoid AB-BA deadlock with ResolveAssemblyInternal (_resolveLock -> _listLock).
                    byte[] bytes = File.ReadAllBytes(dllPath);
                    asm = Assembly.Load(bytes);
                }
                lock (_listLock)
                {
                    _loadedAssembliesById[entry.Record.Id] = asm;
                    entry.LoadedInCurrentSession = true;
                    _previouslyLoadedIds.Add(entry.Record.Id);
                }

                Type entryType = asm.GetType(entry.Record.EntryType, throwOnError: false, ignoreCase: false);
                if (entryType == null)
                {
                    ForceMarkError(entry, "Entry type not found: " + entry.Record.EntryType);
                    return;
                }
                if (!typeof(IRoMultiExtension).IsAssignableFrom(entryType))
                {
                    ForceMarkError(entry, "Entry type does not implement IRoMultiExtension.");
                    return;
                }

                var instance = (IRoMultiExtension)Activator.CreateInstance(entryType);
                var host = _hostFactory != null ? _hostFactory(entry.Record, dataDir) : null;
                lock (_listLock)
                {
                    entry.Host = host;
                    entry.Instance = instance;
                }

                instance.Initialize(host);

                lock (_listLock)
                {
                    entry.ErrorMessage = null;
                    entry.Status = ExtensionRuntimeStatus.Active;
                }
                _log("OK", string.Format("Loaded extension '{0}' v{1}.", entry.Record.Name, entry.Record.Version));
            }
            catch (Exception ex)
            {
                Exception root = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                DisposeInstanceSafely(entry, fromBackgroundThread: false);
                ForceMarkError(entry, root.Message);
            }
            finally
            {
                _currentlyLoadingId = null;
            }
        }

        private void ForceMarkError(ManagedExtension entry, string reason)
        {
            if (entry == null) return;
            lock (_listLock)
            {
                entry.ErrorMessage = string.IsNullOrWhiteSpace(reason) ? "Unknown extension error." : reason;
                entry.Status = ExtensionRuntimeStatus.Error;
            }
            string name = entry.Record != null ? entry.Record.Name : "Extension";
            _log("ERR", string.Format("[{0}] {1}", name, entry.ErrorMessage));
            RaiseFaulted(entry);
        }

        private void MarkFaulted(ManagedExtension entry, string reason, bool fromBackgroundThread)
        {
            if (entry == null) return;
            lock (_listLock)
            {
                // Ignore faults arriving after the UI already disabled or uninstalled the extension.
                if (entry.Status != ExtensionRuntimeStatus.Active) return;
                entry.ErrorMessage = string.IsNullOrWhiteSpace(reason) ? "Unknown extension error." : reason;
                entry.Status = ExtensionRuntimeStatus.Error;
            }
            DisposeInstanceSafely(entry, fromBackgroundThread);
            string name = entry.Record != null ? entry.Record.Name : "Extension";
            _log("ERR", string.Format("[{0}] {1}", name, entry.ErrorMessage));
            RaiseFaulted(entry);
        }

        private void RaiseFaulted(ManagedExtension entry)
        {
            var faulted = ExtensionFaulted;
            if (faulted != null)
            {
                try { faulted(entry); } catch { }
            }
        }

        private void DisposeInstanceSafely(ManagedExtension entry, bool fromBackgroundThread)
        {
            if (entry == null) return;
            IRoMultiExtension inst;
            lock (_listLock)
            {
                inst = entry.Instance;
                entry.Instance = null;
                entry.CachedView = null;
                entry.Host = null;
            }
            if (inst == null) return;

            Action disposeAction = () =>
            {
                try { inst.Dispose(); }
                catch (Exception ex)
                {
                    string name = entry.Record != null ? entry.Record.Name : "Extension";
                    _log("WARN", string.Format("[{0}] Dispose warning: {1}", name, ex.Message));
                }
            };

            if (fromBackgroundThread && _marshalToUi != null)
            {
                try { _marshalToUi(disposeAction); return; }
                catch { }
            }
            disposeAction();
        }

        private void SaveAllRecords()
        {
            if (_options.ReadOnly) return;
            try
            {
                ExtensionInstaller.SaveRegistry(_extensionsRoot, SnapshotExtensions().Select(e => e.Record).ToList());
            }
            catch (Exception ex)
            {
                _log("WARN", "Failed to save extensions registry: " + ex.Message);
            }
        }

        internal Assembly ResolveAssemblyForTest(string assemblyName, Assembly requestingAssembly = null)
        {
            return ResolveAssemblyInternal(assemblyName, requestingAssembly);
        }

        private Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            if (args == null) return null;
            return ResolveAssemblyInternal(args.Name, args.RequestingAssembly);
        }

        private Assembly ResolveAssemblyInternal(string rawName, Assembly requestingAssembly)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return null;
            string simpleName;
            try { simpleName = new AssemblyName(rawName).Name; }
            catch { return null; }

            if (string.IsNullOrWhiteSpace(simpleName) ||
                simpleName.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                simpleName.IndexOf('/') >= 0 ||
                simpleName.IndexOf('\\') >= 0)
            {
                return null;
            }

            var hostAsm = Assembly.GetExecutingAssembly();
            string hostSimple = hostAsm.GetName().Name;
            if (string.Equals(simpleName, "RoMulti", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(simpleName, hostSimple, StringComparison.OrdinalIgnoreCase))
            {
                return hostAsm;
            }

            lock (_resolveLock)
            {
                string loadingId = _currentlyLoadingId;
                var candidates = SnapshotExtensions().Where(e =>
                    e.Record != null &&
                    ExtensionInstaller.IsValidExtensionId(e.Record.Id) &&
                    (e.Status == ExtensionRuntimeStatus.Active ||
                     string.Equals(e.Record.Id, loadingId, StringComparison.OrdinalIgnoreCase))).ToList();

                if (requestingAssembly != null)
                {
                    string ownerId = null;
                    lock (_listLock)
                    {
                        foreach (var kv in _loadedAssembliesById)
                        {
                            if (kv.Value == requestingAssembly) { ownerId = kv.Key; break; }
                        }
                    }
                    if (!string.IsNullOrEmpty(ownerId))
                    {
                        var owner = candidates.FirstOrDefault(e => string.Equals(e.Record.Id, ownerId, StringComparison.OrdinalIgnoreCase));
                        if (owner != null)
                        {
                            candidates.Remove(owner);
                            candidates.Insert(0, owner);
                        }
                    }
                }

                foreach (var entry in candidates)
                {
                    string cacheKey = entry.Record.Id + "|" + simpleName;
                    Assembly cached;
                    if (_companionAssemblies.TryGetValue(cacheKey, out cached))
                        return cached;

                    string candidatePath = Path.Combine(_extensionsRoot, entry.Record.Id, "app", simpleName + ".dll");
                    if (!File.Exists(candidatePath)) continue;
                    try
                    {
                        var loaded = Assembly.Load(File.ReadAllBytes(candidatePath));
                        _companionAssemblies[cacheKey] = loaded;
                        lock (_listLock) _previouslyLoadedIds.Add(entry.Record.Id);
                        return loaded;
                    }
                    catch
                    {
                        continue;
                    }
                }
            }
            return null;
        }
    }
}
