using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace RoMulti
{
    // The card with the background desktop in the Desktops tab.
    public sealed partial class MainWindow
    {
        private const string TestedFischMacro = "1.0.13";
        private static readonly BackgroundPhase[] StartSteps =
        {
            BackgroundPhase.OpeningDesktop, BackgroundPhase.Preparing, BackgroundPhase.OpeningRoMulti,
            BackgroundPhase.OpeningRoblox, BackgroundPhase.Ready
        };
        private static readonly string[] StartStepNames = { "Opening desktop", "Preparing", "Opening RoMulti", "Opening Roblox", "Ready" };

        private readonly string _cardsRoot = DesktopCardStore.DefaultRoot();
        private List<DesktopCard> _cards = new List<DesktopCard>();
        private BackgroundDesktop _background;
        private BackgroundSetupStatus _setup;
        private bool _cardSelected, _cardBusy, _minimizeAgain, _leaveBackground;
        private string _cardNote = "";
        private Window _backgroundWindow; // while popped out
        private WindowState _shownState = WindowState.Normal;

        private StackPanel _cardsPanel;
        private Border _cardPage;
        private Border _cardPill;
        private TextBlock _cardPillText, _cardTitle, _cardFacts, _cardMessage, _cardSteps, _cardPlaceholder;
        private StackPanel _cardActions;
        private WrapPanel _cardFooter, _cardExtensions;
        private Border _cardFirstSteps;
        private BackgroundViewFrame _cardView;
        private Button _cardStart, _cardMacro, _cardPop, _cardStop, _cardDelete, _cardRepair, _cardUnsetup;

        private DesktopCard Card { get { return _cards.FirstOrDefault(x => x.IsBackground); } }

        // --- Start of RoMulti ---

        // Before the extensions start: one that takes the mouse must not start here and on the card.
        private void LoadCards()
        {
            string problem;
            _cards = DesktopCardStore.Load(_cardsRoot, out problem);
            if (problem != null) Log("WARN", problem);
            _background = new BackgroundDesktop(LogFromAnyThread);
            _background.Changed += UpdateCard;
            _background.Notify += TellAboutBackground;
            if (Card != null) _background.FindLeftover();
            RebuildCards();
        }

        private void AssignMouseExtensions()
        {
            if (Card == null || _extensionManager == null) return;
            foreach (string id in Card.ExtensionIds.Where(ExtensionPolicy.TakesMouse))
                _extensionManager.SetRunningOnCard(id, Card.Name);
        }

        private async Task ReadSetupAsync()
        {
            _setup = await Task.Run(() => BackgroundSetup.ReadStatus());
            if (_closed) return;
            if (!_setup.IsProtected) Log("WARN", _setup.Problem);
            UpdateCard();
        }

        private void SaveCards()
        {
            if (!DesktopCardStore.Save(_cardsRoot, _cards)) Log("WARN", "Could not save the desktop cards.");
        }

        // --- Sidebar ---

        private UIElement BuildCardsSection()
        {
            var box = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            box.Children.Add(new TextBlock
            {
                Text = "Background desktop",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(2, 0, 2, 8)
            });
            _cardsPanel = new StackPanel();
            box.Children.Add(_cardsPanel);
            return box;
        }

        private void RebuildCards()
        {
            if (_cardsPanel == null) return;
            _cardsPanel.Children.Clear();
            DesktopCard card = Card;
            if (card == null)
            {
                var add = CreateButton("Add background desktop", Icons.Plus, BgElevated, AccentBlue, BorderSubtle);
                add.Padding = new Thickness(10, 7, 10, 7);
                add.ToolTip = "A second desktop inside RoMulti: one account keeps fishing there while you use this PC";
                add.Click += (s, e) => ShowAddCardDialog();
                _cardsPanel.Children.Add(add);
                SelectCard(false);
                return;
            }

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = card.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock { FontSize = 11.5, Foreground = TextSecondary, TextTrimming = TextTrimming.CharacterEllipsis });
            var tile = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 8, 10, 8),
                Cursor = Cursors.Hand,
                Child = stack
            };
            tile.MouseLeftButtonUp += (s, e) => SelectCard(true);
            _cardsPanel.Children.Add(tile);
            RebuildCardExtensions();
            UpdateCard();
        }

        private void SelectCard(bool selected)
        {
            selected = selected && Card != null;
            if (_cardPage == null) return;
            bool changed = _cardSelected != selected;
            _cardSelected = selected;
            _cardPage.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            _stageCard.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
            if (changed && selected) SuspendStage();
            else if (changed) ResumeStage();
            UpdateCard();
        }

        // --- Page of the card ---

        private Border BuildCardPage()
        {
            var page = new Grid();
            for (int i = 0; i < 7; i++)
                page.RowDefinitions.Add(new RowDefinition { Height = i == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });

            _cardPillText = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            _cardPill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 10, 0),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _cardPillText
            };
            _cardTitle = CardText(13.5, TextPrimary);
            _cardTitle.FontWeight = FontWeights.SemiBold;
            _cardTitle.TextWrapping = TextWrapping.NoWrap;
            _cardTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            _cardTitle.VerticalAlignment = VerticalAlignment.Center;
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(_cardPill);
            left.Children.Add(_cardTitle);

            _cardActions = new StackPanel { Orientation = Orientation.Horizontal };
            _cardStart = CardButton("Start", ActionBlue, Brushes.White, ActionBlue, "Open the background desktop and Roblox in it", () => AwaitUi(StartCardAsync()));
            _cardMacro = CardButton("Macro window", BgElevated, TextPrimary, BorderSubtle, "Show or hide the pages and settings of this card's extensions, inside the background desktop", () => _background.ToggleMacroWindow());
            _cardPop = CardButton("Pop out", BgElevated, TextPrimary, BorderSubtle, "Show the background desktop in its own window", () => PopOutBackground(_backgroundWindow == null));
            _cardStop = CardButton("Stop", Brushes.Transparent, StatusRed, Brushes.Transparent, "Close the background desktop and the Roblox in it", ConfirmStopCard);
            AddRow(page, MakeHeaderGrid(left, _cardActions, new Thickness(2, 0, 2, 6)), 0);

            _cardFacts = CardText(12, TextSecondary);
            AddRow(page, _cardFacts, 1);
            _cardSteps = CardText(12, TextSecondary);
            AddRow(page, _cardSteps, 2);
            _cardMessage = CardText(12, StatusAmber);
            AddRow(page, _cardMessage, 3);
            _cardFirstSteps = BuildFirstSteps();
            AddRow(page, _cardFirstSteps, 4);

            var stage = new Grid();
            _cardPlaceholder = CardText(13, TextSecondary);
            _cardPlaceholder.TextAlignment = TextAlignment.Center;
            _cardPlaceholder.MaxWidth = 440;
            _cardPlaceholder.VerticalAlignment = VerticalAlignment.Center;
            _cardPlaceholder.HorizontalAlignment = HorizontalAlignment.Center;
            stage.Children.Add(_cardPlaceholder);
            _cardView = new BackgroundViewFrame();
            stage.Children.Add(_cardView);
            AddRow(page, new Border { Background = BgCanvas, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 4, 0, 0), Child = stage }, 5);

            _cardFooter = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            _cardExtensions = new WrapPanel { Margin = new Thickness(0, 0, 10, 0) };
            _cardFooter.Children.Add(_cardExtensions);
            _cardRepair = CardButton("Repair", StatusAmberBg, StatusAmber, StatusAmber, "Put the Windows settings for the background desktop right again (administrator)", () => AwaitUi(ChangeSetupAsync("repair")), _cardFooter);
            _cardUnsetup = CardButton("Remove setup", BgElevated, TextSecondary, BorderSubtle, "Put the Windows settings back as they were before (administrator)", ConfirmRemoveSetup, _cardFooter);
            _cardDelete = CardButton("Delete card", BgElevated, TextSecondary, BorderSubtle, "Delete this card and its own extension settings", ConfirmDeleteCard, _cardFooter);
            AddRow(page, _cardFooter, 6);

            _cardPage = CreateSurfaceCard(page, new Thickness(12), new Thickness(0));
            _cardPage.Visibility = Visibility.Collapsed;
            return _cardPage;
        }

        private static void AddRow(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        private static TextBlock CardText(double size, Brush color)
        {
            return new TextBlock { FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 4) };
        }

        private Button CardButton(string text, Brush bg, Brush fg, Brush border, string tip, Action click, Panel panel = null)
        {
            var button = CreateButton(text, bg, fg, border);
            button.Margin = new Thickness(0, 0, 6, 0);
            button.ToolTip = tip;
            button.Click += (s, e) => click();
            (panel ?? _cardActions).Children.Add(button);
            return button;
        }

        private Border BuildFirstSteps()
        {
            var close = CreateButton("Got it", BgElevated, TextPrimary, BorderSubtle);
            close.VerticalAlignment = VerticalAlignment.Top;
            close.Click += (s, e) =>
            {
                Card.FirstStepsClosed = true;
                SaveCards();
                UpdateCard();
            };
            var text = new TextBlock
            {
                Text = "First time: 1. Join Fisch below.  2. Click Macro window.  3. Press F8 and place the box on the fish bar.  4. Press F6 to start fishing.\n" +
                    "This screen is smaller than yours, so the box from your own desktop does not fit here.",
                FontSize = 12,
                Foreground = TextPrimary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var row = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close);
            row.Children.Add(text);
            return new Border
            {
                Background = AccentBlueBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 2, 0, 4),
                Child = row
            };
        }

        private void RebuildCardExtensions()
        {
            if (_cardExtensions == null) return;
            _cardExtensions.Children.Clear();
            DesktopCard card = Card;
            if (card == null) return;
            if (_extensionManager != null)
                foreach (var entry in _extensionManager.Extensions)
                {
                    string id = entry.Record.Id;
                    var tick = CreateModernSwitch(entry.Record.Name, card.ExtensionIds.Contains(id, StringComparer.OrdinalIgnoreCase),
                        "Run this extension for the Roblox on this card, with its own settings");
                    tick.Margin = new Thickness(0, 0, 12, 0);
                    tick.Click += (s, e) =>
                    {
                        if (!TickExtension(id, tick.IsChecked == true)) tick.IsChecked = tick.IsChecked != true;
                    };
                    _cardExtensions.Children.Add(tick);
                }
            var awake = CreateModernSwitch("Keep PC awake", card.KeepAwake, "The PC does not go to sleep while the background desktop runs. The screen may still turn off.");
            awake.Click += (s, e) =>
            {
                card.KeepAwake = awake.IsChecked == true;
                SaveCards();
                KeepAwake();
            };
            _cardExtensions.Children.Add(awake);
        }

        private void UpdateCard()
        {
            if (_closed || _background == null || _cardPage == null) return;
            DesktopCard card = Card;
            BackgroundPhase phase = _background.Phase;
            PlaceBackgroundView();
            KeepAwake();
            ReturnMouseExtensions();
            if (card == null) return;

            string state = DescribeState(phase);
            bool good = phase == BackgroundPhase.Ready && Macro() != MacroState.Stopped;
            bool bad = phase == BackgroundPhase.Failed || phase == BackgroundPhase.Leftover || (_setup != null && !_setup.IsProtected);
            var tile = _cardsPanel.Children.Count > 0 ? _cardsPanel.Children[0] as Border : null;
            if (tile != null)
            {
                tile.Background = _cardSelected ? AccentBlueBg : BgElevated;
                tile.BorderBrush = _cardSelected ? AccentBlue : BorderSubtle;
                var line = (TextBlock)((StackPanel)tile.Child).Children[1];
                line.Text = state;
                line.Foreground = bad ? StatusRed : good ? StatusGreen : TextSecondary;
            }
            if (!_cardSelected) return;

            SetPillStyle(_cardPill, _cardPillText, state,
                bad ? StatusRedBg : good ? StatusGreenBg : BgElevated,
                bad ? StatusRed : good ? StatusGreen : TextSecondary,
                bad ? StatusRed : good ? StatusGreen : BorderSubtle);
            _cardTitle.Text = card.Name;
            bool running = _background.IsRunning, ready = phase == BackgroundPhase.Ready;
            bool needsRoblox = ready && _background.Status != null && _background.Status.RobloxPid == 0;
            bool setupMissing = _setup != null && !_setup.IsSetUp && string.IsNullOrEmpty(_setup.Problem);
            _cardStart.Content = needsRoblox ? "Open Roblox" : phase == BackgroundPhase.Leftover ? "Show" : setupMissing ? "Set up" : "Start";
            Show(_cardStart, (!running && (_setup == null || _setup.IsProtected)) || needsRoblox || phase == BackgroundPhase.Leftover);
            _cardStart.IsEnabled = !_cardBusy;
            Show(_cardMacro, ready);
            Show(_cardPop, _background.View != null);
            _cardPop.Content = _backgroundWindow == null ? "Pop out" : "Put back";
            Show(_cardStop, running && phase != BackgroundPhase.Stopping);
            Show(_cardDelete, !running);
            Show(_cardRepair, !running && _setup != null && !string.IsNullOrEmpty(_setup.Problem));
            Show(_cardUnsetup, !running && _setup != null && (_setup.IsSetUp || !string.IsNullOrEmpty(_setup.Problem)));
            _cardRepair.IsEnabled = _cardUnsetup.IsEnabled = _cardDelete.IsEnabled = !_cardBusy;

            SetText(_cardFacts, ready ? DescribeUse() : "");
            int step = Array.IndexOf(StartSteps, phase);
            SetText(_cardSteps, step < 0 || ready ? "" : string.Join("  →  ", StartStepNames.Select((x, i) => i == step ? x + "…" : x)));
            string message = !string.IsNullOrEmpty(_background.Message) ? _background.Message
                : _cardNote.Length > 0 ? _cardNote : _setup == null || running ? "" : _setup.Problem;
            if (ready && _background.Status != null && _background.Status.ExtensionErrors.Length > 0)
                message = string.Join("\n", _background.Status.ExtensionErrors);
            SetText(_cardMessage, message);
            _cardMessage.Foreground = step >= 0 && !ready ? TextSecondary : StatusAmber;
            Show(_cardFirstSteps, ready && !card.FirstStepsClosed && card.ExtensionIds.Any(ExtensionPolicy.TakesMouse));
            _cardPlaceholder.Text = _backgroundWindow != null ? "The background desktop is in its own window."
                : phase == BackgroundPhase.Leftover ? ""
                : "One account keeps playing here with its own macro, while you use your mouse, keyboard and other games as usual.\n\n" +
                    "All desktops share one Roblox login: start the account for this card first, then switch account for your own Roblox.";
        }

        private static void Show(UIElement element, bool visible)
        {
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetText(TextBlock block, string text)
        {
            block.Text = text;
            Show(block, text.Length > 0);
        }

        private MacroState Macro()
        {
            return SessionRules.Macro(_background.Status == null ? -1 : _background.Status.SecondsSinceMacro);
        }

        private string DescribeState(BackgroundPhase phase)
        {
            switch (phase)
            {
                case BackgroundPhase.Off: return _setup != null && !_setup.IsProtected ? "Needs repair" : "Not running";
                case BackgroundPhase.Failed: return "Not started";
                case BackgroundPhase.Leftover: return "Still open";
                case BackgroundPhase.Stopping: return "Stopping…";
                case BackgroundPhase.Reconnecting: return "Reconnecting…";
                case BackgroundPhase.Ready:
                    if (_background.Status == null || _background.Status.RobloxPid == 0) return "Roblox is closed";
                    if (!_background.Status.InputReady) return "Paused by a Windows screen";
                    if (_background.Roblox != null && _background.Roblox.IsDisconnected) return "Disconnected";
                    MacroState macro = Macro();
                    return macro == MacroState.Working ? "Macro working"
                        : macro == MacroState.Stopped ? "No clicks for " + _background.Status.SecondsSinceMacro / 60 + " min"
                        : "Running";
                default: return "Starting…";
            }
        }

        private string DescribeUse()
        {
            var parts = new List<string>();
            if (_background.Roblox != null)
                parts.Add(string.Format(CultureInfo.InvariantCulture, "Roblox {0:0.0} GB  ·  CPU {1:0} %",
                    _background.Roblox.MemoryMB / 1024, _background.Roblox.CpuPercent));
            if (_background.FreeGb > 0)
                parts.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.0} GB RAM free", _background.FreeGb));
            int seconds = _background.Status == null ? -1 : _background.Status.SecondsSinceMacro;
            if (seconds >= 0 && seconds < 60) parts.Add("last macro click " + seconds + " s ago");
            return string.Join("  ·  ", parts);
        }

        // --- What the buttons do ---

        private void ShowAddCardDialog()
        {
            if (DesktopCardStore.CouldNotRead(_cardsRoot))
            {
                string problem;
                _cards = DesktopCardStore.Load(_cardsRoot, out problem);
                if (DesktopCardStore.CouldNotRead(_cardsRoot))
                {
                    MessageBox.Show(this, problem + "\n\nNothing was changed. Close programs that use the file, then try again.", "Add background desktop", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (Card != null)
                {
                    AssignMouseExtensions();
                    _background.FindLeftover();
                    RebuildCards();
                    SelectCard(true);
                    return;
                }
            }
            var body = new StackPanel();
            body.Children.Add(CardText(13, TextPrimary, "Name"));
            var name = CreateThemedTextBox("Background");
            name.MaxLength = 40;
            name.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(name);
            body.Children.Add(CardText(12, TextSecondary,
                "RoMulti opens a second, small desktop for one Roblox. Its macro clicks there and never on your own screen.\n\n" +
                "All desktops share one Roblox login, and one account cannot play in two places. Start the account for this card first, then switch account for your own Roblox."));
            ShowModalInputDialog("Add background desktop", 440, body, "Add", () => { name.Focus(); name.SelectAll(); }, () =>
            {
                string text = name.Text.Trim();
                if (text.Length == 0) return false;
                AddCard(text, true);
                return true;
            });
        }

        private static TextBlock CardText(double size, Brush color, string text)
        {
            var block = CardText(size, color);
            block.Text = text;
            return block;
        }

        private void AddCard(string name, bool select)
        {
            _cards.Add(new DesktopCard { Id = DesktopCardStore.NewId(), Name = name, IsBackground = true, KeepAwake = true });
            SaveCards();
            RebuildCards();
            if (select) SelectCard(true);
        }

        private bool TickExtension(string id, bool on)
        {
            DesktopCard card = Card;
            var entry = _extensionManager.Find(id);
            if (card == null || entry == null) return false;
            if (on)
            {
                if (ExtensionPolicy.TakesMouse(id) && IsExtensionBusy(entry) &&
                    MessageBox.Show(this, entry.Record.Name + " is running on your own desktop right now. It takes the mouse, so it can run in one place only.\n\nStop it there and use it on this card?",
                        "Use on this card", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
                string error = DesktopCardStore.CopySettingsOnce(ExtensionInstaller.GetDefaultExtensionsRoot(), _cardsRoot, card, id);
                if (error != null)
                {
                    MessageBox.Show(this, error, "Use on this card", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
                if (!card.ExtensionIds.Contains(id, StringComparer.OrdinalIgnoreCase)) card.ExtensionIds.Add(id);
                if (ExtensionPolicy.TakesMouse(id) && ExtensionInstaller.IsVersionNewer(TestedFischMacro, entry.Record.Version))
                    _cardNote = entry.Record.Name + " " + entry.Record.Version + " was not tested here. Update it to " + TestedFischMacro + " or newer in the Extensions tab.";
            }
            else
            {
                card.ExtensionIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
                _cardNote = "";
            }
            SaveCards();
            // Stop it in one place before it starts in the other.
            if (on && ExtensionPolicy.TakesMouse(id)) _extensionManager.SetRunningOnCard(id, card.Name);
            SyncSelectedExtensionUi();
            UpdateCard();
            return true;
        }

        // Back to the main desktop only when it is sure that it no longer runs in the background.
        private void ReturnMouseExtensions()
        {
            if (_extensionManager == null) return;
            DesktopCard card = Card;
            var back = _extensionManager.Extensions.Where(x => x.CardName != null && !_background.MayRunExtension(x.Record.Id) &&
                (card == null || !card.ExtensionIds.Contains(x.Record.Id, StringComparer.OrdinalIgnoreCase))).Select(x => x.Record.Id).ToList();
            if (back.Count == 0) return;
            foreach (string id in back) _extensionManager.SetRunningOnCard(id, null);
            SyncSelectedExtensionUi();
        }

        private void RemoveFromCard(string id)
        {
            DesktopCard card = Card;
            if (card == null || !card.ExtensionIds.Contains(id, StringComparer.OrdinalIgnoreCase)) return;
            card.ExtensionIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            SaveCards();
            string error = DesktopCardStore.DeleteExtensionData(_cardsRoot, card.Id, id);
            if (error != null) Log("WARN", "Some settings on the card could not be deleted: " + error);
        }

        private static bool IsExtensionBusy(ManagedExtension entry)
        {
            try { return entry.Instance != null && entry.Instance.HasActiveBackgroundWork; }
            catch (Exception) { return false; } // the extension's own fault; the manager reports it
        }

        private async Task StartCardAsync()
        {
            DesktopCard card = Card;
            if (card == null || _cardBusy) return;
            if (_background.Phase == BackgroundPhase.Leftover) { _background.Adopt(card); return; }
            if (_background.IsRunning) { _background.OpenRoblox(); return; }

            _cardBusy = true;
            _cardNote = "";
            UpdateCard();
            try
            {
                StartCheck check = await Task.Run(() => BackgroundDesktop.CheckStart());
                if (_closed) return;
                if (check.NeedsSetup)
                {
                    if (ShowSetupDialog()) await ChangeSetupAsync("enable");
                    return;
                }
                if (!check.Allowed)
                {
                    _cardNote = check.Text;
                    _background.FindLeftover();
                    await ReadSetupAsync();
                    return;
                }
                if (check.Warn && MessageBox.Show(this, check.Text + "\n\nStart anyway?", "Start " + card.Name,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                foreach (string id in card.ExtensionIds.ToList())
                {
                    string error = DesktopCardStore.CopySettingsOnce(ExtensionInstaller.GetDefaultExtensionsRoot(), _cardsRoot, card, id);
                    if (error == null) continue;
                    _cardNote = error;
                    return;
                }
                _background.Start(card);
            }
            catch (Exception ex)
            {
                _cardNote = "Start failed: " + ex.Message;
                Log("ERR", _cardNote);
            }
            finally
            {
                _cardBusy = false;
                UpdateCard();
            }
        }

        private void ConfirmStopCard()
        {
            if (MessageBox.Show(this, "Stop the background desktop? Roblox and the macro in it are closed.", "Stop " + Card.Name,
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) _background.Stop();
        }

        private void ConfirmDeleteCard()
        {
            DesktopCard card = Card;
            if (card == null || _background.IsRunning) return;
            string setup = _setup != null && _setup.IsSetUp
                ? "\n\nThe Windows settings for it stay on. If you do not need them any more, choose No and use Remove setup first." : "";
            if (MessageBox.Show(this, "Delete the card \"" + card.Name + "\" and its own extension settings?\nThe settings in the Extensions tab stay as they are." + setup,
                "Delete card", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _cards.Remove(card);
            SaveCards();
            string error = DesktopCardStore.DeleteCard(_cardsRoot, card.Id);
            if (error != null) Log("WARN", "Some files of the card could not be deleted: " + error);
            foreach (string id in card.ExtensionIds.Where(ExtensionPolicy.TakesMouse)) _extensionManager.SetRunningOnCard(id, null);
            _cardNote = "";
            SyncSelectedExtensionUi();
            RebuildCards();
        }

        private bool ShowSetupDialog()
        {
            var body = new StackPanel();
            body.Children.Add(CardText(12.5, TextPrimary,
                "The background desktop is a feature that is already in Windows. RoMulti turns it on once:\n\n" +
                "1. Windows may open a second desktop for you on this PC.\n" +
                "2. Remote Desktop is turned on, because that second desktop needs it.\n" +
                "3. Windows Firewall blocks Remote Desktop for every other device, so only this PC can use it.\n\n" +
                "Windows asks for administrator permission now. After that RoMulti needs none. Remove setup puts everything back as it was."));
            body.Children.Add(CardText(12.5, TextSecondary,
                "Good to know: if you sign in to Windows with a PIN, Windows asks for your account password at each Start. Sign in with the password and it does not ask. RoMulti never sees or saves it."));
            bool go = false;
            ShowModalInputDialog("Set up the background desktop", 500, body, "Set up", null, () => go = true);
            return go;
        }

        private void ConfirmRemoveSetup()
        {
            if (MessageBox.Show(this, "Put the Windows settings back as they were before the setup? The card stays, but needs a new setup before the next Start.",
                "Remove setup", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) AwaitUi(ChangeSetupAsync("remove"));
        }

        private async Task ChangeSetupAsync(string verb)
        {
            _cardBusy = true;
            _cardNote = "Waiting for Windows…";
            UpdateCard();
            try
            {
                int result = await Task.Run(() => BackgroundSetup.RequestElevated(verb));
                _cardNote = DescribeSetupResult(verb, result);
            }
            catch (Exception ex) { _cardNote = "The Windows settings were not changed: " + ex.Message; }
            _cardBusy = false;
            if (_closed) return;
            Log("INFO", _cardNote);
            await ReadSetupAsync();
        }

        private static string DescribeSetupResult(string verb, int result)
        {
            switch (result)
            {
                case BackgroundSetup.Ok:
                    return verb == "remove" ? "The Windows settings are back as they were." : "Set up. You can start the background desktop now.";
                case BackgroundSetup.Declined: return "Nothing was changed: administrator permission was not given.";
                case BackgroundSetup.FirewallOff: return "The background desktop is not set up, because Windows Firewall is off. Turn it on, so that other devices can be kept out, then try again.";
                case BackgroundSetup.SessionRunning: return "Stop the background desktop first.";
                case BackgroundSetup.FailedStillOn:
                    return "Windows did not accept all changes and Remote Desktop is still on. Other devices stay blocked. Use Remove setup to try again.";
                default: return verb == "remove" ? "Some Windows settings could not be put back. Try Remove setup again." : "Windows did not accept the changes. Everything was put back.";
            }
        }

        // --- The view: on the stage or in its own window ---

        private void PlaceBackgroundView()
        {
            BackgroundView view = _background.View;
            var popFrame = _backgroundWindow == null ? null : (BackgroundViewFrame)_backgroundWindow.Content;
            if (view == null)
            {
                _cardView.Child = null;
                if (popFrame != null) CloseBackgroundWindow(popFrame);
                return;
            }
            if (popFrame == null && _cardView.Child != view.Element)
            {
                _cardView.Child = view.Element;
                if (Card != null && Card.PoppedOut)
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (_background.View == view) PopOutBackground(true); }));
            }
            // Hidden before anything minimizes: a minimized view stops the macro.
            view.SetVisible(_backgroundWindow != null || (IsDashboardVisible && !_minimizeAgain));
        }

        private void PopOutBackground(bool out_)
        {
            if (Card == null || _background.View == null) return;
            if (Card.PoppedOut != out_)
            {
                Card.PoppedOut = out_;
                SaveCards();
            }
            if (out_ == (_backgroundWindow != null)) return;
            if (!out_)
            {
                CloseBackgroundWindow((BackgroundViewFrame)_backgroundWindow.Content);
                UpdateCard();
                return;
            }
            _cardView.Child = null;
            var window = new Window
            {
                Title = Card.Name + " — RoMulti",
                Icon = Icon,
                Width = 1000,
                Height = 603,
                Background = BgCanvas,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new BackgroundViewFrame { Child = _background.View.Element }
            };
            window.SourceInitialized += (s, e) =>
            {
                IntPtr handle = new WindowInteropHelper(window).Handle;
                NativeMethods.SetTitleBarTheme(handle, _darkTheme);
                HwndSource.FromHwnd(handle).AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg != NativeMethods.WM_SYSCOMMAND || (wParam.ToInt64() & 0xFFF0) != NativeMethods.SC_MINIMIZE) return IntPtr.Zero;
                    handled = true;
                    PopOutBackground(false);
                    return IntPtr.Zero;
                });
            };
            window.StateChanged += (s, e) =>
            {
                if (window.WindowState == WindowState.Minimized)
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        window.WindowState = WindowState.Normal; // a view that stays minimized stops the macro
                        PopOutBackground(false);
                    }));
            };
            window.Closing += (s, e) =>
            {
                if (_backgroundWindow != window) return;
                e.Cancel = true; // the view goes back first
                Dispatcher.BeginInvoke(new Action(() => PopOutBackground(false)));
            };
            _backgroundWindow = window;
            window.Show();
            UpdateCard();
        }

        private void CloseBackgroundWindow(BackgroundViewFrame frame)
        {
            var window = _backgroundWindow;
            _backgroundWindow = null;
            HideBackgroundView();
            frame.Child = null;
            if (_background.View != null) _cardView.Child = _background.View.Element;
            window.Close();
        }

        private void HideBackgroundView()
        {
            if (_background != null && _background.View != null && _backgroundWindow == null) _background.View.SetVisible(false);
        }

        // The minimize button and the taskbar ask first; then the view can be hidden in time.
        private bool MinimizeAfterHidingView()
        {
            if (_background == null || _background.View == null || _backgroundWindow != null) return false;
            _minimizeAgain = true;
            PlaceBackgroundView();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                WindowState = WindowState.Minimized;
                _minimizeAgain = false;
            }));
            return true;
        }

        // Win+D and similar do not ask: go back, hide the view, minimize again.
        private bool UndoSuddenMinimize()
        {
            if (WindowState != WindowState.Minimized || _minimizeAgain) return false;
            if (_background == null || _background.View == null || _backgroundWindow != null || !_background.View.IsVisible) return false;
            _minimizeAgain = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                WindowState = _shownState;
                MinimizeAfterHidingView();
            }));
            return true;
        }

        // --- While it runs ---

        private void KeepAwake()
        {
            bool on = _background.IsRunning && _background.Phase != BackgroundPhase.Leftover && Card != null && Card.KeepAwake;
            NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS | (on ? NativeMethods.ES_SYSTEM_REQUIRED : 0));
        }

        private void TellAboutBackground(string text)
        {
            if (_closed) return;
            string name = Card == null ? "Background" : Card.Name;
            Log("WARN", name + ": " + text);
            if (_trayIcon != null) _trayIcon.ShowBalloonTip(4000, "RoMulti — " + name, text, Forms.ToolTipIcon.Warning);
            if (_disconnectAlertsToggle != null && _disconnectAlertsToggle.IsChecked == true)
                RobloxLogWatcher.SendDiscordAlertAsync(_discordWebhookUrl, "RoMulti — " + name, text);
        }

        // Exiting without the view would leave a desktop that nobody sees. True: RoMulti may go on.
        private async Task<bool> StopBackgroundFirstAsync(string action)
        {
            if (_background == null || !_background.IsRunning) return true;
            if (MessageBox.Show(this, "The background desktop is still open. Stop it and " + action + "?\nRoblox and the macro in it are closed.",
                "RoMulti", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
            if (_background.IsRunning) await _background.StopAsync("");
            if (!_background.IsRunning) return true;
            _leaveBackground = MessageBox.Show(this, "Windows did not close the background desktop. " + char.ToUpper(action[0]) + action.Substring(1) + " anyway?\nIt closes by itself after about 10 minutes, or when you restart the PC.",
                "RoMulti", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
            return _leaveBackground;
        }

        private async Task CloseAfterBackgroundAsync()
        {
            bool stopped = false;
            try { stopped = await StopBackgroundFirstAsync("exit RoMulti"); }
            finally
            {
                _waitingToClose = false;
                _isExiting = stopped;
            }
            if (stopped) Close();
        }
    }
}
