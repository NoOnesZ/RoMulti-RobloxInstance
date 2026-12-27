using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using RoMulti.Extensions;
using Forms = System.Windows.Forms;

namespace RoMulti
{
    public sealed partial class MainWindow
    {
        private readonly ExtensionFocusLock _extensionFocusLock = new ExtensionFocusLock();
        private readonly HashSet<string> _updatingExtensionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Newest version on GitHub by extension id, found when RoMulti opens.
        private readonly Dictionary<string, string> _newestExtensionVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private ExtensionManager _extensionManager;
        private RadioButton _extensionsTab;
        private StackPanel _extensionsListPanel;
        private Border _extensionsRestartBanner;
        private ContentControl _extensionContentHost;
        private string _selectedExtensionId;

        private void LogFromAnyThread(string level, string message)
        {
            if (_closed) return;
            if (Dispatcher.CheckAccess()) Log(level, message);
            else Dispatcher.BeginInvoke((Action)(() => { if (!_closed) Log(level, message); }));
        }

        private ExtensionThemePalette BuildCurrentThemePalette()
        {
            return _palette.ToExtensionPalette();
        }

        private IReadOnlyList<ExtensionInstanceSnapshot> BuildExtensionSnapshots(IList<RobloxInstanceInfo> source)
        {
            var list = new List<ExtensionInstanceSnapshot>();
            if (source != null)
            {
                foreach (var inst in source)
                {
                    if (inst == null) continue;
                    list.Add(new ExtensionInstanceSnapshot
                    {
                        ProcessId = inst.ProcessId,
                        WindowHandle = inst.WindowHandle,
                        Label = inst.Label ?? "",
                        IsMain = inst.Role == InstanceRole.Main,
                        IsAfkSaver = inst.Role == InstanceRole.AfkSaver,
                        IsDocked = inst.WindowHandle != IntPtr.Zero && inst.WindowHandle == _dockedHwnd && !_stageAway,
                        PlaceId = inst.PlaceId ?? "",
                        IsDisconnected = inst.IsDisconnected,
                        StartTimeUtc = inst.StartTime == DateTime.MinValue ? DateTime.MinValue : inst.StartTime.ToUniversalTime()
                    });
                }
            }
            return list.AsReadOnly();
        }

