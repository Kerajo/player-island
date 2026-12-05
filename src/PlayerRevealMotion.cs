using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

internal enum RevealAnimation { Standard, Capsule, Lift }

internal sealed class PlayerRevealMotion
{
    public static readonly string[] Names = { "Стандартная", "Раскрытие капсулы", "Подъём от значка" };

    private readonly FrameworkElement surface;
    private readonly Border card;
    private readonly FrameworkElement content;
    private readonly ScaleTransform scale = new ScaleTransform(1, 1);
    private readonly TranslateTransform offset = new TranslateTransform();
    private readonly RectangleGeometry outline = new RectangleGeometry();
    private readonly RectangleGeometry shadowBounds = new RectangleGeometry();
    private readonly TranslateTransform shadowCutoutPosition = new TranslateTransform();
    private Rect expanded, collapsed;
    private double closedOffset;
    private RevealAnimation animation;
    private int revision;

    public PlayerRevealMotion(FrameworkElement surface, Border card, FrameworkElement content, Path shadow,
        FrameworkElement shadowLayer)
    {
        this.surface = surface;
        this.card = card;
        this.content = content;
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(offset);
        surface.RenderTransform = transform;
        shadow.Data = outline;
        // Clip the opaque silhouette after applying its shadow so the glass can see through it.
        var shadowCutout = new GeometryGroup { Transform = shadowCutoutPosition };
        shadowCutout.Children.Add(outline);
        shadowLayer.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, shadowBounds, shadowCutout);
    }

    public void Prepare(RevealAnimation choice, Size size, double anchorX, bool aboveAnchor)
    {
        Cancel();
        animation = choice;
        bool capsule = animation == RevealAnimation.Capsule;
        expanded = new Rect(size);
        var capsuleWidth = size.Width * 0.28;
        var capsuleHeight = size.Height * 0.24;
        var capsuleLeft = Math.Max(0, Math.Min(size.Width - capsuleWidth, size.Width * anchorX - capsuleWidth / 2));
        collapsed = new Rect(capsuleLeft, aboveAnchor ? size.Height - capsuleHeight : 0, capsuleWidth, capsuleHeight);
        double travel = capsule ? 8 : 10;
        closedOffset = aboveAnchor ? travel : -travel;
        outline.RadiusX = outline.RadiusY = card.CornerRadius.TopLeft;
        var margin = card.Margin;
        shadowBounds.Rect = new Rect(0, 0, size.Width + margin.Left + margin.Right, size.Height + margin.Top + margin.Bottom);
        shadowCutoutPosition.X = margin.Left;
        shadowCutoutPosition.Y = margin.Top;
        surface.RenderTransformOrigin = new Point(
            (margin.Left + anchorX * size.Width) / (margin.Left + size.Width + margin.Right),
            (margin.Top + (aboveAnchor ? size.Height : 0)) / (margin.Top + size.Height + margin.Bottom));

        bool animate = SystemParameters.ClientAreaAnimation;
        surface.Opacity = animate ? 0 : 1;
        scale.ScaleX = scale.ScaleY = animate && animation == RevealAnimation.Standard ? 0.96 : 1;
        offset.Y = animate && animation != RevealAnimation.Standard ? closedOffset : 0;
        content.Opacity = capsule && animate ? 0 : 1;
        outline.Rect = capsule && animate ? collapsed : expanded;
        card.Clip = capsule && animate ? outline : null;
    }

    public void SetOpen(bool open, Action hide)
    {
        int current = ++revision;
        double opacity = open ? 1 : 0;
        double fromOpacity = surface.Opacity;
        if (!SystemParameters.ClientAreaAnimation || fromOpacity == opacity)
        {
            Cancel();
            surface.Opacity = opacity;
            scale.ScaleX = scale.ScaleY = 1;
            offset.Y = 0;
            content.Opacity = 1;
            outline.Rect = expanded;
            card.Clip = null;
            if (!open) hide();
            return;
        }

        double fullDuration;
        switch (animation)
        {
            case RevealAnimation.Capsule: fullDuration = open ? 310 : 195; break;
            case RevealAnimation.Lift: fullDuration = open ? 200 : 135; break;
            default: fullDuration = open ? 210 : 130; break;
        }
        var time = TimeSpan.FromMilliseconds(Math.Max(1, fullDuration * Math.Abs(opacity - fromOpacity)));
        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = Fade(fromOpacity, opacity, time, ease);
        fade.Completed += (sender, args) =>
        {
            if (current != revision) return;
            if (!open)
            {
                hide();
                return;
            }
            card.Clip = null;
            content.Opacity = 1;
            content.BeginAnimation(UIElement.OpacityProperty, null);
        };
        surface.Opacity = opacity;
        surface.BeginAnimation(UIElement.OpacityProperty, fade);

        if (animation != RevealAnimation.Standard)
        {
            double targetOffset = open ? 0 : closedOffset;
            var move = Fade(offset.Y, targetOffset, time, ease);
            offset.Y = targetOffset;
            offset.BeginAnimation(TranslateTransform.YProperty, move);
            if (animation == RevealAnimation.Capsule) AnimateCapsule(open, time, ease);
            return;
        }
        double targetScale = open ? 1 : 0.96;
        var resize = Fade(scale.ScaleX, targetScale, time, ease);
        scale.ScaleX = scale.ScaleY = targetScale;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, resize);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, resize);
    }

    private void AnimateCapsule(bool open, TimeSpan time, IEasingFunction ease)
    {
        var from = outline.Rect;
        var target = open ? expanded : collapsed;
        outline.Rect = target;
        card.Clip = outline;
        outline.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(from, target, time)
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop });

        double fromContent = content.Opacity;
        double targetContent = open ? 1 : 0;
        var delay = open && fromContent == 0 ? TimeSpan.FromTicks(time.Ticks * 23 / 100) : TimeSpan.Zero;
        var appear = Fade(fromContent, targetContent, time - delay, ease);
        appear.BeginTime = delay;
        // Keep the current base opacity until the delayed fade starts.
        content.Opacity = fromContent;
        appear.FillBehavior = FillBehavior.HoldEnd;
        content.BeginAnimation(UIElement.OpacityProperty, appear);
    }

    public void Cancel()
    {
        revision++;
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        offset.BeginAnimation(TranslateTransform.YProperty, null);
        outline.BeginAnimation(RectangleGeometry.RectProperty, null);
        content.BeginAnimation(UIElement.OpacityProperty, null);
    }

    private static DoubleAnimation Fade(double from, double to, TimeSpan time, IEasingFunction ease)
    {
        return new DoubleAnimation(from, to, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
    }
}
