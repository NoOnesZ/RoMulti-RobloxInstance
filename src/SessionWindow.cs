using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using RoMulti.Extensions;

namespace RoMulti
{
    // The RoMulti copy inside the background desktop: it prepares the desktop, opens Roblox and
    // runs the extensions of one card. It never writes RoMulti's or Roblox's settings.
    internal sealed class SessionWindow : Window
    {
        private const string MutexName = "RoMulti_BackgroundSession"; // one per Windows session
        private static readonly TimeSpan CloseAppsFor = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan CloseDesktopFor = TimeSpan.FromSeconds(120);
        private static readonly TimeSpan ScanEvery = TimeSpan.FromSeconds(3);

        private readonly int _mine = ChildSession.OwnId();
        private readonly int _parentSession;
        private readonly string _dataRoot;
        private readonly string _logFile;
        private readonly ThemePalette _palette = new ThemePalette();
        private readonly ExtensionFocusLock _focusLock = new ExtensionFocusLock();
        private readonly RobloxHandleEngine _engine = new RobloxHandleEngine();
        private readonly ExtensionManager _extensions;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly StackPanel _tabs = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly ContentControl _content = new ContentControl();
        private readonly TextBlock _logLine = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly object _lock = new object();
        private readonly Queue<string> _notices = new Queue<string>();
        private readonly HashSet<string> _ticked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private volatile List<RobloxInstanceInfo> _scan = new List<RobloxInstanceInfo>();
        private volatile bool _inputReady, _desktopGone, _windowInFront, _pulsing, _scanning;
        private DateTime? _lastMacroUtc, _viewLostUtc;
        private DateTime _nextPulseUtc = DateTime.UtcNow.AddMinutes(5), _nextScanUtc;
        private string _gameRequest, _selectedId;
        private bool _dark;
        private PhysicalInputMonitor _input;
        private SessionLinkServer _link;

        // Exit code 2: not in another session than the parent.
        public static int Run(int parentPid, string cardId)
        {
            if (!SessionRules.IsStartedInBackground(parentPid)) return 2;
            bool first;
            using (new Mutex(true, MutexName, out first))
            {
                if (!first) return 0; // the start is repeated when the first one takes long
                int parentSession;
                using (var parent = Process.GetProcessById(parentPid)) parentSession = parent.SessionId;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var window = new SessionWindow(parentSession, Path.Combine(DesktopCardStore.DefaultRoot(), cardId));
                app.DispatcherUnhandledException += (s, e) =>
                {
                    // A message box would stand in front of the game with nobody there to close it.
                    window.Write("ERR", "Unexpected error: " + e.Exception.Message);
                    e.Handled = true;
                };
                window.Begin();
                return app.Run();
            }
        }

        internal SessionWindow(int parentSession, string dataRoot)
        {
            _parentSession = parentSession;
            _dataRoot = dataRoot;
            _logFile = Path.Combine(dataRoot, "session.log");
            _dark = ReadDark();
            _palette.Apply(_dark);
            _palette.RegisterStyles(Resources);
            _extensions = new ExtensionManager(
                ExtensionInstaller.GetDefaultExtensionsRoot(), CreateHost, Write,
                action => Dispatcher.BeginInvoke(action),
                new ExtensionManagerOptions
                {
                    ReadOnly = true,
                    DataDirFor = id => Path.Combine(_dataRoot, id),
                    EnabledFor = id => _ticked.Contains(id)
                });
            _extensions.ExtensionFaulted += _ => Dispatcher.BeginInvoke(new Action(ShowExtensions));

            Title = "RoMulti — Background desktop";
            Width = 1180;
            Height = 680;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = ThemePalette.AppFont;
            FontSize = 13;
            UseLayoutRounding = true;
            Background = _palette.BgCanvas;
            Foreground = _palette.TextPrimary;
            SourceInitialized += (s, e) => NativeMethods.SetTitleBarTheme(Handle, _dark);
            Closing += (s, e) =>
            {
                e.Cancel = true;
                PutAway();
            };
            BuildUi();
        }

        private IntPtr Handle { get { return new WindowInteropHelper(this).Handle; } }

        internal void Begin()
        {
            Directory.CreateDirectory(_dataRoot);
            try { File.WriteAllText(_logFile, ""); }
            catch (IOException) { }
            Write("INFO", "Background desktop opened in session " + _mine + ".");
            new WindowInteropHelper(this).EnsureHandle();
            new Thread(CloseDesktop) { IsBackground = true }.Start();
            new Thread(CloseStartupApps) { IsBackground = true }.Start();
            _input = new PhysicalInputMonitor(OnInput);
            _extensions.LoadInstalledRegistry();
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            _link = new SessionLinkServer(SessionLink.PipeName(_mine), Answer);
        }

