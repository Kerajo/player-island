using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

internal static class PlayerLinkMotion
{
    public static void AttachArtwork(Button button, Border artwork)
    {
        var scale = new ScaleTransform(1, 1);
        artwork.RenderTransform = scale;
        artwork.RenderTransformOrigin = new Point(0.5, 0.5);
        Action update = () =>
        {
            double size = SystemParameters.ClientAreaAnimation && button.IsMouseOver ? 1.05 : 1;
            Animate(scale, ScaleTransform.ScaleXProperty, size);
            Animate(scale, ScaleTransform.ScaleYProperty, size);
        };
        button.MouseEnter += (sender, args) => update();
        button.MouseLeave += (sender, args) => update();
    }

    public static void AttachTitle(Button button, TextBlock text)
    {
        var ink = new SolidColorBrush(Colors.White) { Opacity = 0 };
        text.TextDecorations = new TextDecorationCollection {
            new TextDecoration(TextDecorationLocation.Underline, new Pen(ink, 1), 0,
                TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel)
        };
        Action update = () => Animate(ink, Brush.OpacityProperty,
            button.IsEnabled && (button.IsMouseOver || button.IsKeyboardFocused) ? 1 : 0);
        button.MouseEnter += (sender, args) => update();
        button.MouseLeave += (sender, args) => update();
        button.IsKeyboardFocusedChanged += (sender, args) => update();
        button.IsEnabledChanged += (sender, args) => update();
    }

    public static void SetArtists(TextBlock text, string names, bool hasTrack, Action<int> open)
    {
        if (!hasTrack || string.IsNullOrWhiteSpace(names))
        {
            text.Text = names;
            return;
        }
        var restColor = ((SolidColorBrush)text.Foreground).Color;
        double rest = restColor.A / 255.0;
        text.Inlines.Clear();
        int offset = 0;
        foreach (var name in names.Split(new[] { ", " }, StringSplitOptions.None))
        {
            if (offset > 0) text.Inlines.Add(new Run(", "));
            int clickedOffset = offset;
            offset += name.Length + 2;
            if (name.Length == 0) continue;
            var ink = new SolidColorBrush(Colors.White) { Opacity = rest };
            var link = new Hyperlink(new Run(name)) { Foreground = ink, TextDecorations = null, Cursor = Cursors.Hand };
            Action update = () => Animate(ink, Brush.OpacityProperty,
                link.IsMouseOver || link.IsKeyboardFocused ? 1 : rest);
            link.MouseEnter += (sender, args) => update();
            link.MouseLeave += (sender, args) => update();
            link.IsKeyboardFocusedChanged += (sender, args) => update();
            link.Click += (sender, args) => open(clickedOffset);
            text.Inlines.Add(link);
        }
    }

    private static void Animate(Animatable target, DependencyProperty property, double value)
    {
        var from = (double)target.GetValue(property);
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (SystemParameters.ClientAreaAnimation && from != value)
            target.BeginAnimation(property, IslandStyle.Transition(from, value));
    }
}
