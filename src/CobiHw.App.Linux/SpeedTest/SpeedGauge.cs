using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using CobiHw.Presentation;

namespace CobiHw.App.Linux.SpeedTest;

/// <summary>
/// Speed test gauge: a 270° arc on the <see cref="SpeedGaugeScale"/> with a needle, the counterpart of the WPF
/// <c>SpeedGauge</c>, drawn the same way.
/// </summary>
/// <remarks>
/// The needle slides to each new value. Windows skips the slide when its animations are off; Linux has no common setting
/// for that outside each toolkit, so here it always slides.
/// Sized by its width: the arc ends at about 0.83 × width from the top.
/// </remarks>
public sealed class SpeedGauge : Control
{
    // The arc starts at the bottom left (135°, clockwise from the right) and sweeps 270°.
    private const double StartAngle = 135;
    private const double SweepAngle = 270;
    private const double ArcThickness = 14;
    // Room between the arc and the edge of the control.
    private const double EdgeGap = 20;
    // Mark labels and the needle tip sit inside the arc, this far from its center line.
    private const double LabelInset = 26;
    private const double LabelFontSize = 11;
    private const double NeedleHalfWidth = 3.5;
    private const double HubRadius = 7;
    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>Speed under the needle, in Mbps.</summary>
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<SpeedGauge, double>(nameof(Value));

    /// <summary>Filled part of the arc.</summary>
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<SpeedGauge, IBrush?>(nameof(Fill));

    /// <summary>Empty part of the arc.</summary>
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<SpeedGauge, IBrush?>(nameof(Track));

    /// <summary>Needle and hub.</summary>
    public static readonly StyledProperty<IBrush?> NeedleProperty = AvaloniaProperty.Register<SpeedGauge, IBrush?>(nameof(Needle));

    /// <summary>Mark labels.</summary>
    public static readonly StyledProperty<IBrush?> LabelProperty = AvaloniaProperty.Register<SpeedGauge, IBrush?>(nameof(Label));

    /// <summary>Font of the mark labels, inherited from the window.</summary>
    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<SpeedGauge>();

    // Where the needle is drawn, 0 to 1 along the arc; slides towards Value.
    private static readonly StyledProperty<double> PositionProperty = AvaloniaProperty.Register<SpeedGauge, double>("Position");

    static SpeedGauge() =>
        AffectsRender<SpeedGauge>(FillProperty, TrackProperty, NeedleProperty, LabelProperty, FontFamilyProperty, PositionProperty);

    /// <summary>Creates the gauge at zero.</summary>
    public SpeedGauge() =>
        // A new value mid-slide starts from where the needle is, so it never jumps.
        Transitions = [new DoubleTransition { Property = PositionProperty, Duration = SlideDuration, Easing = new CubicEaseOut() }];

    /// <inheritdoc cref="ValueProperty" />
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <inheritdoc cref="FillProperty" />
    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <inheritdoc cref="TrackProperty" />
    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    /// <inheritdoc cref="NeedleProperty" />
    public IBrush? Needle
    {
        get => GetValue(NeedleProperty);
        set => SetValue(NeedleProperty, value);
    }

    /// <inheritdoc cref="LabelProperty" />
    public IBrush? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <inheritdoc cref="FontFamilyProperty" />
    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var center = new Point(Bounds.Width / 2, Bounds.Width / 2);
        double radius = Bounds.Width / 2 - EdgeGap;

        if (radius <= 0)
        {
            return;
        }

        double position = GetValue(PositionProperty);
        context.DrawGeometry(null, ArcPen(Track), Arc(center, radius, 1));

        if (position > 0)
        {
            context.DrawGeometry(null, ArcPen(Fill), Arc(center, radius, position));
        }

        DrawLabels(context, center, radius - LabelInset);
        DrawNeedle(context, center, radius - LabelInset, position);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ValueProperty)
        {
            SetValue(PositionProperty, SpeedGaugeScale.Fraction(Value));
        }
    }

    // Point on a circle at a fraction of the sweep.
    private static Point At(Point center, double radius, double fraction)
    {
        double angle = (StartAngle + SweepAngle * fraction) * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
    }

    private static StreamGeometry Arc(Point center, double radius, double fraction)
    {
        var geometry = new StreamGeometry();

        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(At(center, radius, 0), isFilled: false);
            context.ArcTo(At(center, radius, fraction), new Size(radius, radius), rotationAngle: 0, isLargeArc: SweepAngle * fraction > 180, SweepDirection.Clockwise);
            context.EndFigure(isClosed: false);
        }

        return geometry;
    }

    private static Pen ArcPen(IBrush? brush) => new(brush, ArcThickness, lineCap: PenLineCap.Round);

    private void DrawLabels(DrawingContext context, Point center, double radius)
    {
        var typeface = new Typeface(FontFamily);
        double[] marks = SpeedGaugeScale.Marks;

        for (int i = 0; i < marks.Length; i++)
        {
            var text = new FormattedText(
                marks[i].ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                LabelFontSize,
                Label);
            Point spot = At(center, radius, (double)i / (marks.Length - 1));
            context.DrawText(text, new Point(spot.X - text.Width / 2, spot.Y - text.Height / 2));
        }
    }

    // A thin triangle from the hub to the needle tip, plus the hub.
    private void DrawNeedle(DrawingContext context, Point center, double length, double position)
    {
        Point tip = At(center, length, position);
        double angle = (StartAngle + SweepAngle * position) * Math.PI / 180;
        var side = new Vector(-Math.Sin(angle) * NeedleHalfWidth, Math.Cos(angle) * NeedleHalfWidth);

        var needle = new StreamGeometry();

        using (StreamGeometryContext geometry = needle.Open())
        {
            geometry.BeginFigure(center + side, isFilled: true);
            geometry.LineTo(tip);
            geometry.LineTo(center - side);
            geometry.EndFigure(isClosed: true);
        }

        context.DrawGeometry(Needle, null, needle);
        context.DrawEllipse(Needle, null, center, HubRadius, HubRadius);
    }
}