        // --- What the main RoMulti asks for (on the link thread) ---

        private SessionStatus Answer(string verb, string argument)
        {
            string error = null;
            if (verb == "roblox") error = OpenRoblox(argument);
            else if (verb == "macro-window") OnUi(ToggleWindow);
            else if (verb == "extensions") OnUi(() => SetExtensions(argument));
            else if (verb != "status") error = "Unknown request: " + verb;

            var status = new SessionStatus
            {
                InputReady = _inputReady,
                DesktopGone = _desktopGone,
                RobloxPid = NewestRobloxPid(),
                MacroWindowVisible = _windowInFront,
                Error = error,
                ExtensionErrors = _extensions.Extensions
                    .Where(x => x.Status == ExtensionRuntimeStatus.Error)
                    .Select(x => x.Record.Name + ": " + x.ErrorMessage).ToArray()
            };
            lock (_lock)
            {
                status.SecondsSinceMacro = SessionRules.SecondsSince(DateTime.UtcNow, _lastMacroUtc);
                // Only for the regular question: other answers are not searched for these.
                if (verb == "status" && argument == SessionLink.Regular)
                {
                    status.Notices = _notices.ToArray();
                    status.GameRequest = _gameRequest;
                    _notices.Clear();
                    _gameRequest = null;
                }
            }
            return status;
        }

        private void OnUi(Action action)
        {
            Dispatcher.Invoke(action, DispatcherPriority.Normal, _shutdown.Token, TimeSpan.FromSeconds(10));
        }

        private void SetExtensions(string list)
        {
            var wanted = new HashSet<string>(
                list.Split(',').Where(ExtensionInstaller.IsValidExtensionId), StringComparer.OrdinalIgnoreCase);
            foreach (string id in wanted.Where(id => _extensions.Find(id) == null)) Write("WARN", "Not installed: " + id);
            foreach (var entry in _extensions.Extensions)
            {
                string id = entry.Record.Id, error;
                if (wanted.Contains(id) == _ticked.Contains(id)) continue;
                if (wanted.Contains(id)) _ticked.Add(id);
                else _ticked.Remove(id);
                _extensions.SetEnabled(id, wanted.Contains(id), out error);
            }
            ShowExtensions();
        }

        // --- Roblox ---

        private Process[] OwnRoblox()
        {
            var own = new List<Process>();
            foreach (Process process in Process.GetProcessesByName(RobloxHandleEngine.TargetProcessName))
            {
                bool mine = false;
                try { mine = process.SessionId == _mine && !process.HasExited; }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                if (mine) own.Add(process);
                else process.Dispose();
            }
            return own.ToArray();
        }

