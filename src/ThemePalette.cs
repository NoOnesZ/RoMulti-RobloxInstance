using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RoMulti.Extensions;

namespace RoMulti
{
    // Colours and control styles shared by the main window and the window inside the background desktop.
    internal sealed class ThemePalette
    {
        public static readonly FontFamily AppFont = new FontFamily("Segoe UI");
        private readonly List<ThemeColor> _colors = new List<ThemeColor>();
        private ControlTemplate _roundedButton;
        private bool _dark = true;

        public readonly SolidColorBrush BgCanvas;
        public readonly SolidColorBrush BgSurface;
        public readonly SolidColorBrush BgElevated;
        public readonly SolidColorBrush BgHover;
        public readonly SolidColorBrush BorderSubtle;
        public readonly SolidColorBrush TextPrimary;
        public readonly SolidColorBrush TextSecondary;
        public readonly SolidColorBrush AccentBlue;
        public readonly SolidColorBrush AccentBlueBg;
        public readonly SolidColorBrush TealAccent;
        public readonly SolidColorBrush TealBg;
        public readonly SolidColorBrush StatusGreen;
        public readonly SolidColorBrush StatusGreenBg;
        public readonly SolidColorBrush StatusAmber;
        public readonly SolidColorBrush StatusAmberBg;
        public readonly SolidColorBrush StatusRed;
        public readonly SolidColorBrush StatusRedBg;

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

        public ThemePalette()
        {
            BgCanvas = Add("#0B0F17", "#F3F5F9");
            BgSurface = Add("#131924", "#FFFFFF");
            BgElevated = Add("#1B2332", "#F1F4F9");
            BgHover = Add("#23324D", "#E3EEFF");
            BorderSubtle = Add("#232D3F", "#D5DCE6");
            TextPrimary = Add("#F1F5F9", "#111827");
            TextSecondary = Add("#94A3B8", "#5B687C");
            AccentBlue = Add("#60A5FA", "#1D4ED8");
            AccentBlueBg = Add("#162947", "#E6F0FF");
            TealAccent = Add("#2DD4BF", "#0D7A6F");
            TealBg = Add("#102B2B", "#DFF7F3");
            StatusGreen = Add("#4ADE80", "#15803D");
            StatusGreenBg = Add("#112C1D", "#E4F7EB");
            StatusAmber = Add("#FBBF24", "#B45309");
            StatusAmberBg = Add("#302410", "#FEF3C7");
            StatusRed = Add("#F87171", "#B91C1C");
            StatusRedBg = Add("#31171B", "#FEE2E2");
        }

        private SolidColorBrush Add(string dark, string light)
        {
            var color = new ThemeColor(dark, light);
            _colors.Add(color);
            return color.Brush;
        }

        // For style setters: a style locks a brush that it holds itself, and then the theme cannot change.
        public static Binding Live(Brush brush)
        {
            return new Binding { Source = brush };
        }

        public void Apply(bool dark)
        {
            _dark = dark;
            foreach (var color in _colors) color.Apply(dark);
        }

        public ExtensionThemePalette ToExtensionPalette()
        {
            return new ExtensionThemePalette
            {
                IsDark = _dark,
                BgCanvas = BgCanvas,
                BgSurface = BgSurface,
                BgElevated = BgElevated,
                BgHover = BgHover,
                BorderSubtle = BorderSubtle,
                TextPrimary = TextPrimary,
                TextSecondary = TextSecondary,
                AccentBlue = AccentBlue,
                AccentBlueBg = AccentBlueBg,
                TealAccent = TealAccent,
                TealBg = TealBg,
                StatusGreen = StatusGreen,
                StatusGreenBg = StatusGreenBg,
                StatusAmber = StatusAmber,
                StatusAmberBg = StatusAmberBg,
                StatusRed = StatusRed,
                StatusRedBg = StatusRedBg
            };
        }

        public Button CreateButton(string text, Brush bg, Brush fg, Brush border, bool primary = false)
        {
            return new Button
            {
                Content = text,
                Padding = primary ? new Thickness(13, 6, 13, 6) : new Thickness(10, 4, 10, 4),
                FontSize = primary ? 12.5 : 12,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Medium,
                Background = bg,
                Foreground = fg,
                BorderBrush = Edge(bg, fg, border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Template = RoundedButton
            };
        }

        // A tinted button or label needs no outline in its text colour as well: the tint is enough.
        public static Brush Edge(Brush bg, Brush fg, Brush border)
        {
            return ReferenceEquals(border, fg) ? bg : border;
        }

        // Icon only. The name is read out by screen readers and shown as the tooltip.
        public Button CreateIconButton(Geometry glyph, string name)
        {
            var button = CreateButton("", Brushes.Transparent, TextSecondary, Brushes.Transparent);
            button.Padding = new Thickness(4);
            button.ToolTip = name;
            Icons.SetGlyph(button, glyph);
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            return button;
        }

        public ControlTemplate RoundedButton
        {
            get { return _roundedButton ?? (_roundedButton = BuildRoundedButton()); }
        }

        private ControlTemplate BuildRoundedButton()
        {
            var template = new ControlTemplate(typeof(ButtonBase));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "bd";
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            borderFactory.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            borderFactory.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });

            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            row.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            row.AppendChild(Icons.ForTemplate("icon"));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.Name = "text";
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            row.AppendChild(cp);
            borderFactory.AppendChild(row);

