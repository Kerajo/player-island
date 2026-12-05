using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

internal sealed class VolumePopupMotion
{
    private const double ClosedOffset = 4;
    private readonly Border panel;
    private readonly TranslateTransform offset = new TranslateTransform();
    private int revision;

    public bool IsOpen { get; private set; }

    public VolumePopupMotion(Border panel)
    {
        this.panel = panel;
        panel.RenderTransform = offset;
    }

    public void ResetInline()
    {
        revision++;
        IsOpen = false;
        SetVisual(1, 0);
        SetInteractive(true);
        panel.Visibility = Visibility.Visible;
    }

    public void SetOpen(bool open, bool animate)
    {
        if (animate && open == IsOpen) return;
        IsOpen = open;
        int current = ++revision;
        double targetOpacity = open ? 1 : 0;
        double targetOffset = open ? 0 : ClosedOffset;
        double previousOpacity = panel.Visibility == Visibility.Visible ? panel.Opacity : 0;
        double previousOffset = panel.Visibility == Visibility.Visible ? offset.Y : ClosedOffset;
        SetInteractive(open);
        SetVisual(targetOpacity, targetOffset);

        if (!animate || !SystemParameters.ClientAreaAnimation || previousOpacity == targetOpacity)
        {
            panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        panel.Visibility = Visibility.Visible;
        var duration = TimeSpan.FromMilliseconds(Math.Max(1, (open ? 170 : 120) *
            Math.Abs(targetOpacity - previousOpacity)));
        var ease = new QuadraticEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = new DoubleAnimation(previousOpacity, targetOpacity, duration)
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        if (!open)
            fade.Completed += (sender, args) =>
            {
                if (current == revision) panel.Visibility = Visibility.Collapsed;
            };
        panel.BeginAnimation(UIElement.OpacityProperty, fade);
        offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(previousOffset, targetOffset, duration)
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private void SetInteractive(bool active)
    {
        panel.IsHitTestVisible = active;
        KeyboardNavigation.SetTabNavigation(panel, active ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
    }

    private void SetVisual(double opacity, double translation)
    {
        panel.BeginAnimation(UIElement.OpacityProperty, null);
        offset.BeginAnimation(TranslateTransform.YProperty, null);
        panel.Opacity = opacity;
        offset.Y = translation;
    }
}
