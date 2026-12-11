using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EasyStart.Views;

/// <summary>
/// Glyph-style touches on open: the dot grid lights up in a ripple from the Start corner and the accent dot
/// by the clock pops in. Skipped with reduce motion (the app setting or Windows "Animation effects").
/// Tile hover glows are in MainWindow.xaml (tile template).
/// </summary>
public partial class MainWindow
{
    private const int RippleMs = 480;

    private void PlayOpenGlyphs()
    {
        // Always start from a clean state (a previous ripple may have been cut short).
        DotGridLayer.Clip = null;
        ClockDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ClockDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (EasyApp.Theme.Motion.Reduced) return;

        // A clip that grows from the bottom-left corner, where the Start button is. A clip, not an opacity mask:
        // a mask makes WPF draw the whole layer through an extra off-screen surface (slower first frame, ~58 MB kept).
        double w = DotGridLayer.ActualWidth, h = DotGridLayer.ActualHeight;
        if (w > 0 && h > 0)
        {
            var clip = new EllipseGeometry(new Point(0, h), 0, 0);
            DotGridLayer.Clip = clip;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(RippleMs);
            // 1.45 × the size reaches the far (top-right) corner, sqrt(2) ≈ 1.41, with a little to spare.
            var grow = new DoubleAnimation(0, 1.45 * w, dur) { EasingFunction = ease };
            grow.Completed += (_, _) => { if (DotGridLayer.Clip == clip) DotGridLayer.Clip = null; }; // nothing left to clip
            clip.BeginAnimation(EllipseGeometry.RadiusXProperty, grow);
            clip.BeginAnimation(EllipseGeometry.RadiusYProperty, new DoubleAnimation(0, 1.45 * h, dur) { EasingFunction = ease });
        }

        var pop = new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 },
            FillBehavior = FillBehavior.Stop,
        };
        ClockDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ClockDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }
}
