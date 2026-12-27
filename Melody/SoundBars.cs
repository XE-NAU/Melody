using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Melody;

// A few small bars that bounce up and down while music plays and rest when it is paused.
public sealed class SoundBars : StackPanel
{
    private static readonly double[] Resting = [.3, .5, .38, .55, .32];
    private static readonly double[] Seconds = [.43, .31, .52, .37, .47];
    private readonly ScaleTransform[] scales = new ScaleTransform[Resting.Length];
    private bool playing, moving;

    public SoundBars()
    {
        Orientation = Orientation.Horizontal;
        Height = 16;
        for (int i = 0; i < scales.Length; i++)
        {
            scales[i] = new ScaleTransform(1, Resting[i]);
            var bar = new Rectangle
            {
                Width = 3, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(i == 0 ? 0 : 2.5, 0, 0, 0),
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = scales[i]
            };
            bar.SetResourceReference(Shape.FillProperty, "Accent");
            Children.Add(bar);
        }
        IsVisibleChanged += (_, _) => Update();
    }

    internal void SetPlaying(bool on)
    {
        playing = on;
        Update();
    }

    // The bars only move while they can be seen, so a hidden notch costs nothing.
    private void Update()
    {
        bool move = playing && IsVisible;
        if (move == moving) return;
        moving = move;
        for (int i = 0; i < scales.Length; i++)
        {
            var bounce = !move ? null : new DoubleAnimation(.18, 1, TimeSpan.FromSeconds(Seconds[i]))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, bounce);
            if (!move) scales[i].ScaleY = Resting[i];
        }
    }
}
