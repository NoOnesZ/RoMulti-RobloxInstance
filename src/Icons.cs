using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RoMulti
{
    // One set of icons on a 16 by 16 grid, all with the same line width. Buttons show the icon in Icons.Glyph before their text.
    internal static class Icons
    {
        private const string Circle = "M13.75,8A5.75,5.75 0 1 1 2.25,8 5.75,5.75 0 1 1 13.75,8Z ";

        public static readonly Geometry Desktops = Draw("M2,3H14V11.2H2Z M5.5,13.8H10.5 M8,11.2V13.8");
        public static readonly Geometry Instances = Draw("M5.5,2.5H13.5V10.5 M2.5,5.5H10.5V13.5H2.5Z");
        public static readonly Geometry Extensions = Draw("M2.5,2.5H7V7H2.5Z M2.5,9H7V13.5H2.5Z M9,9H13.5V13.5H9Z M11.25,2.5V7 M9,4.75H13.5");
        public static readonly Geometry Plus = Draw("M8,3V13 M3,8H13");
        public static readonly Geometry Unlock = Draw("M3.5,7.2H12.5V13.5H3.5Z M5.4,7.2V5A2.6,2.6 0 0 1 10.4,4");
        public static readonly Geometry Games = Draw("M5,4.3H11A3.4,3.4 0 0 1 14.4,7.7C14.4,9.7 14.1,11.7 12.8,11.7 11.6,11.7 11.2,9.9 10.2,9.9H5.8C4.8,9.9 4.4,11.7 3.2,11.7 1.9,11.7 1.6,9.7 1.6,7.7A3.4,3.4 0 0 1 5,4.3Z M5.4,6V8.2 M4.3,7.1H6.5 M10.6,7.1H10.61");
        public static readonly Geometry Clock = Draw(Circle + "M8,4.8V8L10.2,9.5");
        public static readonly Geometry Bolt = Draw("M9,1.8 3.5,9H7.5L7,14.2 12.5,7H8.5Z");
        public static readonly Geometry Settings = Draw("M2.5,5H8.1 M12.4,5H13.5 M2.5,11H3.6 M7.9,11H13.5 M12.4,5A2.15,2.15 0 1 1 8.1,5 2.15,2.15 0 1 1 12.4,5Z M7.9,11A2.15,2.15 0 1 1 3.6,11 2.15,2.15 0 1 1 7.9,11Z");
        public static readonly Geometry Sun = Draw("M10.7,8A2.7,2.7 0 1 1 5.3,8 2.7,2.7 0 1 1 10.7,8Z M8,1.6V3 M8,13V14.4 M1.6,8H3 M13,8H14.4 M3.5,3.5 4.5,4.5 M11.5,11.5 12.5,12.5 M12.5,3.5 11.5,4.5 M4.5,11.5 3.5,12.5");
        public static readonly Geometry Moon = Draw("M13.3,9.6A5.7,5.7 0 1 1 6.4,2.7 4.7,4.7 0 0 0 13.3,9.6Z");
        public static readonly Geometry PopOut = Draw("M9.3,2.5H13.5V6.7 M13.5,2.5 7.8,8.2 M6.5,3.5H2.5V13.5H12.5V9.5");
        public static readonly Geometry Close = Draw("M4,4 12,12 M12,4 4,12");
        public static readonly Geometry Rename = Draw("M2.8,13.2 3.6,10.2 10.9,2.9 13.1,5.1 5.8,12.4Z M9.3,4.5 11.5,6.7");
        public static readonly Geometry Refresh = Draw("M13,8A5,5 0 1 1 11.5,4.4 M13,2.2V5.1H10.1");
        public static readonly Geometry Memory = Draw("M4.5,4.5H11.5V11.5H4.5Z M6.4,2.2V4.5 M9.6,2.2V4.5 M6.4,11.5V13.8 M9.6,11.5V13.8 M2.2,6.4H4.5 M2.2,9.6H4.5 M11.5,6.4H13.8 M11.5,9.6H13.8");
        public static readonly Geometry Activity = Draw("M1.8,8.5H4.5L6.6,3.6 9.5,12.4 11.3,8.5H14.2");
        public static readonly Geometry Focus = Draw("M5.5,2.5H2.5V5.5 M10.5,2.5H13.5V5.5 M5.5,13.5H2.5V10.5 M10.5,13.5H13.5V10.5");
        public static readonly Geometry Remove = Draw("M2.8,4.4H13.2 M6.2,4.4V2.6H9.8V4.4 M4.2,4.4 4.8,13.4H11.2L11.8,4.4");
        public static readonly Geometry Download = Draw("M8,2.4V9.8 M4.9,6.8 8,9.9 11.1,6.8 M3,13.4H13");
        public static readonly Geometry Sound = Draw("M2,6H4.8L8.6,2.8V13.2L4.8,10H2Z M11,5.6C12.3,6.8 12.3,9.2 11,10.4 M13,3.8C15.2,6 15.2,10 13,12.2");
        public static readonly Geometry Muted = Draw("M2,6H4.8L8.6,2.8V13.2L4.8,10H2Z M11,6 14.6,10 M14.6,6 11,10");
        private static readonly Geometry Fish = Draw("M1.8,8C4,4.7 8.4,4.3 11,8 8.4,11.7 4,11.3 1.8,8Z M11,8 14.2,5.3V10.7Z M5,7.2H5.01");
        private static readonly Geometry Clover = Draw(
            "M8,7.6C6.2,6.2 4.9,5.2 4.9,3.7 4.9,2.5 5.8,1.8 6.6,1.8 7.3,1.8 7.8,2.2 8,2.7 8.2,2.2 8.7,1.8 9.4,1.8 10.2,1.8 11.1,2.5 11.1,3.7 11.1,5.2 9.8,6.2 8,7.6Z " +
            "M8.4,8C9.8,6.2 10.8,4.9 12.3,4.9 13.5,4.9 14.2,5.8 14.2,6.6 14.2,7.3 13.8,7.8 13.3,8 13.8,8.2 14.2,8.7 14.2,9.4 14.2,10.2 13.5,11.1 12.3,11.1 10.8,11.1 9.8,9.8 8.4,8Z " +
            "M8,8.4C9.8,9.8 11.1,10.8 11.1,12.3 11.1,13.5 10.2,14.2 9.4,14.2 8.7,14.2 8.2,13.8 8,13.3 7.8,13.8 7.3,14.2 6.6,14.2 5.8,14.2 4.9,13.5 4.9,12.3 4.9,10.8 6.2,9.8 8,8.4Z " +
            "M7.6,8C6.2,9.8 5.2,11.1 3.7,11.1 2.5,11.1 1.8,10.2 1.8,9.4 1.8,8.7 2.2,8.2 2.7,8 2.2,7.8 1.8,7.3 1.8,6.6 1.8,5.8 2.5,4.9 3.7,4.9 5.2,4.9 6.2,6.2 7.6,8Z");

        public static readonly DependencyProperty GlyphProperty =
            DependencyProperty.RegisterAttached("Glyph", typeof(Geometry), typeof(Icons), new FrameworkPropertyMetadata(null));

        public static Geometry GetGlyph(DependencyObject target) { return (Geometry)target.GetValue(GlyphProperty); }
        public static void SetGlyph(DependencyObject target, Geometry value) { target.SetValue(GlyphProperty, value); }

        private static Geometry Draw(string path)
        {
            var geometry = Geometry.Parse(path);
            geometry.Freeze();
            return geometry;
        }

        public static Path Line(Geometry glyph, Brush color)
        {
            return new Path
            {
                Data = glyph,
                Stroke = color,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
        }

        // The icon in front of the text of a button template. Its colour is the text colour of the button.
        public static FrameworkElementFactory ForTemplate(string name)
        {
            var icon = new FrameworkElementFactory(typeof(Path));
            icon.Name = name;
            var owner = new RelativeSource(RelativeSourceMode.TemplatedParent);
            icon.SetBinding(Path.DataProperty, new Binding { Path = new PropertyPath("(0)", GlyphProperty), RelativeSource = owner });
            icon.SetBinding(Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = owner });
            icon.SetValue(Shape.StrokeThicknessProperty, 1.4);
            icon.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
            icon.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
            icon.SetValue(Shape.StrokeLineJoinProperty, PenLineJoin.Round);
            icon.SetValue(FrameworkElement.WidthProperty, 16.0);
            icon.SetValue(FrameworkElement.HeightProperty, 16.0);
            icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
            icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            return icon;
        }

        // The picture of an extension. Extensions without one of their own get the sign of the Extensions tab.
        public static Border ExtensionTile(string id, ThemePalette palette, double size)
        {
            bool clover = string.Equals(id, "clover-event-watcher", StringComparison.OrdinalIgnoreCase);
            bool fish = string.Equals(id, "fisch-macro", StringComparison.OrdinalIgnoreCase);
            Path picture = Line(clover ? Clover : fish ? Fish : Extensions, clover ? null : fish ? palette.TealAccent : palette.TextSecondary);
            if (clover) picture.Fill = palette.StatusGreen;
            double scale = size / 28;
            picture.LayoutTransform = new ScaleTransform(scale, scale);
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 4),
                Background = clover ? palette.StatusGreenBg : fish ? palette.TealBg : palette.BgHover,
                Child = picture
            };
        }
    }
}
