using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

internal static class CoverPalette
{
    private static readonly Color IdleColor = Color.FromRgb(36, 33, 32);

    public static void Apply(Border card, BitmapSource cover, bool animate)
    {
        var brush = (SolidColorBrush)card.Background;
        if (brush.IsFrozen)
        {
            brush = brush.Clone();
            card.Background = brush;
        }

        var next = cover == null ? IdleColor : SurfaceColor(cover);
        var from = brush.Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = next;
        if (animate && SystemParameters.ClientAreaAnimation && from != next)
        {
            var transition = new ColorAnimation(from, next, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, transition);
        }
    }

    private static Color SurfaceColor(BitmapSource cover)
    {
        // Keep the work bounded even for high-resolution album art.
        int width = Math.Min(32, cover.PixelWidth);
        int height = Math.Min(32, cover.PixelHeight);
        var transform = new ScaleTransform((double)width / cover.PixelWidth, (double)height / cover.PixelHeight);
        var thumbnail = new TransformedBitmap(cover, transform);
        var bitmap = new FormatConvertedBitmap(thumbnail, PixelFormats.Bgra32, null, 0);
        int stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);

        // Vote by hue, keeping neutral artwork in its own group. A few bright details
        // should not turn a mostly black sleeve into a brightly colored surface.
        const int neutral = 12;
        var votes = new double[neutral + 1];
        var groups = new List<Color>[neutral];
        double total = 0, red = 0, green = 0, blue = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], alpha = pixels[i + 3];
            if (alpha < 64) continue;
            int max = Math.Max(r, Math.Max(g, b));
            int chroma = max - Math.Min(r, Math.Min(g, b));
            int bin = neutral;
            double weight = 0.35;
            if (chroma > 14)
            {
                double sextant = max == r ? (double)(g - b) / chroma :
                    max == g ? 2 + (double)(b - r) / chroma : 4 + (double)(r - g) / chroma;
                bin = ((int)Math.Floor(sextant * 2 + 0.5) + 12) % 12;
                weight = 0.55 + chroma / 180.0;
                if (groups[bin] == null) groups[bin] = new List<Color>();
                groups[bin].Add(Color.FromRgb((byte)r, (byte)g, (byte)b));
            }
            votes[bin] += weight * alpha;
            total += alpha;
            red += r * alpha;
            green += g * alpha;
            blue += b * alpha;
        }

        int dominant = 0;
        for (int i = 1; i < votes.Length; i++)
            if (votes[i] > votes[dominant]) dominant = i;
        if (total == 0) return IdleColor;
        if (dominant == neutral)
        {
            // The whole cover carries the subtle warm/cool cast of a neutral sleeve.
            var average = Color.FromRgb(Channel(red / total), Channel(green / total), Channel(blue / total));
            var luma = Luma(average);
            var level = Math.Max(26, Math.Min(luma * 0.84, 44 + luma * 0.14));
            int spread = Math.Max(average.R, Math.Max(average.G, average.B)) -
                         Math.Min(average.R, Math.Min(average.G, average.B));
            return Tinted(level, average, Math.Min(0.84, 12.0 / Math.Max(1, spread)));
        }

        // Pick a dark midtone of the dominant hue. Highlights, lettering and
        // unrelated colors on the cover stay out of the player's background.
        var shades = groups[dominant];
        shades.Sort((a, b) => Luma(a).CompareTo(Luma(b)));
        int first = shades.Count / 5;
        int end = Math.Max(first + 1, shades.Count * 2 / 5);
        red = green = blue = 0;
        for (int i = first; i < end; i++)
        {
            red += shades[i].R;
            green += shades[i].G;
            blue += shades[i].B;
        }
        var shade = Color.FromRgb(Channel(red / (end - first)), Channel(green / (end - first)),
            Channel(blue / (end - first)));
        double brightness = Luma(shade);
        double target = Math.Max(25, Math.Min(77, brightness * 0.95));
        return Tinted(target, shade, Math.Min(1, target / brightness) * 0.96);
    }

    private static Color Tinted(double level, Color color, double saturation)
    {
        double brightness = Luma(color);
        return Color.FromRgb(Channel(level + (color.R - brightness) * saturation),
            Channel(level + (color.G - brightness) * saturation), Channel(level + (color.B - brightness) * saturation));
    }

    private static double Luma(Color color)
    {
        return color.R * 0.2126 + color.G * 0.7152 + color.B * 0.0722;
    }

    private static byte Channel(double value)
    {
        return (byte)Math.Round(Math.Max(0, Math.Min(255, value)));
    }
}
