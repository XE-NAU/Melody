using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Melody;

// The body of the notch. Its top is flush with the top of the screen and flares into it through two small curved
// ears; the bottom corners are smoothly round. The content keeps its own size and stays centred while the body
// grows or shrinks around it, so nothing inside reflows during the opening and closing animations.
public sealed class NotchShell : Decorator
{
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null, false);
    public static readonly DependencyProperty StrokeProperty = Register<Brush?>(nameof(Stroke), null, false);
    public static readonly DependencyProperty EarProperty = Register(nameof(Ear), 10d, true);
    public static readonly DependencyProperty RadiusProperty = Register(nameof(Radius), 22d, false);

    private static DependencyProperty Register<T>(string name, T value, bool layout) =>
        DependencyProperty.Register(name, typeof(T), typeof(NotchShell), new FrameworkPropertyMetadata(value,
            layout ? FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender
                   : FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Ear { get => (double)GetValue(EarProperty); set => SetValue(EarProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null) return new Size(Ear * 2, 0);
        Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(Child.DesiredSize.Width + Ear * 2, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child is { } child)
            child.Arrange(new Rect((size.Width - child.DesiredSize.Width) / 2, 0, child.DesiredSize.Width, child.DesiredSize.Height));
        return size;
    }

    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => Outline(RenderSize.Width, RenderSize.Height, Ear, Radius);

    protected override void OnRender(DrawingContext drawing)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        drawing.DrawGeometry(Fill, Stroke == null ? null : new Pen(Stroke, 1), Outline(ActualWidth, ActualHeight, Ear, Radius));
    }

    // The outline starts at the top left, curves in through the ear, runs down the side, round the two bottom
    // corners and back up through the other ear. The edge along the top of the screen is not stroked.
    internal static Geometry Outline(double width, double height, double ear, double radius)
    {
        double e = Math.Max(0, Math.Min(ear, Math.Min(width / 4, height / 2)));
        double half = Math.Max(0, Math.Min((width - e * 2) / 2, height - e));
        double r = Math.Min(Math.Max(radius, 0), half);
        double reach = Math.Min(r * 1.5, half);
        double handle = r <= 0 ? 0 : reach * (0.4477 - 0.2577 * ((reach / r - 1) / 0.5));
        double left = e, right = width - e;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(0, 0), true, false);
            path.QuadraticBezierTo(new Point(left, 0), new Point(left, e), true, true);
            path.LineTo(new Point(left, height - reach), true, true);
            path.BezierTo(new Point(left, height - handle), new Point(left + handle, height), new Point(left + reach, height), true, true);
            path.LineTo(new Point(right - reach, height), true, true);
            path.BezierTo(new Point(right - handle, height), new Point(right, height - handle), new Point(right, height - reach), true, true);
            path.LineTo(new Point(right, e), true, true);
            path.QuadraticBezierTo(new Point(right, 0), new Point(width, 0), true, true);
            path.LineTo(new Point(0, 0), false, false);
        }
        geometry.Freeze();
        return geometry;
    }
}
