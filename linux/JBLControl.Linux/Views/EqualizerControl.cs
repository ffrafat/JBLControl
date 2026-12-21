using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using JBLControlKit.Windows;

namespace JBLControl.Linux.Views;

/// <summary>
/// The custom equalizer's band columns and combined response curve, drawn in one control. Ported from the Windows
/// app's EqualizerControl.cs and Sources/JBLControl/Views/EqualizerView.swift (BandColumn + ResponseCurve): bars are
/// evenly spaced, so x follows band index and the curve interpolates frequency logarithmically between them.
/// Drag a column to change its band; with the keyboard, Left/Right pick a band and Up/Down change it.
/// </summary>
public sealed class EqualizerControl : Control
{
    private const double BarHeight = 150;
    private const double LabelHeight = 22;
    private const double BarWidth = 8;
    private const double ThumbSize = 18;

    /// <summary>Raised while dragging, with the band index and the unsnapped gain under the pointer.</summary>
    public event Action<int, float>? GainChanged;

    private static readonly IBrush BoostBrush = Gradient(up: true);
    private static readonly IBrush CutBrush = Gradient(up: false);
    private static readonly IPen CurvePen = new Pen(new SolidColorBrush(Color.FromArgb(0x8C, 0xFA, 0x61, 0x29)), 2,
        lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private IReadOnlyList<EQBandSpec> specs = Array.Empty<EQBandSpec>();
    private IReadOnlyList<float> gains = Array.Empty<float>();
    private EQBand[]? curveBands;
    private bool editable;
    private bool interactive;
    private int dragging = -1;
    private int hovering = -1;
    private int focusedBand = -1;

    public EqualizerControl()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        Height = BarHeight + LabelHeight;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <param name="curveBands">The combined parametric response, or null on models whose custom EQ isn't parametric.</param>
    /// <param name="editable">Writes are allowed (the model can be written to and the EQ isn't locked).</param>
    /// <param name="enabled">The speaker's EQ state has been read, so dragging makes sense.</param>
    public void Update(IReadOnlyList<EQBandSpec> specs, IReadOnlyList<float> gains, EQBand[]? curveBands, bool editable, bool enabled)
    {
        if (!specs.Select(s => (s.Label, s.Frequency)).SequenceEqual(this.specs.Select(s => (s.Label, s.Frequency))))
        {
            this.specs = specs;
            focusedBand = -1;
        }
        this.gains = gains;
        this.curveBands = curveBands;
        this.editable = editable;
        interactive = editable && enabled;
        Cursor = interactive ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        Focusable = interactive;
        if (!interactive) dragging = -1;
        InvalidateVisual();
    }

    /// <summary>Display range in dB: the bands' own limits plus a little headroom.</summary>
    private (double Low, double High) Range
    {
        get
        {
            double low = specs.Count == 0 ? -6 : specs.Min(s => s.RangeLow);
            double high = specs.Count == 0 ? 6 : specs.Max(s => s.RangeHigh);
            return (low - 1, high + 1);
        }
    }

    private static double Y(double gain, (double Low, double High) range) =>
        BarHeight * (1 - (Math.Clamp(gain, range.Low, range.High) - range.Low) / (range.High - range.Low));

    private double Value(int i) => i < gains.Count ? gains[i] : 0;

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    public override void Render(DrawingContext context)
    {
        int n = specs.Count;
        double w = Bounds.Width;
        if (n == 0 || w <= 0) return;
        double column = w / n;
        var range = Range;
        double zeroY = Y(0, range);
        var track = Resource("TrackBg", Brushes.Gray);
        var fg = Resource("Fg", Brushes.Black);
        var dim = Resource("DimFg", Brushes.Gray);
        var accent = Resource("AccentBg", Brushes.DodgerBlue);
        var bubbleBg = Resource("PopoverBg", Brushes.White);
        var typeface = new Typeface(FontFamily.Parse("Adwaita Sans, Ubuntu Sans, Cantarell, Noto Sans, fonts:Inter#Inter"));

        // Zero line, behind everything.
        context.DrawLine(new Pen(track, 1, new DashStyle(new double[] { 3, 3 }, 0)), new Point(0, zeroY), new Point(w, zeroY));

        for (int i = 0; i < n; i++)
        {
            double x = column * (i + 0.5);
            double value = Value(i);
            double valueY = Y(value, range);
            context.DrawRectangle(track, null, new RoundedRect(new Rect(x - BarWidth / 2, 0, BarWidth, BarHeight), BarWidth / 2));
            double top = Math.Min(zeroY, valueY), height = Math.Max(Math.Abs(zeroY - valueY), 2);
            using (context.PushOpacity(editable ? 1 : 0.45))
                context.DrawRectangle(value >= 0 ? BoostBrush : CutBrush, null, new RoundedRect(new Rect(x - BarWidth / 2, top, BarWidth, height), BarWidth / 2));

            // Band label under the column.
            var label = new FormattedText(specs[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11.5, dim);
            context.DrawText(label, new Point(x - label.Width / 2, BarHeight + 6));
        }

        if (curveBands is not null && n > 1)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var logs = specs.Select(s => Math.Log2(s.Frequency)).ToArray();
                const int steps = 120;
                for (int s = 0; s <= steps; s++)
                {
                    // Half a column beyond each end.
                    double position = -0.5 + (double)n * s / steps;
                    int lower = Math.Clamp((int)Math.Floor(position), 0, n - 2);
                    double t = position - lower;
                    double f = Math.Pow(2, logs[lower] + (logs[lower + 1] - logs[lower]) * t);
                    var point = new Point(column / 2 + position * column, Y(EQResponse.Gain(f, curveBands), range));
                    if (s == 0) g.BeginFigure(point, false);
                    else g.LineTo(point);
                }
                g.EndFigure(false);
            }
            context.DrawGeometry(null, CurvePen, geometry);
        }

        if (!editable) return;
        for (int i = 0; i < n; i++)
        {
            double x = column * (i + 0.5);
            double value = Value(i);
            double valueY = Y(value, range);
            double scale = dragging == i ? 1.2 : hovering == i || focusedBand == i ? 1.08 : 1;
            double r = ThumbSize / 2 * scale;
            bool focused = focusedBand == i && IsFocused;
            using (context.PushOpacity(interactive ? 1 : 0.6))
            {
                context.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 1), new Point(x, valueY + 1), r, r);
                context.DrawEllipse(Brushes.White, focused ? new Pen(accent, 2) : new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1), new Point(x, valueY), r, r);
            }

            bool show = interactive && (dragging == i || (dragging < 0 && (hovering == i || focused)));
            if (!show) continue;
            string format = specs[i].Step < 1 ? "+0.0;-0.0;0.0" : "+0;-0;0";
            var text = new FormattedText(value.ToString(format, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(typeface.FontFamily, weight: FontWeight.Bold), 11.5, fg);
            var bubble = new Rect(x - 22, Math.Max(valueY - 36, -6), 44, 22);
            context.DrawRectangle(bubbleBg, new Pen(Resource("SeparatorBrush", Brushes.Gray), 1), new RoundedRect(bubble, 8),
                new BoxShadows(new BoxShadow { OffsetY = 1, Blur = 4, Color = Color.FromArgb(0x30, 0, 0, 0) }));
            context.DrawText(text, new Point(bubble.Center.X - text.Width / 2, bubble.Center.Y - text.Height / 2));
        }
    }

    // MARK: Pointer

    private int BandAt(double x)
    {
        if (specs.Count == 0 || Bounds.Width <= 0) return -1;
        return Math.Clamp((int)(x / (Bounds.Width / specs.Count)), 0, specs.Count - 1);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!interactive || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this);
        dragging = BandAt(p.X);
        if (dragging < 0) return;
        focusedBand = dragging;
        Focus(NavigationMethod.Pointer);
        e.Pointer.Capture(this);
        Drag(p.Y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (dragging >= 0)
        {
            Drag(p.Y);
            e.Handled = true;
            return;
        }
        int band = interactive && p.Y < BarHeight + LabelHeight ? BandAt(p.X) : -1;
        if (band == hovering) return;
        hovering = band;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        EndDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        hovering = -1;
        InvalidateVisual();
    }

    private void EndDrag()
    {
        if (dragging < 0) return;
        dragging = -1;
        InvalidateVisual();
    }

    private void Drag(double y)
    {
        var range = Range;
        double g = range.High - y / BarHeight * (range.High - range.Low);
        GainChanged?.Invoke(dragging, (float)g);
        InvalidateVisual();
    }

    // MARK: Keyboard

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        if (focusedBand < 0 && specs.Count > 0) focusedBand = 0;
        InvalidateVisual();
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!interactive || specs.Count == 0) return;
        int band = Math.Clamp(focusedBand, 0, specs.Count - 1);
        var spec = specs[band];
        switch (e.Key)
        {
            case Key.Left:
                focusedBand = Math.Max(0, band - 1);
                break;
            case Key.Right:
                focusedBand = Math.Min(specs.Count - 1, band + 1);
                break;
            case Key.Up:
                GainChanged?.Invoke(band, (float)(Value(band) + spec.Step));
                break;
            case Key.Down:
                GainChanged?.Invoke(band, (float)(Value(band) - spec.Step));
                break;
            case Key.PageUp:
                GainChanged?.Invoke(band, (float)(Value(band) + spec.Step * 4));
                break;
            case Key.PageDown:
                GainChanged?.Invoke(band, (float)(Value(band) - spec.Step * 4));
                break;
            case Key.Home:
                GainChanged?.Invoke(band, 0);
                break;
            default:
                return;
        }
        e.Handled = true;
        InvalidateVisual();
    }

    private static IBrush Gradient(bool up) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.5, up ? 0 : 1, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, up ? 1 : 0, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromRgb(0xFF, 0x94, 0x29), 0), new GradientStop(Color.FromRgb(0xE6, 0x2E, 0x33), 1) },
    };
}
