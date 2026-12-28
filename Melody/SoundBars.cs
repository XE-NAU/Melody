using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Melody;

// A row of bars that move with the music while it plays and settle down when it is paused.
// A short row sits on the pill; a long one runs across the open notch.
public sealed class SoundBars : FrameworkElement
{
    public static readonly DependencyProperty BarsProperty = Register(nameof(Bars), 5, true);
    public static readonly DependencyProperty BarWidthProperty = Register(nameof(BarWidth), 3d, true);
    public static readonly DependencyProperty GapProperty = Register(nameof(Gap), 2.5, true);
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null, false);

    private static DependencyProperty Register<T>(string name, T value, bool layout) =>
        DependencyProperty.Register(name, typeof(T), typeof(SoundBars), new FrameworkPropertyMetadata(value,
            layout ? FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender
                   : FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private double[] heights = [];
    private double time;
    private bool playing;

    public SoundBars()
    {
        Height = 16;
        SetResourceReference(FillProperty, "Accent");
        timer.Tick += (_, _) => Step();
        IsVisibleChanged += (_, _) => Update();
    }

    public int Bars { get => (int)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    public double BarWidth { get => (double)GetValue(BarWidthProperty); set => SetValue(BarWidthProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    internal void SetPlaying(bool on)
    {
        playing = on;
        Update();
    }

    // The bars only move while they can be seen, so a hidden notch costs nothing.
    private void Update()
    {
        if (IsVisible) timer.Start();
        else timer.Stop();
    }

    // A short row rests as uneven little bars; a long row rests as a line of dots.
    private double Resting(int bar) => heights.Length > 7 ? 0 : .3 + .25 * (.5 + .5 * Math.Sin(bar * 2.4 + 1));

    private void Step()
    {
        Fit();
        time += timer.Interval.TotalSeconds;
        double level = playing ? SoundLevel.Now() : 0;
        bool still = true;
        for (int i = 0; i < heights.Length; i++)
        {
            double target = Resting(i);
            if (playing)
            {
                // Two waves of different speeds give every bar its own restless movement; how loud the music is
                // right now sets how tall they all get, and a long row is tallest in the middle.
                double slow = .5 + .5 * Math.Sin(time * (3.3 + i % 5 * .53) + i * 1.7);
                double fast = .5 + .5 * Math.Sin(time * (6.1 + i % 7 * .37) + i * .9);
                double arch = heights.Length > 12 ? .4 + .6 * Math.Sin(Math.PI * (i + .5) / heights.Length) : 1;
                target = Math.Clamp((.16 + .84 * (.62 * slow + .38 * fast)) * (.3 + .7 * level) * arch, .12, 1);
            }
            double next = heights[i] + (target - heights[i]) * (target > heights[i] ? .5 : .28);
            if (Math.Abs(next - heights[i]) > .003) still = false;
            heights[i] = next;
        }
        InvalidateVisual();
        if (!playing && still) timer.Stop();
    }

    private void Fit()
    {
        int count = Math.Max(1, Bars);
        if (heights.Length == count) return;
        heights = new double[count];
        for (int i = 0; i < count; i++) heights[i] = Resting(i);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        Fit();
        return new Size(heights.Length * BarWidth + (heights.Length - 1) * Gap, double.IsInfinity(constraint.Height) ? 16 : constraint.Height);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        Fit();
        double width = BarWidth, round = width / 2;
        for (int i = 0; i < heights.Length; i++)
        {
            double height = Math.Max(width, heights[i] * ActualHeight);
            drawing.DrawRoundedRectangle(Fill, null, new Rect(i * (width + Gap), (ActualHeight - height) / 2, width, height), round, round);
        }
    }
}
