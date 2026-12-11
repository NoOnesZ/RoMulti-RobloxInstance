using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoMulti
{
    public sealed partial class MainWindow
    {
        private static readonly Geometry MutedSpeakerGeometry = CreateFrozenGeometry(
            "M 2,6 L 5,6 L 9,2.5 L 9,13.5 L 5,10 L 2,10 Z M 11.5,5.5 L 15,10.5 M 15,5.5 L 11.5,10.5");
        private static readonly Geometry UnmutedSpeakerGeometry = CreateFrozenGeometry(
            "M 2,6 L 5,6 L 9,2.5 L 9,13.5 L 5,10 L 2,10 Z M 11.5,5.5 C 13,6.8 13,9.2 11.5,10.5 M 13.5,3.5 C 16,6 16,10 13.5,12.5");

        private static Geometry CreateFrozenGeometry(string pathData)
        {
            var g = Geometry.Parse(pathData);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        private const string AfkWindowSizeSetting = "AfkWindowSize";
        private AfkWindowSize _afkWindowSize = ReadAfkWindowSize();
        private string _mainRestoreMode = NormalizeMainRestoreMode(ReadStringSetting("MainWindowRestoreMode", "Normal"));
        private bool _dwmPausedForGaming;
        private readonly Dictionary<IntPtr, int> _sizedAfkWindows = new Dictionary<IntPtr, int>();
        private readonly Dictionary<IntPtr, DateTime> _resizeRetryAfter = new Dictionary<IntPtr, DateTime>();
        private readonly Dictionary<IntPtr, SavedWindowState> _preAfkWindowStates = new Dictionary<IntPtr, SavedWindowState>();
        private readonly HashSet<IntPtr> _autoMinimizedAfkWindows = new HashSet<IntPtr>();
        private readonly Dictionary<IntPtr, SavedWindowState> _savedWindowStates = new Dictionary<IntPtr, SavedWindowState>();
        private readonly Dictionary<IntPtr, WindowTile> _tiles = new Dictionary<IntPtr, WindowTile>();
        private List<RobloxInstanceInfo> _latestScan = new List<RobloxInstanceInfo>();

        // Sidebar controls
        private Border _windowsOverviewRoot;
        private ScrollViewer _sidebarScroll;
        private StackPanel _windowListPanel;
        private TextBlock _sidebarCountText;
        private TextBlock _emptyWindowGrid;
        private TextBlock _windowGridStatus;

        // Live Stage controls
        private Border _stageHost;
        private Border _stageStatePill;
        private TextBlock _stageStateText;
        private TextBlock _stageTitleText;
        private StackPanel _stageActionsPanel;
        private Button _stageControlBtn;
        private Button _stageRoleBtn;
        private Button _stageRenameBtn;
        private Button _stagePopOutBtn;
        private Button _stageReleaseBtn;
        private Button _stageCloseBtn;
        private StackPanel _stageEmptyOverlay;
        private TextBlock _stageEmptySub;
        private Button _stageEmptyLaunchBtn;
        private TextBlock _stageHintText;

        // Live Stage & DWM state
        private IntPtr _dockedHwnd;
        private int _dockedPid;
        private IntPtr _stageThumbnail;
        private ThumbnailPlacement _stageThumbnailPlacement;
        private NativeMethods.RECT _lastDockedRect;
        private DateTime _lastStageSyncUtc = DateTime.MinValue;
        private bool _thumbnailRefreshQueued;
        private DispatcherTimer _stageWatchTimer;

        private sealed class SavedWindowState
        {
            public NativeMethods.RECT Bounds;
            public bool WasMaximized;
        }

        private sealed class WindowTile
        {
            public IntPtr Handle;
            public int ProcessId;
            public string Label;
            public InstanceRole Role;
            public bool IsMinimized;
            public bool IsCloaked;
            public bool IsAudioMuted;
            public bool IsDisconnected;
            public string DisconnectReason;
            public Border Card;
            public TextBlock NameText;
            public Border RoleBadge;
            public TextBlock RoleBadgeText;
            public Border ThumbHost;
            public TextBlock ThumbPlaceholder;
            public TextBlock MetaText;
            public Button MuteButton;
            public System.Windows.Shapes.Path MuteIcon;
            public Button PopOutButton;
            public Button CloseButton;
            public IntPtr Thumbnail;
            public ThumbnailPlacement LastPlacement;
        }

        private static AfkWindowSize ReadAfkWindowSize()
        {
            var name = ReadStringSetting(AfkWindowSizeSetting, null);
            return AfkWindowSize.Options.FirstOrDefault(size => size.Name == name) ?? AfkWindowSize.Options[0];
        }

        private UIElement BuildAfkSizeSegmentPicker()
        {
            var outer = new StackPanel();
            var pill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(3)
            };

            var grid = new Grid();
            for (int i = 0; i < AfkWindowSize.Options.Length; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var detailText = new TextBlock
            {
                Text = _afkWindowSize.ToString(),
                FontSize = 11,
                Foreground = TextSecondary,
                Margin = new Thickness(2, 4, 2, 0)
            };

            for (int i = 0; i < AfkWindowSize.Options.Length; i++)
            {
                var capturedSize = AfkWindowSize.Options[i];
                var btn = CreateSegmentOption(capturedSize.Name, "AfkWindowSizeGroup", capturedSize == _afkWindowSize);
                btn.MinWidth = 0;
                btn.MinHeight = 26;
                btn.FontSize = 12;
                btn.Padding = new Thickness(6, 3, 6, 3);
                btn.Margin = i > 0 ? new Thickness(3, 0, 0, 0) : new Thickness(0);
                AutomationProperties.SetName(btn, "AFK window size " + capturedSize.Name);
                btn.Checked += (s, e) =>
                {
                    if (capturedSize == _afkWindowSize) return;
                    _afkWindowSize = capturedSize;
                    _sizedAfkWindows.Clear();
                    _resizeRetryAfter.Clear();
                    detailText.Text = capturedSize.ToString();
                    if (_statusAfkSizeText != null) _statusAfkSizeText.Text = "AFK Size: " + capturedSize.Name;
                    SaveStringSetting(AfkWindowSizeSetting, _afkWindowSize.Name);
                    AwaitUi(RefreshAsync(allowAutoActions: false));
                };
                Grid.SetColumn(btn, i);
                grid.Children.Add(btn);
            }

            pill.Child = grid;
            outer.Children.Add(pill);
            outer.Children.Add(detailText);
            return outer;
        }

        private async Task ApplyAfkWindowSizesAsync(List<RobloxInstanceInfo> scanned)
        {
            var activeWindows = new HashSet<IntPtr>(scanned.SelectMany(inst => inst.Windows.Select(window => window.Handle)));
            foreach (var closedWindow in _sizedAfkWindows.Keys.Where(hwnd => !activeWindows.Contains(hwnd)).ToList())
                _sizedAfkWindows.Remove(closedWindow);
            foreach (var closedWindow in _preAfkWindowStates.Keys.Where(hwnd => !activeWindows.Contains(hwnd)).ToList())
                _preAfkWindowStates.Remove(closedWindow);
            _autoMinimizedAfkWindows.RemoveWhere(hwnd => !activeWindows.Contains(hwnd));
            foreach (var hwnd in _resizeRetryAfter.Keys.Where(hwnd => !activeWindows.Contains(hwnd)).ToList())
                _resizeRetryAfter.Remove(hwnd);

            bool autoMin = _afkAutoMinimizeToggle != null && _afkAutoMinimizeToggle.IsChecked == true;
            bool autoResize = _afkAutoResizeToggle != null && _afkAutoResizeToggle.IsChecked == true;
            IntPtr fg = NativeMethods.GetForegroundWindow();

            var size = _afkWindowSize;
            foreach (var inst in scanned.Where(x => x.Role == InstanceRole.AfkSaver))
            {
                foreach (var window in inst.Windows)
                {
                    if (_closed || size != _afkWindowSize) return;
                    // Do not fight the Live Stage while the user is actively controlling this window.
                    if (window.Handle == _dockedHwnd) continue;

                    // Capture normal pre-AFK bounds once before shrinking or minimizing so Set Main restores cleanly.
                    CapturePreAfkWindowStateIfNormal(window.Handle, inst.ProcessId);

                    if (autoMin && window.Handle != fg && !window.IsMinimized &&
                        !_autoMinimizedAfkWindows.Contains(window.Handle))
                    {
                        bool minimized = await Task.Run(() => AfkOptimizer.MinimizeWindowNoActivate(inst.ProcessId, window.Handle));
                        if (_closed || size != _afkWindowSize) return;
                        if (minimized)
                        {
                            _autoMinimizedAfkWindows.Add(window.Handle);
                            window.IsMinimized = true;
                            continue;
                        }
                    }

                    if (!autoResize || window.IsMinimized || window.IsMaximized ||
                        window.Handle == NativeMethods.GetForegroundWindow()) continue;
                    DateTime nextRetry;
                    if (_resizeRetryAfter.TryGetValue(window.Handle, out nextRetry) && DateTime.UtcNow < nextRetry)
                        continue;
                    int ownerPid;
                    if (_sizedAfkWindows.TryGetValue(window.Handle, out ownerPid) && ownerPid == inst.ProcessId)
                        continue;

                    bool resized = window.Width == size.Width && window.Height == size.Height;
                    if (!resized)
                    {
                        resized = await Task.Run(() => AfkOptimizer.ResizeCompactNoActivate(
                            inst.ProcessId, window.Handle, size.Width, size.Height));
                    }
                    if (_closed || size != _afkWindowSize) return;
                    if (window.Handle == _dockedHwnd) continue;
                    if (!IsWindowOwnedBy(window.Handle, inst.ProcessId) ||
                        NativeMethods.IsIconic(window.Handle) || NativeMethods.IsZoomed(window.Handle))
                        continue;

                    NativeMethods.RECT actual;
                    if (resized && NativeMethods.GetWindowRect(window.Handle, out actual))
                    {
                        _sizedAfkWindows[window.Handle] = inst.ProcessId;
                        _resizeRetryAfter.Remove(window.Handle);
                        window.Width = actual.Right - actual.Left;
                        window.Height = actual.Bottom - actual.Top;
                        Log("OK", string.Format("{0} window: requested {1} × {2}, applied {3}.",
                            inst.Label, size.Width, size.Height, window.DisplaySize));
                    }
                    else
                    {
                        _resizeRetryAfter[window.Handle] = DateTime.UtcNow.AddSeconds(30);
                        Log("WARN", "Windows did not resize the AFK window for " + inst.Label + ".");
                    }
                }
            }
        }

        private Border BuildWindowOverview()
        {
            var split = new Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(268) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // --- LEFT SIDEBAR: LIVE WINDOW CARDS ---
            var sidebarRoot = new DockPanel();

            var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headerLeft.Children.Add(new TextBlock
            {
                Text = "Open Windows",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            var countPill = new Border
            {
                Background = AccentBlueBg,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _sidebarCountText = new TextBlock
            {
                Text = "0",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentBlue
            };
            countPill.Child = _sidebarCountText;
            headerLeft.Children.Add(countPill);

            var restoreAllBtn = CreateCompactButton("Wake All", BgElevated, TextSecondary, BorderSubtle);
            restoreAllBtn.Padding = new Thickness(9, 3, 9, 3);
            restoreAllBtn.FontSize = 11.5;
            restoreAllBtn.ToolTip = "Restore minimized Roblox windows behind RoMulti so all live previews stay active";
            restoreAllBtn.Click += (s, e) => RestoreAllMinimizedBehindHost();

            var sidebarHeader = MakeHeaderGrid(headerLeft, restoreAllBtn, new Thickness(2, 0, 2, 10));
            DockPanel.SetDock(sidebarHeader, Dock.Top);
            sidebarRoot.Children.Add(sidebarHeader);

            _windowGridStatus = new TextBlock
            {
                Foreground = StatusAmber,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 0, 2, 8),
                Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(_windowGridStatus, Dock.Top);
            sidebarRoot.Children.Add(_windowGridStatus);

            var mainRestoreFooter = BuildMainRestoreModeBar();
            DockPanel.SetDock(mainRestoreFooter, Dock.Bottom);
            sidebarRoot.Children.Add(mainRestoreFooter);

            var listHost = new Grid();
            _windowListPanel = new StackPanel { Orientation = Orientation.Vertical };
            _sidebarScroll = new ScrollViewer
            {
                Content = _windowListPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _sidebarScroll.ScrollChanged += (s, e) => QueueThumbnailPositionRefresh();
            _sidebarScroll.SizeChanged += (s, e) => QueueThumbnailPositionRefresh();
            _windowListPanel.SizeChanged += (s, e) => QueueThumbnailPositionRefresh();
            listHost.Children.Add(_sidebarScroll);

            _emptyWindowGrid = new TextBlock
            {
                Text = "No game windows yet\nOpen Roblox to see live cards here.",
                FontSize = 12.5,
                Foreground = TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14),
                IsHitTestVisible = false
            };
            listHost.Children.Add(_emptyWindowGrid);
            sidebarRoot.Children.Add(listHost);

            var sidebarCard = CreateSurfaceCard(sidebarRoot, new Thickness(12), new Thickness(0));
            Grid.SetColumn(sidebarCard, 0);
            split.Children.Add(sidebarCard);

            // --- RIGHT PANEL: LIVE INTERACTIVE STAGE ---
            var stageGrid = new Grid();
            stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            stageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Stage Toolbar
            var stageInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _stageStateText = new TextBlock
            {
                Text = "STAGE READY",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextSecondary
            };
            _stageStatePill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 10, 0),
                Background = BgElevated,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _stageStateText
            };
            stageInfo.Children.Add(_stageStatePill);

            _stageTitleText = new TextBlock
            {
                Text = "Live Window Stage",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            stageInfo.Children.Add(_stageTitleText);

            _stageActionsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _stageControlBtn = CreateCompactButton("Control", ActionBlue, System.Windows.Media.Brushes.White, ActionBlue);
            _stageControlBtn.FontWeight = FontWeights.SemiBold;
            _stageControlBtn.Margin = new Thickness(0, 0, 6, 0);
            _stageControlBtn.ToolTip = "Focus this docked Roblox window so keyboard (WASD) and mouse control it live";
            _stageControlBtn.Click += (s, e) => FocusDockedStage();
            _stageActionsPanel.Children.Add(_stageControlBtn);

            _stageRoleBtn = CreateCompactButton("Set AFK", TealBg, TealAccent, TealAccent);
            _stageRoleBtn.Margin = new Thickness(0, 0, 6, 0);
            _stageRoleBtn.ToolTip = "Toggle between Main and AFK Saver for the active account";
            _stageRoleBtn.Click += (s, e) =>
            {
                if (_dockedPid > 0) AwaitUi(ToggleRoleForPidAsync(_dockedPid));
            };
            _stageActionsPanel.Children.Add(_stageRoleBtn);

            _stageRenameBtn = CreateCompactButton("Rename", BgElevated, TextPrimary, BorderSubtle);
            _stageRenameBtn.Margin = new Thickness(0, 0, 6, 0);
            _stageRenameBtn.ToolTip = "Rename this Roblox account";
            _stageRenameBtn.Click += (s, e) =>
            {
                if (_dockedPid > 0) RenameInstanceByPid(_dockedPid);
            };
            _stageActionsPanel.Children.Add(_stageRenameBtn);

            _stagePopOutBtn = CreateCompactButton("Pop Out", BgElevated, TextPrimary, BorderSubtle);
            _stagePopOutBtn.Margin = new Thickness(0, 0, 6, 0);
            _stagePopOutBtn.ToolTip = "Undock and jump to this Roblox window on your desktop";
            _stagePopOutBtn.Click += (s, e) => PopOutDockedStage();
            _stageActionsPanel.Children.Add(_stagePopOutBtn);

            _stageReleaseBtn = CreateCompactButton("Release", StatusAmberBg, StatusAmber, StatusAmber);
            _stageReleaseBtn.Margin = new Thickness(0, 0, 6, 0);
            _stageReleaseBtn.ToolTip = "Undock and restore this Roblox window to its original desktop position (Esc)";
            _stageReleaseBtn.Click += (s, e) => ReleaseDockedStage(restoreBounds: true);
            _stageActionsPanel.Children.Add(_stageReleaseBtn);

            _stageCloseBtn = CreateCompactButton("Close", StatusRedBg, StatusRed, StatusRed);
            _stageCloseBtn.ToolTip = "Close / kill this Roblox instance (hold Shift to skip confirmation)";
            _stageCloseBtn.Click += (s, e) =>
            {
                if (_dockedPid <= 0) return;
                bool skipConfirm = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                string label = _tiles.ContainsKey(_dockedHwnd) ? _tiles[_dockedHwnd].Label : ("PID " + _dockedPid);
                AwaitUi(CloseOrKillInstanceAsync(_dockedPid, _dockedHwnd, label, skipConfirm));
            };
            _stageActionsPanel.Children.Add(_stageCloseBtn);

            var stageTop = MakeHeaderGrid(stageInfo, _stageActionsPanel, new Thickness(2, 0, 2, 10));
            Grid.SetRow(stageTop, 0);
            stageGrid.Children.Add(stageTop);

            // Stage Viewport Host
            var stageInner = new Grid();
            _stageEmptyOverlay = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 420
            };

            // Crisp vector stage icon badge
            var heroIcon = new Border
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(15),
                Background = AccentBlueBg,
                BorderBrush = AccentBlue,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14),
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 4,6 C 4,4.9 4.9,4 6,4 L 22,4 C 23.1,4 24,4.9 24,6 L 24,18 C 24,19.1 23.1,20 22,20 L 6,20 C 4.9,20 4,19.1 4,18 Z M 4,9 L 24,9 M 12,12 L 17,14.5 L 12,17 Z"),
                    Stroke = AccentBlue,
                    StrokeThickness = 1.6,
                    StrokeLineJoin = PenLineJoin.Round,
                    Fill = Brushes.Transparent,
                    Width = 28,
                    Height = 24,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            _stageEmptyOverlay.Children.Add(heroIcon);

            _stageEmptyOverlay.Children.Add(new TextBlock
            {
                Text = "Live Window Stage",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            _stageEmptySub = new TextBlock
            {
                Text = "Select any open Roblox window on the left to bring it right here and play with full keyboard & mouse control while watching your other accounts.",
                FontSize = 13,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 8, 0, 16)
            };
            _stageEmptyOverlay.Children.Add(_stageEmptySub);

            _stageEmptyLaunchBtn = CreateActionButton("+ Launch Roblox", ActionBlue, Brushes.White, ActionBlue);
            _stageEmptyLaunchBtn.HorizontalAlignment = HorizontalAlignment.Center;
            _stageEmptyLaunchBtn.Padding = new Thickness(18, 8, 18, 8);
            _stageEmptyLaunchBtn.Click += (s, e) =>
            {
                e.Handled = true;
                LaunchNewRoblox();
            };
            _stageEmptyOverlay.Children.Add(_stageEmptyLaunchBtn);

            stageInner.Children.Add(_stageEmptyOverlay);

            _stageHintText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = StatusAmber,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            stageInner.Children.Add(_stageHintText);

            _stageHost = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Cursor = Cursors.Hand,
                Child = stageInner
            };
            _stageHost.SizeChanged += (s, e) =>
            {
                if (_dockedHwnd != IntPtr.Zero && IsWindowsTabActive)
                    SyncDockedWindowToStage(activate: false, asyncMove: true);
                QueueThumbnailPositionRefresh();
            };
            _stageHost.MouseLeftButtonDown += (s, e) =>
            {
                if (_dockedHwnd != IntPtr.Zero)
                {
                    FocusDockedStage();
                }
                else
                {
                    var firstTile = _tiles.Values.FirstOrDefault();
                    if (firstTile != null) SelectAndDockWindow(firstTile.Handle);
                }
            };
            Grid.SetRow(_stageHost, 1);
            stageGrid.Children.Add(_stageHost);

            var stageCard = CreateSurfaceCard(stageGrid, new Thickness(12), new Thickness(0));
            Grid.SetColumn(stageCard, 2);
            split.Children.Add(stageCard);

            _windowsOverviewRoot = new Border
            {
                Background = Brushes.Transparent,
                Child = split
            };
            _windowsOverviewRoot.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && _dockedHwnd != IntPtr.Zero)
                {
                    e.Handled = true;
                    ReleaseDockedStage(restoreBounds: true);
                }
            };

            _stageWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _stageWatchTimer.Tick += (s, e) => PollDockedStageState();

            UpdatePopOutButtonTooltip();
            UpdateStageToolbarState();
            return _windowsOverviewRoot;
        }

        private bool IsWindowsTabActive
        {
            get
            {
                return !_closed &&
                       IsDashboardVisible &&
                       _windowsOverviewRoot != null &&
                       _windowsOverviewRoot.Visibility == Visibility.Visible;
            }
        }

        private void UpdateWindowGrid(List<RobloxInstanceInfo> scanned)
        {
            var active = new HashSet<IntPtr>();

            foreach (var instance in scanned)
            {
                int windowIndex = 0;
                foreach (var window in instance.Windows.OrderBy(w => w.Handle.ToInt64()))
                {
                    windowIndex++;
                    active.Add(window.Handle);

                    WindowTile tile;
                    if (!_tiles.TryGetValue(window.Handle, out tile))
                    {
                        tile = CreateWindowTile(window.Handle);
                        _tiles.Add(window.Handle, tile);
                        _windowListPanel.Children.Add(tile.Card);
                    }

                    tile.ProcessId = instance.ProcessId;
                    tile.Role = instance.Role;
                    tile.IsMinimized = window.IsMinimized;
                    tile.IsCloaked = window.IsCloaked;
                    tile.IsAudioMuted = instance.IsAudioMuted;
                    tile.IsDisconnected = instance.IsDisconnected;
                    tile.DisconnectReason = instance.DisconnectReason;
                    tile.Label = instance.Windows.Count == 1
                        ? instance.Label
                        : instance.Label + " · #" + windowIndex;

                    tile.NameText.Text = tile.Label;
                    tile.MetaText.Text = string.Format("{0} · {1} · {2:0}%", window.DisplaySize, instance.MemoryDisplay, instance.CpuPercent);

                    UpdateTileVisualState(tile);
                    EnsureTileThumbnail(tile);
                }
            }

            foreach (var closedHwnd in _tiles.Keys.Where(hwnd => !active.Contains(hwnd)).ToList())
            {
                var deadTile = _tiles[closedHwnd];
                UnregisterTileThumbnail(deadTile);
                _windowListPanel.Children.Remove(deadTile.Card);
                _tiles.Remove(closedHwnd);
                _savedWindowStates.Remove(closedHwnd);
                if (_dockedHwnd == closedHwnd)
                    ReleaseDockedStage(restoreBounds: false);
            }

            _sidebarCountText.Text = active.Count.ToString();
            _emptyWindowGrid.Visibility = active.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (active.Count == 0) _windowGridStatus.Visibility = Visibility.Collapsed;

            UpdateStageToolbarState();
            QueueThumbnailPositionRefresh();
        }

        private WindowTile CreateWindowTile(IntPtr hwnd)
        {
            var tile = new WindowTile { Handle = hwnd };
            var stack = new StackPanel();

            // Header row: Name + Role/Live badge
            var head = new Grid { Margin = new Thickness(2, 0, 2, 6) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            tile.NameText = new TextBlock
            {
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tile.NameText, 0);
            head.Children.Add(tile.NameText);

            tile.RoleBadgeText = new TextBlock
            {
                FontSize = 9.5,
                FontWeight = FontWeights.Bold
            };
            tile.RoleBadge = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = tile.RoleBadgeText
            };
            Grid.SetColumn(tile.RoleBadge, 1);
            head.Children.Add(tile.RoleBadge);
            stack.Children.Add(head);

            // Live DWM Thumbnail area (no overlapping WPF chrome over live video!)
            tile.ThumbPlaceholder = new TextBlock
            {
                Text = "Live preview",
                FontSize = 11,
                Foreground = TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8),
                IsHitTestVisible = false
            };
            tile.ThumbHost = new Border
            {
                Height = 116,
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = tile.ThumbPlaceholder
            };
            stack.Children.Add(tile.ThumbHost);

            // Footer row: Size/RAM + quick Pop-out button
            var foot = new Grid { Margin = new Thickness(2, 6, 2, 0) };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            tile.MetaText = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tile.MetaText, 0);
            foot.Children.Add(tile.MetaText);

            var cardActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            tile.MuteIcon = new System.Windows.Shapes.Path
            {
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent
            };
            tile.MuteButton = CreateCompactButton("", BgCanvas, TextSecondary, BorderSubtle);
            tile.MuteButton.Content = tile.MuteIcon;
            tile.MuteButton.Padding = new Thickness(5, 2, 5, 2);
            tile.MuteButton.Margin = new Thickness(0, 0, 4, 0);
            tile.MuteButton.Click += (s, e) =>
            {
                e.Handled = true;
                AwaitUi(ToggleAudioMuteForPidAsync(tile.ProcessId, tile.Label));
            };
            cardActions.Children.Add(tile.MuteButton);

            tile.PopOutButton = CreateCompactButton("↗", BgCanvas, TextSecondary, BorderSubtle);
            tile.PopOutButton.Padding = new Thickness(6, 1, 6, 1);
            tile.PopOutButton.Margin = new Thickness(0, 0, 4, 0);
            tile.PopOutButton.FontSize = 11;
            tile.PopOutButton.ToolTip = "Jump to this Roblox window on desktop without docking";
            tile.PopOutButton.Click += (s, e) =>
            {
                e.Handled = true;
                JumpToWindowOnDesktop(tile);
            };
            cardActions.Children.Add(tile.PopOutButton);

            tile.CloseButton = CreateCompactButton("✕", StatusRedBg, StatusRed, StatusRed);
            tile.CloseButton.Padding = new Thickness(6, 1, 6, 1);
            tile.CloseButton.FontSize = 10.5;
            tile.CloseButton.FontWeight = FontWeights.SemiBold;
            tile.CloseButton.ToolTip = "Close / kill this Roblox instance (hold Shift to skip confirmation)";
            tile.CloseButton.Click += (s, e) =>
            {
                e.Handled = true;
                bool skipConfirm = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                AwaitUi(CloseOrKillInstanceAsync(tile.ProcessId, tile.Handle, tile.Label, skipConfirm));
            };
            cardActions.Children.Add(tile.CloseButton);

            Grid.SetColumn(cardActions, 1);
            foot.Children.Add(cardActions);
            stack.Children.Add(foot);

            tile.Card = new Border
            {
                Margin = new Thickness(0, 0, 2, 8),
                Padding = new Thickness(7),
                CornerRadius = new CornerRadius(9),
                Background = BgElevated,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = "Click to dock & control this Roblox window live in the stage",
                Child = stack
            };
            tile.Card.MouseLeftButtonUp += (s, e) => SelectAndDockWindow(tile.Handle);
            return tile;
        }

        private void UpdateTileVisualState(WindowTile tile)
        {
            bool isSelected = tile.Handle == _dockedHwnd;
            bool isControlling = isSelected && NativeMethods.GetForegroundWindow() == tile.Handle;

            tile.Card.Background = isSelected ? AccentBlueBg : BgElevated;
            tile.Card.BorderBrush = tile.IsDisconnected && !isControlling
                ? StatusRed
                : isControlling ? StatusGreen : (isSelected ? AccentBlue : BorderSubtle);
            tile.Card.BorderThickness = (isSelected || tile.IsDisconnected) ? new Thickness(1.5) : new Thickness(1);
            tile.Card.ToolTip = tile.IsDisconnected && !string.IsNullOrEmpty(tile.DisconnectReason)
                ? ("Disconnected: " + tile.DisconnectReason + " — Click to dock & check")
                : "Click to dock & control this Roblox window live in the stage";

            if (tile.MuteButton != null && tile.MuteIcon != null)
            {
                tile.MuteIcon.Data = tile.IsAudioMuted ? MutedSpeakerGeometry : UnmutedSpeakerGeometry;
                tile.MuteIcon.Stroke = tile.IsAudioMuted ? StatusAmber : StatusGreen;
                tile.MuteButton.BorderBrush = tile.IsAudioMuted ? StatusAmber : BorderSubtle;
                tile.MuteButton.Background = tile.IsAudioMuted ? StatusAmberBg : BgCanvas;
                tile.MuteButton.ToolTip = tile.IsAudioMuted ? "Audio Muted — Click to Unmute" : "Audio ON — Click to Mute";
            }

            if (tile.IsDisconnected && !isControlling)
            {
                tile.RoleBadgeText.Text = "DC";
                tile.RoleBadgeText.Foreground = StatusRed;
                tile.RoleBadge.Background = StatusRedBg;
                tile.RoleBadge.BorderBrush = StatusRed;
            }
            else if (isControlling)
            {
                tile.RoleBadgeText.Text = "LIVE";
                tile.RoleBadgeText.Foreground = StatusGreen;
                tile.RoleBadge.Background = StatusGreenBg;
                tile.RoleBadge.BorderBrush = StatusGreen;
            }
            else if (isSelected)
            {
                tile.RoleBadgeText.Text = "DOCKED";
                tile.RoleBadgeText.Foreground = AccentBlue;
                tile.RoleBadge.Background = AccentBlueBg;
                tile.RoleBadge.BorderBrush = AccentBlue;
            }
            else if (tile.Role == InstanceRole.AfkSaver)
            {
                tile.RoleBadgeText.Text = "AFK";
                tile.RoleBadgeText.Foreground = TealAccent;
                tile.RoleBadge.Background = TealBg;
                tile.RoleBadge.BorderBrush = TealAccent;
            }
            else
            {
                tile.RoleBadgeText.Text = "MAIN";
                tile.RoleBadgeText.Foreground = AccentBlue;
                tile.RoleBadge.Background = AccentBlueBg;
                tile.RoleBadge.BorderBrush = AccentBlue;
            }

            if (tile.IsMinimized)
            {
                tile.ThumbPlaceholder.Text = "Minimized\nClick to restore & control";
                tile.ThumbPlaceholder.Visibility = Visibility.Visible;
            }
            else if (tile.IsCloaked)
            {
                tile.ThumbPlaceholder.Text = "On another desktop\nClick to focus";
                tile.ThumbPlaceholder.Visibility = Visibility.Visible;
            }
            else if (_dwmPausedForGaming)
            {
                tile.ThumbPlaceholder.Text = "Preview paused\n(Performance Mode)";
                tile.ThumbPlaceholder.Visibility = Visibility.Visible;
            }
            else
            {
                if (tile.Thumbnail == IntPtr.Zero)
                    tile.ThumbPlaceholder.Text = "Loading preview...";
                tile.ThumbPlaceholder.Visibility = tile.Thumbnail != IntPtr.Zero ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private void SelectAndDockWindow(IntPtr hwnd)
        {
            WindowTile tile;
            if (!_tiles.TryGetValue(hwnd, out tile)) return;

            if (!IsWindowOwnedBy(hwnd, tile.ProcessId) || !NativeMethods.IsWindow(hwnd))
            {
                _windowGridStatus.Text = "This Roblox window is no longer available.";
                _windowGridStatus.Visibility = Visibility.Visible;
                return;
            }

            _windowGridStatus.Visibility = Visibility.Collapsed;

            // Clicking the already-docked tile simply re-focuses it for immediate control.
            if (_dockedHwnd == hwnd)
            {
                FocusDockedStage();
                return;
            }

            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;
            if (_dockedHwnd != IntPtr.Zero)
            {
                IntPtr previous = _dockedHwnd;
                ReleaseDockedStage(restoreBounds: true);
                // Keep the previous window unminimized behind RoMulti so its live thumbnail keeps running!
                if (NativeMethods.IsWindow(previous) && !NativeMethods.IsIconic(previous))
                    RobloxHandleEngine.TuckBehindWindow(previous, hostHwnd);
            }

            // Capture original window bounds before modifying position/size.
            if (!_savedWindowStates.ContainsKey(hwnd))
            {
                bool wasMaximized = NativeMethods.IsZoomed(hwnd);
                NativeMethods.RECT origRect;
                if (NativeMethods.IsIconic(hwnd))
                    RobloxHandleEngine.RestoreIfMinimizedOrMaximized(hwnd);

                if (NativeMethods.GetWindowRect(hwnd, out origRect))
                {
                    _savedWindowStates[hwnd] = new SavedWindowState
                    {
                        Bounds = origRect,
                        WasMaximized = wasMaximized
                    };
                }
            }

            RobloxHandleEngine.RestoreIfMinimizedOrMaximized(hwnd);
            tile.IsMinimized = false;
            _dockedHwnd = hwnd;
            _dockedPid = tile.ProcessId;
            _selectedPid = tile.ProcessId;
            SyncGamingDwmPauseState();

            RegisterStageBackdropThumbnail(hwnd);
            SyncDockedWindowToStage(activate: true, asyncMove: false);

            foreach (var t in _tiles.Values)
            {
                EnsureTileThumbnail(t);
                UpdateTileVisualState(t);
            }

            UpdateStageToolbarState();
            _stageWatchTimer.Start();
            QueueThumbnailPositionRefresh();
            Log("OK", "Docked " + tile.Label + " into Live Stage — keyboard & mouse control active.");
        }

        private void FocusDockedStage()
        {
            if (_dockedHwnd == IntPtr.Zero) return;
            if (!IsWindowOwnedBy(_dockedHwnd, _dockedPid) || !NativeMethods.IsWindow(_dockedHwnd))
            {
                ReleaseDockedStage(restoreBounds: false);
                return;
            }

            SyncDockedWindowToStage(activate: true, asyncMove: false);
            UpdateStageToolbarState();
            RefreshAllTileVisualStates();
        }

        private static string NormalizeMainRestoreMode(string mode)
        {
            if (string.Equals(mode, "Fullscreen", StringComparison.OrdinalIgnoreCase)) return "Fullscreen";
            if (string.Equals(mode, "720p", StringComparison.OrdinalIgnoreCase)) return "720p";
            return "Normal";
        }

        private UIElement BuildMainRestoreModeBar()
        {
            var box = new Border
            {
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 9, 0, 0),
                Margin = new Thickness(0, 8, 0, 0)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Set Main / Pop Out mode",
                FontSize = 11,
                Foreground = TextSecondary,
                Margin = new Thickness(2, 0, 2, 5)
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
            string[] modes = { "Normal", "720p", "Fullscreen" };
            string[] tips =
            {
                "Restore Roblox as a normal resizable window (Screen Biasa)",
                "Restore Roblox at crisp 1280×720 windowed (cuts GPU load >50% vs 1080p for low-end PCs)",
                "Restore Roblox maximized to fill the whole screen (Fullscreen)"
            };
            for (int i = 0; i < modes.Length; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < modes.Length; i++)
            {
                string mode = modes[i];
                var btn = CreateSegmentOption(mode, "MainRestoreModeGroup", _mainRestoreMode == mode);
                btn.MinWidth = 0;
                btn.MinHeight = 25;
                btn.FontSize = 11;
                btn.Padding = new Thickness(4, 2, 4, 2);
                btn.Margin = i > 0 ? new Thickness(2, 0, 0, 0) : new Thickness(0);
                btn.ToolTip = tips[i];
                btn.Checked += (s, e) =>
                {
                    if (_mainRestoreMode == mode) return;
                    _mainRestoreMode = mode;
                    SaveStringSetting("MainWindowRestoreMode", mode);
                    UpdatePopOutButtonTooltip();
                    Log("INFO", "Main / Pop Out mode set to " + mode + ".");
                };
                Grid.SetColumn(btn, i);
                grid.Children.Add(btn);
            }

            pill.Child = grid;
            stack.Children.Add(pill);
            box.Child = stack;
            return box;
        }

        private void UpdatePopOutButtonTooltip()
        {
            if (_stagePopOutBtn != null)
            {
                _stagePopOutBtn.ToolTip = _mainRestoreMode == "Fullscreen"
                    ? "Undock and expand this Roblox window to Fullscreen"
                    : _mainRestoreMode == "720p"
                        ? "Undock and resize this Roblox window to 1280×720 (Low-End Smooth)"
                        : "Undock and restore this Roblox window to Normal screen size";
            }
        }

        private void CapturePreAfkWindowStateIfNormal(IntPtr hwnd, int pid)
        {
            if (hwnd == IntPtr.Zero || _preAfkWindowStates.ContainsKey(hwnd)) return;
            SavedWindowState dockedOrig;
            if (_savedWindowStates.TryGetValue(hwnd, out dockedOrig))
            {
                _preAfkWindowStates[hwnd] = new SavedWindowState
                {
                    Bounds = dockedOrig.Bounds,
                    WasMaximized = dockedOrig.WasMaximized
                };
                return;
            }
            if (!IsWindowOwnedBy(hwnd, pid) || !NativeMethods.IsWindow(hwnd) || NativeMethods.IsIconic(hwnd)) return;

            bool isMax = NativeMethods.IsZoomed(hwnd);
            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(hwnd, out rect)) return;

            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (isMax || (w >= 640 && h >= 420))
            {
                _preAfkWindowStates[hwnd] = new SavedWindowState
                {
                    Bounds = rect,
                    WasMaximized = isMax
                };
            }
        }

        private void RestoreWindowToMainLayout(IntPtr hwnd, int pid, bool focusWindow)
        {
            if (hwnd == IntPtr.Zero || !IsWindowOwnedBy(hwnd, pid) || !NativeMethods.IsWindow(hwnd))
                return;

            if (_dockedHwnd == hwnd)
                ReleaseDockedStage(restoreBounds: false);

            if (NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

            if (_mainRestoreMode == "Fullscreen")
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_MAXIMIZE);
            }
            else
            {
                if (NativeMethods.IsZoomed(hwnd))
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

                var area = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
                var workRect = new NativeMethods.RECT
                {
                    Left = area.Left,
                    Top = area.Top,
                    Right = area.Right,
                    Bottom = area.Bottom
                };

                NativeMethods.RECT target;
                if (_mainRestoreMode == "720p")
                {
                    target = WindowStageLayout.Compute720pMainRect(workRect);
                }
                else
                {
                    SavedWindowState saved;
                    bool hasSaved = _preAfkWindowStates.TryGetValue(hwnd, out saved) && !saved.WasMaximized;
                    NativeMethods.RECT savedBounds = hasSaved ? saved.Bounds : new NativeMethods.RECT();
                    target = WindowStageLayout.ComputeNormalMainRect(workRect, hasSaved, savedBounds);
                }

                NativeMethods.SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    target.Left,
                    target.Top,
                    target.Right - target.Left,
                    target.Bottom - target.Top,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            }

            if (focusWindow)
                RobloxHandleEngine.FocusWindow(hwnd);
        }

        private void PopOutDockedStage()
        {
            if (_dockedHwnd == IntPtr.Zero) return;
            IntPtr hwnd = _dockedHwnd;
            int pid = _dockedPid;
            RestoreWindowToMainLayout(hwnd, pid, focusWindow: true);
        }

        private void JumpToWindowOnDesktop(WindowTile tile)
        {
            if (_dockedHwnd == tile.Handle)
            {
                PopOutDockedStage();
                return;
            }
            if (!IsWindowOwnedBy(tile.Handle, tile.ProcessId) || !RobloxHandleEngine.FocusWindow(tile.Handle))
            {
                _windowGridStatus.Text = "Could not switch to this window. Check its taskbar or desktop.";
                _windowGridStatus.Visibility = Visibility.Visible;
                return;
            }
            _windowGridStatus.Visibility = Visibility.Collapsed;
        }

        private void ReleaseDockedStage(bool restoreBounds)
        {
            if (_stageWatchTimer != null) _stageWatchTimer.Stop();
            UnregisterStageBackdropThumbnail();

            IntPtr previous = _dockedHwnd;
            int previousPid = _dockedPid;
            _dockedHwnd = IntPtr.Zero;
            _dockedPid = 0;
            _lastDockedRect = new NativeMethods.RECT();

            if (restoreBounds && previous != IntPtr.Zero)
            {
                SavedWindowState saved;
                if (_savedWindowStates.TryGetValue(previous, out saved))
                {
                    _savedWindowStates.Remove(previous);
                    if (IsWindowOwnedBy(previous, previousPid) && NativeMethods.IsWindow(previous) && !NativeMethods.IsIconic(previous))
                    {
                        int w = Math.Max(320, saved.Bounds.Right - saved.Bounds.Left);
                        int h = Math.Max(200, saved.Bounds.Bottom - saved.Bounds.Top);
                        NativeMethods.SetWindowPos(
                            previous,
                            IntPtr.Zero,
                            saved.Bounds.Left,
                            saved.Bounds.Top,
                            w,
                            h,
                            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);
                        if (saved.WasMaximized)
                            NativeMethods.ShowWindow(previous, NativeMethods.SW_MAXIMIZE);
                    }
                }
            }
            else if (previous != IntPtr.Zero)
            {
                _savedWindowStates.Remove(previous);
            }

            if (_stageHintText != null) _stageHintText.Visibility = Visibility.Collapsed;
            SyncGamingDwmPauseState();
            UpdateStageToolbarState();
            RefreshAllTileVisualStates();
        }

        private void MarkAfkWindowsManuallyArranged(IEnumerable<RobloxInstanceInfo> instances)
        {
            if (instances == null) return;
            foreach (var inst in instances)
            {
                if (inst == null || inst.Role != InstanceRole.AfkSaver) continue;
                foreach (var w in inst.Windows)
                {
                    if (w.Handle != IntPtr.Zero)
                    {
                        _sizedAfkWindows[w.Handle] = inst.ProcessId;
                        _autoMinimizedAfkWindows.Add(w.Handle);
                    }
                }
            }
        }

        private void RestoreAllMinimizedBehindHost()
        {
            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;
            int restored = 0;
            foreach (var tile in _tiles.Values)
            {
                if (!NativeMethods.IsWindow(tile.Handle)) continue;
                if (NativeMethods.IsIconic(tile.Handle))
                {
                    NativeMethods.ShowWindow(tile.Handle, NativeMethods.SW_SHOWNOACTIVATE);
                    RobloxHandleEngine.TuckBehindWindow(tile.Handle, hostHwnd);
                    restored++;
                }
            }
            if (restored > 0)
            {
                Log("OK", "Woke " + restored + " minimized Roblox window(s) for live sidebar preview.");
                AwaitUi(RefreshAsync(allowAutoActions: false));
            }
            else
            {
                Log("INFO", "All open Roblox windows are already awake.");
            }
        }

        private void SyncDockedWindowToStage(bool activate, bool asyncMove)
        {
            if (_dockedHwnd == IntPtr.Zero || !IsWindowsTabActive || _stageHost == null ||
                !_stageHost.IsVisible || _stageHost.ActualWidth < 80 || _stageHost.ActualHeight < 80)
                return;

            if (!IsWindowOwnedBy(_dockedHwnd, _dockedPid) || !NativeMethods.IsWindow(_dockedHwnd))
            {
                ReleaseDockedStage(restoreBounds: false);
                return;
            }

            NativeMethods.RECT stageScreen;
            if (!TryGetElementScreenRect(_stageHost, out stageScreen))
                return;

            // Measure Windows 10/11 DWM invisible resize frame so visible Roblox edges align cleanly inside _stageHost.
            var insets = new FrameInsets();
            NativeMethods.RECT curWinRect;
            NativeMethods.RECT curExtRect;
            if (NativeMethods.GetWindowRect(_dockedHwnd, out curWinRect) &&
                NativeMethods.TryGetExtendedFrameBounds(_dockedHwnd, out curExtRect))
            {
                insets = WindowStageLayout.ComputeFrameInsets(curWinRect, curExtRect);
            }

            var targetRect = WindowStageLayout.ComputeCompensatedDockRect(stageScreen, insets);
            int width = Math.Max(100, targetRect.Right - targetRect.Left);
            int height = Math.Max(100, targetRect.Bottom - targetRect.Top);

            uint flags = NativeMethods.SWP_SHOWWINDOW;
            if (!activate) flags |= NativeMethods.SWP_NOACTIVATE;
            if (asyncMove) flags |= NativeMethods.SWP_ASYNCWINDOWPOS | NativeMethods.SWP_NOZORDER;

            IntPtr insertAfter = asyncMove ? IntPtr.Zero : NativeMethods.HWND_TOP;
            NativeMethods.SetWindowPos(_dockedHwnd, insertAfter, targetRect.Left, targetRect.Top, width, height, flags);

            if (activate)
            {
                RobloxHandleEngine.FocusWindow(_dockedHwnd);
            }

            _lastDockedRect = targetRect;
            _lastStageSyncUtc = DateTime.UtcNow;

            if (!asyncMove)
            {
                NativeMethods.RECT actualRect;
                if (NativeMethods.GetWindowRect(_dockedHwnd, out actualRect))
                {
                    _lastDockedRect = actualRect;
                    bool clipped = WindowStageLayout.IsClippedByMinimumSize(targetRect, actualRect);
                    _stageHintText.Text = "Roblox minimum window size exceeds stage — enlarge RoMulti for full fit";
                    _stageHintText.Visibility = clipped ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        private void PollDockedStageState()
        {
            if (_dockedHwnd == IntPtr.Zero || !IsWindowsTabActive) return;

            if (!IsWindowOwnedBy(_dockedHwnd, _dockedPid) || !NativeMethods.IsWindow(_dockedHwnd))
            {
                ReleaseDockedStage(restoreBounds: false);
                return;
            }

            if (NativeMethods.IsIconic(_dockedHwnd))
            {
                ReleaseDockedStage(restoreBounds: false);
                Log("INFO", "Released Live Stage because the Roblox window was minimized.");
                return;
            }

            // Detect if user manually dragged the Roblox window away by its title bar.
            if ((DateTime.UtcNow - _lastStageSyncUtc).TotalMilliseconds > 450)
            {
                NativeMethods.RECT actualRect;
                if (NativeMethods.GetWindowRect(_dockedHwnd, out actualRect) &&
                    WindowStageLayout.HasWindowMovedExternally(_lastDockedRect, actualRect))
                {
                    string label = _tiles.ContainsKey(_dockedHwnd) ? _tiles[_dockedHwnd].Label : "Roblox window";
                    ReleaseDockedStage(restoreBounds: false);
                    Log("INFO", "Detached " + label + " from Live Stage after manual move.");
                    return;
                }
            }

            UpdateStageToolbarState();
            RefreshAllTileVisualStates();
        }

        private void OnHostWindowMovedOrResized()
        {
            if (!IsWindowsTabActive) return;
            if (_dockedHwnd != IntPtr.Zero)
                SyncDockedWindowToStage(activate: false, asyncMove: true);
            QueueThumbnailPositionRefresh();
        }

        private void OnHostWindowExitSizeMove()
        {
            if (!IsWindowsTabActive) return;
            if (_dockedHwnd != IntPtr.Zero)
                SyncDockedWindowToStage(activate: false, asyncMove: false);
            QueueThumbnailPositionRefresh();
        }

        private bool IsForegroundMainRoblox()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            return _latestScan.Any(x => x.Role == InstanceRole.Main && x.Windows.Any(w => w.Handle == fg));
        }

        private void SyncGamingDwmPauseState()
        {
            bool shouldPause = _performanceModeToggle != null &&
                               _performanceModeToggle.IsChecked == true &&
                               _dockedHwnd == IntPtr.Zero &&
                               IsForegroundMainRoblox();

            if (shouldPause == _dwmPausedForGaming) return;
            _dwmPausedForGaming = shouldPause;
            UpdateRefreshInterval();

            if (shouldPause)
            {
                UnregisterAllTileThumbnails();
                RefreshAllTileVisualStates();
            }
            else if (IsWindowsTabActive)
            {
                ResumeWindowsOverview();
            }
        }

        private void OnHostActivationChanged(bool hostActive)
        {
            SyncGamingDwmPauseState();
            if (!IsWindowsTabActive) return;
            UpdateStageToolbarState();
            RefreshAllTileVisualStates();
            if (hostActive) QueueThumbnailPositionRefresh();
        }

        private void SuspendWindowsOverview()
        {
            ReleaseDockedStage(restoreBounds: true);
            UnregisterAllTileThumbnails();
        }

        private void ResumeWindowsOverview()
        {
            if (!IsWindowsTabActive) return;
            foreach (var tile in _tiles.Values)
            {
                EnsureTileThumbnail(tile);
                UpdateTileVisualState(tile);
            }
            QueueThumbnailPositionRefresh();
        }

        private void CleanupWindowsOverview()
        {
            ReleaseDockedStage(restoreBounds: true);
            UnregisterAllTileThumbnails();
        }

        private void UpdateStageToolbarState()
        {
            if (_stageStatePill == null) return;

            bool hasDocked = _dockedHwnd != IntPtr.Zero && NativeMethods.IsWindow(_dockedHwnd);
            _stageEmptyOverlay.Visibility = hasDocked ? Visibility.Collapsed : Visibility.Visible;
            if (_stageActionsPanel != null)
                _stageActionsPanel.Visibility = hasDocked ? Visibility.Visible : Visibility.Collapsed;
            if (_stageEmptyLaunchBtn != null)
                _stageEmptyLaunchBtn.Visibility = (!hasDocked && _tiles.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            if (_stageEmptySub != null)
            {
                _stageEmptySub.Text = _tiles.Count > 0
                    ? "Click any open Roblox window on the left to dock it here and control your character live. Press Esc anytime to release."
                    : "Launch Roblox to see your game windows live in the sidebar, then select any window to play right inside RoMulti.";
            }

            if (!hasDocked)
            {
                _stageStateText.Text = _tiles.Count > 0 ? "SELECT A WINDOW" : "READY";
                _stageStateText.Foreground = _tiles.Count > 0 ? AccentBlue : TextSecondary;
                _stageStatePill.Background = _tiles.Count > 0 ? AccentBlueBg : BgElevated;
                _stageStatePill.BorderBrush = _tiles.Count > 0 ? AccentBlue : BorderSubtle;
                _stageTitleText.Text = _tiles.Count > 0
                    ? "Choose an account on the left to control it live"
                    : "Waiting for a Roblox game window";
                _stageRoleBtn.Content = "Set AFK";
                return;
            }

            bool isFocused = NativeMethods.GetForegroundWindow() == _dockedHwnd;
            if (isFocused)
            {
                _stageStateText.Text = "● LIVE CONTROL";
                _stageStateText.Foreground = StatusGreen;
                _stageStatePill.Background = StatusGreenBg;
                _stageStatePill.BorderBrush = StatusGreen;
            }
            else
            {
                _stageStateText.Text = "● LIVE PREVIEW · CLICK STAGE";
                _stageStateText.Foreground = AccentBlue;
                _stageStatePill.Background = AccentBlueBg;
                _stageStatePill.BorderBrush = AccentBlue;
            }

            WindowTile tile;
            if (_tiles.TryGetValue(_dockedHwnd, out tile))
            {
                _stageTitleText.Text = tile.Label + "  (" + (tile.Role == InstanceRole.AfkSaver ? "AFK Saver" : "Main") + ")";
                if (tile.Role == InstanceRole.AfkSaver)
                {
                    _stageRoleBtn.Content = "Set Main";
                    _stageRoleBtn.Background = AccentBlueBg;
                    _stageRoleBtn.Foreground = AccentBlue;
                    _stageRoleBtn.BorderBrush = AccentBlue;
                }
                else
                {
                    _stageRoleBtn.Content = "Set AFK";
                    _stageRoleBtn.Background = TealBg;
                    _stageRoleBtn.Foreground = TealAccent;
                    _stageRoleBtn.BorderBrush = TealAccent;
                }
            }
        }

        private void RefreshAllTileVisualStates()
        {
            foreach (var tile in _tiles.Values)
                UpdateTileVisualState(tile);
        }

        // --- DWM Live Thumbnail Management (Multi-Card Clipped Sidebar + Stage Backdrop) ---

        private void EnsureTileThumbnail(WindowTile tile)
        {
            if (!IsWindowsTabActive || _dwmPausedForGaming || tile.IsMinimized || tile.IsCloaked || !NativeMethods.IsWindow(tile.Handle))
            {
                UnregisterTileThumbnail(tile);
                return;
            }
            if (tile.Thumbnail != IntPtr.Zero) return;

            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;
            if (hostHwnd == IntPtr.Zero || hostHwnd == tile.Handle) return;

            IntPtr thumb;
            if (NativeMethods.DwmRegisterThumbnail(hostHwnd, tile.Handle, out thumb) >= 0 && thumb != IntPtr.Zero)
            {
                tile.Thumbnail = thumb;
                tile.LastPlacement = new ThumbnailPlacement();
                tile.ThumbPlaceholder.Visibility = Visibility.Collapsed;
            }
        }

        private static void UnregisterTileThumbnail(WindowTile tile)
        {
            if (tile.Thumbnail != IntPtr.Zero)
            {
                NativeMethods.DwmUnregisterThumbnail(tile.Thumbnail);
                tile.Thumbnail = IntPtr.Zero;
            }
            tile.LastPlacement = new ThumbnailPlacement();
        }

        private void UnregisterAllTileThumbnails()
        {
            foreach (var tile in _tiles.Values)
                UnregisterTileThumbnail(tile);
        }

        private void RegisterStageBackdropThumbnail(IntPtr sourceHwnd)
        {
            UnregisterStageBackdropThumbnail();
            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;
            if (hostHwnd == IntPtr.Zero || sourceHwnd == IntPtr.Zero || hostHwnd == sourceHwnd) return;

            IntPtr thumb;
            if (NativeMethods.DwmRegisterThumbnail(hostHwnd, sourceHwnd, out thumb) >= 0 && thumb != IntPtr.Zero)
            {
                _stageThumbnail = thumb;
                _stageThumbnailPlacement = new ThumbnailPlacement();
            }
        }

        private void UnregisterStageBackdropThumbnail()
        {
            if (_stageThumbnail != IntPtr.Zero)
            {
                NativeMethods.DwmUnregisterThumbnail(_stageThumbnail);
                _stageThumbnail = IntPtr.Zero;
            }
            _stageThumbnailPlacement = new ThumbnailPlacement();
        }

        private void QueueThumbnailPositionRefresh()
        {
            if (_thumbnailRefreshQueued || _closed) return;
            _thumbnailRefreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _thumbnailRefreshQueued = false;
                if (IsWindowsTabActive)
                    UpdateAllThumbnailPositions();
            }));
        }

        private void UpdateAllThumbnailPositions()
        {
            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;
            if (hostHwnd == IntPtr.Zero) return;

            var sidebarViewport = new NativeMethods.RECT();
            bool hasSidebarViewport = _sidebarScroll != null && TryGetElementClientRect(_sidebarScroll, hostHwnd, out sidebarViewport);

            if (hasSidebarViewport)
            {
                foreach (var tile in _tiles.Values)
                {
                    if (tile.Thumbnail == IntPtr.Zero) continue;

                    NativeMethods.RECT slotClient;
                    NativeMethods.SIZE srcSize;
                    if (!TryGetElementClientRect(tile.ThumbHost, hostHwnd, out slotClient) ||
                        !TryGetThumbnailSourceSize(tile.Handle, tile.Thumbnail, true, out srcSize))
                    {
                        HideThumbnail(tile.Thumbnail, ref tile.LastPlacement);
                        continue;
                    }

                    // Inset by 1px so the WPF rounded border remains cleanly visible around the live video.
                    slotClient.Left += 1;
                    slotClient.Top += 1;
                    slotClient.Right -= 1;
                    slotClient.Bottom -= 1;

                    var placement = WindowStageLayout.ComputeClippedThumbnail(slotClient, sidebarViewport, srcSize, false);
                    ApplyThumbnailPlacement(tile.Thumbnail, placement, true, ref tile.LastPlacement);
                }
            }

            if (_stageThumbnail != IntPtr.Zero && _stageHost != null)
            {
                NativeMethods.RECT stageClient;
                NativeMethods.SIZE srcSize;
                if (TryGetElementClientRect(_stageHost, hostHwnd, out stageClient) &&
                    TryGetThumbnailSourceSize(_dockedHwnd, _stageThumbnail, false, out srcSize))
                {
                    stageClient.Left += 1;
                    stageClient.Top += 1;
                    stageClient.Right -= 1;
                    stageClient.Bottom -= 1;
                    var placement = WindowStageLayout.ComputeClippedThumbnail(stageClient, stageClient, srcSize, false);
                    ApplyThumbnailPlacement(_stageThumbnail, placement, false, ref _stageThumbnailPlacement);
                }
                else
                {
                    HideThumbnail(_stageThumbnail, ref _stageThumbnailPlacement);
                }
            }
        }

        private static bool TryGetThumbnailSourceSize(IntPtr sourceHwnd, IntPtr thumb, bool clientAreaOnly, out NativeMethods.SIZE size)
        {
            size = new NativeMethods.SIZE();
            if (clientAreaOnly && sourceHwnd != IntPtr.Zero)
            {
                NativeMethods.RECT cr;
                if (NativeMethods.GetClientRect(sourceHwnd, out cr) && cr.Right > cr.Left && cr.Bottom > cr.Top)
                {
                    size.Width = cr.Right - cr.Left;
                    size.Height = cr.Bottom - cr.Top;
                    return true;
                }
            }
            return NativeMethods.DwmQueryThumbnailSourceSize(thumb, out size) >= 0 &&
                   size.Width > 0 && size.Height > 0;
        }

        private static void HideThumbnail(IntPtr thumb, ref ThumbnailPlacement last)
        {
            var hidden = new ThumbnailPlacement { Visible = false };
            ApplyThumbnailPlacement(thumb, hidden, true, ref last);
        }

        private static void ApplyThumbnailPlacement(IntPtr thumb, ThumbnailPlacement placement, bool clientAreaOnly, ref ThumbnailPlacement last)
        {
            if (placement.EqualsPlacement(last)) return;

            var props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                Flags = NativeMethods.DWM_TNP_VISIBLE | NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
                Visible = placement.Visible,
                SourceClientAreaOnly = clientAreaOnly
            };

            if (placement.Visible)
            {
                props.Flags |= NativeMethods.DWM_TNP_RECTDESTINATION;
                props.Destination = placement.Destination;
                if (placement.HasSourceCrop)
                {
                    props.Flags |= NativeMethods.DWM_TNP_RECTSOURCE;
                    props.Source = placement.Source;
                }
            }

            if (NativeMethods.DwmUpdateThumbnailProperties(thumb, ref props) >= 0)
                last = placement;
        }

        private static bool TryGetElementScreenRect(FrameworkElement element, out NativeMethods.RECT rect)
        {
            rect = new NativeMethods.RECT();
            if (element == null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;

            try
            {
                var topLeft = element.PointToScreen(new Point(0, 0));
                var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
                rect = new NativeMethods.RECT
                {
                    Left = (int)Math.Round(topLeft.X),
                    Top = (int)Math.Round(topLeft.Y),
                    Right = (int)Math.Round(bottomRight.X),
                    Bottom = (int)Math.Round(bottomRight.Y)
                };
                return rect.Right > rect.Left && rect.Bottom > rect.Top;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetElementClientRect(FrameworkElement element, IntPtr hostHwnd, out NativeMethods.RECT rect)
        {
            rect = new NativeMethods.RECT();
            NativeMethods.RECT screen;
            if (!TryGetElementScreenRect(element, out screen)) return false;

            var tl = new NativeMethods.POINT { X = screen.Left, Y = screen.Top };
            var br = new NativeMethods.POINT { X = screen.Right, Y = screen.Bottom };
            if (!NativeMethods.ScreenToClient(hostHwnd, ref tl) || !NativeMethods.ScreenToClient(hostHwnd, ref br))
                return false;

            rect = new NativeMethods.RECT
            {
                Left = tl.X,
                Top = tl.Y,
                Right = br.X,
                Bottom = br.Y
            };
            return rect.Right > rect.Left && rect.Bottom > rect.Top;
        }

        private static bool IsWindowOwnedBy(IntPtr hwnd, int pid)
        {
            uint currentPid;
            return NativeMethods.GetWindowThreadProcessId(hwnd, out currentPid) != 0 && currentPid == (uint)pid;
        }
    }
}