            // Lies over the button: works on every button colour, in both themes.
            var shade = new FrameworkElementFactory(typeof(Border));
            shade.Name = "shade";
            shade.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            shade.SetBinding(Border.BackgroundProperty, Live(TextPrimary));
            shade.SetValue(UIElement.OpacityProperty, 0.0);
            shade.SetValue(UIElement.IsHitTestVisibleProperty, false);

            var grid = new FrameworkElementFactory(typeof(Grid));
            grid.AppendChild(borderFactory);
            grid.AppendChild(shade);
            template.VisualTree = grid;

            var noIcon = new Trigger { Property = Icons.GlyphProperty, Value = null };
            noIcon.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "icon"));
            template.Triggers.Add(noIcon);
            var noText = new Trigger { Property = ContentControl.ContentProperty, Value = "" };
            noText.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "text"));
            noText.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0), "icon"));
            template.Triggers.Add(noText);

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.08, "shade"));
            template.Triggers.Add(hoverTrigger);
            var pressedTrigger = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            pressedTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.15, "shade"));
            template.Triggers.Add(pressedTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.42, "bd"));
            template.Triggers.Add(disabledTrigger);

            var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, Live(AccentBlue), "bd"));
            focusTrigger.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1.5), "bd"));
            template.Triggers.Add(focusTrigger);
            return template;
        }

        public void RegisterStyles(ResourceDictionary resources)
        {
            // ToolTip style
            var tooltipStyle = new Style(typeof(ToolTip));
            tooltipStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            tooltipStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            tooltipStyle.Setters.Add(new Setter(Control.ForegroundProperty, Live(TextPrimary)));
            tooltipStyle.Setters.Add(new Setter(Control.BackgroundProperty, Live(BgElevated)));
            tooltipStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Live(BorderSubtle)));
            tooltipStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 5, 9, 5)));
            resources.Add(typeof(ToolTip), tooltipStyle);

            // Modern slim rounded ScrollBar style supporting both Vertical and Horizontal orientations
            var sbStyle = new Style(typeof(ScrollBar));
            sbStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, 8.0));
            sbStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 8.0));
            sbStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            sbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Live(BorderSubtle)));
            sbStyle.Setters.Add(new Setter(Control.ForegroundProperty, Live(TextSecondary)));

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
            resources.Add(typeof(ScrollBar), sbStyle);

            // Modern themed ComboBox & ComboBoxItem (readable in both Dark & Light modes).
            // The template takes its colours from the box: a resource used in a template is frozen, and then the theme cannot change any more.
            var cbStyle = new Style(typeof(ComboBox));
            cbStyle.Setters.Add(new Setter(Control.BackgroundProperty, Live(BgElevated)));
            cbStyle.Setters.Add(new Setter(Control.ForegroundProperty, Live(TextPrimary)));
            cbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Live(BorderSubtle)));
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
                "            <Path Data='M 0,0 L 4,4 L 8,0' Stroke='{Binding Foreground, RelativeSource={RelativeSource AncestorType=ComboBox}}' Opacity='0.7' StrokeThickness='1.5' StrokeStartLineCap='Round' StrokeEndLineCap='Round' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,1,9,0'/>" +
                "          </Border>" +
                "          <ControlTemplate.Triggers>" +
                "            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='CbBd' Property='BorderBrush' Value='#3B82F6'/></Trigger>" +
                "            <Trigger Property='IsChecked' Value='True'><Setter TargetName='CbBd' Property='BorderBrush' Value='#3B82F6'/></Trigger>" +
                "          </ControlTemplate.Triggers>" +
                "        </ControlTemplate>" +
                "      </ToggleButton.Template>" +
                "    </ToggleButton>" +
                "    <ContentPresenter x:Name='ContentSite' IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='{TemplateBinding Padding}' VerticalAlignment='Center' HorizontalAlignment='Left'/>" +
                "    <Popup x:Name='PART_Popup' Placement='Bottom' VerticalOffset='4' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>" +
                "      <Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8' Padding='4'>" +
                "        <ScrollViewer VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>" +
                "      </Border>" +
                "    </Popup>" +
                "  </Grid>" +
                "  <ControlTemplate.Triggers>" +
                "    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>" +
                "  </ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            cbStyle.Setters.Add(new Setter(Control.TemplateProperty, System.Windows.Markup.XamlReader.Parse(cbTemplateXaml)));
            resources.Add(typeof(ComboBox), cbStyle);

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
            cbiHover.Setters.Add(new Setter(Border.BackgroundProperty, Live(BgHover), "CbiBd"));
            cbiTpl.Triggers.Add(cbiHover);
            var cbiSel = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
            cbiSel.Setters.Add(new Setter(Border.BackgroundProperty, Live(AccentBlueBg), "CbiBd"));
            cbiSel.Setters.Add(new Setter(Control.ForegroundProperty, Live(AccentBlue)));
            cbiTpl.Triggers.Add(cbiSel);
            cbiStyle.Setters.Add(new Setter(Control.TemplateProperty, cbiTpl));
            cbiStyle.Setters.Add(new Setter(Control.ForegroundProperty, Live(TextPrimary)));
            cbiStyle.Setters.Add(new Setter(Control.FontFamilyProperty, AppFont));
            cbiStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            resources.Add(typeof(ComboBoxItem), cbiStyle);
        }
    }
}
