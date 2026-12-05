using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

internal static class IslandStyle
{
    private static readonly Uri Pack = new Uri("pack://application:,,,/");
    private static readonly string AssemblyPath = "/" + typeof(PlayerDesign).Assembly.GetName().Name + ";component/Assets/";
    private static readonly string[] Buttons = { "OpenMusic", "Like", "Previous", "PlayPause", "Next", "Speaker" };
    private static readonly string[] Icons = { "Open", "Like", "Previous", "Play", "Next", "Speaker" };
    private static readonly DependencyPropertyDescriptor TextValue =
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

    public static void Apply(Window window, bool active)
    {
        if (active) LoadResources(window);
        var card = (Border)window.FindName("Card");
        card.Margin = active ? PlayerDesign.ShadowMargin : new Thickness();
        var shadow = (FrameworkElement)window.FindName("IslandShadow");
        shadow.Margin = card.Margin;
        ((FrameworkElement)window.FindName("IslandShadowLayer")).Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        card.BorderThickness = new Thickness(active ? 0 : 1);
        card.CornerRadius = new CornerRadius(active ? 32 : 22);
        window.FontFamily = active ? new FontFamily(Pack, AssemblyPath + "Fonts/#Manrope") :
            new FontFamily("Segoe UI Variable Text, Segoe UI");
        SetTypography(window, active);
        var open = (Button)window.FindName("OpenMusic");
        var header = (Grid)window.FindName("PlayerHeader");
        header.ColumnDefinitions[0].Width = new GridLength(active ? 0 : 30);
        header.ColumnDefinitions[2].Width = new GridLength(active ? 0 : 30);
        Grid.SetColumn(open, active ? 0 : 2);
        Grid.SetColumnSpan(open, active ? 3 : 1);
        var oldHeader = active ? Visibility.Collapsed : Visibility.Visible;
        ((FrameworkElement)window.FindName("HeaderStar")).Visibility = oldHeader;
        ((FrameworkElement)window.FindName("AlbumContext")).Visibility = oldHeader;
        var buttonStyle = (Style)window.FindResource(active ? "IslandButton" : "ControlButton");
        for (int i = 0; i < Buttons.Length; i++)
        {
            var button = (Button)window.FindName(Buttons[i]);
            button.Style = buttonStyle;
            button.CommandParameter = active ? window.Resources["Island" + Icons[i]] : null;
            button.MouseEnter -= OnHoverChanged;
            button.MouseLeave -= OnHoverChanged;
            if (!active) continue;
            button.MouseEnter += OnHoverChanged;
            button.MouseLeave += OnHoverChanged;
        }
        SetSliders(window, active);
    }

    private static void LoadResources(Window window)
    {
        if (window.Resources.Contains("IslandPrimary")) return;
        foreach (var name in new[] { "Primary", "Open", "Like", "Liked", "Play", "Pause", "Previous", "Next", "Speaker", "Muted" })
        {
            var uri = new Uri(Pack, AssemblyPath + "Island/" + name.ToLowerInvariant() + ".png");
            var image = new BitmapImage(uri);
            image.Freeze();
            if (name == "Primary") window.Resources["IslandPrimary"] = image;
            else
            {
                var mask = new ImageBrush(image);
                mask.Freeze();
                window.Resources.Add("Island" + name, mask);
            }
        }
    }

    private static void SetTypography(Window window, bool active)
    {
        var title = (TextBlock)window.FindName("TrackTitle");
        var artist = (TextBlock)window.FindName("TrackArtist");
        title.FontFamily = window.FontFamily;
        title.FontWeight = active ? FontWeights.SemiBold : FontWeights.Bold;
        artist.FontWeight = active ? FontWeights.Medium : FontWeights.Normal;
        title.Opacity = active ? 0.95 : 1;
        artist.Foreground = (Brush)window.FindResource(active ? "IslandArtistText" : "ArtistText");
        artist.FontSize = active ? 13 : 14;
        LineHeight(title, active ? 20 : double.NaN);
        LineHeight(artist, active ? 15 : double.NaN);
        SetTracking(title, active);
        foreach (var name in new[] { "Elapsed", "Duration" })
        {
            var time = (TextBlock)window.FindName(name);
            time.FontSize = active ? 12 : 11;
            time.Foreground = active ? Brushes.White : (Brush)window.FindResource("Muted");
            time.Opacity = active ? 0.5 : 1;
            time.Margin = new Thickness(0, active ? 18 : 13, 0, 0);
            LineHeight(time, active ? 12 : double.NaN);
            SetTracking(time, active);
        }
    }

    private static void SetTracking(TextBlock text, bool active)
    {
        TextValue.RemoveValueChanged(text, TrackText);
        if (active)
        {
            TextValue.AddValueChanged(text, TrackText);
            TrackText(text, EventArgs.Empty);
        }
        else
        {
            text.ClearValue(TextBlock.TextEffectsProperty);
            if (text.Name == "TrackTitle") text.Margin = new Thickness();
        }
    }

