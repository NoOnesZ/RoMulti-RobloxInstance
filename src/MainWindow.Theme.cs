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
        private static readonly FontFamily AppFont = new FontFamily("Segoe UI");
        private static readonly FontFamily MonoFont = new FontFamily("Consolas");
        private static readonly SolidColorBrush ActionBlue = MakeColorBrush("#2563EB");

        private readonly List<ThemeColor> _themeColors = new List<ThemeColor>();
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

        private sealed class ThemeColor
        {
            private readonly Color _dark;
            private readonly Color _light;
            public SolidColorBrush Brush { get; private set; }

            public ThemeColor(string dark, string light)
            {
                _dark = (Color)ColorConverter.ConvertFromString(dark);
                _light = (Color)ColorConverter.ConvertFromString(light);
                Brush = new SolidColorBrush(_dark);
            }

            public void Apply(bool dark)
            {
                Brush.Color = dark ? _dark : _light;
            }
        }

        private SolidColorBrush AddThemeColor(string dark, string light)
        {
            var color = new ThemeColor(dark, light);
            _themeColors.Add(color);
            return color.Brush;
        }

        private static SolidColorBrush MakeColorBrush(string value)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return brush;
        }

        private void ApplyTheme(bool dark)
        {
            _darkTheme = dark;
            foreach (var color in _themeColors)
                color.Apply(dark);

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

        private void RegisterGlobalDesktopStyles()
        {
            // ToolTip style
            var tooltipStyle = new Style(typeof(ToolTip));
            tooltipStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            tooltipStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            tooltipStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            tooltipStyle.Setters.Add(new Setter(Control.BackgroundProperty, BgElevated));
            tooltipStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            tooltipStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 5, 9, 5)));
            Resources.Add(typeof(ToolTip), tooltipStyle);

            // Modern slim rounded ScrollBar style supporting both Vertical and Horizontal orientations
            var sbStyle = new Style(typeof(ScrollBar));
            sbStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, 8.0));
            sbStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 8.0));
            sbStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            sbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            sbStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextSecondary));

            const string sbThumbXaml =
                "      <Thumb>" +
                "        <Thumb.Template>" +
                "          <ControlTemplate TargetType='Thumb'>" +
                "            <Border x:Name='Bar' Margin='1.5' CornerRadius='3.5' Background='{Binding BorderBrush, RelativeSource={RelativeSource AncestorType=ScrollBar}}'/>" +
                "            <ControlTemplate.Triggers>" +
                "              <Trigger Property='IsMouseOver' Value='True'>" +
                "                <Setter TargetName='Bar' Property='Background' Value='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ScrollBar}}'/>" +
                "              </Trigger>" +
                "            </ControlTemplate.Triggers>" +
                "          </ControlTemplate>" +
                "        </Thumb.Template>" +
                "      </Thumb>";

            const string sbVertTemplateXaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "  <Track x:Name='PART_Track' IsDirectionReversed='True'>" +
                "    <Track.DecreaseRepeatButton><RepeatButton Opacity='0' Focusable='False' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>" +
                "    <Track.IncreaseRepeatButton><RepeatButton Opacity='0' Focusable='False' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>" +
                "    <Track.Thumb>" + sbThumbXaml + "</Track.Thumb>" +
                "  </Track>" +
                "</ControlTemplate>";

            const string sbHorizTemplateXaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "  <Track x:Name='PART_Track' IsDirectionReversed='False'>" +
                "    <Track.DecreaseRepeatButton><RepeatButton Opacity='0' Focusable='False' Command='ScrollBar.PageLeftCommand'/></Track.DecreaseRepeatButton>" +
                "    <Track.IncreaseRepeatButton><RepeatButton Opacity='0' Focusable='False' Command='ScrollBar.PageRightCommand'/></Track.IncreaseRepeatButton>" +
                "    <Track.Thumb>" + sbThumbXaml + "</Track.Thumb>" +
                "  </Track>" +
                "</ControlTemplate>";

            sbStyle.Setters.Add(new Setter(Control.TemplateProperty, System.Windows.Markup.XamlReader.Parse(sbVertTemplateXaml)));
            var horizTrigger = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Horizontal };
            horizTrigger.Setters.Add(new Setter(FrameworkElement.WidthProperty, double.NaN));
            horizTrigger.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
            horizTrigger.Setters.Add(new Setter(FrameworkElement.HeightProperty, 8.0));
            horizTrigger.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 8.0));
            horizTrigger.Setters.Add(new Setter(Control.TemplateProperty, System.Windows.Markup.XamlReader.Parse(sbHorizTemplateXaml)));
            sbStyle.Triggers.Add(horizTrigger);
            Resources.Add(typeof(ScrollBar), sbStyle);

            // Live theme resources for XAML ControlTemplates (ComboBox popup & hover states)
            Resources["RoMultiBgSurface"] = BgSurface;
            Resources["RoMultiBorderSubtle"] = BorderSubtle;
            Resources["RoMultiTextSecondary"] = TextSecondary;
            Resources["RoMultiAccentBlue"] = AccentBlue;

            // Modern themed ComboBox & ComboBoxItem (readable in both Dark & Light modes)
            var cbStyle = new Style(typeof(ComboBox));
            cbStyle.Setters.Add(new Setter(Control.BackgroundProperty, BgElevated));
            cbStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            cbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, BorderSubtle));
            cbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            cbStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            cbStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            cbStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            cbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 4, 24, 4)));

            const string cbTemplateXaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ComboBox'>" +
                "  <Grid>" +
                "    <ToggleButton x:Name='ToggleBtn' Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>" +
                "      <ToggleButton.Template>" +
                "        <ControlTemplate TargetType='ToggleButton'>" +
                "          <Border x:Name='CbBd' CornerRadius='7' Background='{Binding Background, RelativeSource={RelativeSource AncestorType=ComboBox}}' BorderBrush='{Binding BorderBrush, RelativeSource={RelativeSource AncestorType=ComboBox}}' BorderThickness='{Binding BorderThickness, RelativeSource={RelativeSource AncestorType=ComboBox}}'>" +
                "            <Path Data='M 0,0 L 4,4 L 8,0' Stroke='{DynamicResource RoMultiTextSecondary}' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,1,9,0'/>" +
                "          </Border>" +
                "          <ControlTemplate.Triggers>" +
                "            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='CbBd' Property='BorderBrush' Value='{DynamicResource RoMultiAccentBlue}'/></Trigger>" +
                "            <Trigger Property='IsChecked' Value='True'><Setter TargetName='CbBd' Property='BorderBrush' Value='{DynamicResource RoMultiAccentBlue}'/></Trigger>" +
                "          </ControlTemplate.Triggers>" +
                "        </ControlTemplate>" +
                "      </ToggleButton.Template>" +
                "    </ToggleButton>" +
                "    <ContentPresenter x:Name='ContentSite' IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='{TemplateBinding Padding}' VerticalAlignment='Center' HorizontalAlignment='Left'/>" +
                "    <Popup x:Name='PART_Popup' Placement='Bottom' VerticalOffset='4' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>" +
                "      <Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Background='{DynamicResource RoMultiBgSurface}' BorderBrush='{DynamicResource RoMultiBorderSubtle}' BorderThickness='1' CornerRadius='8' Padding='4'>" +
                "        <ScrollViewer VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>" +
                "      </Border>" +
                "    </Popup>" +
                "  </Grid>" +
                "  <ControlTemplate.Triggers>" +
                "    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>" +
                "  </ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            cbStyle.Setters.Add(new Setter(Control.TemplateProperty, System.Windows.Markup.XamlReader.Parse(cbTemplateXaml)));
            Resources.Add(typeof(ComboBox), cbStyle);

            var cbiStyle = new Style(typeof(ComboBoxItem));
            var cbiTpl = new ControlTemplate(typeof(ComboBoxItem));
            var cbiBd = new FrameworkElementFactory(typeof(Border));
            cbiBd.Name = "CbiBd";
            cbiBd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            cbiBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            cbiBd.SetValue(Border.PaddingProperty, new Thickness(8, 5, 8, 5));
            cbiBd.SetValue(FrameworkElement.CursorProperty, Cursors.Hand);
            var cbiCp = new FrameworkElementFactory(typeof(ContentPresenter));
            cbiCp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            cbiBd.AppendChild(cbiCp);
            cbiTpl.VisualTree = cbiBd;
            var cbiHover = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
            cbiHover.Setters.Add(new Setter(Border.BackgroundProperty, BgHover, "CbiBd"));
            cbiTpl.Triggers.Add(cbiHover);
            var cbiSel = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
            cbiSel.Setters.Add(new Setter(Border.BackgroundProperty, AccentBlueBg, "CbiBd"));
            cbiSel.Setters.Add(new Setter(Control.ForegroundProperty, AccentBlue));
            cbiTpl.Triggers.Add(cbiSel);
            cbiStyle.Setters.Add(new Setter(Control.TemplateProperty, cbiTpl));
            cbiStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            cbiStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            cbiStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            Resources.Add(typeof(ComboBoxItem), cbiStyle);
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
                track.SetValue(Border.BackgroundProperty, BgElevated);
                track.SetValue(Border.BorderBrushProperty, BorderSubtle);
                track.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                track.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                track.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));

                var knob = new FrameworkElementFactory(typeof(Border));
                knob.Name = "SwitchKnob";
                knob.SetValue(FrameworkElement.WidthProperty, 12.0);
                knob.SetValue(FrameworkElement.HeightProperty, 12.0);
                knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
                knob.SetValue(Border.BackgroundProperty, TextSecondary);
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

        private Border BuildThemePicker()
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var darkBtn = CreateThemeOption("Dark", true);
            darkBtn.Margin = new Thickness(0, 0, 2, 0);
            var lightBtn = CreateThemeOption("Light", false);
            lightBtn.Margin = new Thickness(0);
            stack.Children.Add(darkBtn);
            stack.Children.Add(lightBtn);

            return new Border
            {
                Background = BgCanvas,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = stack
            };
        }

        private RadioButton CreateThemeOption(string label, bool dark)
        {
            var option = CreateSegmentOption(label, "AppTheme", _darkTheme == dark);
            option.MinWidth = 42;
            option.MinHeight = 24;
            option.FontSize = 11.5;
            option.Padding = new Thickness(7, 2, 7, 2);
            System.Windows.Automation.AutomationProperties.SetName(option, label + " theme");
            option.Checked += (s, e) => ChangeTheme(dark);
            return option;
        }

        private RadioButton CreateSegmentOption(string label, string group, bool isChecked)
        {
            if (_segmentOptionStyle == null)
            {
                var style = new Style(typeof(RadioButton));
                style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
                style.Setters.Add(new Setter(Control.ForegroundProperty, TextSecondary));
                style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
                style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Medium));
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
                style.Triggers.Add(hover);
                var selected = new Trigger { Property = RadioButton.IsCheckedProperty, Value = true };
                selected.Setters.Add(new Setter(Control.BackgroundProperty, AccentBlueBg));
                selected.Setters.Add(new Setter(Control.ForegroundProperty, AccentBlue));
                selected.Setters.Add(new Setter(Control.BorderBrushProperty, AccentBlue));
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
            button.BorderBrush = border;
        }

        private static void SetPillStyle(Border pill, TextBlock label, string text, Brush bg, Brush fg, Brush border)
        {
            if (text != null) label.Text = text;
            label.Foreground = fg;
            pill.Background = bg;
            pill.BorderBrush = border;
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
