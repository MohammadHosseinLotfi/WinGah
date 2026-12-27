using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using WinGah.Models;

namespace WinGah.Controls;

/// <summary>
/// Ultra-lightweight GPU-composited seasonal ambient particle layer.
/// Uses direct OnRender drawing with zero per-frame UIElement allocations,
/// and completely unsubscribes from CompositionTarget.Rendering when stopped (0% idle CPU).
/// </summary>
public sealed class SeasonalEffectsCanvas : FrameworkElement
{
    private struct Particle
    {
        public double X;
        public double Y;
        public double Size;
        public double SpeedY;
        public double DriftX;
        public double Phase;
        public double SwayAmp;
        public double SwayFreq;
        public double Angle;
        public double Spin;
        public double Alpha;
        public int ColorIndex;
    }

    private readonly Random _rng = new();
    private readonly Stopwatch _clock = new();
    private Particle[] _particles = [];
    private SeasonKind _season = SeasonKind.None;
    private bool _isDark = true;
    private bool _isRunning;
    private double _lastTime;

    private static readonly StreamGeometry PetalGeometry = CreatePetalGeometry();
    private static readonly StreamGeometry LeafGeometry = CreateLeafGeometry();

    private static readonly Color[] SnowColorsDark =
    [
        Color.FromRgb(255, 255, 255),
        Color.FromRgb(224, 242, 254),
        Color.FromRgb(186, 230, 253)
    ];

    private static readonly Color[] SnowColorsLight =
    [
        Color.FromRgb(14, 165, 233),
        Color.FromRgb(56, 189, 248),
        Color.FromRgb(125, 211, 252)
    ];

    private static readonly Color[] BlossomColors =
    [
        Color.FromRgb(251, 207, 232),
        Color.FromRgb(249, 168, 212),
        Color.FromRgb(253, 230, 242),
        Color.FromRgb(244, 114, 182)
    ];

    private static readonly Color[] SummerColors =
    [
        Color.FromRgb(253, 224, 71),
        Color.FromRgb(251, 191, 36),
        Color.FromRgb(45, 212, 191),
        Color.FromRgb(103, 232, 249)
    ];

    private static readonly Color[] AutumnColors =
    [
        Color.FromRgb(245, 158, 11),
        Color.FromRgb(234, 88, 12),
        Color.FromRgb(220, 38, 38),
        Color.FromRgb(251, 191, 36)
    ];

    public SeasonalEffectsCanvas()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public void Configure(SeasonKind season, bool isDark, bool enabled)
    {
        bool changed = _season != season || _isDark != isDark;
        _season = enabled ? season : SeasonKind.None;
        _isDark = isDark;

        if (_season == SeasonKind.None)
        {
            _particles = [];
            Stop();
            InvalidateVisual();
            return;
        }

        if (changed || _particles.Length == 0)
        {
            InitializeParticles();
        }
        InvalidateVisual();
    }

    public void Start()
    {
        if (_season == SeasonKind.None) return;
        if (_particles.Length == 0) InitializeParticles();
        if (_isRunning) return;

        _isRunning = true;
        _clock.Restart();
        _lastTime = 0;
        CompositionTarget.Rendering += OnRenderFrame;
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;
        CompositionTarget.Rendering -= OnRenderFrame;
        _clock.Stop();
    }

    private void InitializeParticles()
    {
        double w = ActualWidth > 20 ? ActualWidth : 368;
        double h = ActualHeight > 20 ? ActualHeight : 540;

        int count = _season switch
        {
            SeasonKind.Winter => 24,
            SeasonKind.Spring => 16,
            SeasonKind.Summer => 16,
            SeasonKind.Autumn => 15,
            _ => 0
        };

        _particles = new Particle[count];
        for (int i = 0; i < count; i++)
        {
            _particles[i] = SpawnParticle(w, h, randomY: true);
        }
    }

