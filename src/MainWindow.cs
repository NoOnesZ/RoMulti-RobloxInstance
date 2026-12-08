using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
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
        private readonly Dictionary<int, long> _instanceStartTicks = new Dictionary<int, long>();
        private readonly Dictionary<int, SavedInstanceSession> _restoredSession = InstanceSessionStore.Load();
        private readonly HashSet<int> _appliedAfkPids = new HashSet<int>();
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
        private bool _antiAfkPulsing;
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

            Title = "RoMulti";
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
            _refreshTimer.Tick += async (s, e) => await RefreshAsync(allowAutoActions: true);
            _refreshTimer.Start();

            _antiAfkTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _antiAfkTimer.Tick += async (s, e) => await RunAntiAfkTimerTickAsync();
            if (_antiAfkEnabledToggle.IsChecked == true)
            {
                ScheduleNextAntiAfkPulses();
                _antiAfkTimer.Start();
            }

            Loaded += async (s, e) =>
            {
                await RefreshAsync(allowAutoActions: _autoUnlockToggle.IsChecked == true, forceHandleScan: true);
                AfkOptimizer.TrimSelfWorkingSet();
            };
            IsVisibleChanged += (s, e) =>
            {
                UpdateRefreshInterval();
                if (!IsVisible) SuspendWindowsOverview();
                else ResumeWindowsOverview();
            };
            StateChanged += async (s, e) =>
            {
                UpdateRefreshInterval();
                if (IsDashboardVisible)
                {
                    ResumeWindowsOverview();
                    await RefreshAsync(allowAutoActions: false);
                }
                else
                {
                    SuspendWindowsOverview();
                    _engine.ReleaseScanBuffer();
                    AfkOptimizer.TrimSelfWorkingSet();
                }
            };
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_EXITSIZEMOVE)
            {
                OnHostWindowExitSizeMove();
            }
            return IntPtr.Zero;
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
                Padding = new Thickness(16, 10, 16, 10)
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
                Margin = new Thickness(0, 0, 10, 0),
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
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 18, 0)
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
            _windowsTab.MinHeight = 27;
            _windowsTab.Padding = new Thickness(13, 3, 13, 3);
            _windowsTab.Margin = new Thickness(0, 0, 3, 0);
            _instancesTab = CreateSegmentOption("Instances", "WorkspaceView", false);
            _instancesTab.MinHeight = 27;
            _instancesTab.Padding = new Thickness(13, 3, 13, 3);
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
            _autoUnlockToggle.Margin = new Thickness(0, 0, 14, 0);
            _autoUnlockToggle.Checked += async (s, e) =>
            {
                SaveBoolSetting("AutoUnlock", true);
                UpdateAutoUnlockVisual(true);
                UpdateRefreshInterval();
                Log("INFO", "Auto-Unlock enabled.");
                await RefreshAsync(allowAutoActions: true);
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
            _unlockAllBtn.Margin = new Thickness(0, 0, 8, 0);
            _unlockAllBtn.ToolTip = "Release Roblox singleton lock so you can launch another account";
            _unlockAllBtn.Click += async (s, e) => await UnlockAllAsync();
            right.Children.Add(_unlockAllBtn);

            var launchBtn = CreateActionButton("+ Launch Roblox", ActionBlue, System.Windows.Media.Brushes.White, ActionBlue);
            launchBtn.Margin = new Thickness(0, 0, 8, 0);
            launchBtn.Click += (s, e) => LaunchNewRoblox(forceLowSpec: false);
            right.Children.Add(launchBtn);

            _antiAfkMenuBtn = CreateCompactButton("Anti-AFK ▾", BgElevated, TextPrimary, BorderSubtle);
            _antiAfkMenuBtn.Padding = new Thickness(11, 5, 11, 5);
            _antiAfkMenuBtn.Margin = new Thickness(0, 0, 8, 0);
            _antiAfkMenuBtn.ToolTip = "Configure Anti-AFK mode (Click Only or Movement Pattern) and interval";
            _antiAfkPopup = BuildAntiAfkPopup(_antiAfkMenuBtn);
            _antiAfkMenuBtn.Click += (s, e) =>
            {
                if (_settingsPopup != null) _settingsPopup.IsOpen = false;
                _antiAfkPopup.IsOpen = !_antiAfkPopup.IsOpen;
            };
            right.Children.Add(_antiAfkMenuBtn);
            right.Children.Add(_antiAfkPopup);

            var settingsBtn = CreateCompactButton("Settings ▾", BgElevated, TextPrimary, BorderSubtle);
            settingsBtn.Padding = new Thickness(11, 5, 11, 5);
            settingsBtn.Margin = new Thickness(0, 0, 8, 0);
            settingsBtn.ToolTip = "AFK window size, Low-Spec Graphics 1 / 30 FPS launch, CPU cap, and app options";
            _settingsPopup = BuildSettingsPopup(settingsBtn);
            settingsBtn.Click += (s, e) =>
            {
                if (_antiAfkPopup != null) _antiAfkPopup.IsOpen = false;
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

            var headerRow = new Grid { Margin = new Thickness(2, 0, 2, 10) };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            headerRow.Children.Add(new TextBlock
            {
                Text = "Anti-AFK Keeper",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            _antiAfkCountdownText = new TextBlock
            {
                Text = "Paused",
                FontSize = 11.5,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_antiAfkCountdownText, 1);
            headerRow.Children.Add(_antiAfkCountdownText);
            stack.Children.Add(headerRow);

            _antiAfkEnabledToggle = CreateModernSwitch(
                "Enable Anti-AFK",
                ReadBoolSetting("AntiAfkEnabled", false),
                "Automatically prevent Roblox 20-minute AFK disconnect on AFK Saver accounts");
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
                "Only pulses your Main account if you haven't touched mouse/keyboard for 2+ minutes");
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
            pulseNowBtn.Click += async (s, e) =>
            {
                _antiAfkPopup.IsOpen = false;
                await RunManualAntiAfkPulseAsync();
            };
            stack.Children.Add(pulseNowBtn);

            var card = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(6),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.35,
                    BlurRadius = 18,
                    ShadowDepth = 4
                },
                Child = stack
            };

            return new Popup
            {
                PlacementTarget = target,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = -170,
                VerticalOffset = 6,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = card
            };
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
            _afkAutoResizeToggle.Checked += async (s, e) =>
            {
                SaveBoolSetting("AfkAutoResize", true);
                afkSizePicker.IsEnabled = true;
                afkSizePicker.Opacity = 1.0;
                _sizedAfkWindows.Clear();
                if (_statusAfkSizeText != null) _statusAfkSizeText.Text = "AFK Size: " + _afkWindowSize.Name;
                Log("INFO", "AFK auto-resize enabled (" + _afkWindowSize.Name + ").");
                await RefreshAsync(allowAutoActions: false);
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

            stack.Children.Add(new Border
            {
                Height = 1,
                Background = BorderSubtle,
                Opacity = 0.6,
                Margin = new Thickness(0, 10, 0, 9)
            });

            _afkLowSpecLaunchToggle = CreateModernSwitch(
                "AFK launch: Graphics 1 & 30 FPS cap",
                ReadBoolSetting("AfkLowSpecLaunch", true),
                "Temporarily sets Roblox Graphics=1 and 30 FPS when launching AFK accounts, then restores Main settings");
            _afkLowSpecLaunchToggle.Margin = new Thickness(2, 0, 2, 8);
            _afkLowSpecLaunchToggle.Checked += (s, e) => { SaveBoolSetting("AfkLowSpecLaunch", true); Log("INFO", "Low-spec AFK launch (Graphics 1, 30 FPS) enabled."); };
            _afkLowSpecLaunchToggle.Unchecked += (s, e) => { SaveBoolSetting("AfkLowSpecLaunch", false); Log("INFO", "Low-spec AFK launch disabled."); };
            stack.Children.Add(_afkLowSpecLaunchToggle);

            _afkCpuCapToggle = CreateModernSwitch(
                "Hard CPU cap (8%) + Core Affinity",
                ReadBoolSetting("AfkCpuCapEnabled", true),
                "Limits AFK Saver Roblox processes to 8% CPU on last cores (dramatically cuts FPS, heat & GPU load)");
            _afkCpuCapToggle.Margin = new Thickness(2, 0, 2, 8);
            _afkCpuCapToggle.Checked += async (s, e) =>
            {
                SaveBoolSetting("AfkCpuCapEnabled", true);
                await ReapplyAfkCpuCapToAllAsync(true);
            };
            _afkCpuCapToggle.Unchecked += async (s, e) =>
            {
                SaveBoolSetting("AfkCpuCapEnabled", false);
                await ReapplyAfkCpuCapToAllAsync(false);
            };
            stack.Children.Add(_afkCpuCapToggle);

            _afkAutoMinimizeToggle = CreateModernSwitch(
                "Auto-minimize AFK windows (~0% GPU)",
                ReadBoolSetting("AfkAutoMinimize", false),
                "Minimizes non-docked AFK windows for maximum GPU savings (pauses live sidebar preview until woken)");
            _afkAutoMinimizeToggle.Margin = new Thickness(2, 0, 2, 8);
            _afkAutoMinimizeToggle.Checked += async (s, e) =>
            {
                SaveBoolSetting("AfkAutoMinimize", true);
                _autoMinimizedAfkWindows.Clear();
                Log("INFO", "Auto-minimize AFK windows enabled.");
                await RefreshAsync(allowAutoActions: false);
            };
            _afkAutoMinimizeToggle.Unchecked += (s, e) =>
            {
                SaveBoolSetting("AfkAutoMinimize", false);
                _autoMinimizedAfkWindows.Clear();
                Log("INFO", "Auto-minimize AFK windows disabled.");
            };
            stack.Children.Add(_afkAutoMinimizeToggle);

            _autoAfkToggle = CreateModernSwitch(
                "Auto AFK Saver for new accounts",
                ReadBoolSetting("AutoAfkSaver", false),
                "Automatically set newly launched Roblox clients (after Main) to AFK Saver");
            _autoAfkToggle.Margin = new Thickness(2, 0, 2, 8);
            _autoAfkToggle.Checked += (s, e) => { SaveBoolSetting("AutoAfkSaver", true); Log("INFO", "Auto AFK Saver enabled."); };
            _autoAfkToggle.Unchecked += (s, e) => { SaveBoolSetting("AutoAfkSaver", false); Log("INFO", "Auto AFK Saver disabled."); };
            stack.Children.Add(_autoAfkToggle);

            _autoTrimAfkToggle = CreateModernSwitch(
                "Auto-trim AFK RAM every 60s",
                ReadBoolSetting("AutoTrimAfkRam", true),
                "Periodically reclaim idle RAM from non-focused AFK Saver accounts and RoMulti");
            _autoTrimAfkToggle.Margin = new Thickness(2, 0, 2, 8);
            _autoTrimAfkToggle.Checked += (s, e) => { SaveBoolSetting("AutoTrimAfkRam", true); Log("INFO", "Auto-trim AFK RAM enabled."); };
            _autoTrimAfkToggle.Unchecked += (s, e) => { SaveBoolSetting("AutoTrimAfkRam", false); Log("INFO", "Auto-trim AFK RAM disabled."); };
            stack.Children.Add(_autoTrimAfkToggle);

            _includeMutexToggle = CreateModernSwitch(
                "Also close legacy singleton mutex",
                ReadBoolSetting("IncludeLegacyMutex", true),
                "Close ROBLOX_singletonMutex alongside ROBLOX_singletonEvent");
            _includeMutexToggle.Margin = new Thickness(2, 0, 2, 4);
            _includeMutexToggle.Click += async (s, e) =>
            {
                SaveBoolSetting("IncludeLegacyMutex", _includeMutexToggle.IsChecked == true);
                await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
            };
            stack.Children.Add(_includeMutexToggle);

            stack.Children.Add(new Border
            {
                Height = 1,
                Background = BorderSubtle,
                Opacity = 0.6,
                Margin = new Thickness(0, 9, 0, 9)
            });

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

            // Quick Layout & App Actions
            var layoutGrid = new Grid();
            layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var tileGridBtn = CreateCompactButton("Tile Grid", BgElevated, TextPrimary, BorderSubtle);
            tileGridBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.AutoGrid); };
            Grid.SetColumn(tileGridBtn, 0);
            layoutGrid.Children.Add(tileGridBtn);

            var tileSideBtn = CreateCompactButton("Side-by-Side", BgElevated, TextPrimary, BorderSubtle);
            tileSideBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; TileAllWindows(TileLayout.SideBySide); };
            Grid.SetColumn(tileSideBtn, 2);
            layoutGrid.Children.Add(tileSideBtn);
            stack.Children.Add(layoutGrid);

            var appRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var trayBtn = CreateCompactButton("Minimize to Tray", BgElevated, TextPrimary, BorderSubtle);
            trayBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; HideToTray(); };
            Grid.SetColumn(trayBtn, 0);
            appRow.Children.Add(trayBtn);

            bool isAdmin = RobloxHandleEngine.IsRunningAsAdmin();
            var adminBtn = CreateCompactButton(
                isAdmin ? "Running as Admin" : "Run as Admin",
                isAdmin ? StatusGreenBg : BgElevated,
                isAdmin ? StatusGreen : TextPrimary,
                isAdmin ? StatusGreen : BorderSubtle);
            adminBtn.IsEnabled = !isAdmin;
            adminBtn.Click += (s, e) => { _settingsPopup.IsOpen = false; RestartAsAdmin(); };
            Grid.SetColumn(adminBtn, 2);
            appRow.Children.Add(adminBtn);
            stack.Children.Add(appRow);

            var card = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(6),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.35,
                    BlurRadius = 18,
                    ShadowDepth = 4
                },
                Child = stack
            };

            return new Popup
            {
                PlacementTarget = target,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = -170,
                VerticalOffset = 6,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = card
            };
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
            _instancesTab.Checked += async (s, e) =>
            {
                SuspendWindowsOverview();
                windows.Visibility = Visibility.Collapsed;
                instances.Visibility = Visibility.Visible;
                await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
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
            var card = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 0, 0, 12),
                Padding = new Thickness(14, 12, 14, 12)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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
            Grid.SetColumn(titleStack, 0);
            topGrid.Children.Add(titleStack);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var unlockSelBtn = CreateCompactButton("Unlock", StatusGreenBg, StatusGreen, StatusGreen);
            unlockSelBtn.Margin = new Thickness(0, 0, 6, 0);
            unlockSelBtn.Click += async (s, e) => await UnlockSelectedAsync();
            btnRow.Children.Add(unlockSelBtn);

            _toggleAfkBtn = CreateCompactButton("Set AFK Saver", TealBg, TealAccent, TealAccent);
            _toggleAfkBtn.Margin = new Thickness(0, 0, 6, 0);
            _toggleAfkBtn.Click += async (s, e) => await ToggleSelectedRoleAsync();
            btnRow.Children.Add(_toggleAfkBtn);

            var trimNowBtn = CreateCompactButton("Trim RAM", BgElevated, TealAccent, BorderSubtle);
            trimNowBtn.Margin = new Thickness(0, 0, 6, 0);
            trimNowBtn.Click += async (s, e) => await TrimAllAfkRamAsync(isManual: true);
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
            killBtn.Click += async (s, e) => await KillSelectedAsync();
            btnRow.Children.Add(killBtn);

            var killAllBtn = CreateCompactButton("Close All", BgElevated, StatusRed, BorderSubtle);
            killAllBtn.Click += async (s, e) => await KillAllAsync();
            btnRow.Children.Add(killAllBtn);

            Grid.SetColumn(btnRow, 1);
            topGrid.Children.Add(btnRow);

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
            gv.Columns.Add(CreateRoleColumn("Role", 104));
            gv.Columns.Add(CreateStatusColumn("Multi-Instance", 126));
            gv.Columns.Add(CreateTextColumn("Memory", "MemoryDisplay", 90, bold: true, mono: false));
            gv.Columns.Add(CreateAudioColumn("Audio", 68));
            gv.Columns.Add(CreateTextColumn("Window", "WindowDisplay", 230, bold: false, mono: false));
            gv.Columns.Add(CreateTextColumn("Uptime", "UptimeDisplay", 90, bold: false, mono: false));
            _instancesList.View = gv;

            Grid.SetRow(_instancesList, 1);
            grid.Children.Add(_instancesList);

            card.Child = grid;
            return card;
        }

        private UIElement BuildHandlesCard()
        {
            var card = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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
            Grid.SetColumn(titleStack, 0);
            topGrid.Children.Add(titleStack);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var closeHandleBtn = CreateCompactButton("Close Selected Lock", StatusAmberBg, StatusAmber, StatusAmber);
            closeHandleBtn.Margin = new Thickness(0, 0, 6, 0);
            closeHandleBtn.Click += async (s, e) => await CloseSelectedHandleAsync();
            rightBtns.Children.Add(closeHandleBtn);

            var refreshBtn = CreateCompactButton("Refresh", BgElevated, TextPrimary, BorderSubtle);
            refreshBtn.Click += async (s, e) => await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
            rightBtns.Children.Add(refreshBtn);

            Grid.SetColumn(rightBtns, 1);
            topGrid.Children.Add(rightBtns);

            Grid.SetRow(topGrid, 0);
            grid.Children.Add(topGrid);

            _handlesList = CreateThemedListView();
            _handlesList.ItemsSource = _selectedHandles;

            var gv = new GridView();
            gv.Columns.Add(CreateTextColumn("Handle", "HandleHex", 88, bold: true, mono: true));
            gv.Columns.Add(CreateTextColumn("Type", "TypeName", 76, bold: false, mono: false));
            gv.Columns.Add(CreateHandleRoleColumn("Lock Type", 128));
            gv.Columns.Add(CreateTextColumn("Object Name", "ShortName", 220, bold: true, mono: false));
            gv.Columns.Add(CreateTextColumn("System Path", "FullObjectName", 340, bold: false, mono: true));
            gv.Columns.Add(CreateTextColumn("Access", "AccessHex", 94, bold: false, mono: true));
            _handlesList.View = gv;

            Grid.SetRow(_handlesList, 1);
            grid.Children.Add(_handlesList);

            card.Child = grid;
            return card;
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

            var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            head.Children.Add(new TextBlock
            {
                Text = "Recent Activity",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            var closeBtn = CreateCompactButton("Close", BgElevated, TextSecondary, BorderSubtle);
            closeBtn.Padding = new Thickness(9, 2, 9, 2);
            closeBtn.FontSize = 11.5;
            closeBtn.Click += (s, e) => ToggleActivityDrawer();
            Grid.SetColumn(closeBtn, 1);
            head.Children.Add(closeBtn);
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

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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

            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var optRamBtn = CreateCompactButton("Optimize RAM", BgElevated, TealAccent, BorderSubtle);
            optRamBtn.Padding = new Thickness(10, 2, 10, 2);
            optRamBtn.Margin = new Thickness(0, 0, 6, 0);
            optRamBtn.FontSize = 11.5;
            optRamBtn.ToolTip = "Trim working set RAM of AFK Saver Roblox accounts and RoMulti immediately";
            optRamBtn.Click += async (s, e) => await OptimizeRamNowAsync(isManual: true);
            right.Children.Add(optRamBtn);

            _activityToggleBtn = CreateCompactButton("Activity", BgElevated, TextSecondary, BorderSubtle);
            _activityToggleBtn.Padding = new Thickness(10, 2, 10, 2);
            _activityToggleBtn.FontSize = 11.5;
            _activityToggleBtn.ToolTip = "Show or hide recent app events";
            _activityToggleBtn.Click += (s, e) => ToggleActivityDrawer();
            right.Children.Add(_activityToggleBtn);

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            bar.Child = grid;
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
            _refreshTimer.Interval = _autoUnlockToggle.IsChecked == true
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
                bool autoAfkNew = allowAutoActions && _autoAfkToggle.IsChecked == true;
                bool onInstancesTab = IsDashboardVisible && _instancesTab != null && _instancesTab.IsChecked == true;

                // Determine whether we need Core Audio COM enumeration this tick.
                bool hasUnmutedAfk = _latestScan.Any(x => x.Role == InstanceRole.AfkSaver && !x.IsAudioMuted);
                bool queryAudio = forceHandleScan || onInstancesTab || hasUnmutedAfk || _latestScan.Count == 0;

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
                    var updatedRoles = new Dictionary<int, InstanceRole>(_instanceRoles);
                    var detailed = await Task.Run(() => _engine.ScanRobloxInstances(
                        labels,
                        updatedRoles,
                        includeMutex,
                        scanHandleDetails: true,
                        restrictHandleScanPids: pidsNeedingHandles,
                        queryAudioMute: false));
                    if (_closed) return;

                    DateTime scanStamp = DateTime.UtcNow;
                    var byPid = detailed.ToDictionary(x => x.ProcessId);
                    foreach (var inst in scanned)
                    {
                        RobloxInstanceInfo det;
                        if (pidsNeedingHandles.Contains(inst.ProcessId) && byPid.TryGetValue(inst.ProcessId, out det))
                        {
                            inst.State = det.State;
                            inst.Handles = det.Handles;
                            _cachedHandles[inst.ProcessId] = new CachedHandleSnapshot
                            {
                                State = det.State,
                                Handles = det.Handles,
                                IncludeMutex = includeMutex,
                                ScannedUtc = scanStamp
                            };
                        }
                    }

                    if (fullHandleScan) _lastFullHandleScanUtc = scanStamp;
                }

                await ApplyAfkProfilesAsync(scanned);

                bool unlockedAny = autoUnlock && await AutoUnlockScannedInstancesAsync(scanned, includeMutex);
                if (unlockedAny && !_closed)
                {
                    var recheckPids = new HashSet<int>(scanned.Select(x => x.ProcessId));
                    var updatedRoles = new Dictionary<int, InstanceRole>(_instanceRoles);
                    var detailed = await Task.Run(() => _engine.ScanRobloxInstances(
                        labels,
                        updatedRoles,
                        includeMutex,
                        scanHandleDetails: true,
                        restrictHandleScanPids: recheckPids,
                        queryAudioMute: false));
                    if (!_closed)
                    {
                        DateTime scanStamp = DateTime.UtcNow;
                        var byPid = detailed.ToDictionary(x => x.ProcessId);
                        foreach (var inst in scanned)
                        {
                            RobloxInstanceInfo det;
                            if (byPid.TryGetValue(inst.ProcessId, out det))
                            {
                                inst.State = det.State;
                                inst.Handles = det.Handles;
                                _cachedHandles[inst.ProcessId] = new CachedHandleSnapshot
                                {
                                    State = det.State,
                                    Handles = det.Handles,
                                    IncludeMutex = includeMutex,
                                    ScannedUtc = scanStamp
                                };
                            }
                        }
                    }
                }

                // Release large unmanaged OS handle snapshot buffer when all accounts are unlocked on Windows tab.
                bool anyLocked = scanned.Any(x => x.State == SingletonState.Locked);
                if (!anyLocked && !onInstancesTab && (didHandleScan || scanned.Count == 0))
                {
                    _engine.ReleaseScanBuffer();
                }

                // Gentle periodic RAM trim for non-focused, non-docked AFK Saver accounts + RoMulti itself.
                if (allowAutoActions &&
                    _autoTrimAfkToggle != null && _autoTrimAfkToggle.IsChecked == true &&
                    (DateTime.UtcNow - _lastAutoTrimUtc) >= AutoTrimAfkInterval)
                {
                    _lastAutoTrimUtc = DateTime.UtcNow;
                    await RunPeriodicSafeRamTrimAsync(scanned);
                }

                if (_closed || !IsDashboardVisible) return;

                var sysMem = AfkOptimizer.GetSystemMemoryStats();
                if (!_closed && IsDashboardVisible)
                    ApplyScanToUi(scanned, sysMem);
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

        private async Task RunPeriodicSafeRamTrimAsync(List<RobloxInstanceInfo> scanned)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            var afkCandidates = scanned.Where(x =>
                x.Role == InstanceRole.AfkSaver &&
                x.WindowHandle != _dockedHwnd &&
                x.WindowHandle != fg).ToList();

            if (afkCandidates.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var inst in afkCandidates)
                    {
                        double b, a;
                        string err;
                        AfkOptimizer.TrimWorkingSet(inst.ProcessId, out b, out a, out err);
                    }
                });
            }

            AfkOptimizer.TrimSelfWorkingSet();
        }

        private void PruneInstanceState(List<RobloxInstanceInfo> scanned)
        {
            var activePids = new HashSet<int>(scanned.Select(x => x.ProcessId));
            foreach (int deadPid in _customLabels.Keys.Where(pid => !activePids.Contains(pid)).ToList())
                _customLabels.Remove(deadPid);
            foreach (int deadPid in _instanceRoles.Keys.Where(pid => !activePids.Contains(pid)).ToList())
                _instanceRoles.Remove(deadPid);
            foreach (int deadPid in _instanceStartTicks.Keys.Where(pid => !activePids.Contains(pid)).ToList())
                _instanceStartTicks.Remove(deadPid);
            foreach (int deadPid in _cachedHandles.Keys.Where(pid => !activePids.Contains(pid)).ToList())
                _cachedHandles.Remove(deadPid);
            foreach (int deadPid in _cachedAudioMuted.Keys.Where(pid => !activePids.Contains(pid)).ToList())
                _cachedAudioMuted.Remove(deadPid);
            foreach (int deadPid in _restoredSession.Keys.Where(pid => !activePids.Contains(pid)).ToList())
                _restoredSession.Remove(deadPid);
            foreach (int deadPid in _appliedAfkPids.Where(pid => !activePids.Contains(pid)).ToList())
                AfkOptimizer.ReleaseJobForDeadPid(deadPid);
            _appliedAfkPids.RemoveWhere(pid => !activePids.Contains(pid));
            AntiAfkKeeper.PruneDeadPids(activePids);
        }

        private void UpdateInstanceRoles(List<RobloxInstanceInfo> scanned, bool autoAfkNew)
        {
            // First pass: restore any persisted roles/labels or OS-level Eco AFK state before deciding new-account defaults.
            foreach (var inst in scanned)
            {
                if (inst.StartTime != DateTime.MinValue)
                    _instanceStartTicks[inst.ProcessId] = inst.StartTime.ToUniversalTime().Ticks;

                if (_instanceRoles.ContainsKey(inst.ProcessId)) continue;

                SavedInstanceSession saved;
                if (_restoredSession.TryGetValue(inst.ProcessId, out saved))
                {
                    _restoredSession.Remove(inst.ProcessId);
                    if (InstanceSessionStore.MatchesProcess(saved, inst.ProcessId, inst.StartTime))
                    {
                        _instanceRoles[inst.ProcessId] = saved.Role;
                        if (!string.IsNullOrWhiteSpace(saved.CustomLabel))
                        {
                            _customLabels[inst.ProcessId] = saved.CustomLabel;
                            inst.Label = saved.CustomLabel;
                        }
                        if (saved.Role == InstanceRole.AfkSaver && inst.IsEcoMode)
                            _appliedAfkPids.Add(inst.ProcessId);
                        continue;
                    }
                }

                // Fallback: if Roblox is already running at BelowNormal/Idle priority from a previous RoMulti session, keep it AFK Saver.
                if (inst.IsEcoMode)
                {
                    _instanceRoles[inst.ProcessId] = InstanceRole.AfkSaver;
                    _appliedAfkPids.Add(inst.ProcessId);
                }
            }

            bool hasMain = scanned.Any(x => _instanceRoles.ContainsKey(x.ProcessId) && _instanceRoles[x.ProcessId] == InstanceRole.Main);
            foreach (var inst in scanned)
            {
                InstanceRole role;
                if (!_instanceRoles.TryGetValue(inst.ProcessId, out role))
                {
                    role = hasMain && autoAfkNew ? InstanceRole.AfkSaver : InstanceRole.Main;
                    _instanceRoles.Add(inst.ProcessId, role);
                    if (role == InstanceRole.Main) hasMain = true;
                }
                inst.Role = role;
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
                entries.Add(new SavedInstanceSession
                {
                    ProcessId = kv.Key,
                    StartTimeUtcTicks = startTicks,
                    Role = kv.Value,
                    CustomLabel = label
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
                if (inst.Role != InstanceRole.AfkSaver) continue;

                if (_appliedAfkPids.Add(inst.ProcessId))
                {
                    bool useCpuCap = _afkCpuCapToggle != null && _afkCpuCapToggle.IsChecked == true;
                    var result = await Task.Run(() => AfkOptimizer.ApplyRoleProfile(inst.ProcessId, InstanceRole.AfkSaver, useCpuCap, 8));
                    LogAfkApplyResult(inst.Label, result);
                    inst.IsAudioMuted |= result.AudioMuteUpdated;
                }
                else if (!inst.IsAudioMuted)
                {
                    bool muted = await Task.Run(() =>
                    {
                        string error;
                        return AfkOptimizer.SetProcessAudioMute(inst.ProcessId, true, out error);
                    });
                    if (muted)
                    {
                        inst.IsAudioMuted = true;
                        Log("OK", "Muted late audio session for " + inst.Label + ".");
                    }
                }
            }

            if (!_closed) await ApplyAfkWindowSizesAsync(scanned);
        }

        private async Task<bool> AutoUnlockScannedInstancesAsync(List<RobloxInstanceInfo> scanned, bool includeMutex)
        {
            bool changed = false;
            foreach (var inst in scanned.Where(x => x.State == SingletonState.Locked))
            {
                if (_closed || _autoUnlockToggle.IsChecked != true) break;
                int pid = inst.ProcessId;
                UnlockResult result = await Task.Run(() => _engine.UnlockInstance(pid, true, includeMutex));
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

        private void ApplyScanToUi(List<RobloxInstanceInfo> scanned, SystemMemoryStats sysMem)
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
            UpdateStatusSummary(scanned, sysMem);
            _latestScan = scanned;
            UpdateWindowGrid(scanned);
        }

        private void UpdateHandlesPaneFromSelection()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            _toggleAfkBtn.IsEnabled = selected != null;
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

        private void UpdateStatusSummary(List<RobloxInstanceInfo> scanned, SystemMemoryStats sysMem)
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
                sysMem.AvailablePhysicalGB,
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

        private async Task ToggleSelectedRoleAsync()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null)
            {
                Log("WARN", "Select a Roblox account first.");
                return;
            }
            await ToggleRoleForPidAsync(selected.ProcessId);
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
                _instanceRoles[pid] = newRole;
                if (newRole == InstanceRole.Main)
                {
                    _appliedAfkPids.Remove(pid);
                    foreach (var window in target.Windows)
                    {
                        _sizedAfkWindows.Remove(window.Handle);
                        _autoMinimizedAfkWindows.Remove(window.Handle);
                    }
                }
                else
                {
                    _appliedAfkPids.Add(pid);
                }

                PersistInstanceSession();
                bool useCpuCap = _afkCpuCapToggle != null && _afkCpuCapToggle.IsChecked == true;
                var result = await Task.Run(() => AfkOptimizer.ApplyRoleProfile(pid, newRole, useCpuCap, 8));
                LogAfkApplyResult(target.Label, result);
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
                string cpuNote = res.CpuCapApplied ? ", 8% CPU cap" : "";
                Log("OK", string.Format("AFK Saver ON for {0} ({1}, Idle/Eco{2}, muted).", label, ramNote, cpuNote));
            }
            else
            {
                Log("OK", string.Format("Restored full Main performance for {0}.", label));
            }

            foreach (string w in res.Warnings)
            {
                if (w.IndexOf("No active audio session", StringComparison.OrdinalIgnoreCase) < 0)
                    Log("WARN", w);
            }
        }

        private async Task OptimizeRamNowAsync(bool isManual)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            var afkTargets = _instances.Where(x =>
                x.Role == InstanceRole.AfkSaver &&
                x.WindowHandle != _dockedHwnd &&
                x.WindowHandle != fg).ToList();

            double totalBefore = 0;
            double totalAfter = 0;
            int okCount = 0;

            foreach (var inst in afkTargets)
            {
                double b = 0, a = 0;
                string err = null;
                bool ok = await Task.Run(() => AfkOptimizer.TrimWorkingSet(inst.ProcessId, out b, out a, out err));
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

        private async Task TrimAllAfkRamAsync(bool isManual)
        {
            await OptimizeRamNowAsync(isManual);
        }

        private async Task UnlockAllAsync()
        {
            await RefreshAsync(allowAutoActions: false, forceHandleScan: true);
            bool includeMutex = _includeMutexToggle.IsChecked == true;
            var targets = _instances.Where(x => x.State == SingletonState.Locked || x.SingletonHandleCount > 0).ToList();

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

            string newLabel = PromptRenameDialog(target.Label, target.WindowTitle);
            if (string.IsNullOrWhiteSpace(newLabel)) return;

            _customLabels[target.ProcessId] = newLabel.Trim();
            PersistInstanceSession();
            if (target.WindowHandle != IntPtr.Zero)
                RobloxHandleEngine.RenameWindow(target.WindowHandle, "Roblox — " + newLabel.Trim());

            Log("OK", string.Format("Renamed account to '{0}'.", newLabel.Trim()));
            var refreshTask = RefreshAsync(allowAutoActions: false);
        }

        private void TileAllWindows(TileLayout layout)
        {
            ReleaseDockedStage(restoreBounds: false);
            var hwnds = _instances.Where(x => x.WindowHandle != IntPtr.Zero).Select(x => x.WindowHandle).ToList();
            if (hwnds.Count == 0)
            {
                Log("WARN", "No visible Roblox windows found to arrange.");
                return;
            }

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

            string err = null;
            bool ok = await Task.Run(() => RobloxHandleEngine.CloseOrKillProcess(pid, hwnd, out err));
            if (ok)
                Log("WARN", string.Format("Closed {0} (PID {1}).", displayName, pid));
            else
                Log("ERR", "Failed to close " + displayName + ": " + err);

            await RefreshAsync(allowAutoActions: false);
        }

        private async Task KillSelectedAsync()
        {
            var selected = _instancesList.SelectedItem as RobloxInstanceInfo;
            if (selected == null) return;
            bool skipConfirm = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            await CloseOrKillInstanceAsync(selected.ProcessId, selected.WindowHandle, selected.Label, skipConfirm);
        }

        private async Task KillAllAsync()
        {
            if (_instances.Count == 0) return;

            var res = MessageBox.Show(
                string.Format("Close ALL {0} running Roblox account(s)?", _instances.Count),
                "Close All Roblox Accounts",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (res != MessageBoxResult.Yes) return;

            ReleaseDockedStage(restoreBounds: false);
            var targets = _instances.ToList();
            int killed = await Task.Run(() =>
            {
                int count = 0;
                foreach (var inst in targets)
                {
                    string err;
                    if (RobloxHandleEngine.CloseOrKillProcess(inst.ProcessId, inst.WindowHandle, out err))
                        count++;
                }
                return count;
            });

            Log("WARN", "Closed " + killed + " Roblox account(s).");
            await RefreshAsync(allowAutoActions: false);
        }

        private void LaunchNewRoblox(bool forceLowSpec = false)
        {
            if (_instances.Any(x => x.State == SingletonState.Locked))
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
                    foreach (var inst in _instances.Where(x => x.State == SingletonState.Locked).ToList())
                        _engine.UnlockInstance(inst.ProcessId, true, includeMutex);
                    Log("OK", "Unlocked running account(s) before launch.");
                }
            }

            bool hasMainRunning = _instances.Any(x => x.Role == InstanceRole.Main);
            bool autoAfkEnabled = _autoAfkToggle != null && _autoAfkToggle.IsChecked == true;
            bool lowSpecEnabled = _afkLowSpecLaunchToggle != null && _afkLowSpecLaunchToggle.IsChecked == true;
            bool applyLowSpec = forceLowSpec || (lowSpecEnabled && autoAfkEnabled && hasMainRunning);

            bool swappedXml = false;
            if (applyLowSpec)
            {
                string swapNote;
                swappedXml = RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(30, out swapNote);
                if (!swappedXml && !string.IsNullOrEmpty(swapNote))
                    Log("WARN", swapNote);
            }

            string msg;
            bool ok = RobloxHandleEngine.LaunchNewRobloxClient(out msg);
            if (swappedXml)
            {
                if (ok)
                {
                    RobloxGraphicsSettings.ScheduleRestoreAfterLaunch(6000);
                    Log("OK", "Launched AFK Roblox at Graphics 1 & 30 FPS (Main settings auto-restore in 6s).");
                }
                else
                {
                    RobloxGraphicsSettings.EndTemporaryLowSpecLaunch();
                    Log("ERR", msg);
                }
            }
            else
            {
                Log(ok ? "OK" : "ERR", msg);
            }
        }

        private async Task ReapplyAfkCpuCapToAllAsync(bool enable)
        {
            var afkPids = _instances.Where(x => x.Role == InstanceRole.AfkSaver).Select(x => x.ProcessId).ToList();
            if (afkPids.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (int pid in afkPids)
                    {
                        string e1, e2;
                        AfkOptimizer.SetCpuRateCap(pid, enable, 8, out e1);
                        AfkOptimizer.SetCoreAffinity(pid, enable, out e2);
                    }
                });
            }
            Log("INFO", enable
                ? "Hard CPU cap (8%) + Core Affinity enabled for AFK Saver accounts."
                : "Hard CPU cap + Core Affinity lifted for AFK Saver accounts.");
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
                _trayAntiAfkItem.Text = enabled ? ("Anti-AFK: ON (" + modeShort + ")") : "Anti-AFK: OFF";

            if (!enabled)
            {
                if (_antiAfkCountdownText != null) _antiAfkCountdownText.Text = "Paused";
                if (_statusAntiAfkSep != null) _statusAntiAfkSep.Visibility = Visibility.Collapsed;
                if (_statusAntiAfkText != null) _statusAntiAfkText.Visibility = Visibility.Collapsed;
                return;
            }

            TimeSpan remain = _nextAfkPulseUtc - DateTime.UtcNow;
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
            if (_closed || _antiAfkEnabledToggle == null || _antiAfkEnabledToggle.IsChecked != true)
                return;

            UpdateAntiAfkVisuals();
            if (_antiAfkPulsing) return;

            DateTime now = DateTime.UtcNow;
            bool dueAfk = now >= _nextAfkPulseUtc;
            bool includeMain = _antiAfkMainToggle != null && _antiAfkMainToggle.IsChecked == true;
            bool dueMain = includeMain && now >= _nextMainPulseUtc;
            if (!dueAfk && !dueMain) return;

            _antiAfkPulsing = true;
            try
            {
                var mode = _antiAfkMode;
                if (dueAfk)
                {
                    var afkTargets = _latestScan.Where(x => x.Role == InstanceRole.AfkSaver && x.WindowHandle != IntPtr.Zero).ToList();
                    if (afkTargets.Count > 0)
                    {
                        var res = await Task.Run(() => AntiAfkKeeper.ExecutePulse(afkTargets, mode, respectActiveUser: true, allowMainRole: false));
                        if (res.DeferredBecauseUserBusy)
                        {
                            _nextAfkPulseUtc = DateTime.UtcNow.AddSeconds(15);
                        }
                        else
                        {
                            _nextAfkPulseUtc = DateTime.UtcNow.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
                            if (res.PulsedCount > 0 || res.FocusFailedCount > 0)
                                Log(res.FocusFailedCount > 0 ? "WARN" : "OK", res.Summary);
                        }
                    }
                    else
                    {
                        _nextAfkPulseUtc = DateTime.UtcNow.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
                    }
                }

                if (dueMain && !_closed)
                {
                    var mainTargets = _latestScan.Where(x => x.Role == InstanceRole.Main && x.WindowHandle != IntPtr.Zero).ToList();
                    if (mainTargets.Count > 0)
                    {
                        var res = await Task.Run(() => AntiAfkKeeper.ExecutePulse(mainTargets, mode, respectActiveUser: true, allowMainRole: true));
                        if (res.DeferredBecauseUserBusy)
                        {
                            _nextMainPulseUtc = DateTime.UtcNow.AddSeconds(20);
                        }
                        else
                        {
                            _nextMainPulseUtc = DateTime.UtcNow.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
                            if (res.PulsedCount > 0)
                                Log("OK", "Main idle " + res.Summary);
                        }
                    }
                    else
                    {
                        _nextMainPulseUtc = DateTime.UtcNow.Add(AntiAfkKeeper.GetRandomizedNextDelay(_antiAfkIntervalMinutes));
                    }
                }
            }
            finally
            {
                _antiAfkPulsing = false;
                UpdateAntiAfkVisuals();
            }
        }

        private async Task RunManualAntiAfkPulseAsync()
        {
            if (_antiAfkPulsing) return;
            bool includeMain = _antiAfkMainToggle != null && _antiAfkMainToggle.IsChecked == true;
            var targets = _latestScan
                .Where(x => x.WindowHandle != IntPtr.Zero && (includeMain || x.Role == InstanceRole.AfkSaver))
                .ToList();
            if (targets.Count == 0)
                targets = _latestScan.Where(x => x.WindowHandle != IntPtr.Zero).ToList();

            if (targets.Count == 0)
            {
                Log("WARN", "No open Roblox windows found to pulse.");
                return;
            }

            _antiAfkPulsing = true;
            try
            {
                var mode = _antiAfkMode;
                var res = await Task.Run(() => AntiAfkKeeper.ExecutePulse(targets, mode, respectActiveUser: false, allowMainRole: true));
                Log(res.FocusFailedCount > 0 ? "WARN" : "OK", "Test pulse: " + res.Summary);
                if (_antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true)
                    ScheduleNextAntiAfkPulses();
            }
            finally
            {
                _antiAfkPulsing = false;
                UpdateAntiAfkVisuals();
            }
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

        private string PromptRenameDialog(string currentLabel, string currentWindowTitle)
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
                Icon = CreateAppIcon(),
                Text = "RoMulti",
                Visible = true
            };

            var menu = new Forms.ContextMenuStrip { Font = new Font(AppFontName, 9.5f) };
            menu.Items.Add("Open RoMulti", null, (s, e) => Dispatcher.Invoke(RestoreFromTray));

            bool autoUnlockOn = _autoUnlockToggle != null && _autoUnlockToggle.IsChecked == true;
            _trayAutoUnlockItem = new Forms.ToolStripMenuItem(autoUnlockOn ? "Auto-Unlock: ON" : "Auto-Unlock: OFF");
            _trayAutoUnlockItem.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                _autoUnlockToggle.IsChecked = !(_autoUnlockToggle.IsChecked == true);
            });
            menu.Items.Add(_trayAutoUnlockItem);

            bool antiAfkOn = _antiAfkEnabledToggle != null && _antiAfkEnabledToggle.IsChecked == true;
            _trayAntiAfkItem = new Forms.ToolStripMenuItem(antiAfkOn ? "Anti-AFK: ON" : "Anti-AFK: OFF");
            _trayAntiAfkItem.Click += (s, e) => Dispatcher.Invoke(() =>
            {
                _antiAfkEnabledToggle.IsChecked = !(_antiAfkEnabledToggle.IsChecked == true);
            });
            menu.Items.Add(_trayAntiAfkItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Launch AFK (Graphics 1 · 30 FPS)", null, (s, e) => Dispatcher.Invoke(() => LaunchNewRoblox(forceLowSpec: true)));
            menu.Items.Add("Unlock All Now", null, (s, e) => Dispatcher.Invoke(async () => await UnlockAllAsync()));
            menu.Items.Add("Trim AFK RAM Now", null, (s, e) => Dispatcher.Invoke(async () => await TrimAllAfkRamAsync(isManual: true)));
            menu.Items.Add("Tile Roblox Windows", null, (s, e) => Dispatcher.Invoke(() => TileAllWindows(TileLayout.AutoGrid)));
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

            _closed = true;
            PersistInstanceSession();
            RobloxGraphicsSettings.RestoreIfPendingOnExit();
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
                if (menu != null)
                {
                    var menuFont = menu.Font;
                    menu.Dispose();
                    menuFont.Dispose();
                }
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

            btn.Template = template;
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

        private GridViewColumn CreateRoleColumn(string header, double width)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            border.SetValue(Border.PaddingProperty, new Thickness(8, 2, 8, 2));
            border.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var roleForeground = new CellBrushConverter(value => Equals(value, InstanceRole.AfkSaver) ? TealAccent : AccentBlue);
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Role")
            {
                Converter = new CellBrushConverter(value => Equals(value, InstanceRole.AfkSaver) ? TealBg : AccentBlueBg)
            });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("Role") { Converter = roleForeground });

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("RoleDisplay"));
            tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Role") { Converter = roleForeground });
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

        private GridViewColumn CreateStatusColumn(string header, double width)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            border.SetValue(Border.PaddingProperty, new Thickness(8, 2, 8, 2));
            border.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var statusForeground = new CellBrushConverter(value => GetSingletonBrush(value, foreground: true));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("State")
            {
                Converter = new CellBrushConverter(value => GetSingletonBrush(value, foreground: false))
            });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("State") { Converter = statusForeground });

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("StateDisplay"));
            tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("State") { Converter = statusForeground });
            tb.SetValue(TextBlock.FontSizeProperty, 11.0);
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

            border.AppendChild(tb);
            tpl.VisualTree = border;
            col.CellTemplate = tpl;
            return col;
        }

        private GridViewColumn CreateHandleRoleColumn(string header, double width)
        {
            var col = new GridViewColumn { Header = header, Width = width };
            var tpl = new DataTemplate();

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(Border.PaddingProperty, new Thickness(7, 2, 7, 2));
            border.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("RoleTag")
            {
                Converter = new CellBrushConverter(value => GetHandleRoleBrush(value as string, foreground: false))
            });

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("RoleTag"));
            tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("RoleTag")
            {
                Converter = new CellBrushConverter(value => GetHandleRoleBrush(value as string, foreground: true))
            });
            tb.SetValue(TextBlock.FontSizeProperty, 11.0);
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

            border.AppendChild(tb);
            tpl.VisualTree = border;
            col.CellTemplate = tpl;
            return col;
        }

        private static ImageSource CreateWindowIconSource()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                using (var exeIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                {
                    if (exeIcon != null)
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(
                            exeIcon.Handle,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                }
            }
            catch { }

            using (var icon = CreateAppIcon())
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
        }

        private static Icon CreateAppIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new System.Drawing.Rectangle(0, 0, 32, 32),
                    System.Drawing.Color.FromArgb(59, 130, 246),
                    System.Drawing.Color.FromArgb(29, 78, 216),
                    45f))
                using (var path = CreateRoundedRectPath(2, 2, 28, 28, 7))
                {
                    g.FillPath(bg, path);
                }
                using (var font = new Font("Segoe UI", 12f, System.Drawing.FontStyle.Bold))
                using (var fg = new SolidBrush(System.Drawing.Color.White))
                {
                    var sf = new StringFormat
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center
                    };
                    g.DrawString("R+", font, fg, new RectangleF(1, 2, 30, 29), sf);
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var icon = System.Drawing.Icon.FromHandle(hIcon))
                        return (Icon)icon.Clone();
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        private static GraphicsPath CreateRoundedRectPath(int x, int y, int w, int h, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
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