        private void InitializeExtensionsHost()
        {
            if (_extensionManager != null || _closed) return;
            _extensionManager = new ExtensionManager(
                ExtensionInstaller.GetDefaultExtensionsRoot(),
                CreateExtensionHostContext,
                LogFromAnyThread,
                action =>
                {
                    if (_closed) action();
                    else Dispatcher.BeginInvoke(action);
                });

            _extensionManager.ExtensionFaulted += _ =>
            {
                if (_closed) return;
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (_closed) return;
                    SyncSelectedExtensionUi();
                }));
            };

            _extensionManager.LoadInstalledRegistry();
            LoadCards();
            AssignMouseExtensions();
            AwaitUi(ReadSetupAsync());
            _extensionManager.InitializeAllEnabled();
            if (_selectedExtensionId == null && _extensionManager.Extensions.Count > 0)
                _selectedExtensionId = _extensionManager.Extensions[0].Record.Id;

            SyncSelectedExtensionUi();
        }

        private async Task LookForExtensionUpdatesAsync()
        {
            foreach (var entry in _extensionManager.Extensions.ToList())
            {
                if (string.IsNullOrWhiteSpace(entry.Record.RepoUrl)) continue;
                // Without internet the cards just stay as they are.
                var check = await ExtensionInstaller.CheckForUpdateAsync(entry.Record.RepoUrl, entry.Record.Version, _shutdownCts.Token);
                if (_closed) return;
                if (!string.IsNullOrEmpty(check.Error) || !check.IsNewer) continue;
                _newestExtensionVersions[entry.Record.Id] = check.LatestVersion;
                Log("INFO", string.Format("Update available for {0}: v{1} (installed: v{2}). See the Extensions tab.",
                    entry.Record.Name, check.LatestVersion, entry.Record.Version));
                RebuildExtensionsSidebar();
            }
        }

        private bool HasExtensionUpdate(ManagedExtension entry)
        {
            string newest;
            return _newestExtensionVersions.TryGetValue(entry.Record.Id, out newest) &&
                ExtensionInstaller.IsVersionNewer(newest, entry.Record.Version);
        }

        private IRoMultiHost CreateExtensionHostContext(InstalledExtensionRecord record, string dataDir)
        {
            return new ExtensionHostContext(
                record.Id,
                record.Name,
                dataDir,
                _extensionFocusLock,
                () => BuildExtensionSnapshots(_latestScan),
                BuildCurrentThemePalette,
                () => _discordWebhookUrl ?? "",
                pid =>
                {
                    var inst = _latestScan.FirstOrDefault(x => x.ProcessId == pid);
                    if (inst == null || inst.WindowHandle == IntPtr.Zero) return false;
                    return IsWindowOwnedBy(inst.WindowHandle, inst.ProcessId) &&
                        RobloxHandleEngine.FocusWindow(inst.WindowHandle);
                },
                LogFromAnyThread,
                (title, msg, isWarn) =>
                {
                    if (_closed) return;
                    Action show = () =>
                    {
                        if (_closed || _trayIcon == null) return;
                        _trayIcon.ShowBalloonTip(3500, title, msg, isWarn ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
                    };
                    if (Dispatcher.CheckAccess()) show();
                    else Dispatcher.BeginInvoke(show);
                },
                _shutdownCts.Token);
        }

        private void NotifyExtensionsInstancesUpdated(List<RobloxInstanceInfo> scanned)
        {
            if (_extensionManager == null || _closed) return;
            _extensionManager.NotifyInstancesUpdated(BuildExtensionSnapshots(scanned));
        }

        private void NotifyExtensionsThemeChanged()
        {
            if (_extensionManager == null || _closed) return;
            _extensionManager.NotifyThemeChanged(BuildCurrentThemePalette());
        }

        private void UpdateExtensionsTabHeader()
        {
            if (_extensionsTab == null) return;
            int count = _extensionManager != null ? _extensionManager.Extensions.Count : 0;
            int updates = count > 0 ? _extensionManager.Extensions.Count(HasExtensionUpdate) : 0;
            _extensionsTab.Content = count == 0 ? "Extensions"
                : "Extensions (" + count + ")" + (updates == 0 ? "" : updates == 1 ? " · 1 update" : " · " + updates + " updates");
        }

        private void SyncSelectedExtensionUi()
        {
            RebuildCardExtensions();
            RebuildExtensionsSidebar();
            RefreshSelectedExtensionView();
            if (_extensionManager != null && _extensionsTab != null && _extensionsTab.IsChecked == true)
                _extensionManager.NotifyActiveSelection(_selectedExtensionId);
        }

        private UIElement BuildExtensionsPage()
        {
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(272) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sideGrid = new Grid();
            sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var addBtn = CreateButton("Add", Icons.Plus, BgElevated, AccentBlue, BorderSubtle);
            addBtn.Padding = new Thickness(10, 4, 10, 4);
            addBtn.FontSize = 12;
            addBtn.ToolTip = "Install an extension from a GitHub link or local .zip package";
            addBtn.Click += (s, e) => ShowAddExtensionDialog();

            var sideHeader = MakeHeaderGrid(
                new TextBlock
                {
                    Text = "Extensions",
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                },
                addBtn,
                new Thickness(0, 0, 0, 10));
            Grid.SetRow(sideHeader, 0);
            sideGrid.Children.Add(sideHeader);

            var restartBtn = CreateButton("Restart", StatusAmberBg, StatusAmber, StatusAmber);
            restartBtn.Padding = new Thickness(8, 3, 8, 3);
            restartBtn.FontSize = 11;
            restartBtn.Click += (s, e) => RestartRoMultiForExtensions();

            _extensionsRestartBanner = new Border
            {
                Background = StatusAmberBg,
                BorderBrush = StatusAmber,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed,
                Child = MakeHeaderGrid(
                    new TextBlock
                    {
                        Text = "Restart to activate update",
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = StatusAmber,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    },
                    restartBtn,
                    new Thickness(0))
            };
            Grid.SetRow(_extensionsRestartBanner, 1);
            sideGrid.Children.Add(_extensionsRestartBanner);

            _extensionsListPanel = new StackPanel();
            var sideScroll = new ScrollViewer
            {
                Content = _extensionsListPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(sideScroll, 2);
            sideGrid.Children.Add(sideScroll);

            var sidebarCard = CreateSurfaceCard(sideGrid, new Thickness(12), new Thickness(0));
            Grid.SetColumn(sidebarCard, 0);
            layout.Children.Add(sidebarCard);

            _extensionContentHost = new ContentControl();
            var contentCard = CreateSurfaceCard(_extensionContentHost, new Thickness(14), new Thickness(0));
            Grid.SetColumn(contentCard, 2);
            layout.Children.Add(contentCard);

            RebuildExtensionsSidebar();
            RefreshSelectedExtensionView();
            return layout;
        }

        private void RebuildExtensionsSidebar()
        {
            if (_extensionsListPanel == null) return;
            _extensionsListPanel.Children.Clear();
            UpdateExtensionsTabHeader();

            if (_extensionsRestartBanner != null)
            {
                _extensionsRestartBanner.Visibility =
                    (_extensionManager != null && _extensionManager.HasAnyPendingRestart)
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            if (_extensionManager == null || _extensionManager.Extensions.Count == 0)
            {
                _extensionsListPanel.Children.Add(new TextBlock
                {
                    Text = "No extensions installed.\nPress Add to install an add-on from a GitHub link or local .zip file.",
                    FontSize = 12,
                    Foreground = TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 6, 2, 6)
                });
                return;
            }

            foreach (var entry in _extensionManager.Extensions)
            {
                var item = entry;
                string id = item.Record.Id;
                bool isSelected = string.Equals(_selectedExtensionId, id, StringComparison.OrdinalIgnoreCase);

                var card = new Border
                {
                    Background = isSelected ? AccentBlueBg : Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Cursor = Cursors.Hand
                };
                card.MouseLeftButtonUp += (s, e) => SelectExtension(id);

                var stack = new StackPanel();
                string state;
                Brush stateColor;
                if (item.Status == ExtensionRuntimeStatus.Active) { state = "Active"; stateColor = StatusGreen; }
                else if (item.Status == ExtensionRuntimeStatus.PendingRestart) { state = "Restart needed"; stateColor = StatusAmber; }
                else if (item.Status == ExtensionRuntimeStatus.Error) { state = "Error"; stateColor = StatusRed; }
                else if (item.Status == ExtensionRuntimeStatus.RunningOnCard) { state = "In the background"; stateColor = AccentBlue; }
                else { state = "Off"; stateColor = TextSecondary; }

                stack.Children.Add(new TextBlock
                {
                    Text = item.Record.Name,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var meta = new TextBlock
                {
                    FontSize = 11.5,
                    Foreground = TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1, 0, 6),
                    ToolTip = string.IsNullOrWhiteSpace(item.Record.Author) ? null : "Made by " + item.Record.Author
                };
                meta.Inlines.Add(new System.Windows.Documents.Run(state) { Foreground = stateColor });
                meta.Inlines.Add(" · v" + item.Record.Version);
                stack.Children.Add(meta);

                var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var enableToggle = CreateModernSwitch(
                    item.Record.Enabled ? "On" : "Off",
                    item.Record.Enabled,
                    "Enable or disable this extension");
                enableToggle.Margin = new Thickness(0, 0, 6, 0);
                enableToggle.Click += (s, e) =>
                {
                    e.Handled = true;
                    string err;
                    _extensionManager.SetEnabled(id, enableToggle.IsChecked == true, out err);
                    if (!string.IsNullOrEmpty(err)) Log("WARN", err);
                    SyncSelectedExtensionUi();
                };
                controls.Children.Add(enableToggle);

                if (!string.IsNullOrWhiteSpace(item.Record.RepoUrl))
                {
                    bool busyUpdating = _updatingExtensionIds.Contains(id);
                    bool hasUpdate = HasExtensionUpdate(item);
                    string tip = hasUpdate ? "Download this version from GitHub and install it" : "Look on GitHub for a newer version of " + item.Record.Name;
                    Button updBtn = _palette.CreateIconButton(hasUpdate ? Icons.Download : Icons.Refresh, tip);
                    updBtn.IsEnabled = !busyUpdating;
                    if (hasUpdate)
                    {
                        SetButtonStyle(updBtn, busyUpdating ? "Updating..." : "Update v" + _newestExtensionVersions[id], AccentBlueBg, AccentBlue, AccentBlue);
                        updBtn.Padding = new Thickness(6, 2, 8, 2);
                        updBtn.FontSize = 11.5;
                    }
                    updBtn.Click += (s, e) => { e.Handled = true; AwaitUi(CheckAndUpdateExtensionAsync(item)); };
                    controls.Children.Add(updBtn);
                }

                Button delBtn = _palette.CreateIconButton(Icons.Remove, "Uninstall " + item.Record.Name + " and remove its saved data");
                delBtn.Click += (s, e) => { e.Handled = true; ConfirmUninstallExtension(item); };
                controls.Children.Add(delBtn);

                stack.Children.Add(controls);
                var body = new DockPanel();
                Border picture = Icons.ExtensionTile(id, _palette, 34);
                picture.VerticalAlignment = VerticalAlignment.Top;
                picture.Margin = new Thickness(0, 2, 10, 0);
                body.Children.Add(picture);
                body.Children.Add(stack);
                card.Child = body;
                _extensionsListPanel.Children.Add(card);
            }
        }

        private void SelectExtension(string id)
        {
            _selectedExtensionId = id;
            SyncSelectedExtensionUi();
        }

        private void RefreshSelectedExtensionView()
        {
            if (_extensionContentHost == null) return;

            if (_extensionManager == null || _extensionManager.Extensions.Count == 0)
            {
                _extensionContentHost.Content = BuildExtensionPlaceholderCard(
                    "RoMulti Add-Ons & Extensions",
                    "Install companion tools like Clover Event Watcher or future Macros directly from a GitHub repository link or local .zip package. Add-ons run inside this tab, follow your Dark/Light theme, and can be uninstalled cleanly anytime.",
                    "Add Extension",
                    ShowAddExtensionDialog);
                return;
            }

            var entry = _extensionManager.Find(_selectedExtensionId) ?? _extensionManager.Extensions[0];
            _selectedExtensionId = entry.Record.Id;

            if (entry.Status == ExtensionRuntimeStatus.RunningOnCard)
            {
                _extensionContentHost.Content = BuildExtensionPlaceholderCard(
                    entry.Record.Name,
                    "Running on card \"" + entry.CardName + "\". It takes the mouse, so it runs in one place only. " +
                    "Untick it on the card in the Desktops tab to use it here again.",
                    null,
                    null);
                return;
            }

            if (entry.Status == ExtensionRuntimeStatus.PendingRestart)
            {
                _extensionContentHost.Content = BuildExtensionPlaceholderCard(
                    entry.Record.Name + " v" + entry.Record.Version + " Ready",
                    "The updated package has been staged cleanly (your saved extension data is preserved). Restart RoMulti once so Windows loads the new add-on version.",
                    "Restart RoMulti Now",
                    RestartRoMultiForExtensions);
                return;
            }

            if (entry.Status == ExtensionRuntimeStatus.Disabled)
            {
                _extensionContentHost.Content = BuildExtensionPlaceholderCard(
                    entry.Record.Name + " (Disabled)",
                    string.IsNullOrWhiteSpace(entry.Record.Description)
                        ? "This extension is currently disabled."
                        : entry.Record.Description,
                    "Enable Extension",
                    () =>
                    {
                        string err;
                        _extensionManager.SetEnabled(entry.Record.Id, true, out err);
                        SyncSelectedExtensionUi();
                    });
                return;
            }

            if (entry.Status == ExtensionRuntimeStatus.Error)
            {
                _extensionContentHost.Content = BuildExtensionPlaceholderCard(
                    entry.Record.Name + " — Load Error",
                    entry.ErrorMessage ?? "The extension threw an unexpected error and was isolated to protect RoMulti.",
                    "Uninstall Extension",
                    () => ConfirmUninstallExtension(entry));
                return;
            }

            UIElement view = _extensionManager.EnsureViewCreated(entry.Record.Id);
            if (entry.Status == ExtensionRuntimeStatus.Error)
            {
                RebuildExtensionsSidebar();
                _extensionContentHost.Content = BuildExtensionPlaceholderCard(
                    entry.Record.Name + " — UI Error",
                    entry.ErrorMessage ?? "Failed to create extension view.",
                    "Uninstall Extension",
                    () => ConfirmUninstallExtension(entry));
                return;
            }

            _extensionContentHost.Content = view ?? BuildExtensionPlaceholderCard(
                entry.Record.Name,
                "Extension is active in the background and does not provide a custom view.",
                null,
                null);
        }

        private UIElement BuildExtensionPlaceholderCard(string title, string body, string ctaLabel, Action ctaAction)
        {
            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 460
            };
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });
            stack.Children.Add(new TextBlock
            {
                Text = body,
                FontSize = 12.5,
                Foreground = TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });
            if (!string.IsNullOrEmpty(ctaLabel) && ctaAction != null)
            {
                var btn = CreateButton(ctaLabel, ActionBlue, Brushes.White, ActionBlue, primary: true);
                btn.HorizontalAlignment = HorizontalAlignment.Center;
                btn.Padding = new Thickness(16, 7, 16, 7);
                btn.Click += (s, e) => ctaAction();
                stack.Children.Add(btn);
            }
            return stack;
        }

        private void ShowAddExtensionDialog()
        {
            var dlg = new Window
            {
                Title = "Add Extension",
                Owner = this,
                Width = 480,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = BgSurface,
                Foreground = TextPrimary,
                FontFamily = AppFont
            };
            dlg.SourceInitialized += (s, e) => NativeMethods.SetTitleBarTheme(new WindowInteropHelper(dlg).Handle, _darkTheme);

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock
            {
                Text = "Install from GitHub Link or Local .zip",
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Paste a GitHub repository URL (e.g. https://github.com/owner/repo), a release tag URL, or a direct release .zip link.",
                FontSize = 11.5,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var urlBox = CreateThemedTextBox("");
            urlBox.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(urlBox);

            var statusText = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                Foreground = StatusAmber,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(statusText);

            var actions = new DockPanel { LastChildFill = false };
            var browseBtn = CreateButton("Browse .zip...", BgElevated, TextPrimary, BorderSubtle);
            browseBtn.Padding = new Thickness(10, 6, 10, 6);
            DockPanel.SetDock(browseBtn, Dock.Left);
            actions.Children.Add(browseBtn);

            var installBtn = CreateButton("Fetch from GitHub", ActionBlue, Brushes.White, ActionBlue, primary: true);
            installBtn.IsDefault = true;
            installBtn.Padding = new Thickness(12, 6, 12, 6);
            installBtn.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(installBtn, Dock.Right);
            actions.Children.Add(installBtn);

            var cancelBtn = CreateButton("Cancel", BgElevated, TextPrimary, BorderSubtle);
            cancelBtn.IsCancel = true;
            cancelBtn.Padding = new Thickness(10, 6, 10, 6);
            DockPanel.SetDock(cancelBtn, Dock.Right);
            actions.Children.Add(cancelBtn);

            root.Children.Add(actions);
            dlg.Content = root;

            var cts = new CancellationTokenSource();
            bool dialogClosed = false;
            dlg.Closed += (s, e) =>
            {
                dialogClosed = true;
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            };
            cancelBtn.Click += (s, e) => dlg.Close();

            browseBtn.Click += async (s, e) =>
            {
                var ofd = new OpenFileDialog
                {
                    Title = "Select RoMulti Extension Package (.zip)",
                    Filter = "Extension Package (*.zip)|*.zip"
                };
                if (ofd.ShowDialog(dlg) != true) return;
                installBtn.IsEnabled = false;
                browseBtn.IsEnabled = false;
                statusText.Foreground = TextSecondary;
                statusText.Text = "Inspecting archive...";
                string selectedFile = ofd.FileName;
                string err = null;
                StagedExtensionPackage staged = null;
                try
                {
                    staged = await Task.Run(() =>
                        ExtensionInstaller.StageZipFile(selectedFile, System.IO.Path.GetFileName(selectedFile), null, out err));
                    if (dialogClosed || _closed)
                    {
                        if (staged != null) staged.Dispose();
                        return;
                    }
                    if (staged == null)
                    {
                        statusText.Foreground = StatusRed;
                        statusText.Text = err ?? "Invalid extension archive.";
                        installBtn.IsEnabled = true;
                        browseBtn.IsEnabled = true;
                        return;
                    }
                    dlg.Close();
                    ConfirmAndInstallStagedPackage(staged);
                }
                catch (Exception ex)
                {
                    if (staged != null) staged.Dispose();
                    if (!dialogClosed && !_closed)
                    {
                        statusText.Foreground = StatusRed;
                        statusText.Text = ex.Message;
                        installBtn.IsEnabled = true;
                        browseBtn.IsEnabled = true;
                    }
                }
            };

            installBtn.Click += async (s, e) =>
            {
                string input = (urlBox.Text ?? "").Trim();
                if (string.IsNullOrEmpty(input))
                {
                    statusText.Foreground = StatusRed;
                    statusText.Text = "Paste a GitHub repository or release URL first.";
                    return;
                }

                installBtn.IsEnabled = false;
                browseBtn.IsEnabled = false;
                statusText.Foreground = TextSecondary;
                statusText.Text = "Fetching latest release from GitHub...";
                StagedExtensionPackage staged = null;
                try
                {
                    staged = await ExtensionInstaller.StageFromGitHubAsync(input, cts.Token);
                    if (dialogClosed || _closed)
                    {
                        if (staged != null) staged.Dispose();
                        return;
                    }
                    dlg.Close();
                    ConfirmAndInstallStagedPackage(staged);
                }
                catch (OperationCanceledException)
                {
                    if (staged != null) staged.Dispose();
                }
                catch (Exception ex)
                {
                    if (staged != null) staged.Dispose();
                    if (!dialogClosed && !_closed)
                    {
                        statusText.Foreground = StatusRed;
                        statusText.Text = ex.Message;
                        installBtn.IsEnabled = true;
                        browseBtn.IsEnabled = true;
                    }
                }
            };

            urlBox.Focus();
            dlg.ShowDialog();
        }

        private void ConfirmAndInstallStagedPackage(StagedExtensionPackage staged, string expectedExtensionId = null)
        {
            if (staged == null) return;
            using (staged)
            {
                var m = staged.Manifest;
                if (!string.IsNullOrWhiteSpace(expectedExtensionId) &&
                    !string.Equals(m.Id, expectedExtensionId, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(
                        this,
                        string.Format("Release archive ID '{0}' does not match installed extension '{1}'. Update aborted.", m.Id, expectedExtensionId),
                        "Update Mismatch",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                string details = string.Format(
                    "Name: {0}\nVersion: {1}\nAuthor: {2}\nID: {3}\nSource: {4}\n\n{5}\n\n" +
                    "Warning: Add-ons run native .NET code inside RoMulti. Only install extensions from GitHub repositories you trust.",
                    m.Name,
                    m.Version,
                    string.IsNullOrWhiteSpace(m.Author) ? "(unspecified)" : m.Author,
                    m.Id,
                    staged.SourceLabel ?? "local archive",
                    string.IsNullOrWhiteSpace(m.Description) ? "" : m.Description);

                var confirm = MessageBox.Show(
                    this,
                    details,
                    "Confirm Extension Install",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.OK) return;

                string err;
                var entry = _extensionManager.InstallOrUpdate(staged, out err);
                if (entry == null)
                {
                    MessageBox.Show(this, err ?? "Failed to install extension.", "Install Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    SyncSelectedExtensionUi();
                    return;
                }

                _selectedExtensionId = entry.Record.Id;
                if (_extensionsTab != null && _extensionsTab.IsChecked != true)
                    _extensionsTab.IsChecked = true;
                else
                    SyncSelectedExtensionUi();
            }
        }

        private async Task CheckAndUpdateExtensionAsync(ManagedExtension entry)
        {
            if (entry == null || entry.Record == null || string.IsNullOrWhiteSpace(entry.Record.RepoUrl)) return;
            string id = entry.Record.Id;
            if (!_updatingExtensionIds.Add(id)) return;
            RebuildExtensionsSidebar();
            try
            {
                Log("INFO", "Checking GitHub updates for " + entry.Record.Name + "...");
                var check = await ExtensionInstaller.CheckForUpdateAsync(entry.Record.RepoUrl, entry.Record.Version, _shutdownCts.Token);
                if (_closed || _extensionManager == null || _extensionManager.Find(id) == null) return;

                if (!string.IsNullOrEmpty(check.Error))
                {
                    MessageBox.Show(this, "Update check failed:\n" + check.Error, "Check for Updates", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!check.IsNewer)
                {
                    MessageBox.Show(this,
                        string.Format("{0} is already up to date (v{1}, latest on GitHub: v{2}).",
                            entry.Record.Name, entry.Record.Version, check.LatestVersion ?? entry.Record.Version),
                        "Up to Date",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                Log("INFO", string.Format("Downloading {0} v{1}...", entry.Record.Name, check.LatestVersion));
                var staged = await ExtensionInstaller.StageFromAllowedZipUrlAsync(check.DownloadUrl, entry.Record.RepoUrl, _shutdownCts.Token);
                if (!_closed && _extensionManager != null && _extensionManager.Find(id) != null)
                    ConfirmAndInstallStagedPackage(staged, expectedExtensionId: id);
                else
                    staged.Dispose();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_closed)
                    MessageBox.Show(this, "Download failed:\n" + ex.Message, "Update Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _updatingExtensionIds.Remove(id);
                if (!_closed) RebuildExtensionsSidebar();
            }
        }

        private void ConfirmUninstallExtension(ManagedExtension entry)
        {
            if (entry == null || entry.Record == null) return;
            DesktopCard card = Card;
            bool onCard = card != null && card.ExtensionIds.Contains(entry.Record.Id, StringComparer.OrdinalIgnoreCase);
            if (onCard && _background.IsRunning)
            {
                MessageBox.Show(this, entry.Record.Name + " is running on the card \"" + card.Name + "\". Stop the card first.",
                    "Uninstall Extension", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var res = MessageBox.Show(
                this,
                string.Format("Uninstall '{0}'?\nThis removes the extension files and its saved configuration folder cleanly.", entry.Record.Name) +
                    (onCard ? "\nIt also removes it and its settings from the card \"" + card.Name + "\"." : ""),
                "Uninstall Extension",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;

            string err;
            if (!_extensionManager.Uninstall(entry.Record.Id, out err))
            {
                MessageBox.Show(this, err ?? "Failed to uninstall extension.", "Uninstall Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                SyncSelectedExtensionUi();
                return;
            }

            RemoveFromCard(entry.Record.Id);
            if (string.Equals(_selectedExtensionId, entry.Record.Id, StringComparison.OrdinalIgnoreCase))
                _selectedExtensionId = _extensionManager.Extensions.Count > 0 ? _extensionManager.Extensions[0].Record.Id : null;
            SyncSelectedExtensionUi();
        }

        private void RestartRoMultiForExtensions()
        {
            AwaitUi(RestartForExtensionsAsync());
        }

        private async Task RestartForExtensionsAsync()
        {
            if (!await StopBackgroundFirstAsync("restart RoMulti")) return;
            if (!RestartSelf(null, asAdmin: false))
                MessageBox.Show(this, "Could not restart RoMulti automatically. Please close and reopen RoMulti manually.", "Restart Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
