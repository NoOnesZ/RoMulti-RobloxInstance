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

        private readonly Dictionary<int, string> _customLabels = new Dictionary<int, string>();
        private readonly Dictionary<int, InstanceRole> _instanceRoles = new Dictionary<int, InstanceRole>();
        private readonly Dictionary<int, InstanceAntiAfkMode> _antiAfkOverrides = new Dictionary<int, InstanceAntiAfkMode>();
        private readonly Dictionary<int, long> _instanceStartTicks = new Dictionary<int, long>();
        private readonly Dictionary<int, SavedInstanceSession> _restoredSession = InstanceSessionStore.Load();
        private readonly HashSet<int> _appliedAfkPids = new HashSet<int>();
        private readonly HashSet<int> _checkedMainCpuJobs = new HashSet<int>();
        private readonly Dictionary<int, DateTime> _pendingAfkLaunches = new Dictionary<int, DateTime>();
        private readonly Dictionary<int, DateTime> _boostedPriorities = new Dictionary<int, DateTime>();
        private readonly HashSet<int> _attemptedBoosts = new HashSet<int>();
        private readonly HashSet<int> _isolatedMainPids = new HashSet<int>();
        private readonly HashSet<int> _manualAudioOverridePids = new HashSet<int>();
        private readonly Dictionary<int, AfkApplyResult> _profileResults = new Dictionary<int, AfkApplyResult>();
        private readonly Dictionary<int, DateTime> _profileRetryAfter = new Dictionary<int, DateTime>();
        private ToggleButton _performanceModeToggle;
        private ToggleButton _disconnectAlertsToggle;
        private ToggleButton _globalHotkeysToggle;
        private string _mainLowEndPreset = ReadStringSetting("MainLowEndPreset", "Off");
        private string _discordWebhookUrl = ReadStringSetting("DiscordWebhookUrl", "");
        private readonly List<GameBookmark> _gameBookmarks = GameBookmarkStore.Load();
        private readonly HashSet<int> _intentionalClosedPids = new HashSet<int>();
        private readonly Dictionary<int, string> _lastKnownInstances = new Dictionary<int, string>();
        private readonly HashSet<int> _registeredHotkeyIds = new HashSet<int>();
        private int _pendingBookmarkAfkCount;
        private DateTime _pendingBookmarkAfkUntilUtc = DateTime.MinValue;
        private Popup _gamesPopup;
        private StackPanel _gamesListPanel;
        private const int HotkeyFocusBaseId = 9001; // 9001..9004 = Ctrl+Alt+1..4
        private const int HotkeyAntiAfkToggleId = 9005; // Ctrl+Alt+P
        private const int HotkeyMuteToggleId = 9006; // Ctrl+Alt+M
        private readonly Dictionary<int, CachedHandleSnapshot> _cachedHandles = new Dictionary<int, CachedHandleSnapshot>();
        private readonly Dictionary<int, bool> _cachedAudioMuted = new Dictionary<int, bool>();
        private readonly ObservableCollection<RobloxInstanceInfo> _instances = new ObservableCollection<RobloxInstanceInfo>();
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
        private Forms.NotifyIcon _trayIcon;
        private Forms.ToolStripMenuItem _trayAutoUnlockItem;
        private Forms.ToolStripMenuItem _trayAntiAfkItem;
        private ControlTemplate _roundedButtonTemplate;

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
            BgCanvas = AddThemeColor("#0B0F17", "#F3F5F9");
            BgSurface = AddThemeColor("#131924", "#FFFFFF");
            BgElevated = AddThemeColor("#1B2332", "#F1F4F9");
            BgHover = AddThemeColor("#23324D", "#E3EEFF");
            BorderSubtle = AddThemeColor("#232D3F", "#D5DCE6");
            TextPrimary = AddThemeColor("#F1F5F9", "#111827");
            TextSecondary = AddThemeColor("#94A3B8", "#5B687C");
            AccentBlue = AddThemeColor("#60A5FA", "#1D4ED8");
            AccentBlueBg = AddThemeColor("#162947", "#E6F0FF");
            TealAccent = AddThemeColor("#2DD4BF", "#0D7A6F");
            TealBg = AddThemeColor("#102B2B", "#DFF7F3");
            StatusGreen = AddThemeColor("#4ADE80", "#15803D");
            StatusGreenBg = AddThemeColor("#112C1D", "#E4F7EB");
            StatusAmber = AddThemeColor("#FBBF24", "#B45309");
            StatusAmberBg = AddThemeColor("#302410", "#FEF3C7");
            StatusRed = AddThemeColor("#F87171", "#B91C1C");
            StatusRedBg = AddThemeColor("#31171B", "#FEE2E2");
            ApplyTheme(ReadDarkTheme());

            Title = "RoMulti " + Program.Version;
            Icon = CreateWindowIconSource();
            Width = 1280;
            Height = 820;
            MinWidth = 980;
            MinHeight = 660;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BgCanvas;
            Foreground = TextPrimary;
            FontFamily = AppFont;
            FontSize = 13;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            RegisterGlobalDesktopStyles();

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
            string error = await Task.Run(() => RobloxGraphicsSettings.RestorePendingPreset());
            if (error != null && !_closed) Log("WARN", error);
            await RefreshAsync(allowAutoActions: _autoUnlockToggle.IsChecked == true, forceHandleScan: true);
            AfkOptimizer.TrimSelfWorkingSet();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_EXITSIZEMOVE)
            {
                OnHostWindowExitSizeMove();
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
                Padding = new Thickness(12, 10, 12, 10)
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
                Margin = new Thickness(0, 0, 8, 0),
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
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });

            var navPill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Center
            };
            var navStack = new StackPanel { Orientation = Orientation.Horizontal };
            _windowsTab = CreateSegmentOption("Windows", "WorkspaceView", true);
            _windowsTab.FontSize = 12.5;
            _windowsTab.MinWidth = 60;
            _windowsTab.MinHeight = 27;
            _windowsTab.Padding = new Thickness(10, 3, 10, 3);
            _windowsTab.Margin = new Thickness(0, 0, 2, 0);
            _instancesTab = CreateSegmentOption("Instances", "WorkspaceView", false);
            _instancesTab.FontSize = 12.5;
            _instancesTab.MinWidth = 60;
            _instancesTab.MinHeight = 27;
            _instancesTab.Padding = new Thickness(10, 3, 10, 3);
            navStack.Children.Add(_windowsTab);
            navStack.Children.Add(_instancesTab);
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
            _autoUnlockToggle.Margin = new Thickness(0, 0, 10, 0);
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

            _unlockAllBtn = CreateActionButton("Unlock All", BgElevated, TextPrimary, BorderSubtle);
            _unlockAllBtn.Padding = new Thickness(10, 5, 10, 5);
            _unlockAllBtn.Margin = new Thickness(0, 0, 6, 0);
            _unlockAllBtn.ToolTip = "Release Roblox singleton lock so you can launch another account";
            _unlockAllBtn.Click += (s, e) => AwaitUi(UnlockAllAsync());
            right.Children.Add(_unlockAllBtn);

            var launchBtn = CreateActionButton("+ Launch", ActionBlue, System.Windows.Media.Brushes.White, ActionBlue);
            launchBtn.Padding = new Thickness(11, 5, 11, 5);
            launchBtn.Margin = new Thickness(0, 0, 6, 0);
            launchBtn.ToolTip = "Launch a new Roblox instance";
            launchBtn.Click += (s, e) => LaunchNewRoblox(forceLowSpec: false);
            right.Children.Add(launchBtn);

            var gamesBtn = CreateCompactButton("Games ▾", BgElevated, TextPrimary, BorderSubtle);
            gamesBtn.Padding = new Thickness(8, 5, 8, 5);
            gamesBtn.Margin = new Thickness(0, 0, 6, 0);
            gamesBtn.ToolTip = "Saved Roblox games & Private Server links for 1-click launch";
            _gamesPopup = BuildGamesPopup(gamesBtn);
            gamesBtn.Click += (s, e) =>
            {
                if (_antiAfkPopup != null) _antiAfkPopup.IsOpen = false;
                if (_settingsPopup != null) _settingsPopup.IsOpen = false;
                RebuildGamesBookmarkList();
                _gamesPopup.IsOpen = !_gamesPopup.IsOpen;
            };
            right.Children.Add(gamesBtn);
            right.Children.Add(_gamesPopup);

            _antiAfkMenuBtn = CreateCompactButton("Anti-AFK ▾", BgElevated, TextPrimary, BorderSubtle);
            _antiAfkMenuBtn.Padding = new Thickness(9, 5, 9, 5);
            _antiAfkMenuBtn.Margin = new Thickness(0, 0, 6, 0);
            _antiAfkMenuBtn.ToolTip = "Configure Anti-AFK mode (Click Only or Movement Pattern) and interval";
            _antiAfkPopup = BuildAntiAfkPopup(_antiAfkMenuBtn);
            _antiAfkMenuBtn.Click += (s, e) =>
            {
                if (_settingsPopup != null) _settingsPopup.IsOpen = false;
                if (_gamesPopup != null) _gamesPopup.IsOpen = false;
                _antiAfkPopup.IsOpen = !_antiAfkPopup.IsOpen;
            };
            right.Children.Add(_antiAfkMenuBtn);
            right.Children.Add(_antiAfkPopup);

            var settingsBtn = CreateCompactButton("Settings ▾", BgElevated, TextPrimary, BorderSubtle);
            settingsBtn.Padding = new Thickness(9, 5, 9, 5);
            settingsBtn.Margin = new Thickness(0, 0, 6, 0);
            settingsBtn.ToolTip = "AFK window size, Performance Mode, CPU cap, hotkeys, alerts, and window layouts";
            _settingsPopup = BuildSettingsPopup(settingsBtn);
            settingsBtn.Click += (s, e) =>
            {
                if (_antiAfkPopup != null) _antiAfkPopup.IsOpen = false;
                if (_gamesPopup != null) _gamesPopup.IsOpen = false;
                _settingsPopup.IsOpen = !_settingsPopup.IsOpen;
            };
            right.Children.Add(settingsBtn);
            right.Children.Add(_settingsPopup);

            right.Children.Add(BuildThemePicker());

            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            bar.Child = grid;
            return bar;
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

            var modePill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(3)
            };
            var modeGrid = new Grid();
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var clickOpt = CreateSegmentOption("Click Only", "AntiAfkModeGroup", _antiAfkMode == AntiAfkMode.ClickOnly);
            clickOpt.MinWidth = 0;
            clickOpt.MinHeight = 27;
            clickOpt.FontSize = 12;
            clickOpt.Padding = new Thickness(6, 3, 6, 3);
            clickOpt.Checked += (s, e) =>
            {
                if (_antiAfkMode == AntiAfkMode.ClickOnly) return;
                _antiAfkMode = AntiAfkMode.ClickOnly;
                SaveStringSetting("AntiAfkMode", "ClickOnly");
                UpdateAntiAfkVisuals();
                Log("INFO", "Anti-AFK mode set to Click Only.");
            };
            Grid.SetColumn(clickOpt, 0);
            modeGrid.Children.Add(clickOpt);

            var moveOpt = CreateSegmentOption("Movement Pattern", "AntiAfkModeGroup", _antiAfkMode == AntiAfkMode.MovementPattern);
            moveOpt.MinWidth = 0;
            moveOpt.MinHeight = 27;
            moveOpt.FontSize = 12;
            moveOpt.Padding = new Thickness(6, 3, 6, 3);
            moveOpt.Margin = new Thickness(3, 0, 0, 0);
            moveOpt.Checked += (s, e) =>
            {
                if (_antiAfkMode == AntiAfkMode.MovementPattern) return;
                _antiAfkMode = AntiAfkMode.MovementPattern;
                SaveStringSetting("AntiAfkMode", "MovementPattern");
                UpdateAntiAfkVisuals();
                Log("INFO", "Anti-AFK mode set to Movement Pattern.");
            };
            Grid.SetColumn(moveOpt, 1);
            modeGrid.Children.Add(moveOpt);
            modePill.Child = modeGrid;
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

            var intPill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var intGrid = new Grid();
            int[] intervals = new[] { 5, 8, 12, 15 };
            for (int i = 0; i < intervals.Length; i++)
                intGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < intervals.Length; i++)
            {
                int mins = intervals[i];
                var btn = CreateSegmentOption(mins + "m", "AntiAfkIntervalGroup", _antiAfkIntervalMinutes == mins);
                btn.MinWidth = 0;
                btn.MinHeight = 25;
                btn.FontSize = 12;
                btn.Padding = new Thickness(4, 2, 4, 2);
                btn.Margin = i > 0 ? new Thickness(3, 0, 0, 0) : new Thickness(0);
                btn.Checked += (s, e) =>
                {
                    if (_antiAfkIntervalMinutes == mins) return;
                    _antiAfkIntervalMinutes = mins;
                    SaveIntSetting("AntiAfkIntervalMin", mins);
                    if (_antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true)
                        ScheduleNextAntiAfkPulses();
                    UpdateAntiAfkVisuals();
                };
                Grid.SetColumn(btn, i);
                intGrid.Children.Add(btn);
            }
            intPill.Child = intGrid;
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

            var pulseNowBtn = CreateActionButton("Test Pulse Now", AccentBlueBg, AccentBlue, AccentBlue);
            pulseNowBtn.ToolTip = "Run one immediate Anti-AFK pulse on open AFK Saver windows (restores focus & cursor)";
            pulseNowBtn.Click += (s, e) =>
            {
                _antiAfkPopup.IsOpen = false;
                AwaitUi(RunManualAntiAfkPulseAsync());
            };
            stack.Children.Add(pulseNowBtn);

            return BuildPopupCard(target, stack);
        }

        private Popup BuildSettingsPopup(UIElement target)
        {
            var stack = new StackPanel { Width = 310 };

            stack.Children.Add(new TextBlock
            {
                Text = "Preferences & AFK Power Saver",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(2, 0, 2, 10)
            });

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

            stack.Children.Add(CreateDivider(10, 9));

            _performanceModeToggle = AddSwitchSetting(
                stack,
                "Performance Mode (Low-End Boost)",
                "PerformanceMode",
                false,
                "Boost Main priority, disable Main EcoQoS, 1ms Windows timer, High-Perf GPU & Power Plan, isolate Main cores from AFK, pause DWM preview while gaming, and smart-trim RAM under pressure.",
                "Performance Mode enabled.",
                "Performance Mode disabled.",
                new Thickness(2, 0, 2, 6),
                enabled =>
                {
                    if (enabled) _lastAutoTrimUtc = DateTime.MinValue;
                    SyncGamingDwmPauseState();
                    AwaitUi(RefreshAsync(allowAutoActions: false));
                });

            stack.Children.Add(BuildMainLowEndPresetPicker());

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

            _disconnectAlertsToggle = CreateModernSwitch(
                "Crash & Disconnect alerts",
                ReadBoolSetting("DisconnectAlertsEnabled", true),
                "Notify when a Roblox account crashes or disconnects (reads Roblox logs read-only)");
            _disconnectAlertsToggle.Checked += (s, e) => { SaveBoolSetting("DisconnectAlertsEnabled", true); Log("INFO", "Crash & Disconnect alerts enabled."); };
            _disconnectAlertsToggle.Unchecked += (s, e) => { SaveBoolSetting("DisconnectAlertsEnabled", false); Log("INFO", "Crash & Disconnect alerts disabled."); };
            var webhookBtn = CreateCompactButton(
                string.IsNullOrWhiteSpace(_discordWebhookUrl) ? "Webhook" : "Webhook ✓",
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
                new Thickness(2, 0, 2, 4),
                enabled =>
                {
                    if (enabled) RegisterGlobalHotkeys();
                    else UnregisterGlobalHotkeys();
                });

            stack.Children.Add(CreateDivider(9, 9));

            var launchAfkBtn = CreateCompactButton("+ Launch AFK (Graphics 1 · 30 FPS)", TealBg, TealAccent, TealAccent);
            launchAfkBtn.FontWeight = FontWeights.SemiBold;
            launchAfkBtn.Margin = new Thickness(0, 0, 0, 8);
            launchAfkBtn.ToolTip = "Launch a new Roblox instance with Graphics 1 & 30 FPS cap without changing your Main settings";
            launchAfkBtn.Click += (s, e) =>
            {
                _settingsPopup.IsOpen = false;
                LaunchNewRoblox(forceLowSpec: true);
            };
            stack.Children.Add(launchAfkBtn);

            var tileGridBtn = CreateCompactButton("Tile Grid", BgElevated, TextPrimary, BorderSubtle);
            tileGridBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.AutoGrid); };
            var tileSideBtn = CreateCompactButton("Side-by-Side", BgElevated, TextPrimary, BorderSubtle);
            tileSideBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.SideBySide); };
            stack.Children.Add(MakeEqualPairGrid(tileGridBtn, tileSideBtn, 8, new Thickness(0)));

            var stripBtn = CreateCompactButton("Main + AFK Strip", BgElevated, TextPrimary, BorderSubtle);
            stripBtn.ToolTip = "Place Main large on the left (74%) and stack AFK accounts neatly on the right strip";
            stripBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.MainAndAfkStrip); };
            var mon2Btn = CreateCompactButton("AFK → 2nd Monitor", BgElevated, TextPrimary, BorderSubtle);
            mon2Btn.ToolTip = "Move all AFK Saver windows neatly onto your secondary monitor";
            mon2Btn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.AfkToSecondMonitor); };
            stack.Children.Add(MakeEqualPairGrid(stripBtn, mon2Btn, 8, new Thickness(0, 6, 0, 0)));

            var trayBtn = CreateCompactButton("Minimize to Tray", BgElevated, TextPrimary, BorderSubtle);
            trayBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; HideToTray(); };
            bool isAdmin = RobloxHandleEngine.IsRunningAsAdmin();
            var adminBtn = CreateCompactButton(
                isAdmin ? "Running as Admin" : "Run as Admin",
                isAdmin ? StatusGreenBg : BgElevated,
                isAdmin ? StatusGreen : TextPrimary,
                isAdmin ? StatusGreen : BorderSubtle);
            adminBtn.IsEnabled = !isAdmin;
            adminBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; RestartAsAdmin(); };
            stack.Children.Add(MakeEqualPairGrid(trayBtn, adminBtn, 8, new Thickness(0, 6, 0, 0)));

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

            var addBtn = CreateCompactButton("+ Add", AccentBlueBg, AccentBlue, AccentBlue);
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
                    Text = "Game & Private Server Bookmarks",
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
                    Text = "No saved games yet.\nClick '+ Add' to save a Roblox game URL, Place ID, or Private Server link for 1-click launch.",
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
                var mainBtn = CreateCompactButton("Main", AccentBlueBg, AccentBlue, AccentBlue);
                mainBtn.Padding = new Thickness(7, 2, 7, 2);
                mainBtn.FontSize = 11;
                mainBtn.Margin = new Thickness(0, 0, 4, 0);
                mainBtn.Click += (s, e) => { _gamesPopup.IsOpen = false; AwaitUi(LaunchGameBookmarkAsync(bm, forceLowSpec: false)); };
                actions.Children.Add(mainBtn);

                var afkBtn = CreateCompactButton("AFK", TealBg, TealAccent, TealAccent);
                afkBtn.Padding = new Thickness(7, 2, 7, 2);
                afkBtn.FontSize = 11;
                afkBtn.Margin = new Thickness(0, 0, 4, 0);
                afkBtn.ToolTip = "Launch into this game/server with Low-Spec Graphics 1 / 30 FPS preset";
                afkBtn.Click += (s, e) => { _gamesPopup.IsOpen = false; AwaitUi(LaunchGameBookmarkAsync(bm, forceLowSpec: true)); };
                actions.Children.Add(afkBtn);

                var delBtn = CreateCompactButton("✕", StatusRedBg, StatusRed, StatusRed);
                delBtn.Padding = new Thickness(6, 2, 6, 2);
                delBtn.FontSize = 10.5;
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
            var dlg = new Window
            {
                Title = "Add Game / Private Server Bookmark",
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = BgSurface,
                Foreground = TextPrimary,
                FontFamily = AppFont,
                FontSize = 13
            };
            dlg.SourceInitialized += (s, e) => NativeMethods.SetTitleBarTheme(new WindowInteropHelper(dlg).Handle, _darkTheme);

            var stack = new StackPanel { Margin = new Thickness(18) };
            stack.Children.Add(new TextBlock { Text = "Bookmark Name", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 0, 0, 4) });
            var nameBox = CreateThemedTextBox("");
            stack.Children.Add(nameBox);

            stack.Children.Add(new TextBlock { Text = "Roblox Game URL, Private Server Link, or Place ID", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary, Margin = new Thickness(0, 10, 0, 4) });
            var urlBox = CreateThemedTextBox("");
            stack.Children.Add(urlBox);

            var errText = new TextBlock { FontSize = 11, Foreground = StatusRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
            stack.Children.Add(errText);

            var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var cancelBtn = CreateCompactButton("Cancel", BgElevated, TextSecondary, BorderSubtle);
            cancelBtn.IsCancel = true;
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Click += (s, e) => dlg.Close();
            btnBar.Children.Add(cancelBtn);

            var saveBtn = CreateCompactButton("Save Bookmark", ActionBlue, System.Windows.Media.Brushes.White, ActionBlue);
            saveBtn.IsDefault = true;
            saveBtn.Click += (s, e) =>
            {
                string uri, pidText;
                if (string.IsNullOrWhiteSpace(nameBox.Text))
                {
                    errText.Text = "Enter a short name for this bookmark.";
                    errText.Visibility = Visibility.Visible;
                    return;
                }
                if (!GameBookmarkStore.TryBuildLaunchUri(urlBox.Text, out uri, out pidText))
                {
                    errText.Text = "Paste a valid Roblox game URL, Private Server share link, roblox:// link, or numeric Place ID.";
                    errText.Visibility = Visibility.Visible;
                    return;
                }
                _gameBookmarks.Add(new GameBookmark { Name = nameBox.Text.Trim(), RawTarget = urlBox.Text.Trim() });
                GameBookmarkStore.Save(_gameBookmarks);
                RebuildGamesBookmarkList();
                Log("OK", "Saved game bookmark '" + nameBox.Text.Trim() + "'.");
                dlg.Close();
            };
            btnBar.Children.Add(saveBtn);

            stack.Children.Add(btnBar);
            dlg.Content = stack;
            dlg.Loaded += (s, e) => nameBox.Focus();
            dlg.ShowDialog();
        }

        private void PromptDiscordWebhookDialog(Button webhookBtn)
        {
            var dlg = new Window
            {
                Title = "Discord Webhook (Optional)",
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = BgSurface,
                Foreground = TextPrimary,
                FontFamily = AppFont,
                FontSize = 13
            };
            dlg.SourceInitialized += (s, e) => NativeMethods.SetTitleBarTheme(new WindowInteropHelper(dlg).Handle, _darkTheme);

            var stack = new StackPanel { Margin = new Thickness(18) };
            stack.Children.Add(new TextBlock
            {
                Text = "Paste a Discord Webhook URL to receive Crash & Disconnect alerts (leave empty to disable).",
                FontSize = 12,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var tb = CreateThemedTextBox(_discordWebhookUrl);
            stack.Children.Add(tb);

            var errText = new TextBlock { FontSize = 11, Foreground = StatusRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
            stack.Children.Add(errText);

            var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancelBtn = CreateCompactButton("Cancel", BgElevated, TextSecondary, BorderSubtle);
            cancelBtn.IsCancel = true;
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Click += (s, e) => dlg.Close();
            btnBar.Children.Add(cancelBtn);

            var saveBtn = CreateCompactButton("Save", ActionBlue, System.Windows.Media.Brushes.White, ActionBlue);
            saveBtn.IsDefault = true;
            saveBtn.Click += (s, e) =>
            {
                string val = (tb.Text ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(val) && !RobloxLogWatcher.IsValidDiscordWebhookUrl(val))
                {
                    errText.Text = "Enter a valid HTTPS Discord Webhook URL (https://discord.com/api/webhooks/...) or leave empty to disable.";
                    errText.Visibility = Visibility.Visible;
                    return;
                }
                _discordWebhookUrl = val;
                SaveStringSetting("DiscordWebhookUrl", val);
                bool hasHook = !string.IsNullOrWhiteSpace(val);
                webhookBtn.Content = hasHook ? "Webhook ✓" : "Webhook";
                webhookBtn.Background = hasHook ? StatusGreenBg : BgElevated;
                webhookBtn.Foreground = hasHook ? StatusGreen : TextSecondary;
                webhookBtn.BorderBrush = hasHook ? StatusGreen : BorderSubtle;
                Log("INFO", hasHook ? "Discord Webhook saved for Crash/Disconnect alerts." : "Discord Webhook cleared.");
                dlg.Close();
            };
            btnBar.Children.Add(saveBtn);
            stack.Children.Add(btnBar);
            dlg.Content = stack;
            dlg.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            dlg.ShowDialog();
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
                        _engine.UnlockInstance(pid, true, includeMutex);
                });
                if (_closed) return;
                Log("OK", "Unlocked running account(s) before launching '" + bm.Name + "'.");
            }

            bool swappedXml = false;
            if (forceLowSpec)
            {
                string swapNote;
                swappedXml = RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(30, out swapNote);
                if (!swappedXml && !string.IsNullOrEmpty(swapNote)) Log("WARN", swapNote);
            }
            else if (!string.Equals(_mainLowEndPreset, "Off", StringComparison.OrdinalIgnoreCase))
            {
                int gfx = _mainLowEndPreset == "G1_45" ? 1 : _mainLowEndPreset == "G3_60" ? 3 : 2;
                int fps = _mainLowEndPreset == "G1_45" ? 45 : 60;
                string presetNote;
                if (!RobloxGraphicsSettings.ApplyMainSmoothSettings(gfx, fps, out presetNote) && !string.IsNullOrEmpty(presetNote))
                    Log("WARN", presetNote);
            }

            if (_performanceModeToggle != null && _performanceModeToggle.IsChecked == true)
            {
                string activeExe = RobloxHandleEngine.FindLatestRobloxPlayerExe();
                AfkOptimizer.EnsureHighPerformanceGpuPreference(activeExe);
            }

            string msg;
            bool ok = RobloxHandleEngine.LaunchRobloxUri(uri, out msg);
            if (ok && forceLowSpec)
            {
                _pendingBookmarkAfkCount++;
                _pendingBookmarkAfkUntilUtc = DateTime.UtcNow.AddSeconds(25);
            }

            if (swappedXml)
            {
                if (ok)
                {
                    RobloxGraphicsSettings.ScheduleRestoreAfterLaunch(6000, error =>
                        Dispatcher.BeginInvoke(new Action(() => { if (!_closed) Log("WARN", error); })));
                    Log("OK", "Launched '" + bm.Name + "' in AFK Low-Spec mode (Graphics 1 / 30 FPS).");
                }
                else
                {
                    string err = RobloxGraphicsSettings.EndTemporaryLowSpecLaunch();
                    if (err != null) Log("WARN", err);
                    Log("ERR", msg);
                }
            }
            else
            {
                Log(ok ? "OK" : "ERR", ok ? ("Launched '" + bm.Name + "'.") : msg);
            }

            if (ok && !_closed) AwaitUi(RefreshAsync(allowAutoActions: false));
        }

        private UIElement BuildMainLowEndPresetPicker()
        {
            var outer = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
            outer.Children.Add(new TextBlock
            {
                Text = "Low-End Main launch preset (Grafik & FPS Cap)",
                FontSize = 11,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 0, 0, 4)
            });

            var pill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2)
            };

            var grid = new Grid();
            string[] keys = { "Off", "G1_45", "G2_60", "G3_60" };
            string[] labels = { "Off", "G1 · 45", "G2 · 60", "G3 · 60" };
            string[] tips =
            {
                "Do not change Main Roblox graphics on launch",
                "Lowest graphics (Level 1) + stable 45 FPS cap + ReducedMotion (ultra-low-end PCs)",
                "Low graphics (Level 2) + stable 60 FPS cap + ReducedMotion (recommended for low-end laptops)",
                "Balanced low graphics (Level 3) + 60 FPS cap + ReducedMotion"
            };
            for (int i = 0; i < keys.Length; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                string lbl = labels[i];
                var btn = CreateSegmentOption(lbl, "MainLowEndPresetGroup", string.Equals(_mainLowEndPreset, key, StringComparison.OrdinalIgnoreCase));
                btn.MinWidth = 0;
                btn.MinHeight = 24;
                btn.FontSize = 11;
                btn.Padding = new Thickness(3, 2, 3, 2);
                btn.Margin = i > 0 ? new Thickness(2, 0, 0, 0) : new Thickness(0);
                btn.ToolTip = tips[i];
                btn.Checked += (s, e) =>
                {
                    if (string.Equals(_mainLowEndPreset, key, StringComparison.OrdinalIgnoreCase)) return;
                    _mainLowEndPreset = key;
                    SaveStringSetting("MainLowEndPreset", key);
                    Log("INFO", "Low-End Main launch preset set to " + lbl + ".");
                };
                Grid.SetColumn(btn, i);
                grid.Children.Add(btn);
            }

            pill.Child = grid;
            outer.Children.Add(pill);
            return outer;
        }

        private UIElement BuildWorkspacePages()
        {
            var pages = new Grid { Margin = new Thickness(14, 12, 14, 12) };
            var windows = BuildWindowOverview();
            var instances = BuildInstanceManagement();
            instances.Visibility = Visibility.Collapsed;
            pages.Children.Add(windows);
            pages.Children.Add(instances);

            _windowsTab.Checked += (s, e) =>
            {
                instances.Visibility = Visibility.Collapsed;
                windows.Visibility = Visibility.Visible;
                UpdateWindowGrid(_latestScan);
                ResumeWindowsOverview();
            };
            _instancesTab.Checked += (s, e) =>
            {
                SuspendWindowsOverview();
                windows.Visibility = Visibility.Collapsed;
                instances.Visibility = Visibility.Visible;
                AwaitUi(RefreshAsync(allowAutoActions: false, forceHandleScan: true));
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
                Text = "Select an account to manage role, memory, or singleton handles.",
                FontSize = 12,
                Foreground = TextSecondary,
                Margin = new Thickness(0, 1, 0, 0)
            };
            titleStack.Children.Add(_instancesSummaryText);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var unlockSelBtn = CreateCompactButton("Unlock", StatusGreenBg, StatusGreen, StatusGreen);
            unlockSelBtn.Margin = new Thickness(0, 0, 6, 0);
            unlockSelBtn.Click += (s, e) => AwaitUi(UnlockSelectedAsync());
            btnRow.Children.Add(unlockSelBtn);

            _toggleAfkBtn = CreateCompactButton("Set AFK Saver", TealBg, TealAccent, TealAccent);
            _toggleAfkBtn.Margin = new Thickness(0, 0, 6, 0);
            _toggleAfkBtn.Click += (s, e) => AwaitUi(ToggleSelectedRoleAsync());
            btnRow.Children.Add(_toggleAfkBtn);

            var trimNowBtn = CreateCompactButton("Trim RAM", BgElevated, TealAccent, BorderSubtle);
            trimNowBtn.Margin = new Thickness(0, 0, 6, 0);
            trimNowBtn.Click += (s, e) => AwaitUi(OptimizeRamNowAsync(isManual: true));
            btnRow.Children.Add(trimNowBtn);

            var focusBtn = CreateCompactButton("Focus", BgElevated, TextPrimary, BorderSubtle);
            focusBtn.Margin = new Thickness(0, 0, 6, 0);
            focusBtn.Click += (s, e) => FocusSelected();
            btnRow.Children.Add(focusBtn);

            var renameBtn = CreateCompactButton("Rename", BgElevated, TextPrimary, BorderSubtle);
            renameBtn.Margin = new Thickness(0, 0, 6, 0);
            renameBtn.Click += (s, e) => RenameSelected();
            btnRow.Children.Add(renameBtn);

            var killBtn = CreateCompactButton("Close App", StatusRedBg, StatusRed, StatusRed);
            killBtn.Margin = new Thickness(0, 0, 6, 0);
            killBtn.Click += (s, e) => AwaitUi(KillSelectedAsync());
            btnRow.Children.Add(killBtn);

            var killAllBtn = CreateCompactButton("Close All", BgElevated, StatusRed, BorderSubtle);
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
            gv.Columns.Add(CreateAudioColumn("Audio", 64));
            gv.Columns.Add(CreateTextColumn("Window", "WindowDisplay", 230, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Profile", "ProfileDisplay", 108, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Anti-AFK", "AntiAfkDisplay", 105, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Uptime", "UptimeDisplay", 90, bold: false, mono: false));
            _instancesList.View = gv;

            Grid.SetRow(_instancesList, 1);
            grid.Children.Add(_instancesList);

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _selectedProfileText = new TextBlock
            {
                Text = "Select an account to inspect its profile.",
                Foreground = TextSecondary,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            _retryProfileBtn = CreateCompactButton("Retry profile", BgElevated, TextPrimary, BorderSubtle);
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

            var closeHandleBtn = CreateCompactButton("Close Selected Lock", StatusAmberBg, StatusAmber, StatusAmber);
            closeHandleBtn.Margin = new Thickness(0, 0, 6, 0);
            closeHandleBtn.Click += (s, e) => AwaitUi(CloseSelectedHandleAsync());
            rightBtns.Children.Add(closeHandleBtn);

            var refreshBtn = CreateCompactButton("Refresh", BgElevated, TextPrimary, BorderSubtle);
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

            Grid.SetRow(_handlesList, 1);
            grid.Children.Add(_handlesList);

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

            var closeBtn = CreateCompactButton("Close", BgElevated, TextSecondary, BorderSubtle);
            closeBtn.Padding = new Thickness(9, 2, 9, 2);
            closeBtn.FontSize = 11.5;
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
            timeFactory.SetValue(TextBlock.ForegroundProperty, TextSecondary);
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
            msgFactory.SetValue(TextBlock.ForegroundProperty, TextPrimary);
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

            var optRamBtn = CreateCompactButton("Optimize RAM", BgElevated, TealAccent, BorderSubtle);
            optRamBtn.Padding = new Thickness(10, 2, 10, 2);
            optRamBtn.Margin = new Thickness(0, 0, 6, 0);
            optRamBtn.FontSize = 11.5;
            optRamBtn.ToolTip = "Trim working set RAM of AFK Saver Roblox accounts and RoMulti immediately";
            optRamBtn.Click += (s, e) => AwaitUi(OptimizeRamNowAsync(isManual: true));
            right.Children.Add(optRamBtn);

            _activityToggleBtn = CreateCompactButton("Activity", BgElevated, TextSecondary, BorderSubtle);
            _activityToggleBtn.Padding = new Thickness(10, 2, 10, 2);
            _activityToggleBtn.FontSize = 11.5;
            _activityToggleBtn.ToolTip = "Show or hide recent app events";
            _activityToggleBtn.Click += (s, e) => ToggleActivityDrawer();
            right.Children.Add(_activityToggleBtn);

            bar.Child = MakeHeaderGrid(left, right, new Thickness(0));
            return bar;
        }

        private void ToggleActivityDrawer()
        {
            _activityDrawerOpen = !_activityDrawerOpen;
            _activityDrawer.Visibility = _activityDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
            _activityToggleBtn.Background = _activityDrawerOpen ? AccentBlueBg : BgElevated;
            _activityToggleBtn.Foreground = _activityDrawerOpen ? AccentBlue : TextSecondary;
            _activityToggleBtn.BorderBrush = _activityDrawerOpen ? AccentBlue : BorderSubtle;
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
                bool hasUnmutedAfk = _latestScan.Any(x => x.Role == InstanceRole.AfkSaver && !x.IsAudioMuted && !_manualAudioOverridePids.Contains(x.ProcessId));
                bool hasUncachedAudio = _latestScan.Any(x => !_cachedAudioMuted.ContainsKey(x.ProcessId));
                bool queryAudio = forceHandleScan || onInstancesTab || hasUnmutedAfk || hasUncachedAudio || _latestScan.Count == 0;

                // Fast pass first: discover processes & windows without heavy kernel handle snapshot.
                var labels = new Dictionary<int, string>(_customLabels);
                var roles = new Dictionary<int, InstanceRole>(_instanceRoles);
                var scanned = await Task.Run(() => _engine.ScanRobloxInstances(
                    labels,
                    roles,
                    includeMutex,
                    scanHandleDetails: false,
                    restrictHandleScanPids: null,
                    queryAudioMute: queryAudio));
                if (_closed) return;

                // Preserve cached audio mute flags if we skipped Core Audio COM query this tick.
                if (queryAudio)
                {
                    _cachedAudioMuted.Clear();
                    foreach (var inst in scanned)
                        _cachedAudioMuted[inst.ProcessId] = inst.IsAudioMuted;
                }
                else
                {
                    foreach (var inst in scanned)
                    {
                        bool muted;
                        if (_cachedAudioMuted.TryGetValue(inst.ProcessId, out muted))
                            inst.IsAudioMuted = muted;
                    }
                }

                PruneInstanceState(scanned);
                UpdateInstanceRoles(scanned, autoAfkNew);
                foreach (var inst in scanned)
                    _lastKnownInstances[inst.ProcessId] = inst.Label;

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

                    CachedHandleSnapshot cached;
                    if (fullHandleScan ||
                        isYoungOrWindowless ||
                        !_cachedHandles.TryGetValue(inst.ProcessId, out cached) ||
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
                        _cachedHandles[inst.ProcessId] = new CachedHandleSnapshot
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
                            _cachedHandles[inst.ProcessId] = new CachedHandleSnapshot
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
                await Task.Run(() => RobloxLogWatcher.PollLogsForInstances(scanned));
                if (_closed) return;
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

                if (!_closed && IsDashboardVisible)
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

        private bool IsBackgroundAfk(RobloxInstanceInfo inst)
        {
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            return inst.Role == InstanceRole.AfkSaver && inst.Windows.Count > 0 &&
                !inst.Windows.Any(window => window.Handle == foreground || window.Handle == _dockedHwnd);
        }

        private List<RobloxInstanceInfo> FindBackgroundAfkInstances(List<RobloxInstanceInfo> instances)
        {
            return instances.Where(IsBackgroundAfk).ToList();
        }

        private async Task UpdatePerformancePrioritiesAsync(List<RobloxInstanceInfo> scanned, bool enabled)
        {
            var mainInstances = scanned.Where(x => enabled && x.Role == InstanceRole.Main && x.StartTime != DateTime.MinValue).ToList();
            bool hasAfk = scanned.Any(x => x.Role == InstanceRole.AfkSaver);

            await Task.Run(() =>
            {
                AfkOptimizer.SetGamingBoostActive(enabled && mainInstances.Count > 0);
                if (enabled)
                {
                    string exe = RobloxHandleEngine.FindLatestRobloxPlayerExe();
                    AfkOptimizer.EnsureHighPerformanceGpuPreference(exe);
                }
            });
            if (_closed) return;

            var eligible = new HashSet<int>();
            foreach (var inst in mainInstances)
            {
                if (_closed) return;
                eligible.Add(inst.ProcessId);

                DateTime saved;
                if (!(_boostedPriorities.TryGetValue(inst.ProcessId, out saved) && saved == inst.StartTime) &&
                    _attemptedBoosts.Add(inst.ProcessId))
                {
                    string error = null;
                    bool boosted = await Task.Run(() =>
                        AfkOptimizer.TryBoostMainPriority(inst.ProcessId, inst.StartTime.ToFileTimeUtc(), out error));
                    if (_closed) return;
                    if (boosted) _boostedPriorities[inst.ProcessId] = inst.StartTime;
                    if (error != null) Log("WARN", inst.Label + ": " + error);
                }

                // Isolate Main away from AFK cores when AFK instances are running (6+ thread CPUs only).
                if (hasAfk && !_isolatedMainPids.Contains(inst.ProcessId))
                {
                    string isoErr = null;
                    bool isoOk = await Task.Run(() => AfkOptimizer.SetMainCoreIsolation(inst.ProcessId, true, out isoErr));
                    if (_closed) return;
                    if (isoOk) _isolatedMainPids.Add(inst.ProcessId);
                }
                else if (!hasAfk && _isolatedMainPids.Contains(inst.ProcessId))
                {
                    string isoErr = null;
                    await Task.Run(() => AfkOptimizer.SetMainCoreIsolation(inst.ProcessId, false, out isoErr));
                    if (_closed) return;
                    _isolatedMainPids.Remove(inst.ProcessId);
                }
            }

            var toReleasePriority = _boostedPriorities.Where(kv => !eligible.Contains(kv.Key)).ToList();
            var toReleaseIsolation = _isolatedMainPids.Where(pid => !eligible.Contains(pid)).ToList();
            if (toReleasePriority.Count > 0 || toReleaseIsolation.Count > 0)
            {
                foreach (var kv in toReleasePriority)
                {
                    _boostedPriorities.Remove(kv.Key);
                    _attemptedBoosts.Remove(kv.Key);
                }
                foreach (int pid in toReleaseIsolation)
                    _isolatedMainPids.Remove(pid);

                await Task.Run(() =>
                {
                    foreach (int pid in toReleaseIsolation)
                    {
                        string ignored;
                        AfkOptimizer.SetMainCoreIsolation(pid, false, out ignored);
                    }
                    foreach (var kv in toReleasePriority)
                        AfkOptimizer.ReleaseMainPriority(kv.Key, kv.Value.ToFileTimeUtc());
                });
                if (_closed) return;
            }
            _attemptedBoosts.RemoveWhere(pid => !eligible.Contains(pid));
        }

        private void RestorePerformancePriority(int pid)
        {
            _attemptedBoosts.Remove(pid);
            if (_isolatedMainPids.Remove(pid))
            {
                string ignored;
                AfkOptimizer.SetMainCoreIsolation(pid, false, out ignored);
            }
            DateTime saved;
            if (!_boostedPriorities.TryGetValue(pid, out saved)) return;
            AfkOptimizer.ReleaseMainPriority(pid, saved.ToFileTimeUtc());
            _boostedPriorities.Remove(pid);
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
                long prevTicks;
                if (inst.StartTime != DateTime.MinValue &&
                    _instanceStartTicks.TryGetValue(inst.ProcessId, out prevTicks) &&
                    prevTicks > 0 &&
                    Math.Abs(inst.StartTime.ToUniversalTime().Ticks - prevTicks) > 20000000L)
                {
                    reusedPids.Add(inst.ProcessId);
                }
            }

            // Detect unexpected Roblox crashes (exited or PID reused without user clicking Close in RoMulti).
            bool alertsOn = _disconnectAlertsToggle != null && _disconnectAlertsToggle.IsChecked == true;
            foreach (var kv in _lastKnownInstances.Where(p => !activePids.Contains(p.Key) || reusedPids.Contains(p.Key)).ToList())
            {
                _lastKnownInstances.Remove(kv.Key);
                if (!_intentionalClosedPids.Remove(kv.Key) && alertsOn)
                {
                    string crashMsg = string.Format("{0} (PID {1}) closed or crashed unexpectedly.", kv.Value, kv.Key);
                    Log("WARN", crashMsg);
                    if (_trayIcon != null)
                        _trayIcon.ShowBalloonTip(3500, "RoMulti — Instance Closed", crashMsg, Forms.ToolTipIcon.Warning);
                    RobloxLogWatcher.SendDiscordAlertAsync(_discordWebhookUrl, "RoMulti — Crash / Exit Alert", crashMsg);
                }
            }
            foreach (var inst in scanned)
                _lastKnownInstances[inst.ProcessId] = inst.Label;
            _intentionalClosedPids.RemoveWhere(pid => !activePids.Contains(pid) || reusedPids.Contains(pid));

            Func<int, bool> isStale = pid => !activePids.Contains(pid) || reusedPids.Contains(pid);
            foreach (int deadPid in _customLabels.Keys.Where(isStale).ToList())
                _customLabels.Remove(deadPid);
            foreach (int deadPid in _instanceRoles.Keys.Where(isStale).ToList())
                _instanceRoles.Remove(deadPid);
            foreach (int deadPid in _antiAfkOverrides.Keys.Where(isStale).ToList())
                _antiAfkOverrides.Remove(deadPid);
            foreach (int deadPid in _instanceStartTicks.Keys.Where(isStale).ToList())
                _instanceStartTicks.Remove(deadPid);
            foreach (int deadPid in _cachedHandles.Keys.Where(isStale).ToList())
                _cachedHandles.Remove(deadPid);
            foreach (int deadPid in _cachedAudioMuted.Keys.Where(isStale).ToList())
                _cachedAudioMuted.Remove(deadPid);
            foreach (int deadPid in _restoredSession.Keys.Where(isStale).ToList())
                _restoredSession.Remove(deadPid);
            foreach (int deadPid in _appliedAfkPids.Where(isStale).Concat(_isolatedMainPids.Where(isStale)).Distinct().ToList())
                AfkOptimizer.ReleaseJobForDeadPid(deadPid);
            _appliedAfkPids.RemoveWhere(pid => isStale(pid));
            _checkedMainCpuJobs.RemoveWhere(pid => isStale(pid));
            _isolatedMainPids.RemoveWhere(pid => isStale(pid));
            _manualAudioOverridePids.RemoveWhere(pid => isStale(pid));
            _attemptedBoosts.RemoveWhere(pid => isStale(pid));
            foreach (int deadPid in _boostedPriorities.Keys.Where(isStale).ToList())
                _boostedPriorities.Remove(deadPid);
            foreach (var pid in _profileResults.Keys.Where(isStale).ToList())
            {
                _profileResults.Remove(pid);
                _profileRetryAfter.Remove(pid);
            }
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-45);
            foreach (int pid in _pendingAfkLaunches.Where(p => p.Value < cutoff).Select(p => p.Key).ToList())
                _pendingAfkLaunches.Remove(pid);
            AntiAfkKeeper.PruneDeadPids(activePids);
            RobloxLogWatcher.PruneDeadPids(activePids);
        }

        private void UpdateInstanceRoles(List<RobloxInstanceInfo> scanned, bool autoAfkNew)
        {
            // First pass: restore any persisted roles/labels or OS-level Eco AFK state before deciding new-account defaults.
            foreach (var inst in scanned)
            {
                if (inst.StartTime != DateTime.MinValue)
                    _instanceStartTicks[inst.ProcessId] = inst.StartTime.ToUniversalTime().Ticks;

                DateTime launchedAt;
                if (_pendingAfkLaunches.TryGetValue(inst.ProcessId, out launchedAt) &&
                    inst.StartTime != DateTime.MinValue)
                {
                    _pendingAfkLaunches.Remove(inst.ProcessId);
                    if (inst.StartTime.ToUniversalTime() == launchedAt)
                        _instanceRoles[inst.ProcessId] = InstanceRole.AfkSaver;
                }

                if (_instanceRoles.ContainsKey(inst.ProcessId)) continue;

                SavedInstanceSession saved;
                if (_restoredSession.TryGetValue(inst.ProcessId, out saved))
                {
                    _restoredSession.Remove(inst.ProcessId);
                    if (InstanceSessionStore.MatchesProcess(saved, inst.ProcessId, inst.StartTime))
                    {
                        _instanceRoles[inst.ProcessId] = saved.Role;
                        if (saved.AntiAfkModeOverride != InstanceAntiAfkMode.Default)
                            _antiAfkOverrides[inst.ProcessId] = saved.AntiAfkModeOverride;
                        if (!string.IsNullOrWhiteSpace(saved.CustomLabel))
                        {
                            _customLabels[inst.ProcessId] = saved.CustomLabel;
                            inst.Label = saved.CustomLabel;
                        }
                        continue;
                    }
                }

                // Fallback: if Roblox is already running at BelowNormal/Idle priority from a previous RoMulti session, keep it AFK Saver.
                if (inst.IsEcoMode)
                {
                    _instanceRoles[inst.ProcessId] = InstanceRole.AfkSaver;
                }
            }

            if (_pendingBookmarkAfkCount > 0 && DateTime.UtcNow > _pendingBookmarkAfkUntilUtc)
                _pendingBookmarkAfkCount = 0;

            bool hasMain = scanned.Any(x => _instanceRoles.ContainsKey(x.ProcessId) && _instanceRoles[x.ProcessId] == InstanceRole.Main);
            foreach (var inst in scanned)
            {
                InstanceRole role;
                if (!_instanceRoles.TryGetValue(inst.ProcessId, out role))
                {
                    if (_pendingBookmarkAfkCount > 0 && DateTime.UtcNow <= _pendingBookmarkAfkUntilUtc)
                    {
                        role = InstanceRole.AfkSaver;
                        _pendingBookmarkAfkCount--;
                    }
                    else
                    {
                        role = hasMain && autoAfkNew ? InstanceRole.AfkSaver : InstanceRole.Main;
                    }
                    _instanceRoles.Add(inst.ProcessId, role);
                    if (role == InstanceRole.Main) hasMain = true;
                }
                inst.Role = role;
                InstanceAntiAfkMode overrideMode;
                _antiAfkOverrides.TryGetValue(inst.ProcessId, out overrideMode);
                inst.AntiAfkModeOverride = overrideMode;
            }

            PersistInstanceSession();
        }

        private void PersistInstanceSession()
        {
            var entries = new List<SavedInstanceSession>();
            foreach (var kv in _instanceRoles)
            {
                long startTicks;
                if (!_instanceStartTicks.TryGetValue(kv.Key, out startTicks) || startTicks <= 0)
                    continue;

                string label = null;
                _customLabels.TryGetValue(kv.Key, out label);
                InstanceAntiAfkMode overrideMode;
                _antiAfkOverrides.TryGetValue(kv.Key, out overrideMode);
                entries.Add(new SavedInstanceSession
                {
                    ProcessId = kv.Key,
                    StartTimeUtcTicks = startTicks,
                    Role = kv.Value,
                    CustomLabel = label,
                    AntiAfkModeOverride = overrideMode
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
                if (inst.Role == InstanceRole.Main)
                {
                    if (!_checkedMainCpuJobs.Add(inst.ProcessId) || _profileResults.ContainsKey(inst.ProcessId)) continue;
                    var result = new AfkApplyResult { Role = InstanceRole.Main, AffinityApplied = true };
                    string error = null;
                    result.CpuCapApplied = await Task.Run(() => AfkOptimizer.SetCpuRateCap(inst.ProcessId, false, 0, out error));
                    if (_closed) return;
                    if (error != null) result.Warnings.Add(error);
                    _profileResults[inst.ProcessId] = result;
                    continue;
                }

                bool first = _appliedAfkPids.Add(inst.ProcessId);
                DateTime retryAt;
                if (first || (_profileRetryAfter.TryGetValue(inst.ProcessId, out retryAt) && DateTime.UtcNow >= retryAt))
                {
                    await ApplyInstanceProfileAsync(inst, InstanceRole.AfkSaver, trim: first && IsBackgroundAfk(inst));
                }
                else if (!inst.IsAudioMuted && !_manualAudioOverridePids.Contains(inst.ProcessId))
                {
                    string error = null;
                    bool muted = await Task.Run(() => AfkOptimizer.SetProcessAudioMute(inst.ProcessId, true, out error));
                    if (_closed) return;
                    if (muted)
                    {
                        inst.IsAudioMuted = true;
                        _cachedAudioMuted[inst.ProcessId] = true;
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
            _profileResults[inst.ProcessId] = result;
            if (role == InstanceRole.AfkSaver && (!result.CpuCapApplied || !result.AffinityApplied || !result.EfficiencyApplied))
                _profileRetryAfter[inst.ProcessId] = DateTime.UtcNow.AddSeconds(45);
            else
                _profileRetryAfter.Remove(inst.ProcessId);
            if (result.AudioMuteUpdated)
            {
                inst.IsAudioMuted = role == InstanceRole.AfkSaver;
                _cachedAudioMuted[inst.ProcessId] = inst.IsAudioMuted;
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
                InstanceRole role;
                if (inst == null || !_instanceRoles.TryGetValue(pid, out role)) return;
                CancelAntiAfkPulse();
                RestorePerformancePriority(pid);
                foreach (var window in inst.Windows)
                {
                    _sizedAfkWindows.Remove(window.Handle);
                    _resizeRetryAfter.Remove(window.Handle);
                }
                await ApplyInstanceProfileAsync(inst, role);
            }
            finally { _updateGate.Release(); }

            if (!_closed) await RefreshAsync(allowAutoActions: false);
        }

        private void UpdateProfileDisplay(RobloxInstanceInfo inst)
        {
            AfkApplyResult result;
            _profileResults.TryGetValue(inst.ProcessId, out result);
            bool boost = _boostedPriorities.ContainsKey(inst.ProcessId);
            var warnings = new List<string>();
            if (result != null)
                warnings.AddRange(result.Warnings.Where(w => !w.StartsWith("No active audio session", StringComparison.OrdinalIgnoreCase)));
            if (inst.Role == InstanceRole.Main)
            {
                bool perfActive = boost || (_performanceModeToggle != null && _performanceModeToggle.IsChecked == true);
                inst.ProfileDisplay = warnings.Count > 0 ? "Check profile" : perfActive ? "Boosted" : "Main";
                if (perfActive)
                {
                    var parts = new List<string>();
                    if (boost) parts.Add("Above Normal + No EcoQoS");
                    if (AfkOptimizer.IsTimerBoostActive) parts.Add("1ms Timer");
                    if (AfkOptimizer.IsPowerPlanBoostActive) parts.Add("High-Perf Power");
                    if (AfkOptimizer.IsHighPerfGpuApplied) parts.Add("High-Perf GPU");
                    if (_isolatedMainPids.Contains(inst.ProcessId)) parts.Add("Isolated Cores");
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
                UnlockResult result = await Task.Run(() => _engine.UnlockInstance(pid, true, includeMutex));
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
            if (mode == InstanceAntiAfkMode.Default) _antiAfkOverrides.Remove(inst.ProcessId);
            else _antiAfkOverrides[inst.ProcessId] = mode;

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
            {
                _toggleAfkBtn.Content = "Set as Main";
                _toggleAfkBtn.Background = AccentBlueBg;
                _toggleAfkBtn.Foreground = AccentBlue;
                _toggleAfkBtn.BorderBrush = AccentBlue;
            }
            else
            {
                _toggleAfkBtn.Content = "Set AFK Saver";
                _toggleAfkBtn.Background = TealBg;
                _toggleAfkBtn.Foreground = TealAccent;
                _toggleAfkBtn.BorderBrush = TealAccent;
            }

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
                _windowsTab.Content = windowCount > 0 ? ("Windows (" + windowCount + ")") : "Windows";
            if (_instancesTab != null)
                _instancesTab.Content = total > 0 ? ("Instances (" + total + ")") : "Instances";

            // Smart Unlock All button visual state
            if (locked > 0)
            {
                _unlockAllBtn.Content = "Unlock (" + locked + ")";
                _unlockAllBtn.Background = StatusAmberBg;
                _unlockAllBtn.Foreground = StatusAmber;
                _unlockAllBtn.BorderBrush = StatusAmber;
            }
            else if (total > 0 && denied == 0)
            {
                _unlockAllBtn.Content = "All Unlocked";
                _unlockAllBtn.Background = StatusGreenBg;
                _unlockAllBtn.Foreground = StatusGreen;
                _unlockAllBtn.BorderBrush = StatusGreen;
            }
            else
            {
                _unlockAllBtn.Content = "Unlock All";
                _unlockAllBtn.Background = BgElevated;
                _unlockAllBtn.Foreground = TextPrimary;
                _unlockAllBtn.BorderBrush = BorderSubtle;
            }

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
            var target = FindInstanceByPid(pid);
            if (target == null) return;

            await _updateGate.WaitAsync();
            try
            {
                if (_closed || !_instanceRoles.ContainsKey(pid)) return;
                InstanceRole newRole = _instanceRoles[pid] == InstanceRole.AfkSaver
                    ? InstanceRole.Main : InstanceRole.AfkSaver;
                CancelAntiAfkPulse();
                _manualAudioOverridePids.Remove(pid);
                _instanceRoles[pid] = newRole;
                if (newRole == InstanceRole.Main)
                {
                    _appliedAfkPids.Remove(pid);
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
                    _appliedAfkPids.Add(pid);
                }

                PersistInstanceSession();
                if (newRole == InstanceRole.AfkSaver)
                    RestorePerformancePriority(pid);
                await ApplyInstanceProfileAsync(target, newRole);
                if (_closed) return;

                if (newRole == InstanceRole.Main)
                {
                    string presetErr = await Task.Run(() => RobloxGraphicsSettings.RestorePendingPreset());
                    if (_closed) return;
                    if (presetErr != null) Log("WARN", presetErr);

                    IntPtr targetHwnd = target.WindowHandle != IntPtr.Zero
                        ? target.WindowHandle
                        : target.Windows.Select(w => w.Handle).FirstOrDefault(h => h != IntPtr.Zero);
                    if (targetHwnd != IntPtr.Zero)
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

        private async Task OptimizeRamNowAsync(bool isManual)
        {
            var afkTargets = FindBackgroundAfkInstances(_latestScan);

            double totalBefore = 0;
            double totalAfter = 0;
            int okCount = 0;

            foreach (var inst in afkTargets)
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
                else if (!string.IsNullOrEmpty(err))
                {
                    Log("WARN", err);
                }
            }

            _engine.ReleaseScanBuffer();
            double selfBefore = 0, selfAfter = 0;
            string selfErr;
            int myPid = Process.GetCurrentProcess().Id;
            await Task.Run(() => AfkOptimizer.TrimWorkingSet(myPid, out selfBefore, out selfAfter, out selfErr));
            if (_closed) return;

            double freedAfk = Math.Max(0, totalBefore - totalAfter);
            double freedSelf = Math.Max(0, selfBefore - selfAfter);

            if (isManual)
            {
                if (okCount > 0)
                {
                    Log("OK", string.Format(
                        "Optimized RAM: freed ~{0:0} MB from {1} AFK account(s) + ~{2:0} MB from RoMulti.",
                        freedAfk, okCount, freedSelf));
                }
                else
                {
                    Log("OK", string.Format(
                        "Optimized RoMulti RAM (~{0:0} MB freed). Tag accounts as AFK Saver to trim Roblox RAM too.",
                        freedSelf));
                }
            }

            await RefreshAsync(allowAutoActions: false);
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
                var res = await Task.Run(() => _engine.UnlockInstance(inst.ProcessId, true, includeMutex));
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
            var res = await Task.Run(() => _engine.UnlockInstance(selected.ProcessId, true, includeMutex));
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

            _customLabels[target.ProcessId] = newLabel.Trim();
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
                _manualAudioOverridePids.Add(pid);
                _cachedAudioMuted[pid] = targetMute;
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

            if (layout == TileLayout.MainAndAfkStrip)
            {
                var mainHwnds = source.Where(x => x.Role == InstanceRole.Main && x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
                var afkHwnds = source.Where(x => x.Role == InstanceRole.AfkSaver && x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
                if (mainHwnds.Count == 0 && afkHwnds.Count == 0)
                {
                    Log("WARN", "No visible Roblox windows found to arrange.");
                    return;
                }
                ReleaseDockedStage(restoreBounds: false);
                MarkAfkWindowsManuallyArranged(source);
                int arranged = RobloxHandleEngine.ArrangeMainAndAfkStrip(mainHwnds, afkHwnds);
                Log(arranged > 0 ? "OK" : "WARN", arranged > 0
                    ? string.Format("Arranged {0} window(s) into Main + AFK Strip.", arranged)
                    : "No visible Roblox windows found to arrange.");
                return;
            }

            if (layout == TileLayout.AfkToSecondMonitor)
            {
                if (!RobloxHandleEngine.HasSecondaryMonitor())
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
                if (_dockedHwnd != IntPtr.Zero && afkHwnds.Contains(_dockedHwnd))
                    ReleaseDockedStage(restoreBounds: false);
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

            ReleaseDockedStage(restoreBounds: false);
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

            if (_dockedPid == pid || (hwnd != IntPtr.Zero && _dockedHwnd == hwnd))
                ReleaseDockedStage(restoreBounds: false);

            _intentionalClosedPids.Add(pid);
            string err = null;
            bool ok = await Task.Run(() => RobloxHandleEngine.CloseOrKillProcess(pid, out err));
            if (_closed) return;
            if (ok)
                Log("WARN", string.Format("Closed {0} (PID {1}).", displayName, pid));
            else
            {
                _intentionalClosedPids.Remove(pid);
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

            ReleaseDockedStage(restoreBounds: false);
            foreach (var inst in targets) _intentionalClosedPids.Add(inst.ProcessId);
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
            foreach (int failedPid in failedPids) _intentionalClosedPids.Remove(failedPid);

            Log("WARN", "Closed " + killed + " Roblox account(s).");
            await RefreshAsync(allowAutoActions: false);
        }

        private void LaunchNewRoblox(bool forceLowSpec = false)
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
                    foreach (var inst in _latestScan.Where(x => x.State == SingletonState.Locked).ToList())
                        _engine.UnlockInstance(inst.ProcessId, true, includeMutex);
                    Log("OK", "Unlocked running account(s) before launch.");
                }
            }

            bool hasMainRunning = _latestScan.Any(x => x.Role == InstanceRole.Main);
            bool autoAfkEnabled = _autoAfkToggle != null && _autoAfkToggle.IsChecked == true;
            bool lowSpecEnabled = _afkLowSpecLaunchToggle != null && _afkLowSpecLaunchToggle.IsChecked == true;
            bool launchAsAfk = forceLowSpec || (autoAfkEnabled && hasMainRunning);
            bool applyLowSpec = forceLowSpec || (lowSpecEnabled && launchAsAfk);

            bool swappedXml = false;
            if (applyLowSpec)
            {
                string swapNote;
                swappedXml = RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(30, out swapNote);
                if (!swappedXml && !string.IsNullOrEmpty(swapNote))
                    Log("WARN", swapNote);
            }
            else if (!string.Equals(_mainLowEndPreset, "Off", StringComparison.OrdinalIgnoreCase))
            {
                int gfx = _mainLowEndPreset == "G1_45" ? 1 : _mainLowEndPreset == "G3_60" ? 3 : 2;
                int fps = _mainLowEndPreset == "G1_45" ? 45 : 60;
                string presetNote;
                if (RobloxGraphicsSettings.ApplyMainSmoothSettings(gfx, fps, out presetNote))
                    Log("OK", string.Format("Applied Low-End Main preset (Graphics {0}, {1} FPS, ReducedMotion).", gfx, fps));
                else if (!string.IsNullOrEmpty(presetNote))
                    Log("WARN", presetNote);
            }

            if (_performanceModeToggle != null && _performanceModeToggle.IsChecked == true)
            {
                string activeExe = RobloxHandleEngine.FindLatestRobloxPlayerExe();
                AfkOptimizer.EnsureHighPerformanceGpuPreference(activeExe);
            }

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
            if (swappedXml)
            {
                if (ok)
                {
                    RobloxGraphicsSettings.ScheduleRestoreAfterLaunch(6000, error =>
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!_closed) Log("WARN", error);
                        })));
                    Log("OK", "Launched AFK Roblox with a temporary Graphics 1 / 30 FPS preset.");
                }
                else
                {
                    string error = RobloxGraphicsSettings.EndTemporaryLowSpecLaunch();
                    if (error != null) Log("WARN", error);
                    Log("ERR", msg);
                }
            }
            else
            {
                Log(ok ? "OK" : "ERR", msg);
            }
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
                _antiAfkMenuBtn.Content = enabled ? "● Anti-AFK ▾" : "Anti-AFK ▾";
                _antiAfkMenuBtn.Background = enabled ? StatusGreenBg : BgElevated;
                _antiAfkMenuBtn.Foreground = enabled ? StatusGreen : TextPrimary;
                _antiAfkMenuBtn.BorderBrush = enabled ? StatusGreen : BorderSubtle;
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
            return inst.WindowHandle != IntPtr.Zero && inst.WindowHandle != _dockedHwnd &&
                inst.AntiAfkModeOverride != InstanceAntiAfkMode.Off &&
                (inst.Role == InstanceRole.AfkSaver || _antiAfkMainToggle.IsChecked == true ||
                    inst.AntiAfkModeOverride != InstanceAntiAfkMode.Default);
        }

        private async Task<bool> RunScheduledAntiAfkPulseAsync(InstanceRole role, CancellationToken cancellation)
        {
            var targets = _latestScan.Where(x => x.Role == role && IsAntiAfkEligible(x)).ToList();
            var mode = _antiAfkMode;
            var result = await Task.Run(() =>
                AntiAfkKeeper.ExecutePulse(targets, mode, true, role == InstanceRole.Main, cancellation));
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

            using (var pulse = new CancellationTokenSource())
            {
                _antiAfkPulseCancellation = pulse;
                try
                {
                    var mode = _antiAfkMode;
                    var result = await Task.Run(() =>
                        AntiAfkKeeper.ExecutePulse(targets, mode, false, true, pulse.Token));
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
            _isExiting = true;
            Close();
        }

        private void RestartAsAdmin()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                _isExiting = true;
                Close();
            }
            catch (Exception ex)
            {
                Log("WARN", "Admin elevation cancelled: " + ex.Message);
            }
        }

        private string PromptRenameDialog(string currentLabel)
        {
            var dlg = new Window
            {
                Title = "Rename Account",
                Width = 380,
                Height = 180,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = BgSurface,
                Foreground = TextPrimary,
                FontFamily = AppFont,
                FontSize = 13
            };

            dlg.SourceInitialized += (s, e) =>
            {
                NativeMethods.SetTitleBarTheme(new WindowInteropHelper(dlg).Handle, _darkTheme);
            };

            var stack = new StackPanel { Margin = new Thickness(18) };
            stack.Children.Add(new TextBlock
            {
                Text = "Account Label",
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var tb = CreateThemedTextBox(currentLabel ?? "");
            stack.Children.Add(tb);

            var btnBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };

            string result = null;
            var cancelBtn = CreateCompactButton("Cancel", BgElevated, TextSecondary, BorderSubtle);
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Click += (s, e) => dlg.Close();
            btnBar.Children.Add(cancelBtn);

            var okBtn = CreateCompactButton("Save", ActionBlue, System.Windows.Media.Brushes.White, ActionBlue);
            okBtn.IsDefault = true;
            okBtn.Click += (s, e) =>
            {
                result = tb.Text;
                dlg.Close();
            };
            btnBar.Children.Add(okBtn);

            stack.Children.Add(btnBar);
            dlg.Content = stack;
            dlg.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            dlg.ShowDialog();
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
            menu.Items.Add("Open RoMulti", null, (s, e) => Dispatcher.Invoke(RestoreFromTray));

            bool autoUnlockOn = _autoUnlockToggle != null && _autoUnlockToggle.IsChecked == true;
            _trayAutoUnlockItem = new Forms.ToolStripMenuItem(autoUnlockOn ? "Auto-Unlock: ON" : "Auto-Unlock: OFF");
            _trayAutoUnlockItem.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                _autoUnlockToggle.IsChecked = !(_autoUnlockToggle.IsChecked == true);
            });
            menu.Items.Add(_trayAutoUnlockItem);

            bool antiAfkOn = _antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true;
            _trayAntiAfkItem = new Forms.ToolStripMenuItem(antiAfkOn ? "Pause Anti-AFK" : "Resume Anti-AFK");
            _trayAntiAfkItem.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                _antiAfkEnabledToggle.IsChecked = !(_antiAfkEnabledToggle.IsChecked == true);
            });
            menu.Items.Add(_trayAntiAfkItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Launch AFK (Graphics 1 · 30 FPS)", null, (s, e) => Dispatcher.Invoke(() => LaunchNewRoblox(forceLowSpec: true)));
            menu.Items.Add("Unlock All Now", null, (s, e) => Dispatcher.Invoke(() => AwaitUi(UnlockAllAsync())));
            menu.Items.Add("Trim AFK RAM Now", null, (s, e) => Dispatcher.Invoke(() => AwaitUi(OptimizeRamNowAsync(isManual: true))));
            menu.Items.Add("Tile Roblox Windows", null, (s, e) => Dispatcher.Invoke(() => TileAllWindows(TileLayout.AutoGrid)));
            menu.Items.Add("Main + AFK Strip Layout", null, (s, e) => Dispatcher.Invoke(() => TileAllWindows(TileLayout.MainAndAfkStrip)));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit RoMulti", null, (s, e) => Dispatcher.Invoke(() =>
            {
                _isExiting = true;
                Close();
            }));

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (s, e) => Dispatcher.Invoke(RestoreFromTray);
        }

        private void UpdateAutoUnlockVisual(bool enabled)
        {
            if (_trayAutoUnlockItem != null)
                _trayAutoUnlockItem.Text = enabled ? "Auto-Unlock: ON" : "Auto-Unlock: OFF";
        }

        private async void HideToTray()
        {
            SuspendWindowsOverview();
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
                _autoUnlockToggle.IsChecked == true ||
                (_antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true) ||
                _instanceRoles.ContainsValue(InstanceRole.AfkSaver));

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

            _closed = true;
            UnregisterGlobalHotkeys();
            PersistInstanceSession();
            string restoreError = RobloxGraphicsSettings.RestorePendingPreset(closing: true);
            if (restoreError != null) Log("WARN", restoreError);
            foreach (int pid in _boostedPriorities.Keys.ToList()) RestorePerformancePriority(pid);
            AfkOptimizer.SetGamingBoostActive(false);
            CleanupWindowsOverview();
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

        private Button CreateActionButton(string text, System.Windows.Media.Brush bg, System.Windows.Media.Brush fg, System.Windows.Media.Brush border)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(13, 6, 13, 6),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Background = bg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            ApplyRoundedButtonTemplate(btn);
            return btn;
        }

        private Button CreateCompactButton(string text, System.Windows.Media.Brush bg, System.Windows.Media.Brush fg, System.Windows.Media.Brush border)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Background = bg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            ApplyRoundedButtonTemplate(btn);
            return btn;
        }

        private void ApplyRoundedButtonTemplate(ButtonBase btn)
        {
            if (_roundedButtonTemplate == null)
            {
                var template = new ControlTemplate(typeof(ButtonBase));
                var borderFactory = new FrameworkElementFactory(typeof(Border));
                borderFactory.Name = "bd";
                borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                borderFactory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                borderFactory.AppendChild(cp);

                template.VisualTree = borderFactory;

                var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "bd"));
                template.Triggers.Add(hoverTrigger);

                var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
                disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.42, "bd"));
                template.Triggers.Add(disabledTrigger);

                var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
                focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, AccentBlue, "bd"));
                focusTrigger.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1.5), "bd"));
                template.Triggers.Add(focusTrigger);
                _roundedButtonTemplate = template;
            }

            btn.Template = _roundedButtonTemplate;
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
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, BgElevated));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextSecondary));
            headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            headerStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 11.5));
            headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            lv.Resources.Add(typeof(GridViewColumnHeader), headerStyle);

            var itemStyle = new Style(typeof(ListViewItem));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 5, 4, 5)));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            itemStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Control.BackgroundProperty, BgElevated));
            itemStyle.Triggers.Add(hoverTrigger);

            var selTrigger = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            selTrigger.Setters.Add(new Setter(Control.BackgroundProperty, BgHover));
            selTrigger.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            itemStyle.Triggers.Add(selTrigger);

            lv.ItemContainerStyle = itemStyle;
            return lv;
        }

        private static GridViewColumn CreateTextColumn(string header, string bindingPath, double width, bool bold, bool mono)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(bindingPath));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            if (bold) tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            if (mono) tb.SetValue(TextBlock.FontFamilyProperty, MonoFont);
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
                border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(keyPath) { Converter = fgConv });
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

        private GridViewColumn CreateAudioColumn(string header, double width)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("AudioDisplay"));
            tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("IsAudioMuted")
            {
                Converter = new CellBrushConverter(value => Equals(value, true) ? TextSecondary : StatusGreen)
            });
            tb.SetValue(TextBlock.FontSizeProperty, 11.5);
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            tb.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);

            tpl.VisualTree = tb;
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
