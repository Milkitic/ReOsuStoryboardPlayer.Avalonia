using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

/// <summary>
/// Custom-drawn Fluent 2 media scrub bar with pointer/touch scrubbing,
/// lead-in 00:00 marker, hover preview highlight, dual-ring Win11 thumb,
/// and floating timestamp capsule.
/// </summary>
public sealed class StoryboardSeekBar : Control
{
    private const double TrackInset = 10;
    private const double RestingTrackHeight = 4;
    private const double ActiveTrackHeight = 6;
    private const double TooltipHeight = 20;
    private const double TrackCenterOffsetFromBottom = 11;

    private static readonly Typeface MonoTypeface = new(
        new FontFamily("Cascadia Mono, Consolas, Menlo, Courier New, monospace"),
        FontStyle.Normal,
        FontWeight.SemiBold);

    private static readonly IBrush DefaultTrackBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush DefaultHoverBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush DefaultAccentBrush = new SolidColorBrush(Color.FromRgb(0x60, 0xCD, 0xFF));
    private static readonly IBrush DefaultThumbOuterBrush = new SolidColorBrush(Color.FromRgb(0x32, 0x34, 0x3A));
    private static readonly IBrush DefaultThumbBorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush DefaultThumbShadowBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0x00, 0x00, 0x00));
    private static readonly IBrush DefaultLeadInTickBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush DefaultTooltipBackground = new SolidColorBrush(Color.FromArgb(0xEB, 0x20, 0x22, 0x28));
    private static readonly IBrush DefaultTooltipBorder = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush DefaultTooltipForeground = Brushes.White;

    public static readonly StyledProperty<TimeSpan> CurrentTimeProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, TimeSpan>(nameof(CurrentTime));

    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, TimeSpan>(nameof(Duration));

    public static readonly StyledProperty<TimeSpan> LeadInProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, TimeSpan>(nameof(LeadIn));

    public static readonly StyledProperty<IBrush> AccentBrushProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, IBrush>(nameof(AccentBrush), DefaultAccentBrush);

    public static readonly StyledProperty<IBrush> TrackBrushProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, IBrush>(nameof(TrackBrush), DefaultTrackBrush);

    public static readonly StyledProperty<IBrush> HoverTrackBrushProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, IBrush>(nameof(HoverTrackBrush), DefaultHoverBrush);

    public static readonly StyledProperty<IBrush> ThumbOuterBrushProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, IBrush>(nameof(ThumbOuterBrush), DefaultThumbOuterBrush);

    public static readonly StyledProperty<IBrush> ThumbBorderBrushProperty =
        AvaloniaProperty.Register<StoryboardSeekBar, IBrush>(nameof(ThumbBorderBrush), DefaultThumbBorderBrush);

    private bool isPointerOver;
    private bool isScrubbing;
    private double hoverFraction;
    private double scrubFraction;

    static StoryboardSeekBar()
    {
        AffectsRender<StoryboardSeekBar>(
            CurrentTimeProperty,
            DurationProperty,
            LeadInProperty,
            AccentBrushProperty,
            TrackBrushProperty,
            HoverTrackBrushProperty,
            ThumbOuterBrushProperty,
            ThumbBorderBrushProperty);
    }

    public StoryboardSeekBar()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        Height = 42;
    }

    public TimeSpan CurrentTime
    {
        get => GetValue(CurrentTimeProperty);
        set => SetValue(CurrentTimeProperty, value);
    }

    public TimeSpan Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public TimeSpan LeadIn
    {
        get => GetValue(LeadInProperty);
        set => SetValue(LeadInProperty, value);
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

    public IBrush HoverTrackBrush
    {
        get => GetValue(HoverTrackBrushProperty);
        set => SetValue(HoverTrackBrushProperty, value);
    }

    public IBrush ThumbOuterBrush
    {
        get => GetValue(ThumbOuterBrushProperty);
        set => SetValue(ThumbOuterBrushProperty, value);
    }

    public IBrush ThumbBorderBrush
    {
        get => GetValue(ThumbBorderBrushProperty);
        set => SetValue(ThumbBorderBrushProperty, value);
    }

    public bool IsScrubbing => isScrubbing;

    public event Action<double> ScrubStarted;
    public event Action<double> ScrubMoved;
    public event Action<double> ScrubCompleted;
    public event Action<double> StepRequested;

    internal static double ComputeFraction(TimeSpan currentTime, TimeSpan duration, TimeSpan leadIn)
    {
        var totalMs = (duration + leadIn).TotalMilliseconds;
        if (totalMs <= 0 || !double.IsFinite(totalMs))
            return 0;

        var elapsedMs = (currentTime + leadIn).TotalMilliseconds;
        return Math.Clamp(elapsedMs / totalMs, 0, 1);
    }

    internal static TimeSpan ComputeTime(double fraction, TimeSpan duration, TimeSpan leadIn)
    {
        var totalMs = (duration + leadIn).TotalMilliseconds;
        if (totalMs <= 0 || !double.IsFinite(totalMs))
            return TimeSpan.Zero;

        return TimeSpan.FromMilliseconds(totalMs * Math.Clamp(fraction, 0, 1) - leadIn.TotalMilliseconds);
    }

    internal static double ComputeLeadInFraction(TimeSpan duration, TimeSpan leadIn)
    {
        if (leadIn <= TimeSpan.Zero)
            return 0;

        var totalMs = (duration + leadIn).TotalMilliseconds;
        if (totalMs <= 0 || !double.IsFinite(totalMs))
            return 0;

        return Math.Clamp(leadIn.TotalMilliseconds / totalMs, 0, 1);
    }

    internal static string FormatTime(TimeSpan time)
    {
        var negative = time < TimeSpan.Zero;
        var abs = negative ? time.Duration() : time;
        var text = abs.TotalHours >= 1
            ? abs.ToString(@"h\:mm\:ss\.fff", CultureInfo.InvariantCulture)
            : abs.ToString(@"mm\:ss\.fff", CultureInfo.InvariantCulture);
        return negative ? "-" + text : text;
    }

    private double PositionToFraction(Point point)
    {
        var trackWidth = Bounds.Width - TrackInset * 2;
        if (trackWidth <= 0)
            return 0;

        return Math.Clamp((point.X - TrackInset) / trackWidth, 0, 1);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        isPointerOver = true;
        hoverFraction = PositionToFraction(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        isPointerOver = false;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled)
            return;

        var point = e.GetCurrentPoint(this);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;

        Focus();
        isPointerOver = true;
        isScrubbing = true;
        scrubFraction = PositionToFraction(point.Position);
        hoverFraction = scrubFraction;
        e.Pointer.Capture(this);
        InvalidateVisual();
        ScrubStarted?.Invoke(scrubFraction);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var fraction = PositionToFraction(e.GetPosition(this));
        hoverFraction = fraction;

        if (isScrubbing)
        {
            scrubFraction = fraction;
            ScrubMoved?.Invoke(scrubFraction);
            e.Handled = true;
        }

        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!isScrubbing)
            return;

        scrubFraction = PositionToFraction(e.GetPosition(this));
        hoverFraction = scrubFraction;
        FinishScrub(e.Pointer);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (isScrubbing)
            FinishScrub(null);
    }

    private void FinishScrub(IPointer pointer)
    {
        isScrubbing = false;
        if (pointer?.Captured == this)
            pointer.Capture(null);

        InvalidateVisual();
        ScrubCompleted?.Invoke(scrubFraction);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled)
            return;

        var stepSeconds = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1d : 5d;
        if (e.Key == Key.Left)
        {
            StepRequested?.Invoke(-stepSeconds);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            StepRequested?.Invoke(stepSeconds);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= TrackInset * 2 || height <= 0)
            return;

        var trackLeft = TrackInset;
        var trackWidth = width - TrackInset * 2;
        var trackCenterY = height - TrackCenterOffsetFromBottom;
        var isActive = isPointerOver || isScrubbing;
        var trackHeight = isActive ? ActiveTrackHeight : RestingTrackHeight;
        var trackRadius = trackHeight / 2;
        var trackTop = trackCenterY - trackRadius;

        var progressFraction = isScrubbing
            ? scrubFraction
            : ComputeFraction(CurrentTime, Duration, LeadIn);

        var progressX = trackLeft + trackWidth * progressFraction;

        // Invisible hit-test fill across entire control bounds for comfortable touch/mouse targeting.
        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, width, height));

        // 1. Base track pill
        var trackRect = new Rect(trackLeft, trackTop, trackWidth, trackHeight);
        context.DrawRectangle(TrackBrush ?? DefaultTrackBrush, null, trackRect, trackRadius, trackRadius);

        // 2. Hover preview segment (desktop pointer hover ahead of playhead)
        if (isPointerOver && !isScrubbing && hoverFraction > progressFraction)
        {
            var hoverWidth = trackWidth * hoverFraction;
            if (hoverWidth > 0)
            {
                var hoverRect = new Rect(trackLeft, trackTop, hoverWidth, trackHeight);
                context.DrawRectangle(HoverTrackBrush ?? DefaultHoverBrush, null, hoverRect, trackRadius, trackRadius);
            }
        }

        // 3. Lead-in 00:00 boundary tick when beatmap has lead-in
        var leadInFraction = ComputeLeadInFraction(Duration, LeadIn);
        if (leadInFraction is > 0.005 and < 0.995)
        {
            var zeroX = trackLeft + trackWidth * leadInFraction;
            var tickRect = new Rect(zeroX - 1, trackCenterY - 5.5, 2, 11);
            context.DrawRectangle(DefaultLeadInTickBrush, null, tickRect, 1, 1);
        }

        // 4. Progress fill pill
        var fillWidth = Math.Max(0, progressX - trackLeft);
        if (fillWidth > 0.5)
        {
            var fillRect = new Rect(trackLeft, trackTop, fillWidth, trackHeight);
            context.DrawRectangle(AccentBrush ?? DefaultAccentBrush, null, fillRect, trackRadius, trackRadius);
        }

        // 5. Fluent 2 dual-ring thumb
        var outerRadius = isActive ? 8.5 : 6.0;
        var innerRadius = isScrubbing ? 4.0 : isPointerOver ? 5.6 : 3.6;
        var thumbCenter = new Point(progressX, trackCenterY);

        context.DrawEllipse(DefaultThumbShadowBrush, null, new Point(thumbCenter.X, thumbCenter.Y + 1), outerRadius + 1, outerRadius + 1);
        context.DrawEllipse(
            ThumbOuterBrush ?? DefaultThumbOuterBrush,
            new Pen(ThumbBorderBrush ?? DefaultThumbBorderBrush, 1),
            thumbCenter,
            outerRadius,
            outerRadius);
        context.DrawEllipse(AccentBrush ?? DefaultAccentBrush, null, thumbCenter, innerRadius, innerRadius);

        // 6. Floating timestamp capsule on hover / scrub (kept strictly inside control bounds for BitmapCache safety)
        if (isActive && Duration + LeadIn > TimeSpan.Zero)
        {
            var previewFraction = isScrubbing ? scrubFraction : hoverFraction;
            var previewTime = ComputeTime(previewFraction, Duration, LeadIn);
            var text = FormatTime(previewTime);

            var formatted = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MonoTypeface,
                12,
                DefaultTooltipForeground);

            const double padX = 7;
            var pillWidth = formatted.Width + padX * 2;
            var pillHeight = TooltipHeight;
            var anchorX = trackLeft + trackWidth * previewFraction;
            var pillX = Math.Clamp(anchorX - pillWidth / 2, 2, Math.Max(2, width - pillWidth - 2));
            var pillY = Math.Max(0, trackCenterY - outerRadius - pillHeight - 4);

            var pillRect = new Rect(pillX, pillY, pillWidth, pillHeight);
            context.DrawRectangle(DefaultTooltipBackground, new Pen(DefaultTooltipBorder, 1), pillRect, 5, 5);
            context.DrawText(formatted, new Point(pillX + padX, pillY + (pillHeight - formatted.Height) / 2));
        }
    }
}