    private Particle SpawnParticle(double w, double h, bool randomY)
    {
        var p = new Particle
        {
            X = _rng.NextDouble() * w,
            Phase = _rng.NextDouble() * Math.PI * 2,
            Angle = _rng.NextDouble() * 360.0
        };

        switch (_season)
        {
            case SeasonKind.Winter:
                p.Y = randomY ? _rng.NextDouble() * h : -10 - _rng.NextDouble() * 20;
                p.Size = 1.3 + _rng.NextDouble() * 2.4;
                p.SpeedY = 11 + _rng.NextDouble() * 19;
                p.DriftX = -5 + _rng.NextDouble() * 11;
                p.SwayAmp = 7 + _rng.NextDouble() * 13;
                p.SwayFreq = 0.6 + _rng.NextDouble() * 0.9;
                p.Spin = (-20 + _rng.NextDouble() * 40);
                p.Alpha = _isDark ? (0.20 + _rng.NextDouble() * 0.42) : (0.18 + _rng.NextDouble() * 0.34);
                p.ColorIndex = _rng.Next(3);
                break;

            case SeasonKind.Spring:
                p.Y = randomY ? _rng.NextDouble() * h : -14 - _rng.NextDouble() * 25;
                p.Size = 4.2 + _rng.NextDouble() * 4.5;
                p.SpeedY = 16 + _rng.NextDouble() * 20;
                p.DriftX = 10 + _rng.NextDouble() * 16;
                p.SwayAmp = 14 + _rng.NextDouble() * 22;
                p.SwayFreq = 0.9 + _rng.NextDouble() * 0.9;
                p.Spin = -45 + _rng.NextDouble() * 90;
                p.Alpha = _isDark ? (0.30 + _rng.NextDouble() * 0.40) : (0.35 + _rng.NextDouble() * 0.35);
                p.ColorIndex = _rng.Next(BlossomColors.Length);
                break;

            case SeasonKind.Summer:
                p.Y = randomY ? _rng.NextDouble() * h : h + 10 + _rng.NextDouble() * 20;
                p.Size = 2.5 + _rng.NextDouble() * 6.5;
                p.SpeedY = -(7 + _rng.NextDouble() * 13); // Gentle rising golden motes
                p.DriftX = -5 + _rng.NextDouble() * 10;
                p.SwayAmp = 8 + _rng.NextDouble() * 14;
                p.SwayFreq = 0.5 + _rng.NextDouble() * 0.7;
                p.Spin = 0;
                p.Alpha = _isDark ? (0.16 + _rng.NextDouble() * 0.30) : (0.18 + _rng.NextDouble() * 0.25);
                p.ColorIndex = _rng.Next(SummerColors.Length);
                break;

            case SeasonKind.Autumn:
                p.Y = randomY ? _rng.NextDouble() * h : -16 - _rng.NextDouble() * 30;
                p.Size = 5.5 + _rng.NextDouble() * 4.8;
                p.SpeedY = 20 + _rng.NextDouble() * 24;
                p.DriftX = -10 + _rng.NextDouble() * 22;
                p.SwayAmp = 18 + _rng.NextDouble() * 26;
                p.SwayFreq = 0.85 + _rng.NextDouble() * 0.9;
                p.Spin = -55 + _rng.NextDouble() * 110;
                p.Alpha = _isDark ? (0.30 + _rng.NextDouble() * 0.42) : (0.32 + _rng.NextDouble() * 0.36);
                p.ColorIndex = _rng.Next(AutumnColors.Length);
                break;
        }

        return p;
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastTime;
        if (dt < 0.014) return; // Cap smoothly ~60fps
        if (dt > 0.08) dt = 0.016;
        _lastTime = now;

        double w = ActualWidth > 20 ? ActualWidth : 368;
        double h = ActualHeight > 20 ? ActualHeight : 540;

        for (int i = 0; i < _particles.Length; i++)
        {
            ref var p = ref _particles[i];
            p.Phase += p.SwayFreq * dt;
            p.Y += p.SpeedY * dt;
            p.X += (p.DriftX + Math.Sin(p.Phase) * p.SwayAmp) * dt;
            p.Angle = (p.Angle + p.Spin * dt) % 360.0;

            if (_season == SeasonKind.Summer)
            {
                if (p.Y < -20)
                    p = SpawnParticle(w, h, randomY: false);
            }
            else
            {
                if (p.Y > h + 18)
                    p = SpawnParticle(w, h, randomY: false);
            }

            if (p.X < -20) p.X = w + 16;
            else if (p.X > w + 20) p.X = -16;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_season == SeasonKind.None || _particles.Length == 0)
            return;

        double now = _clock.Elapsed.TotalSeconds;

        for (int i = 0; i < _particles.Length; i++)
        {
            ref readonly var p = ref _particles[i];

            switch (_season)
            {
                case SeasonKind.Winter:
                    {
                        var palette = _isDark ? SnowColorsDark : SnowColorsLight;
                        Color c = palette[p.ColorIndex % palette.Length];
                        byte a = (byte)(p.Alpha * 255);
                        var brush = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));

                        if (p.Size > 3.0)
                        {
                            // Soft glowing frost flake (gentle, never obscures UI text)
                            var glow = new RadialGradientBrush(
                                Color.FromArgb(a, c.R, c.G, c.B),
                                Color.FromArgb(0, c.R, c.G, c.B));
                            dc.DrawEllipse(glow, null, new Point(p.X, p.Y), p.Size * 1.45, p.Size * 1.45);
                            dc.DrawEllipse(brush, null, new Point(p.X, p.Y), p.Size * 0.48, p.Size * 0.48);
                        }
                        else
                        {
                            dc.DrawEllipse(brush, null, new Point(p.X, p.Y), p.Size, p.Size);
                        }
                        break;
                    }

                case SeasonKind.Spring:
                    {
                        Color c = BlossomColors[p.ColorIndex % BlossomColors.Length];
                        byte a = (byte)(p.Alpha * 255);
                        var brush = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
                        double scale = p.Size / 10.0;

                        dc.PushTransform(new TranslateTransform(p.X, p.Y));
                        dc.PushTransform(new RotateTransform(p.Angle));
                        dc.PushTransform(new ScaleTransform(scale, scale));
                        dc.DrawGeometry(brush, null, PetalGeometry);
                        dc.Pop();
                        dc.Pop();
                        dc.Pop();
                        break;
                    }

                case SeasonKind.Summer:
                    {
                        Color c = SummerColors[p.ColorIndex % SummerColors.Length];
                        double pulse = 0.65 + 0.35 * Math.Sin(now * 1.4 + p.Phase);
                        byte a = (byte)(p.Alpha * pulse * 255);
                        var grad = new RadialGradientBrush(
                            Color.FromArgb(a, c.R, c.G, c.B),
                            Color.FromArgb(0, c.R, c.G, c.B));
                        dc.DrawEllipse(grad, null, new Point(p.X, p.Y), p.Size * 1.9, p.Size * 1.9);
                        break;
                    }

                case SeasonKind.Autumn:
                    {
                        Color c = AutumnColors[p.ColorIndex % AutumnColors.Length];
                        byte a = (byte)(p.Alpha * 255);
                        var brush = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
                        double scale = p.Size / 10.0;

                        dc.PushTransform(new TranslateTransform(p.X, p.Y));
                        dc.PushTransform(new RotateTransform(p.Angle));
                        dc.PushTransform(new ScaleTransform(scale, scale));
                        dc.DrawGeometry(brush, null, LeafGeometry);
                        dc.Pop();
                        dc.Pop();
                        dc.Pop();
                        break;
                    }
            }
        }
    }

    private static StreamGeometry CreatePetalGeometry()
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(0, -6), true, true);
            ctx.BezierTo(new Point(5.5, -3), new Point(4.5, 4.5), new Point(0, 6), true, false);
            ctx.BezierTo(new Point(-4.5, 4.5), new Point(-5.5, -3), new Point(0, -6), true, false);
        }
        g.Freeze();
        return g;
    }

    private static StreamGeometry CreateLeafGeometry()
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(0, -7), true, true);
            ctx.BezierTo(new Point(4.5, -4), new Point(6, 1), new Point(2, 4.5), true, false);
            ctx.LineTo(new Point(0, 7), true, false);
            ctx.LineTo(new Point(-2, 4.5), true, false);
            ctx.BezierTo(new Point(-6, 1), new Point(-4.5, -4), new Point(0, -7), true, false);
        }
        g.Freeze();
        return g;
    }
}
