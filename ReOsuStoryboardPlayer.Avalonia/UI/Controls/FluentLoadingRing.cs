using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

/// <summary>
/// Custom-drawn Windows 11 Fluent 2 indeterminate ProgressRing.
/// Smoothly animates head/tail sweep angles while attached and visible.
/// </summary>
public sealed class FluentLoadingRing : Control
{
    private static readonly IBrush DefaultAccentBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));
    private static readonly IBrush DefaultTrackBrush = new SolidColorBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

    public static readonly StyledProperty<IBrush> AccentBrushProperty =
        AvaloniaProperty.Register<FluentLoadingRing, IBrush>(nameof(AccentBrush), DefaultAccentBrush);

    public static readonly StyledProperty<IBrush> TrackBrushProperty =
        AvaloniaProperty.Register<FluentLoadingRing, IBrush>(nameof(TrackBrush), DefaultTrackBrush);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<FluentLoadingRing, double>(nameof(StrokeThickness), 3.5);

    private readonly DispatcherTimer timer;
    private readonly Stopwatch stopwatch = new();

    static FluentLoadingRing()
    {
        AffectsRender<FluentLoadingRing>(AccentBrushProperty, TrackBrushProperty, StrokeThicknessProperty);
    }

    public FluentLoadingRing()
    {
        Width = 36;
        Height = 36;
        IsHitTestVisible = false;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => InvalidateVisual();
    }

    public IBrush AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public IBrush TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTimer();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (VisualRoot != null && IsVisible)
        {
            if (!stopwatch.IsRunning)
                stopwatch.Start();
            if (!timer.IsEnabled)
                timer.Start();
        }
        else
        {
            StopTimer();
        }
    }

    private void StopTimer()
    {
        timer.Stop();
        stopwatch.Stop();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var size = Math.Min(Bounds.Width, Bounds.Height);
        var stroke = Math.Clamp(StrokeThickness, 1.5, size / 4);
        var radius = (size - stroke) / 2;
        if (radius <= 1)
            return;

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);

        // Subtle background ring
        var trackPen = new Pen(TrackBrush ?? DefaultTrackBrush, stroke);
        context.DrawEllipse(null, trackPen, center, radius, radius);

        // Fluent 2 breathing arc sweep (1.35s rotation + 1.8s sweep oscillation)
        var t = stopwatch.Elapsed.TotalSeconds;
        var baseAngleDeg = (t * 270.0) % 360.0;
        var wave = 0.5 - 0.5 * Math.Cos(t * Math.PI * 1.15);
        var sweepDeg = 38.0 + wave * 195.0;
        var startDeg = baseAngleDeg - 90.0;

        var startRad = startDeg * Math.PI / 180.0;
        var endRad = (startDeg + sweepDeg) * Math.PI / 180.0;

        var startPoint = new Point(
            center.X + radius * Math.Cos(startRad),
            center.Y + radius * Math.Sin(startRad));
        var endPoint = new Point(
            center.X + radius * Math.Cos(endRad),
            center.Y + radius * Math.Sin(endRad));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(startPoint, isFilled: false);
            ctx.ArcTo(
                endPoint,
                new Size(radius, radius),
                rotationAngle: 0,
                isLargeArc: sweepDeg > 180.0,
                sweepDirection: SweepDirection.Clockwise);
        }

        var accentPen = new Pen(AccentBrush ?? DefaultAccentBrush, stroke, lineCap: PenLineCap.Round);
        context.DrawGeometry(null, accentPen, geometry);
    }
}
