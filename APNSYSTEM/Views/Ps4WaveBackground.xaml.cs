using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace APNSYSTEM.Views;

/// <summary>
/// GPU-lightweight PS4-inspired slow animated ocean wave background.
/// Gently drifts 3 layered sine ribbons at ~30 FPS so CPU stays near 0%.
/// </summary>
public partial class Ps4WaveBackground : UserControl
{
    private readonly Stopwatch _clock = new();
    private bool _attached;
    private TimeSpan _lastFrame = TimeSpan.Zero;

    public Ps4WaveBackground()
    {
        InitializeComponent();
    }

    private void Control_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_attached)
        {
            _clock.Start();
            CompositionTarget.Rendering += OnRendering;
            _attached = true;
            Redraw(0);
        }
    }

    private void Control_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_attached)
        {
            CompositionTarget.Rendering -= OnRendering;
            _clock.Stop();
            _attached = false;
        }
    }

    private void Control_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Redraw(_clock.Elapsed.TotalSeconds);
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        TimeSpan elapsed = _clock.Elapsed;
        // Soft ~30 FPS throttle keeps animation silky and ultra-low CPU
        if ((elapsed - _lastFrame).TotalMilliseconds < 32)
        {
            return;
        }

        _lastFrame = elapsed;
        Redraw(elapsed.TotalSeconds);
    }

    private void Redraw(double t)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 10 || h < 10) return;

        WaveBack.Data = BuildWaveGeometry(w, h, baseRatio: 0.62, amplitude: 38, frequency: 1.35, speed: 0.22, phase: t, secondaryAmp: 14);
        WaveMid.Data = BuildWaveGeometry(w, h, baseRatio: 0.70, amplitude: 30, frequency: 1.75, speed: -0.30, phase: t + 1.8, secondaryAmp: 12);
        WaveFront.Data = BuildWaveGeometry(w, h, baseRatio: 0.79, amplitude: 22, frequency: 2.10, speed: 0.40, phase: t + 3.4, secondaryAmp: 8);
    }

    private static StreamGeometry BuildWaveGeometry(
        double width,
        double height,
        double baseRatio,
        double amplitude,
        double frequency,
        double speed,
        double phase,
        double secondaryAmp)
    {
        const int segments = 42;
        double baseY = height * baseRatio;
        double step = width / segments;

        var geom = new StreamGeometry();
        using StreamGeometryContext ctx = geom.Open();

        double firstY = SampleWave(0, width, baseY, amplitude, frequency, speed, phase, secondaryAmp);
        ctx.BeginFigure(new Point(0, firstY), isFilled: true, isClosed: true);

        for (int i = 1; i <= segments; i++)
        {
            double x = i * step;
            double y = SampleWave(x, width, baseY, amplitude, frequency, speed, phase, secondaryAmp);
            ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
        }

        ctx.LineTo(new Point(width, height + 4), isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(0, height + 4), isStroked: false, isSmoothJoin: false);
        geom.Freeze();
        return geom;
    }

    private static double SampleWave(
        double x,
        double width,
        double baseY,
        double amplitude,
        double frequency,
        double speed,
        double phase,
        double secondaryAmp)
    {
        double nx = x / width;
        double primary = Math.Sin((nx * Math.PI * 2.0 * frequency) + (phase * speed)) * amplitude;
        double secondary = Math.Cos((nx * Math.PI * 2.0 * (frequency * 0.58)) - (phase * speed * 1.4)) * secondaryAmp;
        return baseY + primary + secondary;
    }
}
