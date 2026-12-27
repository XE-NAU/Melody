using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Melody;

// A rounded box whose corners ease into the edges instead of meeting them as plain circular arcs.
public sealed class SmoothBorder : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = Register<Brush?>(nameof(Background), null, false);
    public static readonly DependencyProperty StrokeProperty = Register<Brush?>(nameof(Stroke), null, false);
    public static readonly DependencyProperty StrokeThicknessProperty = Register(nameof(StrokeThickness), 0d, false);
    public static readonly DependencyProperty RadiusProperty = Register(nameof(Radius), 18d, false);
    public static readonly DependencyProperty PaddingProperty = Register(nameof(Padding), new Thickness(), true);
    public static readonly DependencyProperty ClipContentProperty = Register(nameof(ClipContent), false, true);

    private static DependencyProperty Register<T>(string name, T value, bool layout) =>
        DependencyProperty.Register(name, typeof(T), typeof(SmoothBorder), new FrameworkPropertyMetadata(value,
            layout ? FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender
                   : FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public bool ClipContent { get => (bool)GetValue(ClipContentProperty); set => SetValue(ClipContentProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        var padding = Padding;
        double width = padding.Left + padding.Right, height = padding.Top + padding.Bottom;
        if (Child == null) return new Size(width, height);
        Child.Measure(new Size(Math.Max(0, constraint.Width - width), Math.Max(0, constraint.Height - height)));
        return new Size(Child.DesiredSize.Width + width, Child.DesiredSize.Height + height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var padding = Padding;
        Child?.Arrange(new Rect(padding.Left, padding.Top,
            Math.Max(0, size.Width - padding.Left - padding.Right),
            Math.Max(0, size.Height - padding.Top - padding.Bottom)));
        return size;
    }

    protected override Geometry? GetLayoutClip(Size layoutSlotSize) =>
        ClipContent ? Shape(new Rect(RenderSize), Radius) : base.GetLayoutClip(layoutSlotSize);

    protected override void OnRender(DrawingContext drawing)
    {
        double inset = Stroke == null ? 0 : StrokeThickness / 2;
        var bounds = new Rect(inset, inset, Math.Max(0, ActualWidth - inset * 2), Math.Max(0, ActualHeight - inset * 2));
        if (bounds.Width == 0 || bounds.Height == 0) return;
        var pen = Stroke == null || StrokeThickness <= 0 ? null : new Pen(Stroke, StrokeThickness);
        drawing.DrawGeometry(Background, pen, Shape(bounds, Radius));
    }

    internal static Geometry Shape(Rect box, double radius)
    {
        double half = Math.Min(box.Width, box.Height) / 2;
        double r = Math.Min(Math.Max(radius, 0), half);
        if (r <= 0) return new RectangleGeometry(box);
        // The curve starts further along the edge than a circle would, then tightens toward the corner.
        double reach = Math.Min(r * 1.5, half);
        double handle = reach * (0.4477 - 0.2577 * ((reach / r - 1) / 0.5));
        double left = box.Left, top = box.Top, right = box.Right, bottom = box.Bottom;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(left + reach, top), true, true);
            path.LineTo(new Point(right - reach, top), true, false);
            path.BezierTo(new Point(right - handle, top), new Point(right, top + handle), new Point(right, top + reach), true, true);
            path.LineTo(new Point(right, bottom - reach), true, false);
            path.BezierTo(new Point(right, bottom - handle), new Point(right - handle, bottom), new Point(right - reach, bottom), true, true);
            path.LineTo(new Point(left + reach, bottom), true, false);
            path.BezierTo(new Point(left + handle, bottom), new Point(left, bottom - handle), new Point(left, bottom - reach), true, true);
            path.LineTo(new Point(left, top + reach), true, false);
            path.BezierTo(new Point(left, top + handle), new Point(left + handle, top), new Point(left + reach, top), true, true);
        }
        geometry.Freeze();
        return geometry;
    }
}
