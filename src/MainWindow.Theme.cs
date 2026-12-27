using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace RoMulti
{
    public sealed partial class MainWindow
    {
        private static readonly FontFamily AppFont = ThemePalette.AppFont;
        private static readonly FontFamily MonoFont = new FontFamily("Consolas");
        private static readonly SolidColorBrush ActionBlue = MakeColorBrush("#2563EB");

        private readonly ThemePalette _palette = new ThemePalette();
        private ControlTemplate _modernSwitchTemplate;
        private Style _segmentOptionStyle;
        private readonly SolidColorBrush BgCanvas;
        private readonly SolidColorBrush BgSurface;
        private readonly SolidColorBrush BgElevated;
        private readonly SolidColorBrush BgHover;
        private readonly SolidColorBrush BorderSubtle;
        private readonly SolidColorBrush TextPrimary;
        private readonly SolidColorBrush TextSecondary;
        private readonly SolidColorBrush AccentBlue;
        private readonly SolidColorBrush AccentBlueBg;
        private readonly SolidColorBrush TealAccent;
        private readonly SolidColorBrush TealBg;
        private readonly SolidColorBrush StatusGreen;
        private readonly SolidColorBrush StatusGreenBg;
        private readonly SolidColorBrush StatusAmber;
        private readonly SolidColorBrush StatusAmberBg;
        private readonly SolidColorBrush StatusRed;
        private readonly SolidColorBrush StatusRedBg;
        private bool _darkTheme;

        private static SolidColorBrush MakeColorBrush(string value)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return brush;
        }

        private void ApplyTheme(bool dark)
        {
            _darkTheme = dark;
            _palette.Apply(dark);

            NativeMethods.SetTitleBarTheme(new WindowInteropHelper(this).Handle, dark);
            NotifyExtensionsThemeChanged();
        }

        private static bool ReadDarkTheme()
        {
            return !string.Equals(ReadStringSetting("Theme", "Dark"), "Light", StringComparison.Ordinal);
        }

        private static object ReadRegValue(string name)
        {
            return AppRegistry.ReadValue(name);
        }

        private void SaveRegValue(string name, object value, RegistryValueKind kind)
        {
            if (!AppRegistry.WriteValue(name, value, kind))
                Log("WARN", "Could not save setting: " + name);
        }

        private static bool ReadBoolSetting(string name, bool defaultValue)
        {
            object val = ReadRegValue(name);
            if (val is int) return ((int)val) != 0;
            var str = val as string;
            if (string.Equals(str, "1", StringComparison.Ordinal) ||
                string.Equals(str, "true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(str, "0", StringComparison.Ordinal) ||
                string.Equals(str, "false", StringComparison.OrdinalIgnoreCase))
                return false;
            return defaultValue;
        }

        private void SaveBoolSetting(string name, bool value)
        {
            SaveRegValue(name, value ? 1 : 0, RegistryValueKind.DWord);
        }

        private static string ReadStringSetting(string name, string defaultValue)
        {
            var val = ReadRegValue(name) as string;
            return string.IsNullOrEmpty(val) ? defaultValue : val;
        }

        private void SaveStringSetting(string name, string value)
        {
            SaveRegValue(name, value ?? "", RegistryValueKind.String);
        }

        private static int ReadIntSetting(string name, int defaultValue)
        {
            object val = ReadRegValue(name);
            if (val is int) return (int)val;
            int parsed;
            return (val is string && int.TryParse((string)val, out parsed)) ? parsed : defaultValue;
        }

        private void SaveIntSetting(string name, int value)
        {
            SaveRegValue(name, value, RegistryValueKind.DWord);
        }

        private void ChangeTheme(bool dark)
        {
            if (_darkTheme == dark) return;
            ApplyTheme(dark);
            SaveStringSetting("Theme", dark ? "Dark" : "Light");
        }

        private ToggleButton CreateModernSwitch(string label, bool isChecked, string tooltip)
        {
            if (_modernSwitchTemplate == null)
            {
                var tpl = new ControlTemplate(typeof(ToggleButton));
                var row = new FrameworkElementFactory(typeof(StackPanel));
                row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

                var track = new FrameworkElementFactory(typeof(Border));
                track.Name = "SwitchTrack";
                track.SetValue(FrameworkElement.WidthProperty, 32.0);
                track.SetValue(FrameworkElement.HeightProperty, 18.0);
                track.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
                track.SetBinding(Border.BackgroundProperty, ThemePalette.Live(BgElevated));
                track.SetBinding(Border.BorderBrushProperty, ThemePalette.Live(BorderSubtle));
                track.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                track.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                track.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));

                var knob = new FrameworkElementFactory(typeof(Border));
                knob.Name = "SwitchKnob";
                knob.SetValue(FrameworkElement.WidthProperty, 12.0);
                knob.SetValue(FrameworkElement.HeightProperty, 12.0);
                knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
                knob.SetBinding(Border.BackgroundProperty, ThemePalette.Live(TextSecondary));
                knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
                knob.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                knob.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
                track.AppendChild(knob);

                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);

                row.AppendChild(track);
                row.AppendChild(cp);
                tpl.VisualTree = row;

                var checkedTrig = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
                checkedTrig.Setters.Add(new Setter(Border.BackgroundProperty, ActionBlue, "SwitchTrack"));
                checkedTrig.Setters.Add(new Setter(Border.BorderBrushProperty, ActionBlue, "SwitchTrack"));
                checkedTrig.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.White, "SwitchKnob"));
                checkedTrig.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right, "SwitchKnob"));
                tpl.Triggers.Add(checkedTrig);
                _modernSwitchTemplate = tpl;
            }

            return new ToggleButton
            {
                Content = label,
                IsChecked = isChecked,
                Foreground = TextPrimary,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip,
                Template = _modernSwitchTemplate
            };
        }

        private static Grid MakeHeaderGrid(UIElement left, UIElement right, Thickness margin)
        {
            var g = new Grid { Margin = margin };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 1);
            g.Children.Add(left);
            g.Children.Add(right);
            return g;
        }

        private static Grid MakeEqualPairGrid(UIElement left, UIElement right, double gap, Thickness margin)
        {
            var g = new Grid { Margin = margin };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 2);
            g.Children.Add(left);
            g.Children.Add(right);
            return g;
        }

        private Border CreateSurfaceCard(UIElement child, Thickness padding, Thickness margin)
        {
            return new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = padding,
                Margin = margin,
                Child = child
            };
        }

        private ToggleButton AddSwitchSetting(
            Panel host,
            string label,
            string regKey,
            bool defaultValue,
            string tooltip,
            string onLog,
            string offLog,
            Thickness margin,
            Action<bool> onChanged)
        {
            var tb = CreateModernSwitch(label, ReadBoolSetting(regKey, defaultValue), tooltip);
            tb.Margin = margin;
            tb.Checked += (s, e) =>
            {
                SaveBoolSetting(regKey, true);
                if (!string.IsNullOrEmpty(onLog)) Log("INFO", onLog);
                if (onChanged != null) onChanged(true);
            };
            tb.Unchecked += (s, e) =>
            {
                SaveBoolSetting(regKey, false);
                if (!string.IsNullOrEmpty(offLog)) Log("INFO", offLog);
                if (onChanged != null) onChanged(false);
            };
            host.Children.Add(tb);
            return tb;
        }

        private Border CreateDivider(double top, double bottom)
        {
            return new Border
            {
                Height = 1,
                Background = BorderSubtle,
                Opacity = 0.6,
                Margin = new Thickness(0, top, 0, bottom)
            };
        }

        private Popup BuildPopupCard(UIElement target, UIElement content)
        {
            var card = new Border
            {
                Background = BgSurface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(6),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.35,
                    BlurRadius = 18,
                    ShadowDepth = 4
                },
                Child = content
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

        // Shows what a click brings: the sun in the dark theme, the moon in the light one.
        private Button BuildThemeButton()
        {
            Button button = _palette.CreateIconButton(null, "Theme");
            Action show = () =>
            {
                string name = _darkTheme ? "Switch to the light theme" : "Switch to the dark theme";
                Icons.SetGlyph(button, _darkTheme ? Icons.Sun : Icons.Moon);
                button.ToolTip = name;
                System.Windows.Automation.AutomationProperties.SetName(button, name);
            };
            button.Click += (s, e) => { ChangeTheme(!_darkTheme); show(); };
            show();
            return button;
        }

        private Button CreateButton(string text, Geometry glyph, Brush bg, Brush fg, Brush border, bool primary = false)
        {
            Button button = CreateButton(text, bg, fg, border, primary);
            Icons.SetGlyph(button, glyph);
            return button;
        }

        // For actions beside the main one: no box of its own until the mouse is on it.
        private Button CreateQuietButton(string text, Geometry glyph, Brush fg)
        {
            return CreateButton(text, glyph, Brushes.Transparent, fg, Brushes.Transparent);
        }

        private TextBlock CreateGroupLabel(string text)
        {
            return new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = TextSecondary, Margin = new Thickness(2, 0, 2, 8) };
        }

        private RadioButton CreateSegmentOption(string label, string group, bool isChecked)
        {
            if (_segmentOptionStyle == null)
            {
                var style = new Style(typeof(RadioButton));
                style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
                style.Setters.Add(new Setter(Control.ForegroundProperty, ThemePalette.Live(TextSecondary)));
                style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
                style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Medium));
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Control.ForegroundProperty, ThemePalette.Live(TextPrimary)));
                style.Triggers.Add(hover);
                var selected = new Trigger { Property = RadioButton.IsCheckedProperty, Value = true };
                selected.Setters.Add(new Setter(Control.BackgroundProperty, ThemePalette.Live(AccentBlueBg)));
                selected.Setters.Add(new Setter(Control.ForegroundProperty, ThemePalette.Live(AccentBlue)));
                selected.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
                style.Triggers.Add(selected);
                _segmentOptionStyle = style;
            }

            var option = new RadioButton
            {
                Content = label,
                GroupName = group,
                IsChecked = isChecked,
                FontSize = 13,
                MinWidth = 72,
                MinHeight = 30,
                Padding = new Thickness(13, 5, 13, 5),
                Margin = new Thickness(0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Style = _segmentOptionStyle
            };
            ApplyRoundedButtonTemplate(option);
            return option;
        }

        private static void SetButtonStyle(Button button, string text, Brush bg, Brush fg, Brush border)
        {
            if (text != null) button.Content = text;
            button.Background = bg;
            button.Foreground = fg;
            button.BorderBrush = ThemePalette.Edge(bg, fg, border);
        }

        private static void SetPillStyle(Border pill, TextBlock label, string text, Brush bg, Brush fg, Brush border)
        {
            if (text != null) label.Text = text;
            label.Foreground = fg;
            pill.Background = bg;
            pill.BorderBrush = ThemePalette.Edge(bg, fg, border);
        }

        private Border BuildSegmentedPicker<T>(
            string groupName,
            T currentValue,
            T[] values,
            string[] labels,
            string[] tooltips,
            Action<T> onSelected,
            double minHeight = 25,
            double fontSize = 11.5,
            Thickness? itemPadding = null)
        {
            var pill = new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2)
            };

            var grid = new Grid();
            for (int i = 0; i < values.Length; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Thickness pad = itemPadding.HasValue ? itemPadding.Value : new Thickness(6, 2, 6, 2);
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < values.Length; i++)
            {
                T value = values[i];
                var btn = CreateSegmentOption(labels[i], groupName, comparer.Equals(currentValue, value));
                btn.MinWidth = 0;
                btn.MinHeight = minHeight;
                btn.FontSize = fontSize;
                btn.Padding = pad;
                btn.Margin = i > 0 ? new Thickness(2, 0, 0, 0) : new Thickness(0);
                if (tooltips != null && i < tooltips.Length) btn.ToolTip = tooltips[i];
                btn.Checked += (s, e) => onSelected(value);
                Grid.SetColumn(btn, i);
                grid.Children.Add(btn);
            }

            pill.Child = grid;
            return pill;
        }

        private void ShowModalInputDialog(
            string title,
            double width,
            UIElement body,
            string saveLabel,
            Action onLoadedFocus,
            Func<bool> onSave)
        {
            var dlg = new Window
            {
                Title = title,
                Width = width,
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
            stack.Children.Add(body);

            var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancelBtn = CreateButton("Cancel", BgElevated, TextSecondary, BorderSubtle);
            cancelBtn.IsCancel = true;
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Click += (s, e) => dlg.Close();
            btnBar.Children.Add(cancelBtn);

            var saveBtn = CreateButton(saveLabel, ActionBlue, Brushes.White, ActionBlue);
            saveBtn.IsDefault = true;
            saveBtn.Click += (s, e) => { if (onSave()) dlg.Close(); };
            btnBar.Children.Add(saveBtn);

            stack.Children.Add(btnBar);
            dlg.Content = stack;
            if (onLoadedFocus != null) dlg.Loaded += (s, e) => onLoadedFocus();
            dlg.ShowDialog();
        }
    }
}
