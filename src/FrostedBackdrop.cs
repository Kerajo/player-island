using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using GdiImage = System.Drawing.Imaging;

internal sealed class FrostedBackdrop
{
    private static readonly Rect BrushBounds = new Rect(0, 0, 1, 1);
    private readonly Border card;
    private readonly ImageDrawing sample = new ImageDrawing { Rect = BrushBounds };
    private readonly DrawingGroup tint = new DrawingGroup();
    private readonly DrawingBrush glass;

    public SolidColorBrush Palette { get; private set; }

    public FrostedBackdrop(Border card)
    {
        this.card = card;
        Palette = ((SolidColorBrush)card.Background).Clone();
        card.Background = Palette;
        var blur = new DrawingGroup { Opacity = 0.88 };
        blur.Children.Add(sample);
        tint.Children.Add(new GeometryDrawing(Palette, null, new RectangleGeometry(BrushBounds)));
        var layers = new DrawingGroup();
        layers.Children.Add(blur);
        layers.Children.Add(tint);
        glass = new DrawingBrush(layers);
        RenderOptions.SetBitmapScalingMode(card, BitmapScalingMode.HighQuality);
    }

    public void Prepare(Drawing.Rectangle bounds, bool enabled)
    {
        if (!enabled || SystemParameters.HighContrast)
        {
            Clear();
            return;
        }

        // Sample only the card bounds once, while the card is still hidden.
        sample.ImageSource = Capture(bounds);
        tint.Opacity = sample.ImageSource == null ? 0.88 : 0.80;
        card.Background = glass;
    }

    public void Clear()
    {
        card.Background = Palette;
        sample.ImageSource = null;
    }

    private static BitmapSource Capture(Drawing.Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        const int width = 28;
        int height = Math.Max(1, (int)Math.Round((double)width * bounds.Height / bounds.Width));
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        try
        {
            using (var image = new Drawing.Bitmap(width, height, GdiImage.PixelFormat.Format32bppRgb))
            {
                using (var graphics = Drawing.Graphics.FromImage(image))
                {
                    var target = graphics.GetHdc();
                    try
                    {
                        SetStretchBltMode(target, 4); // HALFTONE averages the sampled desktop pixels.
                        SetBrushOrgEx(target, 0, 0, IntPtr.Zero);
                        const uint sourceCopy = 0x00CC0020, captureLayered = 0x40000000;
                        if (!StretchBlt(target, 0, 0, width, height, screen, bounds.X, bounds.Y,
                            bounds.Width, bounds.Height, sourceCopy | captureLayered) &&
                            !StretchBlt(target, 0, 0, width, height, screen, bounds.X, bounds.Y,
                                bounds.Width, bounds.Height, sourceCopy)) return null;
                    }
                    finally { graphics.ReleaseHdc(target); }
                }

                var bytes = new byte[width * height * 4];
                var data = image.LockBits(new Drawing.Rectangle(0, 0, width, height), GdiImage.ImageLockMode.ReadOnly,
                    GdiImage.PixelFormat.Format32bppRgb);
                try
                {
                    for (int row = 0; row < height; row++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), bytes, row * width * 4, width * 4);
                }
                finally { image.UnlockBits(data); }
                // Keep bright desktop areas from washing out the track metadata.
                for (int i = 0; i < bytes.Length; i += 4)
                {
                    bytes[i] = (byte)(bytes[i] * 0.64);
                    bytes[i + 1] = (byte)(bytes[i + 1] * 0.64);
                    bytes[i + 2] = (byte)(bytes[i + 2] * 0.64);
                }
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bytes, width * 4);
                bitmap.Freeze();
                return bitmap;
            }
        }
        catch (ExternalException error) { Trace.WriteLine(error); return null; }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
}