        private int NewestRobloxPid()
        {
            int pid = 0;
            DateTime newest = DateTime.MinValue;
            foreach (Process process in OwnRoblox())
                using (process)
                {
                    try
                    {
                        if (pid != 0 && process.StartTime < newest) continue;
                        newest = process.StartTime;
                        pid = process.Id;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            return pid;
        }

        // The main RoMulti has applied the low graphics preset just before it asks for this.
        private string OpenRoblox(string target)
        {
            string arguments = SessionRules.LaunchArguments(target);
            if (arguments == null) return "This game link cannot be opened in the background desktop.";
            foreach (Process process in OwnRoblox())
                using (process)
                {
                    if (string.IsNullOrEmpty(target)) return null; // already open
                    try
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception ex) { return "The open Roblox could not be closed: " + ex.Message; }
                }

            string exe = RobloxHandleEngine.FindLatestRobloxPlayerExe();
            if (string.IsNullOrEmpty(exe)) return "Roblox is not installed.";
            var start = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            // A controller belongs to the game on the user's own desktop.
            foreach (string name in new[] { "SDL_XINPUT_ENABLED", "SDL_JOYSTICK_HIDAPI", "SDL_JOYSTICK_RAWINPUT", "SDL_JOYSTICK_WGI" })
                start.EnvironmentVariables[name] = "0";
            try
            {
                using (var process = Process.Start(start))
                {
                    LowerPriority(process);
                    Write("INFO", "Roblox started (PID " + process.Id + ").");
                }
                return null;
            }
            catch (Win32Exception ex) { return "Roblox could not be started: " + ex.Message; }
        }

        // The game on the user's own desktop wins when both want the processor.
        private static void LowerPriority(Process process)
        {
            try
            {
                if (process.PriorityClass != ProcessPriorityClass.BelowNormal)
                    process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        private void Scan()
        {
            foreach (Process process in OwnRoblox())
                using (process) LowerPriority(process);
            var others = new List<RobloxInstanceInfo>();
            var own = _engine.ScanRobloxInstances(null, null, false, others);
            RobloxLogWatcher.PollLogsForInstances(RobloxHandleEngine.WithOtherSessions(own, others));
            foreach (var instance in own)
            {
                string place, reason;
                bool disconnected, isNew;
                if (!RobloxLogWatcher.TryGetState(instance.ProcessId, out place, out disconnected, out reason, out isNew)) continue;
                instance.PlaceId = place;
                instance.IsDisconnected = disconnected;
                instance.DisconnectReason = reason;
            }
            _scan = own;
        }

        // --- Preparing the desktop; every step is for this session only ---

        // Asks the desktop shell of THIS session to exit (its own "Exit Explorer" command).
        // A killed explorer is started again by Windows; one that exits by itself is not.
        private void CloseDesktop()
        {
            int asked = 0;
            DateTime end = DateTime.UtcNow + CloseDesktopFor;
            while (DateTime.UtcNow < end && SessionRules.MayRunInSession(_mine, _parentSession))
            {
                IntPtr shell = NativeMethods.FindWindow("Shell_TrayWnd", null);
                if (shell != IntPtr.Zero && asked < 10)
                {
                    asked++;
                    _desktopGone = false;
                    NativeMethods.PostMessage(shell, 0x5B4, IntPtr.Zero, IntPtr.Zero);
                    Thread.Sleep(1500);
                }
                else if (shell == IntPtr.Zero && asked > 0) _desktopGone = true;
                Thread.Sleep(300);
            }
        }

        private void CloseStartupApps()
        {
            string ownExe;
            using (var me = Process.GetCurrentProcess()) ownExe = me.MainModule.FileName;
            string[] allowed = AllowedFolders();
            DateTime end = DateTime.UtcNow + CloseAppsFor;
            while (DateTime.UtcNow < end)
            {
                foreach (Process process in Process.GetProcesses())
                    using (process)
                    {
                        try
                        {
                            if (process.SessionId != _mine) continue;
                            string path = process.MainModule.FileName;
                            if (string.Equals(path, ownExe, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!SessionRules.ShouldClose(process.SessionId, _mine, _parentSession, path, allowed)) continue;
                            string name = process.ProcessName;
                            process.Kill();
                            Write("INFO", "Closed a startup app in the background desktop: " + name);
                        }
                        catch (InvalidOperationException) { } // ended meanwhile
                        catch (Win32Exception) { }            // protected: leave it
                    }
                Thread.Sleep(1500);
            }
        }

        private static string[] AllowedFolders()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Path.Combine(local, "Roblox"), Path.Combine(programs, "Roblox"), Path.Combine(programs86, "Roblox"),
                Path.Combine(local, "RoMulti"),
                Path.Combine(programs, "NVIDIA Corporation"), Path.Combine(programs, "AMD"), Path.Combine(programs, "Intel"),
                Path.Combine(programs, "Windows Defender"), Path.Combine(data, "Microsoft", "Windows Defender")
            };
        }

        // --- Every second ---

        private void Tick()
        {
            DateTime now = DateTime.UtcNow;
            _inputReady = NativeMethods.GetInputDesktopName() == "Default";
            _windowInFront = IsVisible && NativeMethods.GetForegroundWindow() == Handle;

            _viewLostUtc = NativeMethods.IsOwnSessionDisconnected() ? (_viewLostUtc ?? now) : (DateTime?)null;
            if (SessionRules.ShouldSignOut(now, _viewLostUtc) && SessionRules.MayRunInSession(_mine, _parentSession))
            {
                Write("INFO", "No view for 10 minutes; signing out.");
                _timer.Stop();
                NativeMethods.WTSLogoffSession(IntPtr.Zero, (uint)_mine, false);
                return;
            }

            bool dark = ReadDark();
            if (dark != _dark)
            {
                _dark = dark;
                _palette.Apply(dark);
                NativeMethods.SetTitleBarTheme(Handle, dark);
                _extensions.NotifyThemeChanged(_palette.ToExtensionPalette());
            }

            if (now >= _nextScanUtc && !_scanning)
            {
                _scanning = true;
                _nextScanUtc = now + ScanEvery;
                Task.Run(() =>
                {
                    try { Scan(); }
                    catch (Exception ex) { Write("ERR", "Scan error: " + ex.Message); }
                    finally { _scanning = false; }
                    Dispatcher.BeginInvoke(new Action(() => _extensions.NotifyInstancesUpdated(Snapshots())));
                });
            }
            PulseWhenIdle(now);
        }

        private void OnInput(bool sentByProgram)
        {
            if (!sentByProgram || _pulsing) return;
            // An extension that only borrows the focus for a moment (Clover) is not the macro.
            string owner = _focusLock.CurrentOwner;
            if (owner != null && !ExtensionPolicy.TakesMouse(owner)) return;
            lock (_lock) _lastMacroUtc = DateTime.UtcNow;
        }

        private void PulseWhenIdle(DateTime now)
        {
            int silent;
            lock (_lock) silent = SessionRules.SecondsSince(now, _lastMacroUtc);
            if (!SessionRules.AntiAfkMayRun(silent))
            {
                _nextPulseUtc = now + AntiAfkKeeper.GetRandomizedNextDelay(Interval());
                return;
            }
            if (_pulsing || now < _nextPulseUtc) return;

            // A macro that is on but silent still holds the lock; it must not keep the account idle.
            IDisposable lease;
            if (!_focusLock.TryAcquire("anti-afk", "Anti-AFK pulse", out lease) && !ExtensionPolicy.TakesMouse(_focusLock.CurrentOwner)) return;
            _pulsing = true;
            var mode = string.Equals(AppRegistry.ReadString("AntiAfkMode"), "MovementPattern", StringComparison.OrdinalIgnoreCase)
                ? AntiAfkMode.MovementPattern : AntiAfkMode.ClickOnly;
            var targets = _scan;
            Task.Run(() =>
            {
                try
                {
                    var result = AntiAfkKeeper.ExecutePulse(targets, mode, true, true, _shutdown.Token, _extensions.NotifyAntiAfkInstanceFocused);
                    _nextPulseUtc = DateTime.UtcNow + (result.DeferredBecauseUserBusy
                        ? TimeSpan.FromSeconds(20) : AntiAfkKeeper.GetRandomizedNextDelay(Interval()));
                    if (!result.DeferredBecauseUserBusy) Write("INFO", "Anti-AFK: " + result.Summary);
                    Thread.Sleep(300); // its last events may still be on their way to the input monitor
                }
                catch (Exception ex)
                {
                    _nextPulseUtc = DateTime.UtcNow.AddMinutes(1);
                    Write("ERR", "Anti-AFK error: " + ex.Message);
                }
                finally
                {
                    if (lease != null) lease.Dispose();
                    _pulsing = false;
                }
            });
        }

        private static int Interval()
        {
            object saved = AppRegistry.ReadValue("AntiAfkIntervalMin");
            return saved is int ? (int)saved : 8;
        }

        private static bool ReadDark()
        {
            return !string.Equals(AppRegistry.ReadString("Theme"), "Light", StringComparison.Ordinal);
        }

        // --- Extensions ---

        private IRoMultiHost CreateHost(InstalledExtensionRecord record, string dataDir)
        {
            return new ExtensionHostContext(record.Id, record.Name, dataDir, _focusLock, Snapshots,
                _palette.ToExtensionPalette,
                () => AppRegistry.ReadString("DiscordWebhookUrl") ?? "",
                pid =>
                {
                    var instance = _scan.FirstOrDefault(x => x.ProcessId == pid);
                    return instance != null && Focus(instance.WindowHandle);
                },
                Write,
                (title, text, warn) =>
                {
                    lock (_lock)
                    {
                        if (_notices.Count < 20) _notices.Enqueue(title + ": " + text);
                    }
                },
                _shutdown.Token);
        }

        // There is only one Roblox here and it is the one to watch: Clover looks at AFK Saver
        // accounts, FischMacro takes the Main one.
        private IReadOnlyList<ExtensionInstanceSnapshot> Snapshots()
        {
            return _scan.Select(x => new ExtensionInstanceSnapshot
            {
                ProcessId = x.ProcessId,
                WindowHandle = x.WindowHandle,
                Label = x.Label ?? "",
                IsMain = true,
                IsAfkSaver = true,
                IsDocked = false,
                PlaceId = x.PlaceId ?? "",
                IsDisconnected = x.IsDisconnected,
                StartTimeUtc = x.StartTime == DateTime.MinValue ? DateTime.MinValue : x.StartTime.ToUniversalTime()
            }).ToList().AsReadOnly();
        }

        // --- Window ---

        private void BuildUi()
        {
            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var top = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
            var back = _palette.CreateButton("Back to Roblox", _palette.BgElevated, _palette.TextPrimary, _palette.BorderSubtle);
            back.Click += (s, e) => PutAway();
            DockPanel.SetDock(back, Dock.Right);
            top.Children.Add(back);

            var games = SavedGames();
            if (games.Count > 0)
            {
                var pick = new ComboBox { MinWidth = 190, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                pick.Items.Add(new ComboBoxItem { Content = "Join a saved game…" });
                foreach (var game in games) pick.Items.Add(new ComboBoxItem { Content = game.Name, Tag = game.RawTarget });
                pick.SelectedIndex = 0;
                pick.SelectionChanged += (s, e) =>
                {
                    var item = pick.SelectedItem as ComboBoxItem;
                    if (item == null || item.Tag == null) return;
                    lock (_lock) _gameRequest = (string)item.Tag;
                    Write("INFO", "Opening " + item.Content + "…");
                    pick.SelectedIndex = 0;
                };
                DockPanel.SetDock(pick, Dock.Right);
                top.Children.Add(pick);
            }
            top.Children.Add(_tabs);
            root.Children.Add(top);

            var card = new Border
            {
                Background = _palette.BgSurface,
                BorderBrush = _palette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12),
                Child = _content
            };
            Grid.SetRow(card, 1);
            root.Children.Add(card);
            _logLine.Foreground = _palette.TextSecondary;
            _logLine.Margin = new Thickness(2, 8, 2, 0);
            Grid.SetRow(_logLine, 2);
            root.Children.Add(_logLine);
            Content = root;
            ShowExtensions();
        }

        // Links that would need a browser cannot be opened here.
        private static List<GameBookmark> SavedGames()
        {
            return GameBookmarkStore.Load().Where(x => SessionRules.LaunchArguments(x.RawTarget) != null &&
                !string.IsNullOrEmpty(x.RawTarget)).ToList();
        }

        private void ShowExtensions()
        {
            var shown = _extensions.Extensions.Where(x => _ticked.Contains(x.Record.Id)).ToList();
            var selected = shown.FirstOrDefault(x => x.Record.Id == _selectedId) ?? shown.FirstOrDefault();
            _selectedId = selected == null ? null : selected.Record.Id;
            _tabs.Children.Clear();
            foreach (var entry in shown)
            {
                string id = entry.Record.Id;
                bool active = id == _selectedId;
                var tab = _palette.CreateButton(entry.Record.Name,
                    active ? _palette.AccentBlueBg : _palette.BgElevated,
                    active ? _palette.AccentBlue : _palette.TextPrimary,
                    active ? _palette.AccentBlue : _palette.BorderSubtle);
                tab.Margin = new Thickness(0, 0, 6, 0);
                tab.Click += (s, e) =>
                {
                    _selectedId = id;
                    ShowExtensions();
                };
                _tabs.Children.Add(tab);
            }
            UIElement view = selected == null ? null : _extensions.EnsureViewCreated(_selectedId);
            string text = selected == null ? "No extension is ticked on this card."
                : selected.Status == ExtensionRuntimeStatus.Error ? selected.ErrorMessage
                : "This extension has no page of its own.";
            _content.Content = view ?? new TextBlock
            {
                Text = text,
                Foreground = _palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _extensions.NotifyActiveSelection(_selectedId);
        }

        private void ToggleWindow()
        {
            if (IsVisible && NativeMethods.GetForegroundWindow() == Handle)
            {
                PutAway();
                return;
            }
            Show();
            WindowState = WindowState.Normal;
            Focus(Handle);
            _windowInFront = true;
        }

        private void PutAway()
        {
            Hide();
            _windowInFront = false;
            var game = _scan.FirstOrDefault(x => x.WindowHandle != IntPtr.Zero);
            if (game != null) Focus(game.WindowHandle);
        }

        private static bool Focus(IntPtr window)
        {
            if (window == IntPtr.Zero || !NativeMethods.IsWindow(window)) return false;
            uint ignored, me = NativeMethods.GetCurrentThreadId();
            uint front = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out ignored);
            bool attached = front != 0 && front != me && NativeMethods.AttachThreadInput(me, front, true);
            try { RobloxHandleEngine.FocusWindow(window); }
            finally { if (attached) NativeMethods.AttachThreadInput(me, front, false); }
            return NativeMethods.GetForegroundWindow() == window;
        }

        private void Write(string level, string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + " " + level + " " + message;
            lock (_lock)
            {
                try { File.AppendAllText(_logFile, line + Environment.NewLine); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Dispatcher.BeginInvoke(new Action(() => _logLine.Text = line));
        }
    }
}
