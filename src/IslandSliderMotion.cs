using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

internal static class IslandSliderMotion
{
    private static readonly Duration Duration = new Duration(TimeSpan.FromMilliseconds(180));
    private const double RestScale = 0.86;

    public static void SetEnabled(Slider slider, bool enabled)
    {
        slider.MouseEnter -= OnPointerChanged;
        slider.MouseLeave -= OnPointerChanged;
        slider.IsKeyboardFocusWithinChanged -= OnStateChanged;
        slider.IsMouseCaptureWithinChanged -= OnStateChanged;
        slider.IsEnabledChanged -= OnStateChanged;
        slider.IsVisibleChanged -= OnVisibilityChanged;
        slider.Loaded -= OnLoaded;
        slider.ClearValue(Control.ForegroundProperty);
        if (!enabled) return;

        slider.Foreground = new SolidColorBrush(Colors.White);
        slider.MouseEnter += OnPointerChanged;
        slider.MouseLeave += OnPointerChanged;
        slider.IsKeyboardFocusWithinChanged += OnStateChanged;
        slider.IsMouseCaptureWithinChanged += OnStateChanged;
        slider.IsEnabledChanged += OnStateChanged;
        slider.IsVisibleChanged += OnVisibilityChanged;
        slider.Loaded += OnLoaded;
        Update(slider, false);
    }

    private static void OnPointerChanged(object sender, RoutedEventArgs args) { Update((Slider)sender, true); }
    private static void OnStateChanged(object sender, DependencyPropertyChangedEventArgs args) { Update((Slider)sender, true); }
    private static void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) { Update((Slider)sender, false); }
    private static void OnLoaded(object sender, RoutedEventArgs args) { Update((Slider)sender, false); }

    private static void Update(Slider slider, bool transition)
    {
        slider.ApplyTemplate();
        var thumb = slider.Template.FindName("Handle", slider) as Thumb;
        if (thumb == null) return;
        var scale = thumb.RenderTransform as ScaleTransform;
        if (scale == null)
        {
            scale = new ScaleTransform(RestScale, RestScale);
            thumb.RenderTransformOrigin = new Point(0.5, 0.5);
            thumb.RenderTransform = scale;
            thumb.Opacity = 0;
        }

        bool highlighted = slider.IsVisible && slider.IsEnabled &&
            (slider.IsMouseOver || slider.IsKeyboardFocusWithin || slider.IsMouseCaptureWithin);
        bool animate = transition && slider.IsVisible && SystemParameters.ClientAreaAnimation;
        var ink = (SolidColorBrush)slider.Foreground;
        var yellow = (SolidColorBrush)slider.FindResource("MusicYellow");
        Color color = highlighted ? yellow.Color : Colors.White;
        if (!animate || !Equals(ink.GetAnimationBaseValue(SolidColorBrush.ColorProperty), color))
        {
            var before = ink.Color;
            ink.BeginAnimation(SolidColorBrush.ColorProperty, null);
            ink.Color = color;
            if (animate)
                ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(before, color, Duration) {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                });
        }
        SetOpacity(thumb, highlighted ? 1 : 0, animate);
        double size = highlighted ? 1 : RestScale;
        SetScale(scale, ScaleTransform.ScaleXProperty, size, animate);
        SetScale(scale, ScaleTransform.ScaleYProperty, size, animate);
    }

    private static void SetOpacity(Thumb thumb, double target, bool animate)
    {
        if (animate && Equals(thumb.GetAnimationBaseValue(UIElement.OpacityProperty), target)) return;
        var before = thumb.Opacity;
        thumb.BeginAnimation(UIElement.OpacityProperty, null);
        thumb.Opacity = target;
        if (animate) thumb.BeginAnimation(UIElement.OpacityProperty, Transition(before, target));
    }

    private static void SetScale(ScaleTransform scale, DependencyProperty property, double target, bool animate)
    {
        if (animate && Equals(scale.GetAnimationBaseValue(property), target)) return;
        var before = (double)scale.GetValue(property);
        scale.BeginAnimation(property, null);
        scale.SetValue(property, target);
        if (animate) scale.BeginAnimation(property, Transition(before, target));
    }

    private static DoubleAnimation Transition(double from, double to)
    {
        return new DoubleAnimation(from, to, Duration) {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        };
    }
}