    // WPF's TextBlock shapes the original text, including fallback glyphs.
    // Move complete text elements so combining accents keep their base.
    private static void TrackText(object sender, EventArgs args)
    {
        var text = (TextBlock)sender;
        string value = text.Text ?? "";
        int[] starts = StringInfo.ParseCombiningCharacters(value);
        bool title = text.Name == "TrackTitle";
        double step = title ? -0.32 : 0.24;
        int count = starts.Length;
        if (title && count != 0)
        {
            var caption = (FrameworkElement)((FrameworkElement)((FrameworkElement)text.Parent).Parent).Parent;
            var type = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
            // Give the native ellipsis just the width reclaimed by visible gaps.
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo + 1) / 2;
                string sample = mid == starts.Length ? value : value.Substring(0, starts[mid]) + "…";
                var line = new FormattedText(sample, CultureInfo.CurrentUICulture, text.FlowDirection, type,
                    text.FontSize, Brushes.White, VisualTreeHelper.GetDpi(text).PixelsPerDip);
                if (line.WidthIncludingTrailingWhitespace + (mid - 1) * step <= caption.Width) lo = mid;
                else hi = mid - 1;
            }
            count = Math.Min(starts.Length, lo + 1);
            text.Margin = new Thickness(0, 0, Math.Min(0, (count - 1) * step), 0);
        }
        var effects = new TextEffectCollection();
        int anchor = text.Name == "Duration" ? count - 1 : 0;
        for (int i = 0; i < count; i++)
        {
            if (i == anchor) continue;
            int end = i + 1 < starts.Length ? starts[i + 1] : value.Length;
            effects.Add(new TextEffect(new TranslateTransform((i - anchor) * step, 0), null, null, starts[i], end - starts[i]));
        }
        effects.Freeze();
        text.TextEffects = effects;
    }

    private static void LineHeight(TextBlock text, double height)
    {
        text.LineStackingStrategy = double.IsNaN(height) ? LineStackingStrategy.MaxHeight : LineStackingStrategy.BlockLineHeight;
        text.LineHeight = height;
    }

    private static void SetSliders(Window window, bool active)
    {
        var seek = (Slider)window.FindName("SeekBar");
        var volume = (Slider)window.FindName("Volume");
        var sliderStyle = (Style)window.FindResource(active ? "IslandSlider" : "VolumeStyle");
        seek.Style = volume.Style = sliderStyle;
        IslandSliderMotion.SetEnabled(seek, active);
        IslandSliderMotion.SetEnabled(volume, active);
        seek.Margin = active ? new Thickness() : new Thickness(-7, -5, -7, 0);
        seek.Height = active ? 18 : 22;
        seek.Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        volume.Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        var popup = (Border)window.FindName("VolumeBar");
        popup.Background = new SolidColorBrush(active ? Color.FromRgb(26, 26, 26) : Color.FromArgb(20, 255, 255, 255));
        popup.BorderBrush = new SolidColorBrush(Color.FromArgb(59, 255, 255, 255));
        popup.BorderThickness = new Thickness(active ? 1 : 0);
        popup.CornerRadius = new CornerRadius(active ? 16 : 14.5);
        popup.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        var body = (Grid)window.FindName("VolumeBody");
        body.Margin = active ? new Thickness(12, 0, 12, 0) : new Thickness(10, 0, 9, 0);
        body.ColumnDefinitions[0].Width = new GridLength(active ? 0 : 24);
        body.ColumnDefinitions[2].Width = new GridLength(active ? 0 : 35);
        ((FrameworkElement)window.FindName("InlineSpeaker")).Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        volume.Margin = active ? new Thickness() : new Thickness(1, 0, 2, 0);
        volume.Height = active ? 20 : double.NaN;
    }

    private static void OnHoverChanged(object sender, System.Windows.Input.MouseEventArgs args)
    {
        var button = (Button)sender;
        var visual = button.Template.FindName("Visual", button) as Grid;
        if (visual == null) return;
        var scale = (ScaleTransform)visual.RenderTransform;
        if (scale.IsFrozen) { scale = scale.Clone(); visual.RenderTransform = scale; }
        double size = button.IsMouseOver ? 1.05 : 1;
        Animate(scale, ScaleTransform.ScaleXProperty, size);
        Animate(scale, ScaleTransform.ScaleYProperty, size);
        if (button.Name == "PlayPause") return;
        double opacity = button.IsMouseOver ? 1 : 0.6;
        double previous = visual.Opacity;
        visual.BeginAnimation(UIElement.OpacityProperty, null);
        visual.Opacity = opacity;
        if (SystemParameters.ClientAreaAnimation)
            visual.BeginAnimation(UIElement.OpacityProperty, Transition(previous, opacity));
    }

    private static void Animate(ScaleTransform scale, DependencyProperty property, double target)
    {
        var before = (double)scale.GetValue(property);
        scale.BeginAnimation(property, null);
        scale.SetValue(property, target);
        if (SystemParameters.ClientAreaAnimation) scale.BeginAnimation(property, Transition(before, target));
    }

    internal static DoubleAnimationUsingKeyFrames Transition(double from, double to)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150)),
            new KeySpline(0, 0, 0.58, 1)));
        return animation;
    }
}
