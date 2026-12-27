using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace RoMulti
{
    public sealed partial class MainWindow : Window
    {
        private static readonly TimeSpan ForegroundRefreshInterval = TimeSpan.FromSeconds(3.0);
        private static readonly TimeSpan BackgroundRefreshInterval = TimeSpan.FromSeconds(10.0);
        private static readonly TimeSpan AutoUnlockRefreshInterval = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan AutoTrimAfkInterval = TimeSpan.FromSeconds(60.0);
        private static readonly TimeSpan InstancesTabHandleRescanInterval = TimeSpan.FromSeconds(6.0);
        private static readonly TimeSpan SettledHandleRecheckAutoUnlock = TimeSpan.FromSeconds(6.0);
        private static readonly TimeSpan SettledHandleRecheckIdle = TimeSpan.FromSeconds(12.0);
        private const double NewProcessGraceSeconds = 20.0;

        private readonly RobloxHandleEngine _engine = new RobloxHandleEngine();
        private readonly SemaphoreSlim _updateGate = new SemaphoreSlim(1);

        private sealed class InstanceRuntimeState
        {
            public string CustomLabel;
            public InstanceRole? Role;
            public InstanceAntiAfkMode AntiAfkOverride;
            public long StartTimeUtcTicks;
            public bool AppliedAfkProfile;
            public bool CheckedMainCpuJob;
            public DateTime? BoostedStartTime;
            public bool AttemptedBoost;
            public bool IsolatedMain;
            public bool ManualAudioOverride;
            public AfkApplyResult ProfileResult;
            public DateTime? ProfileRetryAfter;
            public bool IntentionalClose;
            public string LastKnownLabel;
            public CachedHandleSnapshot CachedHandles;
            public bool? CachedAudioMuted;
        }

        private readonly Dictionary<int, InstanceRuntimeState> _instanceStates = new Dictionary<int, InstanceRuntimeState>();
        private readonly Dictionary<int, SavedInstanceSession> _restoredSession = InstanceSessionStore.Load();
        private readonly Dictionary<int, DateTime> _pendingAfkLaunches = new Dictionary<int, DateTime>();
        private ToggleButton _performanceModeToggle;
        private ToggleButton _gpuDriverBoostToggle;
        private TextBlock _gpuDriverBoostInfoText;
        private TextBlock _boostStatusText;
        private TextBlock _mainFpsCapInfoText;
        private ToggleButton _disconnectAlertsToggle;
        private ToggleButton _globalHotkeysToggle;
        private string _mainLowEndPreset = ReadStringSetting("MainLowEndPreset", "Off");
        private int _mainFpsCap = NormalizeMainFpsCap(ReadIntSetting("MainFpsCap", 0));
        private string _cpuBoostMode = ReadStringSetting("CpuBoostMode", "Auto");
        private string _lastLoggedCpuBoostKey;
        private string _lastLoggedAmdBoostKey;
        private bool _nvidiaDrsSyncedForSession;
        private bool _pendingMainFpsCapSync;
        private string _discordWebhookUrl = ReadStringSetting("DiscordWebhookUrl", "");
        private readonly List<GameBookmark> _gameBookmarks = GameBookmarkStore.Load();
        private readonly HashSet<int> _registeredHotkeyIds = new HashSet<int>();
        private readonly Dictionary<int, SavedInstanceSession> _pendingBookmarkRoles =
            new Dictionary<int, SavedInstanceSession>();
        private Popup _gamesPopup;
        private StackPanel _gamesListPanel;
        private const int HotkeyFocusBaseId = 9001; // 9001..9004 = Ctrl+Alt+1..4
        private const int HotkeyAntiAfkToggleId = 9005; // Ctrl+Alt+P
        private const int HotkeyMuteToggleId = 9006; // Ctrl+Alt+M
        private readonly ObservableCollection<RobloxInstanceInfo> _instances = new ObservableCollection<RobloxInstanceInfo>();

        private InstanceRuntimeState GetOrCreateState(int pid)
        {
            InstanceRuntimeState st;
            if (!_instanceStates.TryGetValue(pid, out st))
            {
                st = new InstanceRuntimeState();
                _instanceStates[pid] = st;
            }
            return st;
        }
        private readonly ObservableCollection<RobloxHandleInfo> _selectedHandles = new ObservableCollection<RobloxHandleInfo>();
        private readonly ObservableCollection<ActivityEntry> _activityEntries = new ObservableCollection<ActivityEntry>();

        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _antiAfkTimer;
        private DateTime _lastFullHandleScanUtc = DateTime.MinValue;
        private DateTime _lastAutoTrimUtc = DateTime.UtcNow;
        private DateTime _nextAfkPulseUtc = DateTime.UtcNow.AddMinutes(8);
        private DateTime _nextMainPulseUtc = DateTime.UtcNow.AddMinutes(8);
        private string _lastSavedSessionPayload;
        private AntiAfkMode _antiAfkMode = AntiAfkMode.ClickOnly;
        private int _antiAfkIntervalMinutes = 8;
        private readonly CancellationTokenSource _shutdownCts = new CancellationTokenSource();
        private CancellationTokenSource _antiAfkPulseCancellation;
        private bool _waitingToClose;
        private bool _updatingRows;
        private bool _isExiting;
        private bool _closed;
        private int _selectedPid = -1;
        private bool _activityDrawerOpen;

        // UI Controls — Top App Bar, Anti-AFK & Settings Flyouts
        private RadioButton _windowsTab;
        private RadioButton _instancesTab;
        private ToggleButton _autoUnlockToggle;
        private ToggleButton _includeMutexToggle;
        private ToggleButton _autoAfkToggle;
        private ToggleButton _afkAutoResizeToggle;
        private ToggleButton _autoTrimAfkToggle;
        private ToggleButton _afkLowSpecLaunchToggle;
        private ToggleButton _afkCpuCapToggle;
        private ToggleButton _afkAutoMinimizeToggle;
        private Button _unlockAllBtn;
        private Button _antiAfkMenuBtn;
        private Popup _antiAfkPopup;
        private Button _boostMenuBtn;
        private Popup _boostPopup;
        private ToggleButton _antiAfkEnabledToggle;
        private ToggleButton _antiAfkMainToggle;
        private TextBlock _antiAfkCountdownText;
        private TextBlock _antiAfkModeDescText;
        private Popup _settingsPopup;

        // UI Controls — Instances & Handles Tab
        private ListView _instancesList;
        private ListView _handlesList;
        private TextBlock _handlesHeaderSub;
        private Button _toggleAfkBtn;
        private TextBlock _instancesSummaryText;
        private TextBlock _selectedProfileText;
        private Button _retryProfileBtn;
        private ComboBox _instanceAntiAfkPicker;
        private bool _updatingAntiAfkPicker;

        // UI Controls — Bottom Status Bar & Activity Drawer
        private Ellipse _statusDot;
        private TextBlock _statusMainText;
        private TextBlock _statusRamText;
        private TextBlock _statusAfkSizeText;
        private TextBlock _statusAntiAfkSep;
        private TextBlock _statusAntiAfkText;
        private Border _activityDrawer;
        private Button _activityToggleBtn;
        private Button _optimizeRamBtn;
        private bool _optimizingRam;
        private int _optimizeRamFeedbackGen;
        private Button _statusUpdateBtn;
        private Button _checkUpdateBtn;
        private AppUpdateInfo _availableAppUpdate;
        private bool _appUpdateBusy;
        private Forms.NotifyIcon _trayIcon;
        private Forms.ToolStripMenuItem _trayAutoUnlockItem;
        private Forms.ToolStripMenuItem _trayAntiAfkItem;

        private static async void AwaitUi(Task task)
        {
            await task;
        }

        private sealed class ActivityEntry
        {
            public string Time { get; set; }
            public string Level { get; set; }
            public string Message { get; set; }
        }

        private sealed class CachedHandleSnapshot
        {
            public SingletonState State;
            public List<RobloxHandleInfo> Handles;
            public bool IncludeMutex;
            public DateTime ScannedUtc;
        }

        public MainWindow()
        {
            BgCanvas = _palette.BgCanvas;
            BgSurface = _palette.BgSurface;
            BgElevated = _palette.BgElevated;
            BgHover = _palette.BgHover;
            BorderSubtle = _palette.BorderSubtle;
            TextPrimary = _palette.TextPrimary;
            TextSecondary = _palette.TextSecondary;
            AccentBlue = _palette.AccentBlue;
            AccentBlueBg = _palette.AccentBlueBg;
            TealAccent = _palette.TealAccent;
            TealBg = _palette.TealBg;
            StatusGreen = _palette.StatusGreen;
            StatusGreenBg = _palette.StatusGreenBg;
            StatusAmber = _palette.StatusAmber;
            StatusAmberBg = _palette.StatusAmberBg;
            StatusRed = _palette.StatusRed;
            StatusRedBg = _palette.StatusRedBg;
            ApplyTheme(ReadDarkTheme());

            Title = "RoMulti " + Program.Version;
            Icon = CreateWindowIconSource();
            Width = 1280;
            Height = 820;
            MinWidth = 1040;
            MinHeight = 660;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BgCanvas;
            Foreground = TextPrimary;
            FontFamily = AppFont;
            FontSize = 13;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _palette.RegisterStyles(Resources);

            SourceInitialized += (s, e) =>
            {
                var helper = new WindowInteropHelper(this);
                NativeMethods.SetTitleBarTheme(helper.Handle, _darkTheme);
                var source = HwndSource.FromHwnd(helper.Handle);
                if (source != null) source.AddHook(WndProc);
                if (_globalHotkeysToggle != null && _globalHotkeysToggle.IsChecked == true)
                    RegisterGlobalHotkeys();
            };

            LocationChanged += (s, e) => OnHostWindowMovedOrResized();
            SizeChanged += (s, e) => OnHostWindowMovedOrResized();
            Activated += (s, e) => OnHostActivationChanged(true);
            Deactivated += (s, e) => OnHostActivationChanged(false);
            Closing += OnWindowClosing;

            _antiAfkMode = string.Equals(ReadStringSetting("AntiAfkMode", "ClickOnly"), "MovementPattern", StringComparison.OrdinalIgnoreCase)
                ? AntiAfkMode.MovementPattern
                : AntiAfkMode.ClickOnly;
            int savedInterval = ReadIntSetting("AntiAfkIntervalMin", 8);
            _antiAfkIntervalMinutes = (savedInterval == 5 || savedInterval == 8 || savedInterval == 12 || savedInterval == 15) ? savedInterval : 8;

            BuildUi();
            InitTrayIcon();
            UpdateAntiAfkVisuals();
            UpdateBoostVisuals();

            Log("INFO", "RoMulti started (" + (RobloxHandleEngine.IsRunningAsAdmin() ? "Administrator" : "Standard User") + ").");

            _refreshTimer = new DispatcherTimer
            {
                Interval = _autoUnlockToggle.IsChecked == true ? AutoUnlockRefreshInterval : ForegroundRefreshInterval
            };
            _refreshTimer.Tick += (s, e) => AwaitUi(RefreshAsync(allowAutoActions: true));
            _refreshTimer.Start();

            _antiAfkTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _antiAfkTimer.Tick += (s, e) => AwaitUi(RunAntiAfkTimerTickAsync());
            if (_antiAfkEnabledToggle.IsChecked == true)
            {
                ScheduleNextAntiAfkPulses();
                _antiAfkTimer.Start();
            }

            Loaded += (s, e) => AwaitUi(OnLoadedAsync());
            IsVisibleChanged += (s, e) =>
            {
                UpdateRefreshInterval();
                if (!IsVisible) SuspendWindowsOverview();
                else ResumeWindowsOverview();
            };
            StateChanged += (s, e) =>
            {
                if (UndoSuddenMinimize()) return;
                if (WindowState != WindowState.Minimized) _shownState = WindowState;
                UpdateCard();
                UpdateRefreshInterval();
                if (IsDashboardVisible)
                {
                    ResumeWindowsOverview();
                    AwaitUi(RefreshAsync(allowAutoActions: false));
                }
                else
                {
                    SuspendWindowsOverview();
                    _engine.ReleaseScanBuffer();
                    AfkOptimizer.TrimSelfWorkingSet();
                }
            };
        }

        private async Task OnLoadedAsync()
        {
            string error = await Task.Run(() =>
                RobloxGraphicsSettings.ResumeHold(RobloxHandleEngine.GetRunningClients(), e => LogFromAnyThread("WARN", e))
                    ? null
                    : RobloxGraphicsSettings.RestorePendingPreset());
            if (_closed) return;
            if (error != null) Log("WARN", error);
            StartDocking();
            InitializeExtensionsHost();
            AwaitUi(RefreshGpuCapabilityCaptionAsync());
            AwaitUi(CheckAppUpdateAsync(silent: true));
            AwaitUi(LookForExtensionUpdatesAsync());
            await RefreshAsync(allowAutoActions: _autoUnlockToggle.IsChecked == true, forceHandleScan: true);
            if (_closed) return;
            AfkOptimizer.TrimSelfWorkingSet();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_EXITSIZEMOVE)
            {
                OnHostWindowExitSizeMove();
            }
            else if (msg == NativeMethods.WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == NativeMethods.SC_MINIMIZE)
            {
                handled = MinimizeAfterHidingView();
            }
            else if (msg == NativeMethods.WM_HOTKEY)
            {
                int hkId = wParam.ToInt32();
                if (_registeredHotkeyIds.Contains(hkId))
                {
                    HandleGlobalHotkey(hkId);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void RegisterGlobalHotkeys()
        {
            if (_registeredHotkeyIds.Count > 0 || _closed) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            uint mods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT;
            var failed = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                int id = HotkeyFocusBaseId + i;
                if (NativeMethods.RegisterHotKey(hwnd, id, mods, (uint)(0x31 + i)))
                    _registeredHotkeyIds.Add(id);
                else
                    failed.Add("Ctrl+Alt+" + (i + 1));
            }
            if (NativeMethods.RegisterHotKey(hwnd, HotkeyAntiAfkToggleId, mods, 0x50))
                _registeredHotkeyIds.Add(HotkeyAntiAfkToggleId);
            else
                failed.Add("Ctrl+Alt+P");

            if (NativeMethods.RegisterHotKey(hwnd, HotkeyMuteToggleId, mods, 0x4D))
                _registeredHotkeyIds.Add(HotkeyMuteToggleId);
            else
                failed.Add("Ctrl+Alt+M");

            if (failed.Count > 0)
                Log("WARN", "Global hotkey(s) already in use by another app: " + string.Join(", ", failed) + ".");
        }

        private void UnregisterGlobalHotkeys()
        {
            if (_registeredHotkeyIds.Count == 0) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                foreach (int id in _registeredHotkeyIds)
                    NativeMethods.UnregisterHotKey(hwnd, id);
            }
            _registeredHotkeyIds.Clear();
        }

        private void HandleGlobalHotkey(int id)
        {
            if (_closed) return;

            if (id >= HotkeyFocusBaseId && id < HotkeyFocusBaseId + 4)
            {
                int idx = id - HotkeyFocusBaseId;
                var list = _latestScan.Where(x => x.WindowHandle != IntPtr.Zero).ToList();
                if (idx < list.Count)
                {
                    var inst = list[idx];
                    if (IsWindowOwnedBy(inst.WindowHandle, inst.ProcessId) &&
                        RobloxHandleEngine.FocusWindow(inst.WindowHandle))
                    {
                        Log("INFO", "Hotkey focused " + inst.Label + ".");
                    }
                }
                return;
            }

            if (id == HotkeyAntiAfkToggleId && _antiAfkEnabledToggle != null)
            {
                bool next = !(_antiAfkEnabledToggle.IsChecked == true);
                _antiAfkEnabledToggle.IsChecked = next;
                if (!IsVisible && _trayIcon != null)
                    _trayIcon.ShowBalloonTip(1500, "RoMulti — Anti-AFK", next ? "Anti-AFK resumed." : "Anti-AFK paused.", Forms.ToolTipIcon.Info);
                return;
            }

            if (id == HotkeyMuteToggleId)
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                var target = _latestScan.FirstOrDefault(x => x.Windows.Any(w => w.Handle == fg))
                             ?? FindInstanceByPid(_selectedPid)
                             ?? _latestScan.FirstOrDefault();
                if (target != null)
                    AwaitUi(ToggleAudioMuteForPidAsync(target.ProcessId, target.Label));
            }
        }

        private void BuildUi()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Edge-to-edge Top App Bar
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Main Content
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Optional Activity Drawer
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Native Bottom Status Bar

            var topBar = BuildTopAppBar();
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            var workspace = BuildWorkspacePages();
            Grid.SetRow(workspace, 1);
            root.Children.Add(workspace);

            _activityDrawer = BuildActivityDrawer();
            Grid.SetRow(_activityDrawer, 2);
            root.Children.Add(_activityDrawer);

            var statusBar = BuildStatusBar();
            Grid.SetRow(statusBar, 3);
            root.Children.Add(statusBar);

            Content = root;
        }

        private UIElement BuildTopAppBar()
        {
            var bar = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 8, 8, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Left: Brand + Integrated Segmented Navigation
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var logoBadge = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = new System.Windows.Media.LinearGradientBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3B82F6"),
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1D4ED8"),
                    45),
                Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock
                {
                    Text = "R+",
                    FontWeight = FontWeights.Bold,
                    FontSize = 13.5,
                    Foreground = System.Windows.Media.Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            left.Children.Add(logoBadge);

            left.Children.Add(new TextBlock
            {
                Text = "RoMulti",
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });

            var navPill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(2),
                VerticalAlignment = VerticalAlignment.Center
            };
            var navStack = new StackPanel { Orientation = Orientation.Horizontal };
            _windowsTab = CreateSegmentOption("Desktops", "WorkspaceView", true);
            _windowsTab.FontSize = 11.5;
            _windowsTab.MinWidth = 48;
            _windowsTab.MinHeight = 26;
            _windowsTab.Padding = new Thickness(7, 3, 7, 3);
            _windowsTab.Margin = new Thickness(0, 0, 2, 0);
            _instancesTab = CreateSegmentOption("Instances", "WorkspaceView", false);
            _instancesTab.FontSize = 11.5;
            _instancesTab.MinWidth = 48;
            _instancesTab.MinHeight = 26;
            _instancesTab.Padding = new Thickness(7, 3, 7, 3);
            _instancesTab.Margin = new Thickness(0, 0, 2, 0);
            _extensionsTab = CreateSegmentOption("Extensions", "WorkspaceView", false);
            _extensionsTab.FontSize = 11.5;
            _extensionsTab.MinWidth = 48;
            _extensionsTab.MinHeight = 26;
            _extensionsTab.Padding = new Thickness(7, 3, 7, 3);
            Icons.SetGlyph(_windowsTab, Icons.Desktops);
            Icons.SetGlyph(_instancesTab, Icons.Instances);
            Icons.SetGlyph(_extensionsTab, Icons.Extensions);
            navStack.Children.Add(_windowsTab);
            navStack.Children.Add(_instancesTab);
            navStack.Children.Add(_extensionsTab);
            navPill.Child = navStack;
            left.Children.Add(navPill);

            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            // Right: Clean Primary Controls + Theme + Settings Popover
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _autoUnlockToggle = CreateModernSwitch(
                "Auto-Unlock",
                ReadBoolSetting("AutoUnlock", false),
                "Automatically unlock newly launched Roblox accounts for multi-instance");
            _autoUnlockToggle.Margin = new Thickness(0, 0, 6, 0);
            _autoUnlockToggle.Checked += (s, e) =>
            {
                SaveBoolSetting("AutoUnlock", true);
                UpdateAutoUnlockVisual(true);
                UpdateRefreshInterval();
                Log("INFO", "Auto-Unlock enabled.");
                AwaitUi(RefreshAsync(allowAutoActions: true));
            };
            _autoUnlockToggle.Unchecked += (s, e) =>
            {
                SaveBoolSetting("AutoUnlock", false);
                UpdateAutoUnlockVisual(false);
                UpdateRefreshInterval();
                Log("INFO", "Auto-Unlock disabled.");
            };
            right.Children.Add(_autoUnlockToggle);

            _unlockAllBtn = CreateButton("Unlock All", Icons.Unlock, BgElevated, TextPrimary, BorderSubtle, primary: true);
            _unlockAllBtn.FontSize = 11.5;
            _unlockAllBtn.Padding = new Thickness(6, 4, 6, 4);
            _unlockAllBtn.Margin = new Thickness(0, 0, 3, 0);
            _unlockAllBtn.ToolTip = "Release Roblox singleton lock so you can launch another account";
            _unlockAllBtn.Click += (s, e) => AwaitUi(UnlockAllAsync());
            right.Children.Add(_unlockAllBtn);

            var gamesBtn = CreateButton("Games", Icons.Games, BgElevated, TextPrimary, BorderSubtle);
            gamesBtn.FontSize = 11.5;
            gamesBtn.Padding = new Thickness(6, 4, 6, 4);
            gamesBtn.Margin = new Thickness(0, 0, 3, 0);
            gamesBtn.ToolTip = "Saved Roblox games & Private Server links for 1-click launch";
            _gamesPopup = BuildGamesPopup(gamesBtn);
            gamesBtn.Click += (s, e) => { RebuildGamesBookmarkList(); TogglePopup(_gamesPopup); };
            right.Children.Add(gamesBtn);
            right.Children.Add(_gamesPopup);

            _antiAfkMenuBtn = CreateButton("Anti-AFK", Icons.Clock, BgElevated, TextPrimary, BorderSubtle);
            _antiAfkMenuBtn.FontSize = 11.5;
            _antiAfkMenuBtn.Padding = new Thickness(6, 4, 6, 4);
            _antiAfkMenuBtn.Margin = new Thickness(0, 0, 3, 0);
            _antiAfkMenuBtn.ToolTip = "Configure Anti-AFK mode (Click Only or Movement Pattern) and interval";
            _antiAfkPopup = BuildAntiAfkPopup(_antiAfkMenuBtn);
            _antiAfkMenuBtn.Click += (s, e) => TogglePopup(_antiAfkPopup);
            right.Children.Add(_antiAfkMenuBtn);
            right.Children.Add(_antiAfkPopup);

            _boostMenuBtn = CreateButton("Boost", Icons.Bolt, BgElevated, TextPrimary, BorderSubtle);
            _boostMenuBtn.FontSize = 11.5;
            _boostMenuBtn.Padding = new Thickness(6, 4, 6, 4);
            _boostMenuBtn.Margin = new Thickness(0, 0, 3, 0);
            _boostMenuBtn.ToolTip = "Performance Mode, 60–360 FPS cap, Low-End graphics preset, CPU Turbo Boost, and GPU Driver Boost";
            _boostPopup = BuildBoostPopup(_boostMenuBtn);
            _boostMenuBtn.Click += (s, e) => TogglePopup(_boostPopup);
            right.Children.Add(_boostMenuBtn);
            right.Children.Add(_boostPopup);

            Button settingsBtn = _palette.CreateIconButton(Icons.Settings, "Settings");
            settingsBtn.Margin = new Thickness(3, 0, 0, 0);
            settingsBtn.ToolTip = "Settings: AFK window size, CPU cap, hotkeys, alerts, window layouts, and app updates";
            _settingsPopup = BuildSettingsPopup(settingsBtn);
            settingsBtn.Click += (s, e) => TogglePopup(_settingsPopup);
            right.Children.Add(settingsBtn);
            right.Children.Add(_settingsPopup);

            right.Children.Add(BuildThemeButton());

            var launchBtn = CreateButton("Launch", Icons.Plus, ActionBlue, System.Windows.Media.Brushes.White, ActionBlue, primary: true);
            launchBtn.FontSize = 11.5;
            launchBtn.Padding = new Thickness(9, 4, 11, 4);
            launchBtn.Margin = new Thickness(6, 0, 0, 0);
            launchBtn.ToolTip = "Launch a new Roblox instance";
            launchBtn.Click += (s, e) => AwaitUi(LaunchNewRobloxAsync(forceLowSpec: false));
            right.Children.Add(launchBtn);

            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            bar.Child = grid;
            return bar;
        }

        private void TogglePopup(Popup target)
        {
            Popup[] popups = { _gamesPopup, _antiAfkPopup, _boostPopup, _settingsPopup };
            foreach (var p in popups)
            {
                if (p != null && p != target) p.IsOpen = false;
            }
            if (target != null) target.IsOpen = !target.IsOpen;
        }

        private Popup BuildAntiAfkPopup(UIElement target)
        {
            var stack = new StackPanel { Width = 304 };

            _antiAfkCountdownText = new TextBlock
            {
                Text = "Paused",
                FontSize = 11.5,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(MakeHeaderGrid(
                new TextBlock
                {
                    Text = "Anti-AFK Keeper",
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                },
                _antiAfkCountdownText,
                new Thickness(2, 0, 2, 10)));

            _antiAfkEnabledToggle = CreateModernSwitch(
                "Enable Anti-AFK",
                ReadBoolSetting("AntiAfkEnabled", false),
                "Send periodic input to eligible Roblox windows when Windows grants focus.");
            _antiAfkEnabledToggle.Margin = new Thickness(2, 0, 2, 10);
            _antiAfkEnabledToggle.Checked += (s, e) =>
            {
                SaveBoolSetting("AntiAfkEnabled", true);
                ScheduleNextAntiAfkPulses();
                if (_antiAfkTimer != null) _antiAfkTimer.Start();
                UpdateAntiAfkVisuals();
                Log("OK", string.Format("Anti-AFK enabled ({0}, every ~{1}m).",
                    _antiAfkMode == AntiAfkMode.ClickOnly ? "Click Only" : "Movement Pattern",
                    _antiAfkIntervalMinutes));
            };
            _antiAfkEnabledToggle.Unchecked += (s, e) =>
            {
                SaveBoolSetting("AntiAfkEnabled", false);
                CancelAntiAfkPulse();
                if (_antiAfkTimer != null) _antiAfkTimer.Stop();
                UpdateAntiAfkVisuals();
                Log("INFO", "Anti-AFK paused.");
            };
            stack.Children.Add(_antiAfkEnabledToggle);

            // Mode selector: Click Only vs Movement Pattern
            stack.Children.Add(new TextBlock
            {
                Text = "Anti-AFK Mode",
                FontSize = 11.5,
                Foreground = TextSecondary,
                Margin = new Thickness(2, 0, 2, 5)
            });

            var modePill = BuildSegmentedPicker(
                "AntiAfkModeGroup",
                _antiAfkMode,
                new[] { AntiAfkMode.ClickOnly, AntiAfkMode.MovementPattern },
                new[] { "Click Only", "Movement Pattern" },
                null,
                selected =>
                {
                    if (_antiAfkMode == selected) return;
                    _antiAfkMode = selected;
                    SaveStringSetting("AntiAfkMode", selected == AntiAfkMode.ClickOnly ? "ClickOnly" : "MovementPattern");
                    UpdateAntiAfkVisuals();
                    Log("INFO", "Anti-AFK mode set to " + (selected == AntiAfkMode.ClickOnly ? "Click Only." : "Movement Pattern."));
                },
                minHeight: 27,
                fontSize: 12,
                itemPadding: new Thickness(6, 3, 6, 3));
            modePill.Padding = new Thickness(3);
            stack.Children.Add(modePill);

            _antiAfkModeDescText = new TextBlock
            {
                FontSize = 11,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 5, 2, 10)
            };
            stack.Children.Add(_antiAfkModeDescText);

            // Interval selector: 5m | 8m | 12m | 15m
            stack.Children.Add(new TextBlock
            {
                Text = "Pulse interval (randomized ±40s)",
                FontSize = 11.5,
                Foreground = TextSecondary,
                Margin = new Thickness(2, 0, 2, 5)
            });

            int[] intervals = { 5, 8, 12, 15 };
            var intPill = BuildSegmentedPicker(
                "AntiAfkIntervalGroup",
                _antiAfkIntervalMinutes,
                intervals,
                intervals.Select(m => m + "m").ToArray(),
                null,
                mins =>
                {
                    if (_antiAfkIntervalMinutes == mins) return;
                    _antiAfkIntervalMinutes = mins;
                    SaveIntSetting("AntiAfkIntervalMin", mins);
                    if (_antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true)
                        ScheduleNextAntiAfkPulses();
                    UpdateAntiAfkVisuals();
                },
                minHeight: 25,
                fontSize: 12,
                itemPadding: new Thickness(4, 2, 4, 2));
            intPill.Padding = new Thickness(3);
            intPill.Margin = new Thickness(0, 0, 0, 10);
            stack.Children.Add(intPill);

            _antiAfkMainToggle = CreateModernSwitch(
                "Also keep Main awake (when idle >2m)",
                ReadBoolSetting("AntiAfkIncludeMain", false),
                "Also pulse your Main account when the desktop has been idle for 2+ minutes");
            _antiAfkMainToggle.Margin = new Thickness(2, 0, 2, 12);
            _antiAfkMainToggle.Checked += (s, e) =>
            {
                SaveBoolSetting("AntiAfkIncludeMain", true);
                _nextMainPulseUtc = DateTime.UtcNow.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
            };
            _antiAfkMainToggle.Unchecked += (s, e) => SaveBoolSetting("AntiAfkIncludeMain", false);
            stack.Children.Add(_antiAfkMainToggle);

            var pulseNowBtn = CreateButton("Test Pulse Now", Icons.Activity, AccentBlueBg, AccentBlue, AccentBlue, primary: true);
            pulseNowBtn.ToolTip = "Run one immediate Anti-AFK pulse on open AFK Saver windows (restores focus & cursor)";
            pulseNowBtn.Click += (s, e) =>
            {
                _antiAfkPopup.IsOpen = false;
                AwaitUi(RunManualAntiAfkPulseAsync());
            };
            stack.Children.Add(pulseNowBtn);

            return BuildPopupCard(target, stack);
        }

        private Popup BuildBoostPopup(UIElement target)
        {
            var stack = new StackPanel { Width = 328 };

            _boostStatusText = new TextBlock
            {
                Text = "Off",
                FontSize = 11.5,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(MakeHeaderGrid(
                new TextBlock
                {
                    Text = "Performance Boost",
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                },
                _boostStatusText,
                new Thickness(2, 0, 2, 10)));

            _performanceModeToggle = AddSwitchSetting(
                stack,
                "Performance Mode (Gaming Boost)",
                "PerformanceMode",
                false,
                "Boost Main priority, disable Main EcoQoS, 1ms Windows timer, High-Perf Power Plan (or Best Perf Overlay on Modern Standby), High-Perf GPU, isolate Main cores from AFK, pause DWM preview while gaming, and smart-trim RAM under pressure.",
                "Performance Mode enabled.",
                "Performance Mode disabled.",
                new Thickness(2, 0, 2, 6),
                enabled =>
                {
                    if (enabled) _lastAutoTrimUtc = DateTime.MinValue;
                    UpdateBoostVisuals();
                    SyncGamingDwmPauseState();
                    AwaitUi(RefreshAsync(allowAutoActions: false));
                });

            stack.Children.Add(CreateDivider(8, 8));
            stack.Children.Add(BuildMainFpsCapPicker());
            stack.Children.Add(BuildMainLowEndPresetPicker());

            stack.Children.Add(CreateDivider(8, 8));
            stack.Children.Add(BuildCpuBoostModePicker());

            _gpuDriverBoostToggle = CreateModernSwitch(
                "GPU Driver Boost (NVIDIA / AMD)",
                ReadBoolSetting("GpuDriverBoost", false),
                "NVIDIA: applies per-app RobloxPlayerBeta.exe driver profile (Prefer Max Performance, Low Latency, High-Perf Textures; takes effect on next Roblox launch). AMD: enables live Radeon Anti-Lag & Boost while Roblox runs. Zero overclocking or injection.");
            _gpuDriverBoostToggle.Margin = new Thickness(2, 0, 2, 2);
            _gpuDriverBoostToggle.Checked += (s, e) =>
            {
                SaveBoolSetting("GpuDriverBoost", true);
                _lastLoggedAmdBoostKey = null;
                UpdateBoostVisuals();
                AwaitUi(ApplyGpuDriverBoostSettingAsync());
            };
            _gpuDriverBoostToggle.Unchecked += (s, e) =>
            {
                SaveBoolSetting("GpuDriverBoost", false);
                _lastLoggedAmdBoostKey = null;
                UpdateBoostVisuals();
                AwaitUi(ApplyGpuDriverBoostSettingAsync());
            };
            stack.Children.Add(_gpuDriverBoostToggle);

            _gpuDriverBoostInfoText = new TextBlock
            {
                Text = "Detecting GPU driver API...",
                FontSize = 10.5,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 0, 2, 2)
            };
            stack.Children.Add(_gpuDriverBoostInfoText);

            var boostScroll = new ScrollViewer
            {
                Content = stack,
                MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 100),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            return BuildPopupCard(target, boostScroll);
        }

        private Popup BuildSettingsPopup(UIElement target)
        {
            var stack = new StackPanel { Width = 310 };

            stack.Children.Add(new TextBlock
            {
                Text = "Settings",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(2, 0, 2, 10)
            });

            stack.Children.Add(CreateGroupLabel("AFK accounts"));

            // AFK Window Size toggle + segmented picker
            _afkAutoResizeToggle = CreateModernSwitch(
                "Auto-resize AFK windows",
                ReadBoolSetting("AfkAutoResize", true),
                "Automatically resize AFK Saver windows to the compact preset below");
            _afkAutoResizeToggle.Margin = new Thickness(2, 0, 2, 6);
            var afkSizePicker = BuildAfkSizeSegmentPicker();
            afkSizePicker.IsEnabled = _afkAutoResizeToggle.IsChecked == true;
            afkSizePicker.Opacity = _afkAutoResizeToggle.IsChecked == true ? 1.0 : 0.45;
            _afkAutoResizeToggle.Checked += (s, e) =>
            {
                SaveBoolSetting("AfkAutoResize", true);
                afkSizePicker.IsEnabled = true;
                afkSizePicker.Opacity = 1.0;
                _sizedAfkWindows.Clear();
                if (_statusAfkSizeText != null) _statusAfkSizeText.Text = "AFK Size: " + _afkWindowSize.Name;
                Log("INFO", "AFK auto-resize enabled (" + _afkWindowSize.Name + ").");
                AwaitUi(RefreshAsync(allowAutoActions: false));
            };
            _afkAutoResizeToggle.Unchecked += (s, e) =>
            {
                SaveBoolSetting("AfkAutoResize", false);
                afkSizePicker.IsEnabled = false;
                afkSizePicker.Opacity = 0.45;
                if (_statusAfkSizeText != null) _statusAfkSizeText.Text = "AFK Size: Keep";
                Log("INFO", "AFK auto-resize disabled — keeping current Roblox window sizes.");
            };
            stack.Children.Add(_afkAutoResizeToggle);
            stack.Children.Add(afkSizePicker);

            ((FrameworkElement)afkSizePicker).Margin = new Thickness(0, 0, 0, 10);

            _afkLowSpecLaunchToggle = AddSwitchSetting(
                stack,
                "AFK launch: Graphics 1 & 30 FPS cap",
                "AfkLowSpecLaunch",
                true,
                "Temporarily sets Roblox Graphics=1 and 30 FPS when launching AFK accounts, then restores Main settings",
                "Low-spec AFK launch (Graphics 1, 30 FPS) enabled.",
                "Low-spec AFK launch disabled.",
                new Thickness(2, 0, 2, 8),
                null);

            _afkCpuCapToggle = AddSwitchSetting(
                stack,
                "Hard CPU cap (8%) + Core Affinity",
                "AfkCpuCapEnabled",
                true,
                "Limits AFK Saver Roblox processes to 8% CPU on last cores (dramatically cuts FPS, heat & GPU load)",
                null,
                null,
                new Thickness(2, 0, 2, 8),
                _ => AwaitUi(ReapplyAfkCpuCapToAllAsync()));

            _afkAutoMinimizeToggle = AddSwitchSetting(
                stack,
                "Auto-minimize AFK windows (~0% GPU)",
                "AfkAutoMinimize",
                false,
                "Minimizes non-docked AFK windows for maximum GPU savings (pauses live sidebar preview until woken)",
                "Auto-minimize AFK windows enabled.",
                "Auto-minimize AFK windows disabled.",
                new Thickness(2, 0, 2, 8),
                en =>
                {
                    _autoMinimizedAfkWindows.Clear();
                    if (en) AwaitUi(RefreshAsync(allowAutoActions: false));
                });

            _autoAfkToggle = AddSwitchSetting(
                stack,
                "Auto AFK Saver for new accounts",
                "AutoAfkSaver",
                false,
                "Automatically set newly launched Roblox clients (after Main) to AFK Saver",
                "Auto AFK Saver enabled.",
                "Auto AFK Saver disabled.",
                new Thickness(2, 0, 2, 8),
                null);

            _autoTrimAfkToggle = AddSwitchSetting(
                stack,
                "Auto-trim AFK RAM every 60s",
                "AutoTrimAfkRam",
                true,
                "Periodically reclaim idle RAM from non-focused AFK Saver accounts and RoMulti",
                "Auto-trim AFK RAM enabled.",
                "Auto-trim AFK RAM disabled.",
                new Thickness(2, 0, 2, 8),
                null);

            var launchAfkBtn = CreateButton("Launch AFK account", Icons.Plus, TealBg, TealAccent, TealAccent);
            launchAfkBtn.FontWeight = FontWeights.SemiBold;
            launchAfkBtn.Margin = new Thickness(0, 4, 0, 0);
            launchAfkBtn.ToolTip = "Launch a new Roblox instance with Graphics 1 & 30 FPS cap without changing your Main settings";
            launchAfkBtn.Click += (s, e) =>
            {
                _settingsPopup.IsOpen = false;
                AwaitUi(LaunchNewRobloxAsync(forceLowSpec: true));
            };
            stack.Children.Add(launchAfkBtn);

            stack.Children.Add(CreateDivider(12, 10));
            stack.Children.Add(CreateGroupLabel("Alerts, keys and locks"));

            _disconnectAlertsToggle = CreateModernSwitch(
                "Crash & Disconnect alerts",
                ReadBoolSetting("DisconnectAlertsEnabled", true),
                "Notify when a Roblox account crashes or disconnects (reads Roblox logs read-only)");
            _disconnectAlertsToggle.Checked += (s, e) => { SaveBoolSetting("DisconnectAlertsEnabled", true); Log("INFO", "Crash & Disconnect alerts enabled."); };
            _disconnectAlertsToggle.Unchecked += (s, e) => { SaveBoolSetting("DisconnectAlertsEnabled", false); Log("INFO", "Crash & Disconnect alerts disabled."); };
            var webhookBtn = CreateButton(
                string.IsNullOrWhiteSpace(_discordWebhookUrl) ? "Webhook" : "Webhook set",
                string.IsNullOrWhiteSpace(_discordWebhookUrl) ? BgElevated : StatusGreenBg,
                string.IsNullOrWhiteSpace(_discordWebhookUrl) ? TextSecondary : StatusGreen,
                string.IsNullOrWhiteSpace(_discordWebhookUrl) ? BorderSubtle : StatusGreen);
            webhookBtn.Padding = new Thickness(8, 2, 8, 2);
            webhookBtn.FontSize = 11;
            webhookBtn.ToolTip = "Optional Discord Webhook URL for crash & disconnect alerts";
            webhookBtn.Click += (s, e) =>
            {
                _settingsPopup.IsOpen = false;
                PromptDiscordWebhookDialog(webhookBtn);
            };
            stack.Children.Add(MakeHeaderGrid(_disconnectAlertsToggle, webhookBtn, new Thickness(2, 0, 2, 8)));

            _globalHotkeysToggle = AddSwitchSetting(
                stack,
                "Global hotkeys (Ctrl+Alt+1..4 / P / M)",
                "GlobalHotkeysEnabled",
                true,
                "Ctrl+Alt+1..4 focus accounts, Ctrl+Alt+P pause/resume Anti-AFK, Ctrl+Alt+M mute/unmute",
                "Global hotkeys enabled (Ctrl+Alt+1..4, P, M).",
                "Global hotkeys disabled.",
                new Thickness(2, 0, 2, 8),
                enabled =>
                {
                    if (enabled) RegisterGlobalHotkeys();
                    else UnregisterGlobalHotkeys();
                });

            _includeMutexToggle = AddSwitchSetting(
                stack,
                "Also close legacy singleton mutex",
                "IncludeLegacyMutex",
                true,
                "Close ROBLOX_singletonMutex alongside ROBLOX_singletonEvent",
                null,
                null,
                new Thickness(2, 0, 2, 8),
                _ => AwaitUi(RefreshAsync(allowAutoActions: false, forceHandleScan: true)));

            stack.Children.Add(CreateDivider(8, 10));
            stack.Children.Add(CreateGroupLabel("Arrange windows"));

            var tileGridBtn = CreateButton("Tile Grid", BgElevated, TextPrimary, BorderSubtle);
            tileGridBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.AutoGrid); };
            var tileSideBtn = CreateButton("Side-by-Side", BgElevated, TextPrimary, BorderSubtle);
            tileSideBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.SideBySide); };
            stack.Children.Add(MakeEqualPairGrid(tileGridBtn, tileSideBtn, 8, new Thickness(0)));

            var stripBtn = CreateButton("Main + AFK Strip", BgElevated, TextPrimary, BorderSubtle);
            stripBtn.ToolTip = "Place Main large on the left (74%) and stack AFK accounts neatly on the right strip";
            stripBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.MainAndAfkStrip); };
            var mon2Btn = CreateButton("AFK to 2nd Monitor", BgElevated, TextPrimary, BorderSubtle);
            mon2Btn.ToolTip = "Move all AFK Saver windows neatly onto your secondary monitor";
            mon2Btn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.AfkToSecondMonitor); };
            stack.Children.Add(MakeEqualPairGrid(stripBtn, mon2Btn, 8, new Thickness(0, 6, 0, 0)));

            stack.Children.Add(CreateDivider(12, 10));
            stack.Children.Add(CreateGroupLabel("RoMulti"));

            var trayBtn = CreateButton("Minimize to Tray", BgElevated, TextPrimary, BorderSubtle);
            trayBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; HideToTray(); };
            bool isAdmin = RobloxHandleEngine.IsRunningAsAdmin();
            var adminBtn = CreateButton(
                isAdmin ? "Running as Admin" : "Run as Admin",
                isAdmin ? StatusGreenBg : BgElevated,
                isAdmin ? StatusGreen : TextPrimary,
                isAdmin ? StatusGreen : BorderSubtle);
            adminBtn.IsEnabled = !isAdmin;
            adminBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; RestartAsAdmin(); };
            stack.Children.Add(MakeEqualPairGrid(trayBtn, adminBtn, 8, new Thickness(0)));

            _checkUpdateBtn = CreateButton("Check for Updates (v" + Program.Version + ")", BgElevated, AccentBlue, BorderSubtle);
            _checkUpdateBtn.Margin = new Thickness(0, 6, 0, 0);
            _checkUpdateBtn.ToolTip = "Check GitHub Releases (NoOnesZ/RoMulti-RobloxInstance) and update RoMulti in-app";
            _checkUpdateBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; AwaitUi(CheckAppUpdateAsync(silent: false)); };
            stack.Children.Add(_checkUpdateBtn);

            var settingsScroll = new ScrollViewer
            {
                Content = stack,
                MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 100),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            return BuildPopupCard(target, settingsScroll);
        }

        private Popup BuildGamesPopup(UIElement target)
        {
            var stack = new StackPanel { Width = 326 };

            var addBtn = CreateButton("Add", Icons.Plus, AccentBlueBg, AccentBlue, AccentBlue);
            addBtn.Padding = new Thickness(9, 2, 9, 2);
            addBtn.FontSize = 11.5;
            addBtn.Click += (s, e) =>
            {
                _gamesPopup.IsOpen = false;
                PromptAddBookmarkDialog();
            };

            stack.Children.Add(MakeHeaderGrid(
                new TextBlock
                {
                    Text = "Saved games",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                },
                addBtn,
                new Thickness(2, 0, 2, 8)));

            _gamesListPanel = new StackPanel();
            var scroll = new ScrollViewer
            {
                Content = _gamesListPanel,
                MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            stack.Children.Add(scroll);
            RebuildGamesBookmarkList();

            return BuildPopupCard(target, stack);
        }

        private void RebuildGamesBookmarkList()
        {
            if (_gamesListPanel == null) return;
            _gamesListPanel.Children.Clear();

            if (_gameBookmarks.Count == 0)
            {
                _gamesListPanel.Children.Add(new TextBlock
                {
                    Text = "No saved games yet.\nPress Add to save a Roblox game URL, Place ID, or Private Server link for 1-click launch.",
                    FontSize = 11.5,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 4, 2, 4)
                });
                return;
            }

            foreach (var bookmark in _gameBookmarks.ToList())
            {
                var bm = bookmark;
                string uri;
                string pidText;
                GameBookmarkStore.TryBuildLaunchUri(bm.RawTarget, out uri, out pidText);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = bm.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                info.Children.Add(new TextBlock
                {
                    Text = !string.IsNullOrEmpty(pidText) ? ("Place " + pidText) : "Private Server / Link",
                    FontSize = 10.5,
                    Foreground = TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var mainBtn = CreateButton("Main", AccentBlueBg, AccentBlue, AccentBlue);
                mainBtn.Padding = new Thickness(7, 2, 7, 2);
                mainBtn.FontSize = 11;
                mainBtn.Margin = new Thickness(0, 0, 4, 0);
                mainBtn.Click += (s, e) => { _gamesPopup.IsOpen = false; AwaitUi(LaunchGameBookmarkAsync(bm, forceLowSpec: false)); };
                actions.Children.Add(mainBtn);

                var afkBtn = CreateButton("AFK", TealBg, TealAccent, TealAccent);
                afkBtn.Padding = new Thickness(7, 2, 7, 2);
                afkBtn.FontSize = 11;
                afkBtn.Margin = new Thickness(0, 0, 4, 0);
                afkBtn.ToolTip = "Launch into this game/server with Low-Spec Graphics 1 / 30 FPS preset";
                afkBtn.Click += (s, e) => { _gamesPopup.IsOpen = false; AwaitUi(LaunchGameBookmarkAsync(bm, forceLowSpec: true)); };
                actions.Children.Add(afkBtn);

                Button delBtn = _palette.CreateIconButton(Icons.Remove, "Remove " + bm.Name + " from the saved games");
                delBtn.Click += (s, e) =>
                {
                    _gameBookmarks.Remove(bm);
                    GameBookmarkStore.Save(_gameBookmarks);
                    RebuildGamesBookmarkList();
                };
                actions.Children.Add(delBtn);

                var rowCard = new Border
                {
                    Background = BgElevated,
                    BorderBrush = BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 6),
                    Child = MakeHeaderGrid(info, actions, new Thickness(0))
                };
                _gamesListPanel.Children.Add(rowCard);
            }
        }

        private void PromptAddBookmarkDialog()
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = "Bookmark Name", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 0, 0, 4) });
            var nameBox = CreateThemedTextBox("");
            body.Children.Add(nameBox);

            body.Children.Add(new TextBlock { Text = "Roblox Game URL, Private Server Link, or Place ID", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 10, 0, 4) });
            var urlBox = CreateThemedTextBox("");
            body.Children.Add(urlBox);

            var errText = new TextBlock { FontSize = 11, Foreground = StatusRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
            body.Children.Add(errText);

            ShowModalInputDialog("Add Game / Private Server Bookmark", 440, body, "Save Bookmark", () => nameBox.Focus(), () =>
            {
                string uri, pidText;
                if (string.IsNullOrWhiteSpace(nameBox.Text))
                {
                    errText.Text = "Enter a short name for this bookmark.";
                    errText.Visibility = Visibility.Visible;
                    return false;
                }
                if (!GameBookmarkStore.TryBuildLaunchUri(urlBox.Text, out uri, out pidText))
                {
                    errText.Text = "Paste a valid Roblox game URL, Private Server share link, roblox:// link, or numeric Place ID.";
                    errText.Visibility = Visibility.Visible;
                    return false;
                }
                _gameBookmarks.Add(new GameBookmark { Name = nameBox.Text.Trim(), RawTarget = urlBox.Text.Trim() });
                GameBookmarkStore.Save(_gameBookmarks);
                RebuildGamesBookmarkList();
                Log("OK", "Saved game bookmark '" + nameBox.Text.Trim() + "'.");
                return true;
            });
        }

        private void PromptDiscordWebhookDialog(Button webhookBtn)
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock
            {
                Text = "Paste a Discord Webhook URL to receive Crash & Disconnect alerts (leave empty to disable).",
                FontSize = 12,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var tb = CreateThemedTextBox(_discordWebhookUrl);
            body.Children.Add(tb);

            var errText = new TextBlock { FontSize = 11, Foreground = StatusRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
            body.Children.Add(errText);

            ShowModalInputDialog("Discord Webhook (Optional)", 440, body, "Save", () => { tb.Focus(); tb.SelectAll(); }, () =>
            {
                string val = (tb.Text ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(val) && !RobloxLogWatcher.IsValidDiscordWebhookUrl(val))
                {
                    errText.Text = "Enter a valid HTTPS Discord Webhook URL (https://discord.com/api/webhooks/...) or leave empty to disable.";
                    errText.Visibility = Visibility.Visible;
                    return false;
                }
                _discordWebhookUrl = val;
                SaveStringSetting("DiscordWebhookUrl", val);
                bool hasHook = !string.IsNullOrWhiteSpace(val);
                SetButtonStyle(webhookBtn,
                    hasHook ? "Webhook set" : "Webhook",
                    hasHook ? StatusGreenBg : BgElevated,
                    hasHook ? StatusGreen : TextSecondary,
                    hasHook ? StatusGreen : BorderSubtle);
                Log("INFO", hasHook ? "Discord Webhook saved for Crash/Disconnect alerts." : "Discord Webhook cleared.");
                return true;
            });
        }

        private bool PrepareLaunchGraphics(bool applyLowSpec, bool logMainPresetApplied)
        {
            if (_performanceModeToggle != null && _performanceModeToggle.IsChecked == true)
                AfkOptimizer.EnsureHighPerformanceGpuPreference(RobloxHandleEngine.FindLatestRobloxPlayerExe());

            if (applyLowSpec)
            {
                string swapNote;
                bool swapped = RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(30, out swapNote);
                if (!swapped && !string.IsNullOrEmpty(swapNote)) Log("WARN", swapNote);
                return swapped;
            }

            if (!string.Equals(_mainLowEndPreset, "Off", StringComparison.OrdinalIgnoreCase))
            {
                int gfx = _mainLowEndPreset == "G1_45" ? 1 : _mainLowEndPreset == "G3_60" ? 3 : 2;
                int fps = _mainFpsCap >= 60 ? _mainFpsCap : (_mainLowEndPreset == "G1_45" ? 45 : 60);
                string presetNote;
                if (RobloxGraphicsSettings.ApplyMainSmoothSettings(gfx, fps, out presetNote))
                {
                    if (logMainPresetApplied)
                        Log("OK", string.Format("Applied Main launch preset (Graphics {0}, {1} FPS, ReducedMotion).", gfx, fps));
                }
                else if (!string.IsNullOrEmpty(presetNote))
                {
                    Log("WARN", presetNote);
                }
            }
            else if (_mainFpsCap >= 60)
            {
                string fpsNote;
                if (RobloxGraphicsSettings.ApplyMainFpsCap(_mainFpsCap, out fpsNote))
                {
                    if (logMainPresetApplied)
                        Log("OK", string.Format("Applied Main FPS cap ({0} FPS).", _mainFpsCap));
                }
                else if (!string.IsNullOrEmpty(fpsNote))
                {
                    Log("WARN", fpsNote);
                }
            }
            return false;
        }

        private void CompleteLaunchGraphics(bool ok, bool swappedXml, int pid, DateTime startTimeUtc, string okLowSpecMsg, string okNormalMsg, string errMsg)
        {
            if (swappedXml)
            {
                if (ok)
                {
                    RobloxGraphicsSettings.HoldPreset(pid, startTimeUtc, error => LogFromAnyThread("WARN", error));
                    Log("OK", okLowSpecMsg);
                }
                else
                {
                    string err = RobloxGraphicsSettings.EndTemporaryLowSpecLaunch();
                    if (err != null) Log("WARN", err);
                    Log("ERR", errMsg);
                }
            }
            else
            {
                Log(ok ? "OK" : "ERR", ok ? okNormalMsg : errMsg);
            }
        }

        private async Task LaunchGameBookmarkAsync(GameBookmark bm, bool forceLowSpec)
        {
            string uri, placeId;
            if (!GameBookmarkStore.TryBuildLaunchUri(bm.RawTarget, out uri, out placeId))
            {
                Log("ERR", "Invalid game bookmark target for '" + bm.Name + "'.");
                return;
            }

            var lockedPids = _latestScan.Where(x => x.State == SingletonState.Locked).Select(x => x.ProcessId).ToList();
            if (lockedPids.Count > 0)
            {
                bool includeMutex = _includeMutexToggle.IsChecked == true;
                await Task.Run(() =>
                {
                    foreach (int pid in lockedPids)
                        _engine.UnlockInstance(pid, includeMutex);
                });
                if (_closed) return;
                Log("OK", "Unlocked running account(s) before launching '" + bm.Name + "'.");
            }

            if (!uri.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase))
            {
                if (_performanceModeToggle != null && _performanceModeToggle.IsChecked == true)
                    AfkOptimizer.EnsureHighPerformanceGpuPreference(RobloxHandleEngine.FindLatestRobloxPlayerExe());

                string browserMessage;
                int browserPid;
                DateTime browserStart;
                bool opened = RobloxHandleEngine.LaunchRobloxUri(uri, out browserMessage, out browserPid, out browserStart);
                Log(opened ? "INFO" : "ERR", opened
                    ? "Bookmark opened in the browser. Set the role after Roblox joins."
                    : browserMessage);
                if (opened && !_closed) AwaitUi(RefreshAsync(allowAutoActions: false));
                return;
            }

            bool swappedXml = PrepareLaunchGraphics(forceLowSpec, logMainPresetApplied: false);

            string msg;
            int launchedPid;
            DateTime startedAt;
            bool ok = RobloxHandleEngine.LaunchRobloxUri(uri, out msg, out launchedPid, out startedAt);
            if (ok && launchedPid != 0)
            {
                _pendingBookmarkRoles[launchedPid] = new SavedInstanceSession
                {
                    ProcessId = launchedPid,
                    StartTimeUtcTicks = startedAt.Ticks,
                    Role = forceLowSpec ? InstanceRole.AfkSaver : InstanceRole.Main
                };
            }
            else if (ok)
            {
                Log("WARN", "Windows did not identify the launched Roblox client. Set the bookmark role manually if needed.");
            }

            CompleteLaunchGraphics(
                ok,
                swappedXml,
                launchedPid,
                startedAt,
                "Launched '" + bm.Name + "' in AFK Low-Spec mode (Graphics 1 / 30 FPS).",
                "Launched '" + bm.Name + "'.",
                msg);

            if (ok && !_closed) AwaitUi(RefreshAsync(allowAutoActions: false));
        }

        private static int NormalizeMainFpsCap(int value)
        {
            int[] allowed = { 0, 60, 120, 144, 165, 240, 360 };
            for (int i = 0; i < allowed.Length; i++)
            {
                if (allowed[i] == value) return value;
            }
            return 0;
        }

        private string GetMainFpsCapHint(int fps)
        {
            if (fps <= 0) return "Uses Roblox's own FramerateCap setting (no override).";
            if (fps > 240) return "Writes FramerateCap=" + fps + " to GlobalBasicSettings_13.xml (next launch; >240 depends on Roblox client & V-Sync/driver cap).";
            return "Writes FramerateCap=" + fps + " to GlobalBasicSettings_13.xml (takes effect on next Roblox launch).";
        }

        private UIElement BuildMainFpsCapPicker()
        {
            var outer = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
            outer.Children.Add(new TextBlock
            {
                Text = "Main Target FPS Cap (60–360 FPS)",
                FontSize = 11,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 0, 0, 4)
            });

            int[] values = { 0, 60, 120, 144, 165, 240, 360 };
            string[] labels = { "Auto", "60", "120", "144", "165", "240", "360" };
            string[] tips =
            {
                "Do not override Roblox FramerateCap",
                "Cap Main Roblox to 60 FPS",
                "Cap Main Roblox to 120 FPS",
                "Cap Main Roblox to 144 FPS",
                "Cap Main Roblox to 165 FPS",
                "Cap Main Roblox to 240 FPS (official Roblox max)",
                "Write 360 FPS cap to GlobalBasicSettings_13.xml (high-refresh monitors)"
            };
            outer.Children.Add(BuildSegmentedPicker(
                "MainFpsCapGroup",
                _mainFpsCap,
                values,
                labels,
                tips,
                fps =>
                {
                    if (_mainFpsCap == fps) return;
                    _mainFpsCap = fps;
                    SaveIntSetting("MainFpsCap", fps);
                    if (_mainFpsCapInfoText != null) _mainFpsCapInfoText.Text = GetMainFpsCapHint(fps);
                    UpdateBoostVisuals();
                    if (fps <= 0)
                    {
                        _pendingMainFpsCapSync = false;
                        Log("INFO", "Main FPS cap set to Auto (Roblox default).");
                        AwaitUi(RefreshAsync(allowAutoActions: false));
                    }
                    else
                    {
                        AwaitUi(ApplyMainFpsCapNowAsync());
                    }
                },
                minHeight: 24,
                fontSize: 10.5,
                itemPadding: new Thickness(2, 2, 2, 2)));

            _mainFpsCapInfoText = new TextBlock
            {
                Text = GetMainFpsCapHint(_mainFpsCap),
                FontSize = 10.5,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            outer.Children.Add(_mainFpsCapInfoText);
            return outer;
        }

        private async Task ApplyMainFpsCapNowAsync()
        {
            await _updateGate.WaitAsync();
            try
            {
                if (_closed) return;
                int targetFps = _mainFpsCap;
                if (targetFps < 60)
                {
                    _pendingMainFpsCapSync = false;
                    return;
                }

                string note = null;
                bool ok = await Task.Run(() => RobloxGraphicsSettings.ApplyMainFpsCap(targetFps, out note));
                if (_closed) return;
                if (ok)
                {
                    _pendingMainFpsCapSync = false;
                    Log("OK", string.Format("Main FPS cap set to {0} FPS in Roblox settings (takes effect on next Roblox launch).", targetFps));
                }
                else
                {
                    _pendingMainFpsCapSync = RobloxGraphicsSettings.IsTemporaryLowSpecSwapActive;
                    if (!string.IsNullOrEmpty(note))
                        Log("WARN", _pendingMainFpsCapSync ? (note + " Will apply automatically once AFK launch completes.") : note);
                }
            }
            finally
            {
                _updateGate.Release();
            }

            if (!_closed)
                await RefreshAsync(allowAutoActions: false);
        }

        private void UpdateBoostVisuals()
        {
            bool perfOn = _performanceModeToggle != null && _performanceModeToggle.IsChecked == true;
            bool fpsOn = _mainFpsCap >= 60;
            bool cpuOn = !string.Equals(_cpuBoostMode, "Auto", StringComparison.OrdinalIgnoreCase);
            bool gpuOn = _gpuDriverBoostToggle != null && _gpuDriverBoostToggle.IsChecked == true;
            bool presetOn = !string.Equals(_mainLowEndPreset, "Off", StringComparison.OrdinalIgnoreCase);
            bool anyActive = perfOn || fpsOn || cpuOn || gpuOn || presetOn;

            if (_boostStatusText != null)
            {
                if (!anyActive)
                {
                    _boostStatusText.Text = "Off";
                    _boostStatusText.Foreground = TextSecondary;
                }
                else
                {
                    _boostStatusText.Text = fpsOn ? ("Active · " + _mainFpsCap + " FPS") : "Active";
                    _boostStatusText.Foreground = AccentBlue;
                }
            }

            if (_boostMenuBtn != null)
            {
                SetButtonStyle(
                    _boostMenuBtn,
                    "Boost",
                    anyActive ? AccentBlueBg : BgElevated,
                    anyActive ? AccentBlue : TextPrimary,
                    anyActive ? AccentBlue : BorderSubtle);
            }
        }

        private UIElement BuildMainLowEndPresetPicker()
        {
            var outer = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
            outer.Children.Add(new TextBlock
            {
                Text = "Low-End Main graphics preset",
                FontSize = 11,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 0, 0, 4)
            });

            string[] keys = { "Off", "G1_45", "G2_60", "G3_60" };
            string[] labels = { "Off", "G1 · 45", "G2 · 60", "G3 · 60" };
            string[] tips =
            {
                "Do not change Main Roblox graphics quality on launch",
                "Graphics Level 1 + ReducedMotion (45 FPS default unless 60–360 FPS cap is selected above)",
                "Graphics Level 2 + ReducedMotion (60 FPS default unless 60–360 FPS cap is selected above)",
                "Graphics Level 3 + ReducedMotion (60 FPS default unless 60–360 FPS cap is selected above)"
            };
            string currentKey = keys.FirstOrDefault(k => string.Equals(k, _mainLowEndPreset, StringComparison.OrdinalIgnoreCase)) ?? "Off";
            outer.Children.Add(BuildSegmentedPicker(
                "MainLowEndPresetGroup",
                currentKey,
                keys,
                labels,
                tips,
                key =>
                {
                    if (string.Equals(_mainLowEndPreset, key, StringComparison.OrdinalIgnoreCase)) return;
                    _mainLowEndPreset = key;
                    SaveStringSetting("MainLowEndPreset", key);
                    UpdateBoostVisuals();
                    int idx = Array.IndexOf(keys, key);
                    Log("INFO", "Low-End Main graphics preset set to " + (idx >= 0 ? labels[idx] : key) + ".");
                },
                minHeight: 24,
                fontSize: 11,
                itemPadding: new Thickness(3, 2, 3, 2)));
            return outer;
        }

        private UIElement BuildCpuBoostModePicker()
        {
            var outer = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
            outer.Children.Add(new TextBlock
            {
                Text = "CPU Turbo Boost (Windows PERFBOOSTMODE)",
                FontSize = 11,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 0, 0, 4)
            });

            string[] keys = { "Auto", "Aggressive", "CoolAfk" };
            string[] labels = { "Auto", "Aggressive", "Cool AFK" };
            string[] tips =
            {
                "Keep your system's default Windows CPU boost setting (no changes)",
                "Sets hidden Windows PERFBOOSTMODE=Aggressive while Main Roblox runs for maximum single-core boost (auto-restores on close/idle; may require Run as Admin)",
                "Disables CPU Turbo Boost (PERFBOOSTMODE=Disabled) while Roblox runs to lower laptop heat & fan noise during long AFK sessions (auto-restores on close/idle)"
            };
            string currentKey = keys.FirstOrDefault(k => string.Equals(k, _cpuBoostMode, StringComparison.OrdinalIgnoreCase)) ?? "Auto";
            outer.Children.Add(BuildSegmentedPicker(
                "CpuBoostModeGroup",
                currentKey,
                keys,
                labels,
                tips,
                key =>
                {
                    if (string.Equals(_cpuBoostMode, key, StringComparison.OrdinalIgnoreCase)) return;
                    _cpuBoostMode = key;
                    SaveStringSetting("CpuBoostMode", key);
                    _lastLoggedCpuBoostKey = null;
                    UpdateBoostVisuals();
                    int idx = Array.IndexOf(keys, key);
                    string label = idx >= 0 ? labels[idx] : key;
                    Log("INFO", key == "Auto"
                        ? "CPU Turbo Boost set to Auto (restoring Windows default)."
                        : "CPU Turbo Boost set to " + label + " (applies while Roblox is running).");
                    AwaitUi(RefreshAsync(allowAutoActions: false));
                },
                minHeight: 24,
                fontSize: 11,
                itemPadding: new Thickness(3, 2, 3, 2)));
            return outer;
        }

        private async Task RefreshGpuCapabilityCaptionAsync()
        {
            GpuBoostCapability cap = await Task.Run(() => GpuBoostEngine.DetectCapability());
            if (_closed || _gpuDriverBoostInfoText == null || cap == null) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_closed && _gpuDriverBoostInfoText != null)
                    _gpuDriverBoostInfoText.Text = cap.Summary;
            });
        }

        private async Task ApplyGpuDriverBoostSettingAsync()
        {
            await _updateGate.WaitAsync();
            try
            {
                if (_closed) return;
                bool enable = _gpuDriverBoostToggle != null && _gpuDriverBoostToggle.IsChecked == true;
                _nvidiaDrsSyncedForSession = true;

                GpuBoostCapability cap = await Task.Run(() => GpuBoostEngine.DetectCapability());
                if (_closed) return;

                if (enable)
                {
                    await Task.Run(() =>
                    {
                        string exe = RobloxHandleEngine.FindLatestRobloxPlayerExe();
                        AfkOptimizer.EnsureHighPerformanceGpuPreference(exe);
                    });
                    if (_closed) return;
                }

                if (cap != null && cap.HasNvidiaDrs)
                {
                    string nvDetail = null;
                    bool nvNeedsAdmin = false;
                    bool nvOk = await Task.Run(() => GpuBoostEngine.ApplyNvidiaRobloxBoost(enable, out nvDetail, out nvNeedsAdmin));
                    if (_closed) return;
                    if (!string.IsNullOrEmpty(nvDetail))
                        Log(nvOk ? "OK" : "WARN", nvDetail);
                }
                else if (cap != null && !cap.HasAmdAdlx)
                {
                    Log("INFO", enable
                        ? "GPU Driver Boost enabled (using Windows DirectX High-Perf GPU preference; no NVIDIA/AMD driver API detected)."
                        : "GPU Driver Boost disabled.");
                }

                if (cap != null && cap.HasAmdAdlx && !enable)
                {
                    string amdDetail = null;
                    bool amdOk = await Task.Run(() => AfkOptimizer.SetAmdGpuBoostActive(false, out amdDetail));
                    if (_closed) return;
                    if (!string.IsNullOrEmpty(amdDetail))
                        Log(amdOk ? "INFO" : "WARN", amdDetail);
                }
            }
            finally
            {
                _updateGate.Release();
            }

            if (!_closed)
                await RefreshAsync(allowAutoActions: false);
        }

        private UIElement BuildWorkspacePages()
        {
            var pages = new Grid { Margin = new Thickness(14, 12, 14, 12) };
            var windows = BuildWindowOverview();
            var instances = BuildInstanceManagement();
            var extensions = BuildExtensionsPage();
            instances.Visibility = Visibility.Collapsed;
            extensions.Visibility = Visibility.Collapsed;
            pages.Children.Add(windows);
            pages.Children.Add(instances);
            pages.Children.Add(extensions);

            _windowsTab.Checked += (s, e) =>
            {
                instances.Visibility = Visibility.Collapsed;
                extensions.Visibility = Visibility.Collapsed;
                windows.Visibility = Visibility.Visible;
                if (_extensionManager != null) _extensionManager.NotifyActiveSelection(null);
                UpdateWindowGrid(_latestScan);
                ResumeWindowsOverview();
            };
            _instancesTab.Checked += (s, e) =>
            {
                SuspendWindowsOverview();
                windows.Visibility = Visibility.Collapsed;
                extensions.Visibility = Visibility.Collapsed;
                instances.Visibility = Visibility.Visible;
                if (_extensionManager != null) _extensionManager.NotifyActiveSelection(null);
                AwaitUi(RefreshAsync(allowAutoActions: false, forceHandleScan: true));
            };
            _extensionsTab.Checked += (s, e) =>
            {
                SuspendWindowsOverview();
                windows.Visibility = Visibility.Collapsed;
                instances.Visibility = Visibility.Collapsed;
                extensions.Visibility = Visibility.Visible;
                RebuildExtensionsSidebar();
                RefreshSelectedExtensionView();
                if (_extensionManager != null) _extensionManager.NotifyActiveSelection(_selectedExtensionId);
            };

            return pages;
        }

        private Grid BuildInstanceManagement()
        {
            var workspace = new Grid();
            workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.25, GridUnitType.Star) });
            workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.85, GridUnitType.Star) });

            var instances = BuildInstancesCard();
            Grid.SetRow(instances, 0);
            workspace.Children.Add(instances);

            var handles = BuildHandlesCard();
            Grid.SetRow(handles, 1);
            workspace.Children.Add(handles);
            return workspace;
        }

        private UIElement BuildInstancesCard()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "Running Accounts",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary
            });
            _instancesSummaryText = new TextBlock
            {
                Text = "Select an account to manage it.",
                FontSize = 12,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 1, 0, 0)
            };
            titleStack.Children.Add(_instancesSummaryText);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var unlockSelBtn = CreateButton("Unlock", Icons.Unlock, BgElevated, TextPrimary, BorderSubtle);
            unlockSelBtn.Margin = new Thickness(0, 0, 6, 0);
            unlockSelBtn.Click += (s, e) => AwaitUi(UnlockSelectedAsync());
            btnRow.Children.Add(unlockSelBtn);

            _toggleAfkBtn = CreateButton("Set AFK Saver", TealBg, TealAccent, TealAccent);
            _toggleAfkBtn.Margin = new Thickness(0, 0, 6, 0);
            _toggleAfkBtn.Click += (s, e) => AwaitUi(ToggleSelectedRoleAsync());
            btnRow.Children.Add(_toggleAfkBtn);

            var trimNowBtn = CreateButton("Trim RAM", Icons.Memory, BgElevated, TextPrimary, BorderSubtle);
            trimNowBtn.Margin = new Thickness(0, 0, 6, 0);
            trimNowBtn.ToolTip = "Trim working set RAM of the selected account and all AFK Saver accounts";
            trimNowBtn.Click += (s, e) =>
            {
                var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
                AwaitUi(OptimizeRamNowAsync(selected != null ? (int?)selected.ProcessId : null));
            };
            btnRow.Children.Add(trimNowBtn);

            var focusBtn = CreateButton("Focus", Icons.Focus, BgElevated, TextPrimary, BorderSubtle);
            focusBtn.Margin = new Thickness(0, 0, 6, 0);
            focusBtn.Click += (s, e) => FocusSelected();
            btnRow.Children.Add(focusBtn);

            var renameBtn = CreateButton("Rename", Icons.Rename, BgElevated, TextPrimary, BorderSubtle);
            renameBtn.Margin = new Thickness(0, 0, 6, 0);
            renameBtn.Click += (s, e) => RenameSelected();
            btnRow.Children.Add(renameBtn);

            var killBtn = CreateQuietButton("Close App", Icons.Close, StatusRed);
            killBtn.Margin = new Thickness(6, 0, 0, 0);
            killBtn.Click += (s, e) => AwaitUi(KillSelectedAsync());
            btnRow.Children.Add(killBtn);

            var killAllBtn = CreateQuietButton("Close All", null, StatusRed);
            killAllBtn.Click += (s, e) => AwaitUi(KillAllAsync());
            btnRow.Children.Add(killAllBtn);

            var topGrid = MakeHeaderGrid(titleStack, btnRow, new Thickness(0, 0, 0, 10));
            Grid.SetRow(topGrid, 0);
            grid.Children.Add(topGrid);

            _instancesList = CreateThemedListView();
            _instancesList.ItemsSource = _instances;
            _instancesList.SelectionChanged += (s, e) =>
            {
                if (!_updatingRows) UpdateHandlesPaneFromSelection();
            };
            _instancesList.MouseDoubleClick += (s, e) => FocusSelected();

            var gv = new GridView();
            gv.Columns.Add(CreateTextColumn("Account", "Label", 150, bold: true, mono: false));
            gv.Columns.Add(CreateTextColumn("PID", "ProcessId", 74, bold: false, mono: true));
            gv.Columns.Add(CreateBadgeColumn("Role", 104, "RoleDisplay", "Role",
                v => Equals(v, InstanceRole.AfkSaver) ? TealAccent : AccentBlue,
                v => Equals(v, InstanceRole.AfkSaver) ? TealBg : AccentBlueBg, bordered: true));
            gv.Columns.Add(CreateBadgeColumn("Multi-Instance", 126, "StateDisplay", "State",
                v => GetSingletonBrush(v, true), v => GetSingletonBrush(v, false), bordered: true));
            gv.Columns.Add(CreateTextColumn("Memory", "MemoryDisplay", 86, bold: true, mono: false));
            gv.Columns.Add(CreateTextColumn("CPU", "CpuDisplay", 62, bold: false, mono: true));
            gv.Columns.Add(CreateTextColumn("Audio", "AudioDisplay", 64, bold: true, mono: false,
                foregroundKey: "IsAudioMuted", foregroundSelect: value => Equals(value, true) ? TextSecondary : StatusGreen, fontSize: 11.5));
            gv.Columns.Add(CreateTextColumn("Window", "WindowDisplay", 210, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Profile", "ProfileDisplay", 108, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Anti-AFK", "AntiAfkDisplay", 105, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Uptime", "UptimeDisplay", 90, bold: false, mono: false));
            _instancesList.View = gv;

            UIElement instancesArea = WithEmptyText(_instancesList, "No Roblox is running. Press Launch to open an account.");
            Grid.SetRow(instancesArea, 1);
            grid.Children.Add(instancesArea);

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _selectedProfileText = new TextBlock
            {
                Text = "Select an account to inspect its profile.",
                Foreground = TextSecondary,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            _retryProfileBtn = CreateButton("Retry profile", BgElevated, TextPrimary, BorderSubtle);
            _retryProfileBtn.IsEnabled = false;
            _retryProfileBtn.Margin = new Thickness(12, 0, 0, 0);
            _retryProfileBtn.Click += (s, e) => AwaitUi(RetrySelectedProfileAsync());
            var profileControls = new StackPanel { Orientation = Orientation.Horizontal };
            profileControls.Children.Add(new TextBlock
            {
                Text = "Anti-AFK",
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 7, 0)
            });
            _instanceAntiAfkPicker = new ComboBox
            {
                Width = 136,
                IsEnabled = false,
                VerticalAlignment = VerticalAlignment.Center,
                ItemsSource = new[] { "Default (global)", "Click Only", "Movement", "Off" },
                ToolTip = "Choose the Anti-AFK mode for this instance. The global Pause switch still applies."
            };
            System.Windows.Automation.AutomationProperties.SetName(_instanceAntiAfkPicker, "Instance Anti-AFK mode");
            _instanceAntiAfkPicker.SelectionChanged += (s, e) => SetSelectedAntiAfkOverride();
            profileControls.Children.Add(_instanceAntiAfkPicker);
            profileControls.Children.Add(_retryProfileBtn);
            var profileFooter = MakeHeaderGrid(_selectedProfileText, profileControls, new Thickness(0, 10, 0, 0));
            Grid.SetRow(profileFooter, 2);
            grid.Children.Add(profileFooter);

            return CreateSurfaceCard(grid, new Thickness(14, 12, 14, 12), new Thickness(0, 0, 0, 12));
        }

        private UIElement BuildHandlesCard()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "Singleton Locks & Handles",
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary
            });

            _handlesHeaderSub = new TextBlock
            {
                Text = "Select an account above to inspect its active Roblox singleton locks.",
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 1, 0, 0)
            };
            titleStack.Children.Add(_handlesHeaderSub);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var closeHandleBtn = CreateButton("Close Selected Lock", Icons.Unlock, BgElevated, TextPrimary, BorderSubtle);
            closeHandleBtn.Margin = new Thickness(0, 0, 6, 0);
            closeHandleBtn.Click += (s, e) => AwaitUi(CloseSelectedHandleAsync());
            rightBtns.Children.Add(closeHandleBtn);

            var refreshBtn = CreateButton("Refresh", Icons.Refresh, BgElevated, TextPrimary, BorderSubtle);
            refreshBtn.Click += (s, e) => AwaitUi(RefreshAsync(allowAutoActions: false, forceHandleScan: true));
            rightBtns.Children.Add(refreshBtn);

            var topGrid = MakeHeaderGrid(titleStack, rightBtns, new Thickness(0, 0, 0, 8));
            Grid.SetRow(topGrid, 0);
            grid.Children.Add(topGrid);

            _handlesList = CreateThemedListView();
            _handlesList.ItemsSource = _selectedHandles;

            var gv = new GridView();
            gv.Columns.Add(CreateTextColumn("Handle", "HandleHex", 88, bold: true, mono: true));
            gv.Columns.Add(CreateTextColumn("Type", "TypeName", 76, bold: false, mono: false));
            gv.Columns.Add(CreateBadgeColumn("Lock Type", 128, "RoleTag", "RoleTag",
                v => GetHandleRoleBrush(v as string, true), v => GetHandleRoleBrush(v as string, false), bordered: false));
            gv.Columns.Add(CreateTextColumn("Object Name", "ShortName", 220, bold: true, mono: false));
            gv.Columns.Add(CreateTextColumn("System Path", "FullObjectName", 340, bold: false, mono: true));
            gv.Columns.Add(CreateTextColumn("Access", "AccessHex", 94, bold: false, mono: true));
            _handlesList.View = gv;

            UIElement handlesArea = WithEmptyText(_handlesList, "No locks on this account.");
            Grid.SetRow(handlesArea, 1);
            grid.Children.Add(handlesArea);

            return CreateSurfaceCard(grid, new Thickness(14, 12, 14, 12), new Thickness(0));
        }

        private Border BuildActivityDrawer()
        {
            var drawer = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10),
                Height = 148,
                Visibility = Visibility.Collapsed
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Button closeBtn = _palette.CreateIconButton(Icons.Close, "Close the activity list");
            closeBtn.Click += (s, e) => ToggleActivityDrawer();
            var head = MakeHeaderGrid(
                new TextBlock
                {
                    Text = "Recent Activity",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                },
                closeBtn,
                new Thickness(0, 0, 0, 6));
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            var list = new ListBox
            {
                ItemsSource = _activityEntries,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            var tpl = new DataTemplate();
            var rowFactory = new FrameworkElementFactory(typeof(DockPanel));
            rowFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 2));

            var timeFactory = new FrameworkElementFactory(typeof(TextBlock));
            timeFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Time"));
            timeFactory.SetBinding(TextBlock.ForegroundProperty, ThemePalette.Live(TextSecondary));
            timeFactory.SetValue(TextBlock.FontSizeProperty, 11.5);
            timeFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
            timeFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            timeFactory.SetValue(DockPanel.DockProperty, Dock.Right);
            rowFactory.AppendChild(timeFactory);

            var pillFactory = new FrameworkElementFactory(typeof(Border));
            pillFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            pillFactory.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
            pillFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            pillFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            pillFactory.SetValue(DockPanel.DockProperty, Dock.Left);
            pillFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Level")
            {
                Converter = new CellBrushConverter(v => GetActivityBrush(v as string, foreground: false))
            });

            var levelText = new FrameworkElementFactory(typeof(TextBlock));
            levelText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Level"));
            levelText.SetValue(TextBlock.FontSizeProperty, 10.0);
            levelText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            levelText.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Level")
            {
                Converter = new CellBrushConverter(v => GetActivityBrush(v as string, foreground: true))
            });
            pillFactory.AppendChild(levelText);
            rowFactory.AppendChild(pillFactory);

            var msgFactory = new FrameworkElementFactory(typeof(TextBlock));
            msgFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Message"));
            msgFactory.SetBinding(TextBlock.ForegroundProperty, ThemePalette.Live(TextPrimary));
            msgFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            msgFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            msgFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            rowFactory.AppendChild(msgFactory);

            tpl.VisualTree = rowFactory;
            list.ItemTemplate = tpl;

            Grid.SetRow(list, 1);
            grid.Children.Add(list);
            drawer.Child = grid;
            return drawer;
        }

        private UIElement BuildStatusBar()
        {
            var bar = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 6, 16, 6)
            };

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _statusDot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = TextSecondary,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(_statusDot);

            _statusMainText = new TextBlock
            {
                Text = "Ready — launch Roblox to begin",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(_statusMainText);

            left.Children.Add(new TextBlock
            {
                Text = "  ·  ",
                FontSize = 12,
                Foreground = BorderSubtle,
                VerticalAlignment = VerticalAlignment.Center
            });

            _statusRamText = new TextBlock
            {
                Text = "Checking memory...",
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(_statusRamText);

            left.Children.Add(new TextBlock
            {
                Text = "  ·  ",
                FontSize = 12,
                Foreground = BorderSubtle,
                VerticalAlignment = VerticalAlignment.Center
            });

            _statusAfkSizeText = new TextBlock
            {
                Text = (_afkAutoResizeToggle != null && _afkAutoResizeToggle.IsChecked == true)
                    ? ("AFK Size: " + _afkWindowSize.Name)
                    : "AFK Size: Keep",
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(_statusAfkSizeText);

            _statusAntiAfkSep = new TextBlock
            {
                Text = "  ·  ",
                FontSize = 12,
                Foreground = BorderSubtle,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            left.Children.Add(_statusAntiAfkSep);

            _statusAntiAfkText = new TextBlock
            {
                Text = "",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = StatusGreen,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            left.Children.Add(_statusAntiAfkText);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _statusUpdateBtn = CreateButton("Update", StatusGreenBg, StatusGreen, StatusGreen);
            _statusUpdateBtn.Padding = new Thickness(10, 2, 10, 2);
            _statusUpdateBtn.Margin = new Thickness(0, 0, 6, 0);
            _statusUpdateBtn.FontSize = 11.5;
            _statusUpdateBtn.FontWeight = FontWeights.SemiBold;
            _statusUpdateBtn.Visibility = Visibility.Collapsed;
            _statusUpdateBtn.ToolTip = "A newer RoMulti release is available on GitHub — click to update & restart";
            _statusUpdateBtn.Click += (s, e) => AwaitUi(PromptAndApplyAppUpdateAsync(_availableAppUpdate));
            right.Children.Add(_statusUpdateBtn);

            _optimizeRamBtn = CreateButton("Optimize RAM", Icons.Memory, BgElevated, TealAccent, BorderSubtle);
            _optimizeRamBtn.Padding = new Thickness(10, 2, 10, 2);
            _optimizeRamBtn.Margin = new Thickness(0, 0, 6, 0);
            _optimizeRamBtn.FontSize = 11.5;
            _optimizeRamBtn.ToolTip = "Trim working set RAM of AFK Saver Roblox accounts (or Main when none are AFK) and RoMulti immediately";
            _optimizeRamBtn.Click += (s, e) => AwaitUi(OptimizeRamNowAsync());
            right.Children.Add(_optimizeRamBtn);

            _activityToggleBtn = CreateButton("Activity", Icons.Activity, BgElevated, TextSecondary, BorderSubtle);
            _activityToggleBtn.Padding = new Thickness(10, 2, 10, 2);
            _activityToggleBtn.FontSize = 11.5;
            _activityToggleBtn.ToolTip = "Show or hide recent app events";
            _activityToggleBtn.Click += (s, e) => ToggleActivityDrawer();
            right.Children.Add(_activityToggleBtn);

            bar.Child = MakeHeaderGrid(left, right, new Thickness(0));
            return bar;
        }

        private async Task CheckAppUpdateAsync(bool silent)
        {
            if (_closed || _appUpdateBusy) return;
            _appUpdateBusy = true;
            if (_checkUpdateBtn != null)
            {
                _checkUpdateBtn.IsEnabled = false;
                _checkUpdateBtn.Content = "Checking GitHub...";
            }
            try
            {
                var info = await AppUpdater.CheckForUpdateAsync(_shutdownCts.Token);
                if (_closed) return;

                if (!string.IsNullOrEmpty(info.Error))
                {
                    if (!silent)
                    {
                        var open = MessageBox.Show(
                            this,
                            "Could not check for updates:\n" + info.Error + "\n\nOpen the GitHub Releases page in your browser?",
                            "Check for Updates",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);
                        if (open == MessageBoxResult.Yes)
                            OpenUrlSafely(info.ReleasePageUrl ?? AppUpdater.ReleasesPageUrl);
                    }
                    return;
                }

                if (info.IsUpdateAvailable)
                {
                    _availableAppUpdate = info;
                    if (_statusUpdateBtn != null)
                    {
                        _statusUpdateBtn.Content = "Update v" + info.LatestVersion;
                        _statusUpdateBtn.Visibility = Visibility.Visible;
                    }
                    Log("INFO", "New RoMulti release available on GitHub: v" + info.LatestVersion + ".");
                    if (!silent)
                    {
                        _appUpdateBusy = false;
                        await PromptAndApplyAppUpdateAsync(info);
                        return;
                    }
                }
                else if (!silent)
                {
                    MessageBox.Show(
                        this,
                        "RoMulti v" + Program.Version + " is already up to date (latest on GitHub: v" + info.LatestVersion + ").",
                        "RoMulti Up to Date",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            finally
            {
                _appUpdateBusy = false;
                if (_checkUpdateBtn != null && !_closed)
                {
                    _checkUpdateBtn.IsEnabled = true;
                    _checkUpdateBtn.Content = _availableAppUpdate != null
                        ? ("Update Available (v" + _availableAppUpdate.LatestVersion + ")")
                        : ("Check for Updates (v" + Program.Version + ")");
                }
            }
        }

        private async Task PromptAndApplyAppUpdateAsync(AppUpdateInfo info)
        {
            if (_closed || _appUpdateBusy || info == null || !info.IsUpdateAvailable) return;

            string notes = info.ReleaseNotes ?? "";
            if (notes.Length > 550) notes = notes.Substring(0, 550).TrimEnd() + "...";
            string prompt = string.Format(
                "A new version of RoMulti is available on GitHub.\n\nCurrent: v{0}\nLatest:  v{1}\n\n{2}\n\nDownload and restart RoMulti now? (Your settings and installed Extensions will be preserved.)",
                Program.Version,
                info.LatestVersion,
                string.IsNullOrWhiteSpace(notes) ? "Download directly from GitHub Releases." : notes);

            if (MessageBox.Show(this, prompt, "Update RoMulti to v" + info.LatestVersion, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            _appUpdateBusy = true;
            if (_statusUpdateBtn != null)
            {
                _statusUpdateBtn.IsEnabled = false;
                _statusUpdateBtn.Content = "Updating...";
            }
            if (_checkUpdateBtn != null) _checkUpdateBtn.IsEnabled = false;

            string stagedExe = null;
            try
            {
                string currentExe = Process.GetCurrentProcess().MainModule.FileName;
                string exeDir = System.IO.Path.GetDirectoryName(currentExe);
                Log("INFO", "Downloading RoMulti v" + info.LatestVersion + " from GitHub...");
                stagedExe = await AppUpdater.DownloadAndStageExeAsync(info, exeDir, _shutdownCts.Token);
                if (_closed) return;

                if (!await StopBackgroundFirstAsync("update RoMulti")) return;
                string oldExe;
                string swapErr;
                if (!AppUpdater.ApplyStagedExeSwap(currentExe, stagedExe, out oldExe, out swapErr))
                {
                    Log("WARN", "Self-update swap failed: " + swapErr);
                    var open = MessageBox.Show(
                        this,
                        "Could not replace RoMulti.exe in this folder:\n" + swapErr + "\n\nOpen the GitHub Release page to download manually?",
                        "Update Failed",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (open == MessageBoxResult.Yes)
                        OpenUrlSafely(info.ReleasePageUrl ?? AppUpdater.ReleasesPageUrl);
                    return;
                }

                stagedExe = null;
                if (!RestartSelf(null, asAdmin: false))
                {
                    AppUpdater.RollbackSwap(currentExe, oldExe);
                    Log("ERR", "Could not start the updated RoMulti executable; rolled back to previous version.");
                    MessageBox.Show(this, "Could not start the updated RoMulti executable. Your previous version has been restored.", "Update Rolled Back", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_closed)
                {
                    Log("ERR", "App update failed: " + ex.Message);
                    var open = MessageBox.Show(
                        this,
                        "Download failed:\n" + ex.Message + "\n\nOpen the GitHub Release page instead?",
                        "Update Failed",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (open == MessageBoxResult.Yes)
                        OpenUrlSafely(info.ReleasePageUrl ?? AppUpdater.ReleasesPageUrl);
                }
            }
            finally
            {
                if (!string.IsNullOrEmpty(stagedExe))
                    ExtensionInstaller.TryDeleteFile(stagedExe);
                _appUpdateBusy = false;
                if (!_closed)
                {
                    if (_statusUpdateBtn != null)
                    {
                        _statusUpdateBtn.IsEnabled = true;
                        _statusUpdateBtn.Content = "Update v" + info.LatestVersion;
                    }
                    if (_checkUpdateBtn != null) _checkUpdateBtn.IsEnabled = true;
                }
            }
        }

        private static void OpenUrlSafely(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !ExtensionInstaller.IsAllowedDownloadUri(uri))
                return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            }
            catch { }
        }

        private void ToggleActivityDrawer()
        {
            _activityDrawerOpen = !_activityDrawerOpen;
            _activityDrawer.Visibility = _activityDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
            SetButtonStyle(_activityToggleBtn, null,
                _activityDrawerOpen ? AccentBlueBg : BgElevated,
                _activityDrawerOpen ? AccentBlue : TextSecondary,
                _activityDrawerOpen ? AccentBlue : BorderSubtle);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(OnHostWindowMovedOrResized));
        }

        private bool IsDashboardVisible
        {
            get { return IsVisible && WindowState != WindowState.Minimized; }
        }

        private void UpdateRefreshInterval()
        {
            if (_refreshTimer == null) return;
            bool autoUnlockOn = _autoUnlockToggle.IsChecked == true;
            if (_dwmPausedForGaming && !autoUnlockOn)
            {
                _refreshTimer.Interval = BackgroundRefreshInterval;
                return;
            }
            _refreshTimer.Interval = autoUnlockOn
                ? AutoUnlockRefreshInterval
                : IsDashboardVisible ? ForegroundRefreshInterval : BackgroundRefreshInterval;
        }

        private async Task RefreshAsync(bool allowAutoActions, bool forceHandleScan = false)
        {
            if (allowAutoActions)
            {
                if (!_updateGate.Wait(0)) return;
            }
            else
            {
                await _updateGate.WaitAsync();
            }

            try
            {
                if (_closed) return;
                bool includeMutex = _includeMutexToggle.IsChecked == true;
                bool autoUnlock = allowAutoActions && _autoUnlockToggle.IsChecked == true;
                bool autoAfkNew = _autoAfkToggle.IsChecked == true;
                bool onInstancesTab = IsDashboardVisible && _instancesTab != null && _instancesTab.IsChecked == true;

                // Determine whether we need Core Audio COM enumeration this tick.
                bool hasUnmutedAfk = _latestScan.Any(x =>
                {
                    InstanceRuntimeState st;
                    return x.Role == InstanceRole.AfkSaver && !x.IsAudioMuted &&
                           !(_instanceStates.TryGetValue(x.ProcessId, out st) && st.ManualAudioOverride);
                });
                bool hasUncachedAudio = _latestScan.Any(x =>
                {
                    InstanceRuntimeState st;
                    return !_instanceStates.TryGetValue(x.ProcessId, out st) || !st.CachedAudioMuted.HasValue;
                });
                bool queryAudio = forceHandleScan || onInstancesTab || hasUnmutedAfk || hasUncachedAudio || _latestScan.Count == 0;

                // Fast pass first: discover processes & windows without heavy kernel handle snapshot.
                var labels = new Dictionary<int, string>();
                var roles = new Dictionary<int, InstanceRole>();
                foreach (var kv in _instanceStates)
                {
                    if (!string.IsNullOrEmpty(kv.Value.CustomLabel)) labels[kv.Key] = kv.Value.CustomLabel;
                    if (kv.Value.Role.HasValue) roles[kv.Key] = kv.Value.Role.Value;
                }
                var otherSessions = new List<RobloxInstanceInfo>();
                var scanned = await Task.Run(() => _engine.ScanRobloxInstances(
                    labels,
                    roles,
                    queryAudio,
                    otherSessions));
                if (_closed) return;
                _otherSessionScan = otherSessions;

                // Preserve cached audio mute flags if we skipped Core Audio COM query this tick.
                if (queryAudio)
                {
                    foreach (var st in _instanceStates.Values) st.CachedAudioMuted = null;
                    foreach (var inst in scanned)
                        GetOrCreateState(inst.ProcessId).CachedAudioMuted = inst.IsAudioMuted;
                }
                else
                {
                    foreach (var inst in scanned)
                    {
                        InstanceRuntimeState st;
                        if (_instanceStates.TryGetValue(inst.ProcessId, out st) && st.CachedAudioMuted.HasValue)
                            inst.IsAudioMuted = st.CachedAudioMuted.Value;
                    }
                }

                PruneInstanceState(scanned);
                UpdateInstanceRoles(scanned, autoAfkNew);
                foreach (var inst in scanned)
                    GetOrCreateState(inst.ProcessId).LastKnownLabel = inst.Label;

                // Selectively scan kernel handles:
                // - Always scan new processes (<20s old or no game window yet) because Roblox creates
                //   ROBLOX_singletonEvent ~0.5-2s AFTER process launch.
                // - Always scan Locked / AccessDenied / changed Mutex-option PIDs.
                // - Periodically re-verify settled Unlocked PIDs (6s when Auto-Unlock is ON, 12s when idle)
                //   so Auto-Unlock works seamlessly from the Windows tab & System Tray too.
                DateTime nowUtc = DateTime.UtcNow;
                DateTime nowLocal = DateTime.Now;
                TimeSpan recheckTtl = autoUnlock ? SettledHandleRecheckAutoUnlock : SettledHandleRecheckIdle;
                bool periodicInstancesRescan = onInstancesTab &&
                    (nowUtc - _lastFullHandleScanUtc) >= InstancesTabHandleRescanInterval;
                bool fullHandleScan = forceHandleScan || periodicInstancesRescan;
                var pidsNeedingHandles = new HashSet<int>();

                foreach (var inst in scanned)
                {
                    bool isYoungOrWindowless =
                        inst.Windows.Count == 0 ||
                        inst.StartTime == DateTime.MinValue ||
                        (nowLocal - inst.StartTime).TotalSeconds < NewProcessGraceSeconds;

                    InstanceRuntimeState handleState;
                    CachedHandleSnapshot cached = _instanceStates.TryGetValue(inst.ProcessId, out handleState)
                        ? handleState.CachedHandles : null;
                    if (fullHandleScan ||
                        isYoungOrWindowless ||
                        cached == null ||
                        cached.IncludeMutex != includeMutex ||
                        cached.State == SingletonState.Locked ||
                        cached.State == SingletonState.AccessDenied ||
                        (nowUtc - cached.ScannedUtc) >= recheckTtl)
                    {
                        pidsNeedingHandles.Add(inst.ProcessId);
                    }
                    else
                    {
                        inst.State = cached.State;
                        inst.Handles = cached.Handles;
                    }
                }

                bool didHandleScan = false;
                if (pidsNeedingHandles.Count > 0 && (IsDashboardVisible || autoUnlock || forceHandleScan))
                {
                    didHandleScan = true;
                    await Task.Run(() => _engine.PopulateHandleDetails(scanned, pidsNeedingHandles, includeMutex));
                    if (_closed) return;

                    DateTime scanStamp = DateTime.UtcNow;
                    foreach (var inst in scanned)
                    {
                        if (!pidsNeedingHandles.Contains(inst.ProcessId)) continue;
                        GetOrCreateState(inst.ProcessId).CachedHandles = new CachedHandleSnapshot
                        {
                            State = inst.State,
                            Handles = inst.Handles,
                            IncludeMutex = includeMutex,
                            ScannedUtc = scanStamp
                        };
                    }

                    if (fullHandleScan) _lastFullHandleScanUtc = scanStamp;
                }

                await ApplyAfkProfilesAsync(scanned);

                bool unlockedAny = autoUnlock && await AutoUnlockScannedInstancesAsync(scanned, includeMutex);
                if (unlockedAny && !_closed)
                {
                    await Task.Run(() => _engine.PopulateHandleDetails(scanned, null, includeMutex));
                    if (!_closed)
                    {
                        DateTime scanStamp = DateTime.UtcNow;
                        foreach (var inst in scanned)
                        {
                            GetOrCreateState(inst.ProcessId).CachedHandles = new CachedHandleSnapshot
                            {
                                State = inst.State,
                                Handles = inst.Handles,
                                IncludeMutex = includeMutex,
                                ScannedUtc = scanStamp
                            };
                        }
                    }
                }

                // Release large unmanaged OS handle snapshot buffer when all accounts are unlocked on Windows tab.
                bool anyLocked = scanned.Any(x => x.State == SingletonState.Locked);
                if (!anyLocked && !onInstancesTab && (didHandleScan || scanned.Count == 0))
                {
                    _engine.ReleaseScanBuffer();
                }

                if (_closed) return;

                // Read-only incremental Roblox log tailing for Place ID & Disconnect alerts.
                await Task.Run(() => RobloxLogWatcher.PollLogsForInstances(
                    RobloxHandleEngine.WithOtherSessions(scanned, otherSessions)));
                if (_closed) return;
                if (_background != null) _background.OnScan(otherSessions);
                bool alertsOn = _disconnectAlertsToggle != null && _disconnectAlertsToggle.IsChecked == true;
                foreach (var inst in scanned)
                {
                    string placeId;
                    bool isDisc;
                    string discReason;
                    bool isNewDisc;
                    if (RobloxLogWatcher.TryGetState(inst.ProcessId, out placeId, out isDisc, out discReason, out isNewDisc))
                    {
                        inst.PlaceId = placeId;
                        inst.IsDisconnected = isDisc;
                        inst.DisconnectReason = discReason;
                        if (isNewDisc && alertsOn)
                        {
                            string alertMsg = string.Format("{0} disconnected: {1}", inst.Label, discReason ?? "Lost connection");
                            Log("WARN", alertMsg);
                            if (_trayIcon != null)
                                _trayIcon.ShowBalloonTip(3500, "RoMulti — Disconnected", alertMsg, Forms.ToolTipIcon.Warning);
                            RobloxLogWatcher.SendDiscordAlertAsync(_discordWebhookUrl, "RoMulti — Disconnect Alert", alertMsg);
                        }
                    }
                }

                _latestScan = scanned;
                CareForDocked(scanned);
                NotifyExtensionsInstancesUpdated(scanned);

                bool performanceMode = _performanceModeToggle.IsChecked == true;
                await UpdatePerformancePrioritiesAsync(scanned, performanceMode);
                if (_closed) return;
                SyncGamingDwmPauseState();
                foreach (var inst in scanned) UpdateProfileDisplay(inst);

                double availRamGb;
                uint memLoadPct;
                AfkOptimizer.GetMemoryStats(out availRamGb, out memLoadPct);

                // Smart RAM trim: under Performance Mode, only trim AFK Roblox when RAM is actually tight (<2 GB free or >=80% load)
                // to avoid page-fault micro-stutters on low-end drives.
                bool trimDue = (performanceMode || (allowAutoActions && _autoTrimAfkToggle.IsChecked == true)) &&
                               (DateTime.UtcNow - _lastAutoTrimUtc) >= AutoTrimAfkInterval;
                if (trimDue)
                {
                    _lastAutoTrimUtc = DateTime.UtcNow;
                    bool shouldTrimAfk = !performanceMode || AfkOptimizer.ShouldTrimBackgroundRam(availRamGb, memLoadPct);
                    await RunPeriodicSafeRamTrimAsync(scanned, trimAfkProcesses: shouldTrimAfk);
                }

                if (_closed || !IsDashboardVisible) return;
                ApplyScanToUi(scanned, availRamGb);
            }
            catch (Exception ex)
            {
                if (!_closed) Log("ERR", "Scan error: " + ex.Message);
            }
            finally
            {
                _updateGate.Release();
            }
        }

        private bool IsBackgroundAfk(RobloxInstanceInfo inst, IntPtr foreground)
        {
            return inst.Role == InstanceRole.AfkSaver &&
                (foreground == IntPtr.Zero || !inst.Windows.Any(window => window.Handle == foreground));
        }

        private List<RobloxInstanceInfo> FindBackgroundAfkInstances(List<RobloxInstanceInfo> instances)
        {
            return AfkOptimizer.SelectRamTrimTargets(instances, NativeMethods.GetForegroundWindow(), isManual: false);
        }

        private async Task UpdatePerformancePrioritiesAsync(List<RobloxInstanceInfo> scanned, bool enabled)
        {
            var mainInstances = scanned.Where(x => enabled && x.Role == InstanceRole.Main && x.StartTime != DateTime.MinValue).ToList();
            bool hasAnyMain = scanned.Any(x => x.Role == InstanceRole.Main);
            bool hasAnyRoblox = scanned.Count > 0;
            bool hasAfk = AfkOptimizer.ShouldIsolateMain(enabled, _afkCpuCapToggle.IsChecked == true,
                scanned, AfkOptimizer.HasAfkCoreRestriction);

            bool gamingBoost = enabled && mainInstances.Count > 0;
            string cpuMode = _cpuBoostMode ?? "Auto";
            bool cpuBoostActive = hasAnyRoblox &&
                (string.Equals(cpuMode, "CoolAfk", StringComparison.OrdinalIgnoreCase) ||
                 (string.Equals(cpuMode, "Aggressive", StringComparison.OrdinalIgnoreCase) && hasAnyMain));
            bool gpuDriverBoostOn = _gpuDriverBoostToggle != null && _gpuDriverBoostToggle.IsChecked == true;
            bool amdBoostActive = gpuDriverBoostOn && hasAnyMain;
            bool syncNvidiaNow = !_nvidiaDrsSyncedForSession;
            if (syncNvidiaNow) _nvidiaDrsSyncedForSession = true;
            bool flushPendingFps = _pendingMainFpsCapSync && _mainFpsCap >= 60 && !RobloxGraphicsSettings.IsTemporaryLowSpecSwapActive;
            int pendingFpsTarget = _mainFpsCap;

            string cpuDetail = null;
            bool cpuOk = true;
            bool cpuNeedsAdmin = false;
            string nvDetail = null;
            bool nvOk = true;
            string amdDetail = null;
            bool amdOk = true;
            bool ranAmd = false;
            string pendingFpsNote = null;
            bool pendingFpsApplied = false;

            await Task.Run(() =>
            {
                if (gamingBoost)
                {
                    if (!AfkOptimizer.IsPowerPlanBoostActive && AfkOptimizer.IsCpuBoostOverrideActive)
                    {
                        string igD; bool igA;
                        AfkOptimizer.SetCpuBoostMode("Auto", false, out igD, out igA);
                    }
                    AfkOptimizer.SetGamingBoostActive(true);
                    cpuOk = AfkOptimizer.SetCpuBoostMode(cpuMode, cpuBoostActive, out cpuDetail, out cpuNeedsAdmin);
                }
                else
                {
                    if (AfkOptimizer.IsPowerPlanBoostActive)
                    {
                        string igD; bool igA;
                        AfkOptimizer.SetCpuBoostMode("Auto", false, out igD, out igA);
                    }
                    AfkOptimizer.SetGamingBoostActive(false);
                    cpuOk = AfkOptimizer.SetCpuBoostMode(cpuMode, cpuBoostActive, out cpuDetail, out cpuNeedsAdmin);
                }

                if (enabled || gpuDriverBoostOn)
                {
                    string exe = RobloxHandleEngine.FindLatestRobloxPlayerExe();
                    AfkOptimizer.EnsureHighPerformanceGpuPreference(exe);
                }

                if (flushPendingFps)
                {
                    pendingFpsApplied = RobloxGraphicsSettings.ApplyMainFpsCap(pendingFpsTarget, out pendingFpsNote);
                }

                if (syncNvidiaNow || amdBoostActive || GpuBoostEngine.IsAmdBoostActive)
                {
                    GpuBoostCapability cap = GpuBoostEngine.DetectCapability();
                    if (syncNvidiaNow && cap.HasNvidiaDrs)
                    {
                        bool nvAdmin;
                        if (gpuDriverBoostOn && !GpuBoostEngine.IsNvidiaBoostActive)
                            nvOk = GpuBoostEngine.ApplyNvidiaRobloxBoost(true, out nvDetail, out nvAdmin);
                        else if (!gpuDriverBoostOn && GpuBoostEngine.IsNvidiaBoostActive)
                            nvOk = GpuBoostEngine.ApplyNvidiaRobloxBoost(false, out nvDetail, out nvAdmin);
                    }
                    if (cap.HasAmdAdlx && (amdBoostActive || GpuBoostEngine.IsAmdBoostActive))
                    {
                        ranAmd = true;
                        amdOk = AfkOptimizer.SetAmdGpuBoostActive(amdBoostActive, out amdDetail);
                    }
                }
            });
            if (_closed) return;

            if (flushPendingFps)
            {
                if (pendingFpsApplied)
                {
                    _pendingMainFpsCapSync = false;
                    Log("OK", string.Format("Applied pending Main FPS cap ({0} FPS) after AFK launch completed.", pendingFpsTarget));
                }
                else if (!RobloxGraphicsSettings.IsTemporaryLowSpecSwapActive)
                {
                    _pendingMainFpsCapSync = false;
                    if (!string.IsNullOrEmpty(pendingFpsNote)) Log("WARN", pendingFpsNote);
                }
            }

            string cpuKey = (cpuBoostActive ? cpuMode : "Off") + "|" + (cpuOk ? "1" : "0") + "|" + (cpuDetail ?? "");
            if (!string.IsNullOrEmpty(cpuDetail) && !string.Equals(_lastLoggedCpuBoostKey, cpuKey, StringComparison.Ordinal))
            {
                _lastLoggedCpuBoostKey = cpuKey;
                Log(cpuOk ? "OK" : "WARN", cpuDetail);
            }
            else if (!cpuBoostActive && _lastLoggedCpuBoostKey != null)
            {
                _lastLoggedCpuBoostKey = null;
            }

            if (!string.IsNullOrEmpty(nvDetail))
                Log(nvOk ? "OK" : "WARN", nvDetail);

            if (ranAmd && !string.IsNullOrEmpty(amdDetail))
            {
                string amdKey = (amdBoostActive ? "On" : "Off") + "|" + (amdOk ? "1" : "0") + "|" + amdDetail;
                if (!string.Equals(_lastLoggedAmdBoostKey, amdKey, StringComparison.Ordinal))
                {
                    _lastLoggedAmdBoostKey = amdKey;
                    Log(amdOk ? (amdBoostActive ? "OK" : "INFO") : "WARN", amdDetail);
                }
            }

            var eligible = new HashSet<int>();
            foreach (var inst in mainInstances)
            {
                if (_closed) return;
                eligible.Add(inst.ProcessId);
                var st = GetOrCreateState(inst.ProcessId);

                if (!(st.BoostedStartTime.HasValue && st.BoostedStartTime.Value == inst.StartTime) &&
                    !st.AttemptedBoost)
                {
                    st.AttemptedBoost = true;
                    string error = null;
                    bool boosted = await Task.Run(() =>
                        AfkOptimizer.TryBoostMainPriority(inst.ProcessId, inst.StartTime.ToFileTimeUtc(), out error));
                    if (_closed) return;
                    if (boosted) st.BoostedStartTime = inst.StartTime;
                    if (error != null) Log("WARN", inst.Label + ": " + error);
                }

                // Isolate Main away from AFK cores when AFK instances are running (6+ thread CPUs only).
                if (hasAfk && !st.IsolatedMain)
                {
                    string isoErr = null;
                    bool isoOk = await Task.Run(() => AfkOptimizer.SetMainCoreIsolation(inst.ProcessId, true, out isoErr));
                    if (_closed) return;
                    if (isoOk) st.IsolatedMain = true;
                }
                else if (!hasAfk && st.IsolatedMain)
                {
                    string isoErr = null;
                    bool restored = await Task.Run(() => AfkOptimizer.SetMainCoreIsolation(inst.ProcessId, false, out isoErr));
                    if (_closed) return;
                    if (restored) st.IsolatedMain = false;
                }
            }

            var toReleasePriority = _instanceStates
                .Where(kv => !eligible.Contains(kv.Key) && kv.Value.BoostedStartTime.HasValue)
                .Select(kv => new KeyValuePair<int, DateTime>(kv.Key, kv.Value.BoostedStartTime.Value))
                .ToList();
            var toReleaseIsolation = _instanceStates
                .Where(kv => !eligible.Contains(kv.Key) && kv.Value.IsolatedMain)
                .Select(kv => kv.Key)
                .ToList();
            if (toReleasePriority.Count > 0 || toReleaseIsolation.Count > 0)
            {
                foreach (var kv in toReleasePriority)
                {
                    var st = _instanceStates[kv.Key];
                    st.BoostedStartTime = null;
                    st.AttemptedBoost = false;
                }
                var restoredIsolation = await Task.Run(() =>
                {
                    var restored = new List<int>();
                    foreach (int pid in toReleaseIsolation)
                    {
                        string ignored;
                        if (AfkOptimizer.SetMainCoreIsolation(pid, false, out ignored))
                            restored.Add(pid);
                    }
                    foreach (var kv in toReleasePriority)
                        AfkOptimizer.ReleaseMainPriority(kv.Key, kv.Value.ToFileTimeUtc());
                    return restored;
                });
                if (_closed) return;
                foreach (int pid in restoredIsolation)
                {
                    InstanceRuntimeState st;
                    if (_instanceStates.TryGetValue(pid, out st)) st.IsolatedMain = false;
                }
            }
            foreach (var kv in _instanceStates)
            {
                if (!eligible.Contains(kv.Key)) kv.Value.AttemptedBoost = false;
            }
        }

        private void RestorePerformancePriority(int pid)
        {
            InstanceRuntimeState st;
            if (!_instanceStates.TryGetValue(pid, out st)) return;
            st.AttemptedBoost = false;
            if (st.IsolatedMain)
            {
                string ignored;
                if (AfkOptimizer.SetMainCoreIsolation(pid, false, out ignored))
                    st.IsolatedMain = false;
            }
            if (!st.BoostedStartTime.HasValue) return;
            AfkOptimizer.ReleaseMainPriority(pid, st.BoostedStartTime.Value.ToFileTimeUtc());
            st.BoostedStartTime = null;
        }

        private async Task RunPeriodicSafeRamTrimAsync(List<RobloxInstanceInfo> scanned, bool trimAfkProcesses)
        {
            var afkCandidates = trimAfkProcesses ? FindBackgroundAfkInstances(scanned) : new List<RobloxInstanceInfo>();
            await Task.Run(() =>
            {
                foreach (var inst in afkCandidates)
                {
                    IntPtr foreground = NativeMethods.GetForegroundWindow();
                    if (inst.Windows.Any(window => window.Handle == foreground)) continue;

                    double before, after;
                    string error;
                    AfkOptimizer.TrimWorkingSet(inst.ProcessId, out before, out after, out error);
                }
                AfkOptimizer.TrimSelfWorkingSet();
            });
        }

        private void PruneInstanceState(List<RobloxInstanceInfo> scanned)
        {
            var activePids = new HashSet<int>(scanned.Select(x => x.ProcessId));
            var reusedPids = new HashSet<int>();
            foreach (var inst in scanned)
            {
                InstanceRuntimeState st;
                if (inst.StartTime != DateTime.MinValue &&
                    _instanceStates.TryGetValue(inst.ProcessId, out st) &&
                    st.StartTimeUtcTicks > 0 &&
                    Math.Abs(inst.StartTime.ToUniversalTime().Ticks - st.StartTimeUtcTicks) > 20000000L)
                {
                    reusedPids.Add(inst.ProcessId);
                }
            }

            // Detect unexpected Roblox crashes and prune all stale per-PID state in one pass.
            bool alertsOn = _disconnectAlertsToggle != null && _disconnectAlertsToggle.IsChecked == true;
            Func<int, bool> isStale = pid => !activePids.Contains(pid) || reusedPids.Contains(pid);
            foreach (var kv in _instanceStates.Where(p => isStale(p.Key)).ToList())
            {
                var st = kv.Value;
                if (!string.IsNullOrEmpty(st.LastKnownLabel) && !st.IntentionalClose && alertsOn)
                {
                    string crashMsg = string.Format("{0} (PID {1}) closed or crashed unexpectedly.", st.LastKnownLabel, kv.Key);
                    Log("WARN", crashMsg);
                    if (_trayIcon != null)
                        _trayIcon.ShowBalloonTip(3500, "RoMulti — Instance Closed", crashMsg, Forms.ToolTipIcon.Warning);
                    RobloxLogWatcher.SendDiscordAlertAsync(_discordWebhookUrl, "RoMulti — Crash / Exit Alert", crashMsg);
                }
                if (st.AppliedAfkProfile || st.IsolatedMain || st.BoostedStartTime.HasValue)
                    AfkOptimizer.ReleaseJobForDeadPid(kv.Key);
                _instanceStates.Remove(kv.Key);
            }
            foreach (int deadPid in _restoredSession.Keys.Where(isStale).ToList())
                _restoredSession.Remove(deadPid);
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-45);
            foreach (int pid in _pendingAfkLaunches.Where(p => p.Value < cutoff).Select(p => p.Key).ToList())
                _pendingAfkLaunches.Remove(pid);
            AntiAfkKeeper.PruneDeadPids(activePids);
            RobloxLogWatcher.PruneDeadPids(new HashSet<int>(
                RobloxHandleEngine.WithOtherSessions(scanned, _otherSessionScan).Select(x => x.ProcessId)));
        }

        private void UpdateInstanceRoles(List<RobloxInstanceInfo> scanned, bool autoAfkNew)
        {
            // First pass: restore any persisted roles/labels or OS-level Eco AFK state before deciding new-account defaults.
            foreach (var inst in scanned)
            {
                var st = GetOrCreateState(inst.ProcessId);
                if (inst.StartTime != DateTime.MinValue)
                    st.StartTimeUtcTicks = inst.StartTime.ToUniversalTime().Ticks;

                SavedInstanceSession bookmark;
                if (_pendingBookmarkRoles.TryGetValue(inst.ProcessId, out bookmark) &&
                    inst.StartTime != DateTime.MinValue)
                {
                    _pendingBookmarkRoles.Remove(inst.ProcessId);
                    if (GameBookmarkStore.MatchesLaunch(bookmark, inst))
                        st.Role = bookmark.Role;
                }

                DateTime launchedAt;
                if (_pendingAfkLaunches.TryGetValue(inst.ProcessId, out launchedAt) &&
                    inst.StartTime != DateTime.MinValue)
                {
                    _pendingAfkLaunches.Remove(inst.ProcessId);
                    if (inst.StartTime.ToUniversalTime() == launchedAt)
                        st.Role = InstanceRole.AfkSaver;
                }

                if (st.Role.HasValue) continue;

                SavedInstanceSession saved;
                if (_restoredSession.TryGetValue(inst.ProcessId, out saved))
                {
                    _restoredSession.Remove(inst.ProcessId);
                    if (InstanceSessionStore.MatchesProcess(saved, inst.ProcessId, inst.StartTime))
                    {
                        st.Role = saved.Role;
                        if (saved.AntiAfkModeOverride != InstanceAntiAfkMode.Default)
                            st.AntiAfkOverride = saved.AntiAfkModeOverride;
                        if (!string.IsNullOrWhiteSpace(saved.CustomLabel))
                        {
                            st.CustomLabel = saved.CustomLabel;
                            inst.Label = saved.CustomLabel;
                        }
                        continue;
                    }
                }

                // Fallback: if Roblox is already running at BelowNormal/Idle priority from a previous RoMulti session, keep it AFK Saver.
                if (inst.IsEcoMode)
                    st.Role = InstanceRole.AfkSaver;
            }

            long oldestPendingBookmark = DateTime.UtcNow.AddMinutes(-2).Ticks;
            foreach (int pid in _pendingBookmarkRoles.Where(x => x.Value.StartTimeUtcTicks < oldestPendingBookmark)
                .Select(x => x.Key).ToList())
                _pendingBookmarkRoles.Remove(pid);

            bool hasMain = scanned.Any(x =>
            {
                InstanceRuntimeState st;
                return _instanceStates.TryGetValue(x.ProcessId, out st) && st.Role == InstanceRole.Main;
            });
            foreach (var inst in scanned)
            {
                var st = GetOrCreateState(inst.ProcessId);
                if (!st.Role.HasValue)
                {
                    st.Role = hasMain && autoAfkNew ? InstanceRole.AfkSaver : InstanceRole.Main;
                    if (st.Role == InstanceRole.Main) hasMain = true;
                }
                inst.Role = st.Role.Value;
                inst.AntiAfkModeOverride = st.AntiAfkOverride;
            }

            PersistInstanceSession();
        }

        private void PersistInstanceSession()
        {
            var entries = new List<SavedInstanceSession>();
            foreach (var kv in _instanceStates)
            {
                var st = kv.Value;
                if (!st.Role.HasValue || st.StartTimeUtcTicks <= 0)
                    continue;

                entries.Add(new SavedInstanceSession
                {
                    ProcessId = kv.Key,
                    StartTimeUtcTicks = st.StartTimeUtcTicks,
                    Role = st.Role.Value,
                    CustomLabel = st.CustomLabel,
                    AntiAfkModeOverride = st.AntiAfkOverride
                });
            }

            string payload = InstanceSessionStore.Serialize(entries);
            if (string.Equals(payload, _lastSavedSessionPayload, StringComparison.Ordinal))
                return;

            if (InstanceSessionStore.Save(entries))
                _lastSavedSessionPayload = payload;
        }

        private async Task ApplyAfkProfilesAsync(List<RobloxInstanceInfo> scanned)
        {
            foreach (var inst in scanned)
            {
                if (_closed) return;
                var st = GetOrCreateState(inst.ProcessId);
                if (inst.Role == InstanceRole.Main)
                {
                    if (st.CheckedMainCpuJob || st.ProfileResult != null) continue;
                    st.CheckedMainCpuJob = true;
                    var result = new AfkApplyResult { Role = InstanceRole.Main, AffinityApplied = true };
                    string error = null;
                    result.CpuCapApplied = await Task.Run(() => AfkOptimizer.SetCpuRateCap(inst.ProcessId, false, 0, out error));
                    if (_closed) return;
                    if (error != null) result.Warnings.Add(error);
                    st.ProfileResult = result;
                    continue;
                }

                bool first = !st.AppliedAfkProfile;
                if (first) st.AppliedAfkProfile = true;
                if (first || (st.ProfileRetryAfter.HasValue && DateTime.UtcNow >= st.ProfileRetryAfter.Value))
                {
                    await ApplyInstanceProfileAsync(inst, InstanceRole.AfkSaver, trim: first && IsBackgroundAfk(inst, NativeMethods.GetForegroundWindow()));
                }
                else if (!inst.IsAudioMuted && !st.ManualAudioOverride)
                {
                    string error = null;
                    bool muted = await Task.Run(() => AfkOptimizer.SetProcessAudioMute(inst.ProcessId, true, out error));
                    if (_closed) return;
                    if (muted)
                    {
                        inst.IsAudioMuted = true;
                        st.CachedAudioMuted = true;
                        Log("OK", "Muted late audio session for " + inst.Label + ".");
                    }
                }
            }

            if (!_closed) await ApplyAfkWindowSizesAsync(scanned);
        }

        private async Task ApplyInstanceProfileAsync(RobloxInstanceInfo inst, InstanceRole role, bool trim = false)
        {
            bool useCpuCap = _afkCpuCapToggle.IsChecked == true;
            var result = await Task.Run(() => AfkOptimizer.ApplyRoleProfile(inst.ProcessId, role, useCpuCap, 8, trim));
            if (_closed) return;
            var st = GetOrCreateState(inst.ProcessId);
            st.ProfileResult = result;
            if (role == InstanceRole.AfkSaver && (!result.CpuCapApplied || !result.AffinityApplied || !result.EfficiencyApplied))
                st.ProfileRetryAfter = DateTime.UtcNow.AddSeconds(45);
            else
                st.ProfileRetryAfter = null;
            if (result.AudioMuteUpdated)
            {
                inst.IsAudioMuted = role == InstanceRole.AfkSaver;
                st.CachedAudioMuted = inst.IsAudioMuted;
            }
            LogAfkApplyResult(inst.Label, result);
        }

        private async Task RetrySelectedProfileAsync()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null) return;
            int pid = selected.ProcessId;
            DateTime start = selected.StartTime;

            await _updateGate.WaitAsync();
            try
            {
                if (_closed) return;
                var inst = _latestScan.FirstOrDefault(x => x.ProcessId == pid && x.StartTime == start);
                InstanceRuntimeState st;
                if (inst == null || !_instanceStates.TryGetValue(pid, out st) || !st.Role.HasValue) return;
                CancelAntiAfkPulse();
                RestorePerformancePriority(pid);
                foreach (var window in inst.Windows)
                {
                    _sizedAfkWindows.Remove(window.Handle);
                    _resizeRetryAfter.Remove(window.Handle);
                }
                await ApplyInstanceProfileAsync(inst, st.Role.Value);
            }
            finally { _updateGate.Release(); }

            if (!_closed) await RefreshAsync(allowAutoActions: false);
        }

        private void UpdateProfileDisplay(RobloxInstanceInfo inst)
        {
            InstanceRuntimeState st;
            _instanceStates.TryGetValue(inst.ProcessId, out st);
            AfkApplyResult result = st != null ? st.ProfileResult : null;
            bool boost = st != null && st.BoostedStartTime.HasValue;
            var warnings = new List<string>();
            if (result != null)
                warnings.AddRange(result.Warnings.Where(w => !w.StartsWith("No active audio session", StringComparison.OrdinalIgnoreCase)));
            if (inst.Role == InstanceRole.Main)
            {
                string powerLabel = AfkOptimizer.PowerBoostModeLabel;
                string cpuBoostLabel = AfkOptimizer.CpuBoostActiveLabel;
                string gpuDriverLabel = GpuBoostEngine.ActiveBoostLabel;
                bool perfActive = boost ||
                    (_performanceModeToggle != null && _performanceModeToggle.IsChecked == true) ||
                    _mainFpsCap >= 60 ||
                    !string.IsNullOrEmpty(cpuBoostLabel) ||
                    !string.IsNullOrEmpty(gpuDriverLabel);
                inst.ProfileDisplay = warnings.Count > 0 ? "Check profile" : perfActive ? "Boosted" : "Main";
                if (perfActive)
                {
                    var parts = new List<string>();
                    if (boost) parts.Add("Above Normal + No EcoQoS");
                    if (_mainFpsCap >= 60) parts.Add(_mainFpsCap + " FPS Cap");
                    if (AfkOptimizer.IsTimerBoostActive) parts.Add("1ms Timer");
                    if (!string.IsNullOrEmpty(powerLabel)) parts.Add(powerLabel);
                    if (!string.IsNullOrEmpty(cpuBoostLabel)) parts.Add(cpuBoostLabel);
                    if (AfkOptimizer.IsHighPerfGpuApplied) parts.Add("High-Perf GPU");
                    if (!string.IsNullOrEmpty(gpuDriverLabel)) parts.Add(gpuDriverLabel);
                    if (st != null && st.IsolatedMain) parts.Add("Isolated Cores");
                    if (_dwmPausedForGaming) parts.Add("DWM Paused");
                    inst.ProfileDetail = parts.Count > 0 ? string.Join(" · ", parts) : "Performance Mode active";
                }
                else
                {
                    inst.ProfileDetail = "Main priority";
                }
            }
            else
            {
                var window = inst.Windows.FirstOrDefault(x => x.Handle == inst.WindowHandle) ?? inst.Windows.FirstOrDefault();
                string windowStatus = window == null ? "Waiting for window"
                    : window.IsMinimized ? "Minimized" : window.DisplaySize;
                if (_afkAutoResizeToggle.IsChecked == true && inst.Windows.Any(w => _resizeRetryAfter.ContainsKey(w.Handle)))
                    warnings.Add("Resize failed; retry scheduled.");
                string cap = result == null ? "CPU cap pending"
                    : !result.CpuCapApplied ? "CPU cap error"
                    : result.CpuCapRequested ? "CPU cap 8%" : "CPU cap off";
                string affinity = result == null ? "Core affinity pending" : !result.AffinityApplied ? "Core affinity error"
                    : result.CpuCapRequested ? "Core limit checked" : "Core limit off";
                string audio = inst.IsAudioMuted ? "Muted" : "Audio unmuted or pending";
                inst.ProfileDisplay = warnings.Count > 0 ? "Check profile"
                    : result == null || !inst.IsAudioMuted ? "Pending" : "Applied";
                inst.ProfileDetail = string.Join(" · ", cap, affinity, audio, windowStatus);
                if (string.Equals(_cpuBoostMode, "CoolAfk", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(AfkOptimizer.CpuBoostActiveLabel))
                {
                    inst.ProfileDetail += " · " + AfkOptimizer.CpuBoostActiveLabel;
                }
            }

            if (inst.IsDisconnected)
            {
                inst.ProfileDisplay = "Disconnected";
                inst.ProfileDetail = (inst.DisconnectReason ?? "Disconnected") + " · " + inst.ProfileDetail;
            }
            else if (!string.IsNullOrEmpty(inst.PlaceId))
            {
                inst.ProfileDetail = "Place " + inst.PlaceId + " · " + inst.ProfileDetail;
            }

            if (warnings.Count > 0)
                inst.ProfileDetail += " · " + string.Join(" ", warnings);
        }

        private async Task<bool> AutoUnlockScannedInstancesAsync(List<RobloxInstanceInfo> scanned, bool includeMutex)
        {
            bool changed = false;
            foreach (var inst in scanned.Where(x => x.State == SingletonState.Locked))
            {
                if (_closed || _autoUnlockToggle.IsChecked != true) break;
                int pid = inst.ProcessId;
                UnlockResult result = await Task.Run(() => _engine.UnlockInstance(pid, includeMutex));
                if (_closed) return changed;
                if (result.ClosedCount > 0)
                {
                    changed = true;
                    Log("OK", string.Format("Auto-unlocked {0}: closed {1}", inst.Label, string.Join(", ", result.ClosedHandleNames)));
                    if (!IsVisible && _trayIcon != null)
                        _trayIcon.ShowBalloonTip(2000, "RoMulti — Unlocked", "Unlocked " + inst.Label + " for multi-instance.", Forms.ToolTipIcon.Info);
                }
                else if (!string.IsNullOrEmpty(result.ErrorMessage))
                {
                    Log("WARN", result.ErrorMessage);
                }
            }
            return changed;
        }

        private void ApplyScanToUi(List<RobloxInstanceInfo> scanned, double availRamGb)
        {
            int previousPid = _selectedPid;
            var activePids = new HashSet<int>(scanned.Select(x => x.ProcessId));

            _updatingRows = true;
            try
            {
                for (int i = _instances.Count - 1; i >= 0; i--)
                {
                    if (!activePids.Contains(_instances[i].ProcessId)) _instances.RemoveAt(i);
                }

                for (int i = 0; i < scanned.Count; i++)
                {
                    var next = scanned[i];
                    if (i == _instances.Count)
                    {
                        _instances.Add(next);
                        continue;
                    }

                    if (_instances[i].ProcessId != next.ProcessId)
                    {
                        int currentIndex = i + 1;
                        while (currentIndex < _instances.Count && _instances[currentIndex].ProcessId != next.ProcessId)
                            currentIndex++;
                        if (currentIndex < _instances.Count) _instances.Move(currentIndex, i);
                        else _instances.Insert(i, next);
                    }

                    _instances[i].UpdateDisplay(next);
                }

                var toSelect = _instances.FirstOrDefault(x => x.ProcessId == previousPid) ?? _instances.FirstOrDefault();
                _selectedPid = toSelect == null ? -1 : toSelect.ProcessId;
                _instancesList.SelectedItem = toSelect;
            }
            finally
            {
                _updatingRows = false;
            }

            UpdateHandlesPaneFromSelection();
            UpdateStatusSummary(scanned, availRamGb);
            UpdateWindowGrid(scanned);
        }

        private void UpdateInstanceAntiAfkPicker(RobloxInstanceInfo selected)
        {
            _updatingAntiAfkPicker = true;
            try
            {
                _instanceAntiAfkPicker.IsEnabled = selected != null;
                _instanceAntiAfkPicker.SelectedIndex = selected == null ? -1 : (int)selected.AntiAfkModeOverride;
            }
            finally { _updatingAntiAfkPicker = false; }
        }

        private void SetSelectedAntiAfkOverride()
        {
            if (_updatingAntiAfkPicker || _instanceAntiAfkPicker.SelectedIndex < 0) return;
            var inst = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (inst == null) return;

            var mode = (InstanceAntiAfkMode)_instanceAntiAfkPicker.SelectedIndex;
            GetOrCreateState(inst.ProcessId).AntiAfkOverride = mode;

            CancelAntiAfkPulse();
            if (inst.Role == InstanceRole.Main && mode != InstanceAntiAfkMode.Default && mode != InstanceAntiAfkMode.Off &&
                _nextMainPulseUtc <= DateTime.UtcNow)
            {
                _nextMainPulseUtc = DateTime.UtcNow.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
            }
            UpdateAntiAfkVisuals();
            PersistInstanceSession();
            AwaitUi(RefreshAsync(allowAutoActions: false));
        }

        private void UpdateHandlesPaneFromSelection()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            _toggleAfkBtn.IsEnabled = selected != null;
            _retryProfileBtn.IsEnabled = selected != null;
            UpdateInstanceAntiAfkPicker(selected);
            _selectedProfileText.Text = selected == null ? "Select an account to inspect its profile."
                : selected.ProfileDetail ?? "Profile status pending.";
            if (selected == null)
            {
                _selectedHandles.Clear();
                _handlesHeaderSub.Text = "Select an account above to inspect its active Roblox singleton locks.";
                _toggleAfkBtn.Content = "Set AFK Saver";
                return;
            }

            _selectedPid = selected.ProcessId;
            if (selected.Role == InstanceRole.AfkSaver)
                SetButtonStyle(_toggleAfkBtn, "Set as Main", AccentBlueBg, AccentBlue, AccentBlue);
            else
                SetButtonStyle(_toggleAfkBtn, "Set AFK Saver", TealBg, TealAccent, TealAccent);

            if (selected.State == SingletonState.AccessDenied)
            {
                _selectedHandles.Clear();
                _handlesHeaderSub.Text = "Administrator access required for PID " + selected.ProcessId + " — open Settings to run as Admin.";
                return;
            }

            if (_selectedHandles.Count != selected.Handles.Count ||
                !_selectedHandles.Zip(selected.Handles, (previous, next) => previous.Matches(next)).All(match => match))
            {
                var selectedHandle = _handlesList.SelectedItem as RobloxHandleInfo;
                _selectedHandles.Clear();
                foreach (var h in selected.Handles)
                {
                    _selectedHandles.Add(h);
                    if (selectedHandle != null && selectedHandle.Matches(h)) _handlesList.SelectedItem = h;
                }
            }

            _handlesHeaderSub.Text = string.Format(
                "{0} (PID {1} · {2}) — {3} handle(s), {4} active lock(s).",
                selected.Label,
                selected.ProcessId,
                selected.RoleDisplay,
                selected.Handles.Count,
                selected.SingletonHandleCount);
        }

        private void UpdateStatusSummary(List<RobloxInstanceInfo> scanned, double availRamGb)
        {
            int total = scanned.Count;
            int mainCount = scanned.Where(x => x.Role == InstanceRole.Main).Sum(x => x.Windows.Count);
            int afkCount = scanned.Where(x => x.Role == InstanceRole.AfkSaver).Sum(x => x.Windows.Count);
            int locked = scanned.Count(x => x.State == SingletonState.Locked);
            int denied = scanned.Count(x => x.State == SingletonState.AccessDenied);
            double totalMb = scanned.Sum(x => x.MemoryMB);
            int windowCount = mainCount + afkCount;

            if (_windowsTab != null)
                _windowsTab.Content = windowCount > 0 ? ("Desktops (" + windowCount + ")") : "Desktops";
            if (_instancesTab != null)
                _instancesTab.Content = total > 0 ? ("Instances (" + total + ")") : "Instances";

            // Smart Unlock All button visual state
            if (locked > 0)
                SetButtonStyle(_unlockAllBtn, "Unlock (" + locked + ")", StatusAmberBg, StatusAmber, StatusAmber);
            else if (total > 0 && denied == 0)
                SetButtonStyle(_unlockAllBtn, "All Unlocked", StatusGreenBg, StatusGreen, StatusGreen);
            else
                SetButtonStyle(_unlockAllBtn, "Unlock All", BgElevated, TextPrimary, BorderSubtle);

            // Bottom status bar dot + text
            if (total == 0)
            {
                _statusDot.Fill = TextSecondary;
                _statusMainText.Text = "Ready — launch Roblox to get started";
            }
            else if (denied > 0)
            {
                _statusDot.Fill = StatusRed;
                _statusMainText.Text = denied + " account(s) need Administrator permission (Settings → Run as Admin)";
            }
            else if (locked > 0)
            {
                _statusDot.Fill = StatusAmber;
                _statusMainText.Text = string.Format("{0} account(s) locked · {1} window(s) open — click Unlock before launching another", locked, windowCount);
            }
            else
            {
                _statusDot.Fill = StatusGreen;
                _statusMainText.Text = string.Format("Multi-instance ready · {0} Main, {1} AFK Saver", mainCount, afkCount);
            }

            string robloxRamStr = totalMb >= 1024.0
                ? (totalMb / 1024.0).ToString("0.00") + " GB"
                : totalMb.ToString("0") + " MB";

            _statusRamText.Text = string.Format(
                "Free RAM: {0:0.0} GB (Roblox {1})",
                availRamGb,
                robloxRamStr);

            if (_statusAfkSizeText != null)
                _statusAfkSizeText.Text = (_afkAutoResizeToggle != null && _afkAutoResizeToggle.IsChecked == true)
                    ? ("AFK Size: " + _afkWindowSize.Name)
                    : "AFK Size: Keep";

            if (_instancesSummaryText != null)
            {
                _instancesSummaryText.Text = total == 0
                    ? "No Roblox accounts running right now."
                    : string.Format("{0} account(s) running · {1} using {2} total RAM.", total, windowCount + " open window(s)", robloxRamStr);
            }
        }

        private RobloxInstanceInfo FindInstanceByPid(int pid)
        {
            var found = _latestScan.FirstOrDefault(x => x.ProcessId == pid);
            if (found != null) return found;
            return _instances.FirstOrDefault(x => x.ProcessId == pid);
        }

        private Task ToggleSelectedRoleAsync()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null)
            {
                Log("WARN", "Select a Roblox account first.");
                return Task.FromResult(0);
            }
            return ToggleRoleForPidAsync(selected.ProcessId);
        }

        private async Task ToggleRoleForPidAsync(int pid)
        {
            await _updateGate.WaitAsync();
            try
            {
                InstanceRuntimeState st;
                if (_closed || !_instanceStates.TryGetValue(pid, out st) || !st.Role.HasValue) return;
                var target = FindInstanceByPid(pid);
                if (target == null) return;
                InstanceRole newRole = st.Role.Value == InstanceRole.AfkSaver
                    ? InstanceRole.Main : InstanceRole.AfkSaver;
                CancelAntiAfkPulse();
                st.ManualAudioOverride = false;
                st.Role = newRole;
                if (newRole == InstanceRole.Main)
                {
                    st.AppliedAfkProfile = false;
                    foreach (var window in target.Windows)
                    {
                        _sizedAfkWindows.Remove(window.Handle);
                        _resizeRetryAfter.Remove(window.Handle);
                        _autoMinimizedAfkWindows.Remove(window.Handle);
                    }
                }
                else
                {
                    foreach (var window in target.Windows)
                        CapturePreAfkWindowStateIfNormal(window.Handle, pid);
                    st.AppliedAfkProfile = true;
                }

                PersistInstanceSession();
                if (newRole == InstanceRole.AfkSaver)
                    RestorePerformancePriority(pid);
                await ApplyInstanceProfileAsync(target, newRole, trim: newRole == InstanceRole.AfkSaver);
                if (_closed) return;

                if (newRole == InstanceRole.Main)
                {
                    string presetErr = await Task.Run(() => RobloxGraphicsSettings.RestorePendingPreset());
                    if (_closed) return;
                    if (presetErr != null) Log("WARN", presetErr);

                    IntPtr targetHwnd = target.WindowHandle != IntPtr.Zero
                        ? target.WindowHandle
                        : target.Windows.Select(w => w.Handle).FirstOrDefault(h => h != IntPtr.Zero);
                    if (targetHwnd != IntPtr.Zero && !IsDocked(targetHwnd))
                    {
                        RestoreWindowToMainLayout(targetHwnd, pid, focusWindow: true);
                        Log("OK", string.Format("Restored {0} window to {1} mode.", target.Label, _mainRestoreMode));
                    }
                }
            }
            finally
            {
                _updateGate.Release();
            }
            await RefreshAsync(allowAutoActions: false);
        }

        private void LogAfkApplyResult(string label, AfkApplyResult res)
        {
            if (res.Role == InstanceRole.AfkSaver)
            {
                string ramNote = res.RamTrimmed
                    ? string.Format("RAM {0:0} → {1:0} MB", res.BeforeWorkingSetMB, res.AfterWorkingSetMB)
                    : "RAM unchanged";
                string cpuNote = res.CpuCapApplied && res.CpuCapRequested ? ", 8% CPU cap" : "";
                Log(res.Warnings.Count == 0 ? "OK" : "INFO", string.Format("AFK profile checked for {0} ({1}{2}).", label, ramNote, cpuNote));
            }
            else
            {
                Log(res.Warnings.Count == 0 ? "OK" : "WARN", "Main profile checked for " + label + ".");
            }

            foreach (string w in res.Warnings)
            {
                if (w.IndexOf("No active audio session", StringComparison.OrdinalIgnoreCase) < 0)
                    Log("WARN", w);
            }
        }

        private async Task OptimizeRamNowAsync(int? preferredPid = null)
        {
            if (_closed || _optimizingRam) return;
            _optimizingRam = true;
            int feedbackGen = ++_optimizeRamFeedbackGen;

            if (_optimizeRamBtn != null)
            {
                _optimizeRamBtn.IsEnabled = false;
                SetButtonStyle(_optimizeRamBtn, "Optimizing...", BgElevated, TextSecondary, BorderSubtle);
            }

            try
            {
                var targets = AfkOptimizer.SelectRamTrimTargets(
                    _latestScan,
                    NativeMethods.GetForegroundWindow(),
                    isManual: true,
                    preferredPid: preferredPid);

                double totalBefore = 0;
                double totalAfter = 0;
                int okCount = 0;
                int failCount = 0;
                string lastError = null;

                foreach (var inst in targets)
                {
                    double b = 0, a = 0;
                    string err = null;
                    bool ok = await Task.Run(() => AfkOptimizer.TrimWorkingSet(inst.ProcessId, out b, out a, out err));
                    if (_closed) return;
                    if (ok)
                    {
                        okCount++;
                        totalBefore += b;
                        totalAfter += a;
                    }
                    else
                    {
                        failCount++;
                        lastError = err;
                        if (!string.IsNullOrEmpty(err))
                            Log("WARN", err);
                    }
                }

                _engine.ReleaseScanBuffer();
                double selfBefore = 0, selfAfter = 0;
                string selfErr;
                int myPid = Process.GetCurrentProcess().Id;
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    AfkOptimizer.TrimWorkingSet(myPid, out selfBefore, out selfAfter, out selfErr);
                });
                if (_closed) return;

                double freedRoblox = Math.Max(0, totalBefore - totalAfter);
                double freedSelf = Math.Max(0, selfBefore - selfAfter);

                string btnLabel;
                System.Windows.Media.Brush btnBg = StatusGreenBg;
                System.Windows.Media.Brush btnFg = StatusGreen;
                System.Windows.Media.Brush btnBorder = StatusGreen;

                if (okCount > 0)
                {
                    string freedText = freedRoblox >= 1024.0
                        ? string.Format("{0:0.0} GB", freedRoblox / 1024.0)
                        : string.Format("{0:0} MB", freedRoblox);
                    Log("OK", string.Format(
                        "Optimized RAM: freed ~{0} from {1} Roblox account(s) ({2:0} → {3:0} MB) + ~{4:0} MB from RoMulti.",
                        freedText, okCount, totalBefore, totalAfter, freedSelf));
                    btnLabel = freedRoblox >= 1.0 ? ("Freed ~" + freedText) : ("Trimmed (" + okCount + ")");
                }
                else if (failCount > 0)
                {
                    btnLabel = "Trim Failed";
                    btnBg = StatusAmberBg;
                    btnFg = StatusAmber;
                    btnBorder = StatusAmber;
                    if (!string.IsNullOrEmpty(lastError))
                        Log("WARN", "RAM optimize failed: " + lastError);
                }
                else
                {
                    string extra = _latestScan.Count > 0
                        ? "No background Roblox accounts to trim."
                        : "Launch Roblox to trim game RAM too.";
                    Log("OK", string.Format("Optimized RoMulti RAM (~{0:0} MB freed). {1}", freedSelf, extra));
                    btnLabel = freedSelf >= 1.0 ? string.Format("RoMulti -{0:0} MB", freedSelf) : "RAM OK";
                }

                await RefreshAsync(allowAutoActions: false);
                if (_closed) return;

                if (_optimizeRamBtn != null && _optimizeRamFeedbackGen == feedbackGen)
                {
                    SetButtonStyle(_optimizeRamBtn, btnLabel, btnBg, btnFg, btnBorder);
                    _optimizeRamBtn.IsEnabled = true;
                    AwaitUi(ResetOptimizeRamButtonLaterAsync(feedbackGen));
                }
            }
            finally
            {
                _optimizingRam = false;
                if (!_closed && _optimizeRamBtn != null && !_optimizeRamBtn.IsEnabled)
                {
                    SetButtonStyle(_optimizeRamBtn, "Optimize RAM", BgElevated, TealAccent, BorderSubtle);
                    _optimizeRamBtn.IsEnabled = true;
                }
            }
        }

        private async Task ResetOptimizeRamButtonLaterAsync(int expectedGen)
        {
            await Task.Delay(4000);
            if (_closed || _optimizingRam || _optimizeRamFeedbackGen != expectedGen || _optimizeRamBtn == null) return;
            SetButtonStyle(_optimizeRamBtn, "Optimize RAM", BgElevated, TealAccent, BorderSubtle);
        }

        private async Task UnlockAllAsync()
        {
            await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
            bool includeMutex = _includeMutexToggle.IsChecked == true;
            var targets = _latestScan.Where(x => x.State == SingletonState.Locked || x.SingletonHandleCount > 0).ToList();

            if (targets.Count == 0)
            {
                Log("INFO", "All running accounts are already unlocked.");
                return;
            }

            int totalClosed = 0;
            foreach (var inst in targets)
            {
                var res = await Task.Run(() => _engine.UnlockInstance(inst.ProcessId, includeMutex));
                if (res.ClosedCount > 0)
                {
                    totalClosed += res.ClosedCount;
                    Log("OK", string.Format("Unlocked {0} ({1} lock closed).", inst.Label, res.ClosedCount));
                }
                else if (!string.IsNullOrEmpty(res.ErrorMessage))
                {
                    Log("ERR", res.ErrorMessage);
                }
            }

            if (totalClosed > 0)
                await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
        }

        private async Task UnlockSelectedAsync()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null)
            {
                Log("WARN", "Select a Roblox account first.");
                return;
            }

            bool includeMutex = _includeMutexToggle.IsChecked == true;
            var res = await Task.Run(() => _engine.UnlockInstance(selected.ProcessId, includeMutex));
            if (res.ClosedCount > 0)
                Log("OK", string.Format("Unlocked {0}.", selected.Label));
            else if (!string.IsNullOrEmpty(res.ErrorMessage))
                Log("ERR", res.ErrorMessage);
            else
                Log("INFO", selected.Label + " is already unlocked.");

            await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
        }

        private async Task CloseSelectedHandleAsync()
        {
            var h = _handlesList.SelectedItem as RobloxHandleInfo;
            if (h == null)
            {
                Log("WARN", "Select a handle in the lower pane first.");
                return;
            }

            if (!h.IsPrimaryTarget)
            {
                var confirm = MessageBox.Show(
                    "'" + h.ShortName + "' is not a primary Roblox singleton lock.\nClosing non-singleton handles can destabilize the client.\n\nClose this handle anyway?",
                    "Confirm Close Handle",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }

            string err = null;
            bool ok = await Task.Run(() => _engine.CloseSpecificHandle(h.ProcessId, h.HandleValue, h.FullObjectName, out err));
            if (ok)
                Log("OK", string.Format("Closed handle {0} ({1}).", h.HandleHex, h.ShortName));
            else
                Log("ERR", err ?? "Failed to close handle.");

            await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
        }

        private void FocusSelected()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null) return;
            if (selected.WindowHandle == IntPtr.Zero)
            {
                Log("WARN", selected.Label + " has no visible window yet.");
                return;
            }

            RobloxHandleEngine.FocusWindow(selected.WindowHandle);
            Log("INFO", "Focused " + selected.Label + ".");
        }

        private void RenameSelected()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null)
            {
                Log("WARN", "Select a Roblox account to rename.");
                return;
            }
            RenameInstanceByPid(selected.ProcessId);
        }

        private void RenameInstanceByPid(int pid)
        {
            var target = FindInstanceByPid(pid);
            if (target == null) return;

            string newLabel = PromptRenameDialog(target.Label);
            if (string.IsNullOrWhiteSpace(newLabel)) return;

            GetOrCreateState(target.ProcessId).CustomLabel = newLabel.Trim();
            PersistInstanceSession();
            if (target.WindowHandle != IntPtr.Zero)
                RobloxHandleEngine.RenameWindow(target.WindowHandle, "Roblox — " + newLabel.Trim());

            Log("OK", string.Format("Renamed account to '{0}'.", newLabel.Trim()));
            AwaitUi(RefreshAsync(allowAutoActions: false));
        }

        private async Task ToggleAudioMuteForPidAsync(int pid, string label)
        {
            string err = null;
            bool targetMute = false;
            bool ok = await Task.Run(() =>
            {
                var mutedPids = AfkOptimizer.GetMutedPids();
                bool curMuted = mutedPids.Contains(pid);
                targetMute = !curMuted;
                return AfkOptimizer.SetProcessAudioMute(pid, targetMute, out err);
            });
            if (_closed) return;

            if (ok)
            {
                var st = GetOrCreateState(pid);
                st.ManualAudioOverride = true;
                st.CachedAudioMuted = targetMute;
                Log("OK", string.Format("{0} audio {1}.", string.IsNullOrWhiteSpace(label) ? ("PID " + pid) : label, targetMute ? "muted" : "unmuted"));
                await RefreshAsync(allowAutoActions: false);
            }
            else
            {
                Log("WARN", err ?? "Could not toggle audio mute.");
            }
        }

        private void TileAllWindows(TileLayout layout)
        {
            var source = (_latestScan.Count > 0 ? (IEnumerable<RobloxInstanceInfo>)_latestScan : _instances).ToList();
            int docked = source.RemoveAll(x => IsDocked(x.WindowHandle));
            if (docked > 0) Log("INFO", docked + " docked window(s) stay in RoMulti. Use Pop Out or Release to arrange them too.");

            if (layout == TileLayout.MainAndAfkStrip)
            {
                var mainHwnds = source.Where(x => x.Role == InstanceRole.Main && x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
                var afkHwnds = source.Where(x => x.Role == InstanceRole.AfkSaver && x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
                if (mainHwnds.Count == 0 && afkHwnds.Count == 0)
                {
                    Log("WARN", "No visible Roblox windows found to arrange.");
                    return;
                }
                MarkAfkWindowsManuallyArranged(source);
                int arranged = RobloxHandleEngine.ArrangeMainAndAfkStrip(mainHwnds, afkHwnds);
                Log(arranged > 0 ? "OK" : "WARN", arranged > 0
                    ? string.Format("Arranged {0} window(s) into Main + AFK Strip.", arranged)
                    : "No visible Roblox windows found to arrange.");
                return;
            }

            if (layout == TileLayout.AfkToSecondMonitor)
            {
                if (Forms.Screen.AllScreens.Length <= 1)
                {
                    Log("WARN", "No secondary monitor detected.");
                    return;
                }
                var afkHwnds = source.Where(x => x.Role == InstanceRole.AfkSaver && x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
                if (afkHwnds.Count == 0)
                {
                    Log("WARN", "No visible AFK Saver windows to move.");
                    return;
                }
                MarkAfkWindowsManuallyArranged(source);
                string note;
                int moved2 = RobloxHandleEngine.MoveAfkToSecondMonitor(afkHwnds, out note);
                Log(moved2 > 0 ? "OK" : "WARN", moved2 > 0
                    ? string.Format("Moved {0} AFK window(s) to secondary monitor.", moved2)
                    : (note ?? "Could not move AFK windows."));
                return;
            }

            var hwnds = source.Where(x => x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
            if (hwnds.Count == 0)
            {
                Log("WARN", "No visible Roblox windows found to arrange.");
                return;
            }

            MarkAfkWindowsManuallyArranged(source);
            int moved = RobloxHandleEngine.TileWindows(hwnds, layout);
            Log("OK", string.Format("Arranged {0} Roblox window(s).", moved));
        }

        private async Task CloseOrKillInstanceAsync(int pid, IntPtr hwnd, string label, bool skipConfirm)
        {
            string displayName = string.IsNullOrWhiteSpace(label) ? ("PID " + pid) : label;
            if (!skipConfirm)
            {
                var res = MessageBox.Show(
                    string.Format("Close {0} (PID {1})?\n\nTip: Hold Shift while clicking Close to skip confirmation.", displayName, pid),
                    "Close Roblox Instance",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (res != MessageBoxResult.Yes) return;
            }

            GetOrCreateState(pid).IntentionalClose = true;
            string err = null;
            bool ok = await Task.Run(() => RobloxHandleEngine.CloseOrKillProcess(pid, out err));
            if (_closed) return;
            if (ok)
                Log("WARN", string.Format("Closed {0} (PID {1}).", displayName, pid));
            else
            {
                InstanceRuntimeState st;
                if (_instanceStates.TryGetValue(pid, out st)) st.IntentionalClose = false;
                Log("ERR", "Failed to close " + displayName + ": " + err);
            }

            await RefreshAsync(allowAutoActions: false);
        }

        private Task KillSelectedAsync()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null) return Task.FromResult(0);
            bool skipConfirm = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            return CloseOrKillInstanceAsync(selected.ProcessId, selected.WindowHandle, selected.Label, skipConfirm);
        }

        private async Task KillAllAsync()
        {
            var targets = (_latestScan.Count > 0 ? (IEnumerable<RobloxInstanceInfo>)_latestScan : _instances).ToList();
            if (targets.Count == 0) return;

            var res = MessageBox.Show(
                string.Format("Close ALL {0} running Roblox account(s)?", targets.Count),
                "Close All Roblox Accounts",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (res != MessageBoxResult.Yes) return;

            foreach (var inst in targets) GetOrCreateState(inst.ProcessId).IntentionalClose = true;
            var failedPids = new List<int>();
            int killed = await Task.Run(() =>
            {
                int count = 0;
                foreach (var inst in targets)
                {
                    string err;
                    if (RobloxHandleEngine.CloseOrKillProcess(inst.ProcessId, out err))
                        count++;
                    else
                        failedPids.Add(inst.ProcessId);
                }
                return count;
            });
            if (_closed) return;
            foreach (int failedPid in failedPids)
            {
                InstanceRuntimeState st;
                if (_instanceStates.TryGetValue(failedPid, out st)) st.IntentionalClose = false;
            }

            Log("WARN", "Closed " + killed + " Roblox account(s).");
            await RefreshAsync(allowAutoActions: false);
        }

        private async Task LaunchNewRobloxAsync(bool forceLowSpec = false)
        {
            if (_latestScan.Any(x => x.State == SingletonState.Locked))
            {
                var r = MessageBox.Show(
                    "A running Roblox account still holds the single-instance lock.\nUnlock it first before launching a new client?",
                    "Locked Account Detected",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (r == MessageBoxResult.Cancel) return;
                if (r == MessageBoxResult.Yes)
                {
                    bool includeMutex = _includeMutexToggle.IsChecked == true;
                    var lockedPids = _latestScan.Where(x => x.State == SingletonState.Locked).Select(x => x.ProcessId).ToList();
                    await Task.Run(() =>
                    {
                        foreach (int pidToUnlock in lockedPids)
                            _engine.UnlockInstance(pidToUnlock, includeMutex);
                    });
                    if (_closed) return;
                    Log("OK", "Unlocked running account(s) before launch.");
                }
            }

            bool hasMainRunning = _latestScan.Any(x => x.Role == InstanceRole.Main);
            bool autoAfkEnabled = _autoAfkToggle != null && _autoAfkToggle.IsChecked == true;
            bool lowSpecEnabled = _afkLowSpecLaunchToggle != null && _afkLowSpecLaunchToggle.IsChecked == true;
            bool launchAsAfk = forceLowSpec || (autoAfkEnabled && hasMainRunning);
            bool applyLowSpec = forceLowSpec || (lowSpecEnabled && launchAsAfk);

            bool swappedXml = PrepareLaunchGraphics(applyLowSpec, logMainPresetApplied: true);

            string msg;
            int pid;
            DateTime startTime;
            bool ok = RobloxHandleEngine.LaunchNewRobloxClient(out msg, out pid, out startTime);
            if (ok && launchAsAfk)
            {
                if (pid != 0 && startTime != DateTime.MinValue)
                    _pendingAfkLaunches[pid] = startTime;
                else
                    Log("WARN", "Roblox started without a trackable process ID. Check its AFK Saver role after it opens.");
            }
            CompleteLaunchGraphics(
                ok,
                swappedXml,
                pid,
                startTime,
                "Launched AFK Roblox with a temporary Graphics 1 / 30 FPS preset.",
                msg,
                msg);
            if (ok) AwaitUi(RefreshAsync(allowAutoActions: false));
        }

        private async Task ReapplyAfkCpuCapToAllAsync()
        {
            await _updateGate.WaitAsync();
            try
            {
                if (_closed) return;
                bool enable = _afkCpuCapToggle.IsChecked == true;
                foreach (var inst in _latestScan.Where(x => x.Role == InstanceRole.AfkSaver))
                {
                    if (_closed) return;
                    await ApplyInstanceProfileAsync(inst, InstanceRole.AfkSaver);
                }
                if (!_closed) Log("INFO", enable ? "AFK CPU cap enabled." : "AFK CPU cap disabled.");
            }
            finally
            {
                _updateGate.Release();
            }
            if (!_closed) await RefreshAsync(allowAutoActions: false);
        }

        private void ScheduleNextAntiAfkPulses()
        {
            var now = DateTime.UtcNow;
            _nextAfkPulseUtc = now.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
            _nextMainPulseUtc = now.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
        }

        private void UpdateAntiAfkVisuals()
        {
            bool enabled = _antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true;
            string modeShort = _antiAfkMode == AntiAfkMode.ClickOnly ? "Click" : "Move";

            if (_antiAfkModeDescText != null)
            {
                _antiAfkModeDescText.Text = _antiAfkMode == AntiAfkMode.ClickOnly
                    ? "Safe viewport click only. Best for games without custom AFK detectors (never presses movement or skill keys)."
                    : "Randomized 4-step W/S/D/A patrol, jump & subtle camera nudge to bypass strict in-game AFK systems.";
            }

            if (_antiAfkMenuBtn != null)
            {
                SetButtonStyle(_antiAfkMenuBtn,
                    "Anti-AFK",
                    enabled ? StatusGreenBg : BgElevated,
                    enabled ? StatusGreen : TextPrimary,
                    enabled ? StatusGreen : BorderSubtle);
            }

            if (_trayAntiAfkItem != null)
                _trayAntiAfkItem.Text = enabled ? "Pause Anti-AFK" : "Resume Anti-AFK";

            if (!enabled)
            {
                if (_antiAfkCountdownText != null) _antiAfkCountdownText.Text = "Paused";
                if (_statusAntiAfkSep != null) _statusAntiAfkSep.Visibility = Visibility.Collapsed;
                if (_statusAntiAfkText != null) _statusAntiAfkText.Visibility = Visibility.Collapsed;
                return;
            }

            bool hasEligibleAfk = _latestScan.Any(x => x.Role == InstanceRole.AfkSaver && IsAntiAfkEligible(x));
            bool hasEligibleMain = _latestScan.Any(x => x.Role == InstanceRole.Main && IsAntiAfkEligible(x));
            DateTime nextPulse = !hasEligibleAfk && hasEligibleMain
                ? _nextMainPulseUtc
                : hasEligibleMain && _nextMainPulseUtc < _nextAfkPulseUtc
                    ? _nextMainPulseUtc
                    : _nextAfkPulseUtc;

            TimeSpan remain = nextPulse - DateTime.UtcNow;
            if (remain < TimeSpan.Zero) remain = TimeSpan.Zero;
            string timeText = string.Format("{0}m {1:00}s", (int)remain.TotalMinutes, remain.Seconds);

            if (_antiAfkCountdownText != null)
                _antiAfkCountdownText.Text = "Next in " + timeText;

            if (_statusAntiAfkSep != null) _statusAntiAfkSep.Visibility = Visibility.Visible;
            if (_statusAntiAfkText != null)
            {
                _statusAntiAfkText.Text = string.Format("Anti-AFK: {0} ({1})", modeShort, timeText);
                _statusAntiAfkText.Visibility = Visibility.Visible;
            }
        }

        private async Task RunAntiAfkTimerTickAsync()
        {
            if (_closed || _antiAfkEnabledToggle.IsChecked != true) return;
            UpdateAntiAfkVisuals();
            if (_antiAfkPulseCancellation != null) return;

            DateTime now = DateTime.UtcNow;
            bool dueAfk = now >= _nextAfkPulseUtc;
            bool dueMain = now >= _nextMainPulseUtc && _latestScan.Any(x => x.Role == InstanceRole.Main && IsAntiAfkEligible(x));
            if (!dueAfk && !dueMain) return;

            using (var pulse = new CancellationTokenSource())
            {
                _antiAfkPulseCancellation = pulse;
                try
                {
                    if (dueAfk && !await RunScheduledAntiAfkPulseAsync(InstanceRole.AfkSaver, pulse.Token))
                    {
                        if (!pulse.IsCancellationRequested && _nextMainPulseUtc < _nextAfkPulseUtc)
                            _nextMainPulseUtc = _nextAfkPulseUtc;
                        return;
                    }

                    if (dueMain && !pulse.IsCancellationRequested &&
                        !await RunScheduledAntiAfkPulseAsync(InstanceRole.Main, pulse.Token) &&
                        !pulse.IsCancellationRequested && _nextAfkPulseUtc < _nextMainPulseUtc)
                        _nextAfkPulseUtc = _nextMainPulseUtc;
                }
                finally
                {
                    _antiAfkPulseCancellation = null;
                    UpdateAntiAfkVisuals();
                }
            }
        }

        private bool IsAntiAfkEligible(RobloxInstanceInfo inst)
        {
            return !inst.IsDisconnected && inst.WindowHandle != IntPtr.Zero &&
                StageDocking.AntiAfkAllowed(IsDocked(inst.WindowHandle), NativeMethods.GetForegroundWindow() == inst.WindowHandle) &&
                inst.AntiAfkModeOverride != InstanceAntiAfkMode.Off &&
                (inst.Role == InstanceRole.AfkSaver || _antiAfkMainToggle.IsChecked == true ||
                    inst.AntiAfkModeOverride != InstanceAntiAfkMode.Default);
        }

        private async Task<bool> RunScheduledAntiAfkPulseAsync(InstanceRole role, CancellationToken cancellation)
        {
            IDisposable focusLease;
            if (!_extensionFocusLock.TryAcquire("anti-afk", "Scheduled Anti-AFK pulse", out focusLease))
            {
                DateTime retryAt = DateTime.UtcNow.AddSeconds(15);
                if (role == InstanceRole.Main) _nextMainPulseUtc = retryAt;
                else _nextAfkPulseUtc = retryAt;
                return false;
            }

            AntiAfkPulseResult result;
            try
            {
                var targets = _latestScan.Where(x => x.Role == role && IsAntiAfkEligible(x)).ToList();
                var mode = _antiAfkMode;
                Action<int, Func<bool>> focusHook = _extensionManager != null
                    ? (Action<int, Func<bool>>)_extensionManager.NotifyAntiAfkInstanceFocused
                    : null;
                result = await Task.Run(() =>
                    AntiAfkKeeper.ExecutePulse(targets, mode, true, role == InstanceRole.Main, cancellation, focusHook));
            }
            finally
            {
                focusLease.Dispose();
            }
            if (PauseAfterFocusRestoreFailure(result)) return false;
            if (cancellation.IsCancellationRequested) return false;

            bool paused = result.DeferredBecauseUserBusy || result.Interrupted;
            bool failed = result.FocusFailedCount > 0 || result.InputFailedCount > 0;
            TimeSpan delay = result.DeferredBecauseUserBusy ? TimeSpan.FromSeconds(20)
                : paused || failed ? TimeSpan.FromMinutes(_antiAfkIntervalMinutes)
                : AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes);
            DateTime next = DateTime.UtcNow.Add(delay);
            if (role == InstanceRole.Main) _nextMainPulseUtc = next;
            else _nextAfkPulseUtc = next;

            if (result.Interrupted || failed) Log("WARN", result.Summary);
            else if (result.PulsedCount > 0) Log("OK", result.Summary);
            return !paused;
        }

        private async Task RunManualAntiAfkPulseAsync()
        {
            if (_closed || _antiAfkPulseCancellation != null) return;
            var targets = _latestScan.Where(IsAntiAfkEligible).ToList();
            if (targets.Count == 0)
            {
                Log("WARN", "No eligible Roblox windows to pulse.");
                return;
            }

            IDisposable focusLease;
            if (!_extensionFocusLock.TryAcquire("anti-afk", "Manual Anti-AFK pulse", out focusLease))
            {
                string owner = _extensionFocusLock.CurrentOwner ?? "another extension";
                Log("WARN", "Focus lock is currently held by '" + owner + "'. Try again in a moment.");
                return;
            }

            using (focusLease)
            using (var pulse = new CancellationTokenSource())
            {
                _antiAfkPulseCancellation = pulse;
                try
                {
                    var mode = _antiAfkMode;
                    Action<int, Func<bool>> focusHook = _extensionManager != null
                        ? (Action<int, Func<bool>>)_extensionManager.NotifyAntiAfkInstanceFocused
                        : null;
                    var result = await Task.Run(() =>
                        AntiAfkKeeper.ExecutePulse(targets, mode, false, true, pulse.Token, focusHook));
                    if (!PauseAfterFocusRestoreFailure(result) && !pulse.IsCancellationRequested)
                    {
                        Log(result.Interrupted || result.FocusFailedCount > 0 || result.InputFailedCount > 0 ? "WARN" : "OK",
                            "Test pulse: " + result.Summary);
                        if (_antiAfkEnabledToggle.IsChecked == true) ScheduleNextAntiAfkPulses();
                    }
                }
                finally
                {
                    _antiAfkPulseCancellation = null;
                    UpdateAntiAfkVisuals();
                }
            }
        }

        private bool PauseAfterFocusRestoreFailure(AntiAfkPulseResult result)
        {
            if (!result.FocusRestoreFailed) return false;
            if (_antiAfkEnabledToggle.IsChecked == true)
                _antiAfkEnabledToggle.IsChecked = false;
            Log("WARN", result.Summary + " Scheduled Anti-AFK is paused.");
            return true;
        }

        private void CancelAntiAfkPulse()
        {
            if (_antiAfkPulseCancellation != null) _antiAfkPulseCancellation.Cancel();
        }

        private async Task CloseAfterAntiAfkAsync()
        {
            CancelAntiAfkPulse();
            while (_antiAfkPulseCancellation != null) await Task.Delay(25);
            _waitingToClose = false;
            _isExiting = true;
            Close();
        }

        private bool RestartSelf(string extraArgs, bool asAdmin)
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                string args = "--wait-pid " + Process.GetCurrentProcess().Id;
                if (!string.IsNullOrWhiteSpace(extraArgs))
                    args += " " + extraArgs.Trim();

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = args,
                    UseShellExecute = asAdmin
                };
                if (asAdmin) psi.Verb = "runas";
                Process.Start(psi);
                _isExiting = true;
                Close();
                return true;
            }
            catch (Exception ex)
            {
                Log("WARN", (asAdmin ? "Admin elevation cancelled: " : "Could not restart RoMulti: ") + ex.Message);
                return false;
            }
        }

        private async Task RestartAsAdminAsync()
        {
            if (await StopBackgroundFirstAsync("restart RoMulti")) RestartSelf(null, asAdmin: true);
        }

        private void RestartAsAdmin()
        {
            AwaitUi(RestartAsAdminAsync());
        }

        private string PromptRenameDialog(string currentLabel)
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock
            {
                Text = "Account Label",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var tb = CreateThemedTextBox(currentLabel ?? "");
            body.Children.Add(tb);

            string result = null;
            ShowModalInputDialog("Rename Account", 380, body, "Save", () => { tb.Focus(); tb.SelectAll(); }, () =>
            {
                result = tb.Text;
                return true;
            });
            return result;
        }

        private void InitTrayIcon()
        {
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = ExtractAppIcon(),
                Text = "RoMulti",
                Visible = true
            };

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open RoMulti", null, (s, e) => Dispatcher.Invoke(() => { if (!_closed) RestoreFromTray(); }));

            bool autoUnlockOn = _autoUnlockToggle != null && _autoUnlockToggle.IsChecked == true;
            _trayAutoUnlockItem = new Forms.ToolStripMenuItem(autoUnlockOn ? "Auto-Unlock: ON" : "Auto-Unlock: OFF");
            _trayAutoUnlockItem.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                if (_closed) return;
                _autoUnlockToggle.IsChecked = !(_autoUnlockToggle.IsChecked == true);
            });
            menu.Items.Add(_trayAutoUnlockItem);

            bool antiAfkOn = _antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true;
            _trayAntiAfkItem = new Forms.ToolStripMenuItem(antiAfkOn ? "Pause Anti-AFK" : "Resume Anti-AFK");
            _trayAntiAfkItem.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                if (_closed) return;
                _antiAfkEnabledToggle.IsChecked = !(_antiAfkEnabledToggle.IsChecked == true);
            });
            menu.Items.Add(_trayAntiAfkItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Launch AFK (Graphics 1 · 30 FPS)", null, (s, e) => Dispatcher.Invoke(() => { if (!_closed) AwaitUi(LaunchNewRobloxAsync(forceLowSpec: true)); }));
            menu.Items.Add("Unlock All Now", null, (s, e) => Dispatcher.Invoke(() => { if (!_closed) AwaitUi(UnlockAllAsync()); }));
            menu.Items.Add("Trim AFK RAM Now", null, (s, e) => Dispatcher.Invoke(() => { if (!_closed) AwaitUi(OptimizeRamNowAsync()); }));
            menu.Items.Add("Tile Roblox Windows", null, (s, e) => Dispatcher.Invoke(() => { if (!_closed) TileAllWindows(TileLayout.AutoGrid); }));
            menu.Items.Add("Main + AFK Strip Layout", null, (s, e) => Dispatcher.Invoke(() => { if (!_closed) TileAllWindows(TileLayout.MainAndAfkStrip); }));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit RoMulti", null, (s, e) => Dispatcher.Invoke(() =>
            {
                if (_closed) return;
                _isExiting = true;
                Close();
            }));

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (s, e) => Dispatcher.Invoke(() => { if (!_closed) RestoreFromTray(); });
        }

        private void UpdateAutoUnlockVisual(bool enabled)
        {
            if (_trayAutoUnlockItem != null)
                _trayAutoUnlockItem.Text = enabled ? "Auto-Unlock: ON" : "Auto-Unlock: OFF";
        }

        private async void HideToTray()
        {
            SuspendWindowsOverview();
            HideBackgroundView();
            Hide();
            if (_trayIcon != null)
            {
                _trayIcon.ShowBalloonTip(1500, "RoMulti", "Running in System Tray. Double-click icon to reopen.", Forms.ToolTipIcon.Info);
            }

            await _updateGate.WaitAsync();
            try
            {
                if (_closed || IsVisible || _autoUnlockToggle.IsChecked == true) return;
                await Task.Run(() =>
                {
                    _engine.ReleaseScanBuffer();
                    NativeMethods.EmptyWorkingSet(NativeMethods.GetCurrentProcess());
                });
            }
            finally
            {
                _updateGate.Release();
            }
        }

        private async void RestoreFromTray()
        {
            if (_closed) return;
            bool wasMinimized = WindowState == WindowState.Minimized;
            Show();
            WindowState = WindowState.Normal;
            Activate();
            SyncGamingDwmPauseState();
            ResumeWindowsOverview();
            if (!wasMinimized) await RefreshAsync(allowAutoActions: false);
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            bool keepInTray = !_isExiting && (
                (_background != null && _background.IsRunning) ||
                _autoUnlockToggle.IsChecked == true ||
                (_antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true) ||
                _instanceStates.Values.Any(s => s.Role == InstanceRole.AfkSaver) ||
                (_extensionManager != null && _extensionManager.HasActiveBackgroundWork));

            if (keepInTray)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (_antiAfkPulseCancellation != null)
            {
                e.Cancel = true;
                if (!_waitingToClose)
                {
                    _waitingToClose = true;
                    AwaitUi(CloseAfterAntiAfkAsync());
                }
                return;
            }

            if (_background != null && _background.IsRunning && !_leaveBackground)
            {
                e.Cancel = true;
                if (!_waitingToClose)
                {
                    _waitingToClose = true;
                    AwaitUi(CloseAfterBackgroundAsync());
                }
                return;
            }

            _closed = true;
            if (_background != null) _background.Dispose();
            try { _shutdownCts.Cancel(); } catch { }
            if (_extensionManager != null) _extensionManager.Dispose();
            try { _shutdownCts.Dispose(); } catch { }
            UnregisterGlobalHotkeys();
            PersistInstanceSession();
            string restoreError = RobloxGraphicsSettings.RestorePendingPreset(closing: true);
            if (restoreError != null) Log("WARN", restoreError);
            foreach (int pid in _instanceStates.Where(kv => kv.Value.BoostedStartTime.HasValue || kv.Value.IsolatedMain).Select(kv => kv.Key).ToList())
                RestorePerformancePriority(pid);
            string closeCpuDetail;
            bool closeCpuAdmin;
            AfkOptimizer.SetCpuBoostMode("Auto", false, out closeCpuDetail, out closeCpuAdmin);
            AfkOptimizer.SetGamingBoostActive(false);
            StopDocking();
            SuspendWindowsOverview();
            if (_antiAfkTimer != null) _antiAfkTimer.Stop();
            _refreshTimer.Stop();
            AfkOptimizer.ReleaseAllJobs();
            _engine.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                var icon = _trayIcon.Icon;
                var menu = _trayIcon.ContextMenuStrip;
                _trayIcon.Dispose();
                if (menu != null) menu.Dispose();
                if (icon != null) icon.Dispose();
                _trayIcon = null;
            }
        }

        private void Log(string level, string message)
        {
            _activityEntries.Insert(0, new ActivityEntry
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                Level = level,
                Message = message
            });
            while (_activityEntries.Count > 120)
                _activityEntries.RemoveAt(_activityEntries.Count - 1);
        }

        // --- Styling & Helper Controls ---

        private TextBox CreateThemedTextBox(string text)
        {
            return new TextBox
            {
                Text = text ?? "",
                Background = BgCanvas,
                Foreground = TextPrimary,
                CaretBrush = TextPrimary,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 6, 9, 6),
                FontSize = 13
            };
        }

        private Button CreateButton(string text, System.Windows.Media.Brush bg, System.Windows.Media.Brush fg, System.Windows.Media.Brush border, bool primary = false)
        {
            return _palette.CreateButton(text, bg, fg, border, primary);
        }

        private void ApplyRoundedButtonTemplate(ButtonBase btn)
        {
            btn.Template = _palette.RoundedButton;
        }

        private ListView CreateThemedListView()
        {
            var lv = new ListView
            {
                Background = BgCanvas,
                Foreground = TextPrimary,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                SelectionMode = SelectionMode.Single
            };

            var headerStyle = new Style(typeof(GridViewColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, ThemePalette.Live(BgElevated)));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, ThemePalette.Live(TextSecondary)));
            headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, ThemePalette.Live(BorderSubtle)));
            headerStyle.Setters.Add(new Setter(Control.TemplateProperty, HeaderTemplate));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            headerStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 11.5));
            headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            lv.Resources.Add(typeof(GridViewColumnHeader), headerStyle);

            var itemStyle = new Style(typeof(ListViewItem));
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, RowTemplate));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, ThemePalette.Live(TextPrimary)));
            itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            itemStyle.Setters.Add(new Setter(Control.BorderBrushProperty, ThemePalette.Live(BorderSubtle)));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Control.BackgroundProperty, ThemePalette.Live(BgElevated)));
            itemStyle.Triggers.Add(hoverTrigger);

            var selTrigger = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            selTrigger.Setters.Add(new Setter(Control.BackgroundProperty, ThemePalette.Live(AccentBlueBg)));
            selTrigger.Setters.Add(new Setter(Control.ForegroundProperty, ThemePalette.Live(TextPrimary)));
            itemStyle.Triggers.Add(selTrigger);

            lv.ItemContainerStyle = itemStyle;
            return lv;
        }

        // The templates of Windows draw white lines between the columns and a shine on the selected row.
        private const string TemplateHead = "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='";
        private static readonly ControlTemplate HeaderTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(TemplateHead + "GridViewColumnHeader'>" +
            "<Grid>" +
            "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='0,0,0,1' Padding='{TemplateBinding Padding}'>" +
            "<ContentPresenter HorizontalAlignment='Left' VerticalAlignment='Center'/></Border>" +
            // Still there to drag a column wider; its line shows only under the mouse.
            "<Thumb x:Name='PART_HeaderGripper' HorizontalAlignment='Right' Width='9' Cursor='SizeWE'><Thumb.Template><ControlTemplate TargetType='Thumb'>" +
            "<Border Background='Transparent'><Border x:Name='Line' Width='1' HorizontalAlignment='Right' Margin='0,6' Opacity='0' Background='{Binding Foreground, RelativeSource={RelativeSource AncestorType=GridViewColumnHeader}}'/></Border>" +
            "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Line' Property='Opacity' Value='0.6'/></Trigger></ControlTemplate.Triggers>" +
            "</ControlTemplate></Thumb.Template></Thumb>" +
            "</Grid></ControlTemplate>");
        private static readonly ControlTemplate RowTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(TemplateHead + "ListViewItem'>" +
            "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' Padding='2,6'>" +
            "<GridViewRowPresenter VerticalAlignment='Center'/></Border></ControlTemplate>");

        private UIElement WithEmptyText(ListView list, string text)
        {
            var note = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
            var empty = new DataTrigger { Binding = new System.Windows.Data.Binding("HasItems") { Source = list }, Value = false };
            empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible));
            style.Triggers.Add(empty);
            note.Style = style;
            var area = new Grid();
            area.Children.Add(list);
            area.Children.Add(note);
            return area;
        }

        private static GridViewColumn CreateTextColumn(
            string header,
            string bindingPath,
            double width,
            bool bold,
            bool mono,
            string foregroundKey = null,
            Func<object, SolidColorBrush> foregroundSelect = null,
            double fontSize = 0)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(bindingPath));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            if (bold) tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            if (mono) tb.SetValue(TextBlock.FontFamilyProperty, MonoFont);
            if (fontSize > 0) tb.SetValue(TextBlock.FontSizeProperty, fontSize);
            if (foregroundKey != null && foregroundSelect != null)
            {
                tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(foregroundKey)
                {
                    Converter = new CellBrushConverter(foregroundSelect)
                });
            }
            tpl.VisualTree = tb;
            col.CellTemplate = tpl;
            return col;
        }

        private static GridViewColumn CreateBadgeColumn(
            string header,
            double width,
            string textPath,
            string keyPath,
            Func<object, SolidColorBrush> fgSelect,
            Func<object, SolidColorBrush> bgSelect,
            bool bordered)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(bordered ? 10 : 8));
            border.SetValue(Border.PaddingProperty, bordered ? new Thickness(8, 2, 8, 2) : new Thickness(7, 2, 7, 2));
            border.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            var fgConv = new CellBrushConverter(fgSelect);
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(keyPath)
            {
                Converter = new CellBrushConverter(bgSelect)
            });
            if (bordered)
            {
                border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                border.SetValue(Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
            }

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(textPath));
            tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(keyPath) { Converter = fgConv });
            tb.SetValue(TextBlock.FontSizeProperty, 11.0);
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

            border.AppendChild(tb);
            tpl.VisualTree = border;
            col.CellTemplate = tpl;
            return col;
        }

        private static Icon ExtractAppIcon()
        {
            try
            {
                var exeIcon = System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName);
                if (exeIcon != null) return exeIcon;
            }
            catch { }
            return (Icon)SystemIcons.Application.Clone();
        }

        private static ImageSource CreateWindowIconSource()
        {
            using (var icon = ExtractAppIcon())
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
        }

        private SolidColorBrush GetSingletonBrush(object value, bool foreground)
        {
            if (value is SingletonState)
            {
                switch ((SingletonState)value)
                {
                    case SingletonState.Unlocked: return foreground ? StatusGreen : StatusGreenBg;
                    case SingletonState.Locked: return foreground ? StatusAmber : StatusAmberBg;
                    case SingletonState.AccessDenied: return foreground ? StatusRed : StatusRedBg;
                }
            }
            return foreground ? TextSecondary : BgElevated;
        }

        private SolidColorBrush GetHandleRoleBrush(string tag, bool foreground)
        {
            if (tag == "PRIMARY LOCK") return foreground ? StatusAmber : StatusAmberBg;
            if (tag == "LEGACY LOCK") return foreground ? AccentBlue : AccentBlueBg;
            return foreground ? TextSecondary : BgElevated;
        }

        private SolidColorBrush GetActivityBrush(string level, bool foreground)
        {
            if (level == "OK") return foreground ? StatusGreen : StatusGreenBg;
            if (level == "WARN") return foreground ? StatusAmber : StatusAmberBg;
            if (level == "ERR") return foreground ? StatusRed : StatusRedBg;
            return foreground ? AccentBlue : AccentBlueBg;
        }

        private sealed class CellBrushConverter : System.Windows.Data.IValueConverter
        {
            private readonly Func<object, SolidColorBrush> _select;

            public CellBrushConverter(Func<object, SolidColorBrush> select)
            {
                _select = select;
            }

            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                return _select(value);
            }

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                throw new NotSupportedException();
            }
        }
    }
}
