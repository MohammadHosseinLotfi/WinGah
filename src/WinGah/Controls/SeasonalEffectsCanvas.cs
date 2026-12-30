using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using WinGah.Models;
using WinGah.Services;

namespace WinGah.Controls;

/// <summary>
/// Ultra-lightweight adaptive seasonal ambient particle layer.
/// - Zero per-frame brush or transform heap allocations (pre-baked frozen brush buckets + reused MatrixTransforms).
/// - Automatically adapts to GraphicsPerformanceService (Tier 0 = auto-disabled, Tier 1 = ~30 FPS &amp; 65% count, Tier 2 = ~60 FPS).
/// - Completely unsubscribes from CompositionTarget.Rendering when stopped (0% idle CPU).
/// </summary>
public sealed class SeasonalEffectsCanvas : FrameworkElement
{
    private const int AlphaBuckets = 16;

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
    private MatrixTransform[] _transforms = [];
    private SeasonKind _season = SeasonKind.None;
    private bool _isDark = true;
    private bool _isRunning;
    private double _lastTime;
    private double _minFrameIntervalSec = 0.015;
    private GraphicsPerformanceProfile _activeProfile = GraphicsPerformanceProfile.Full;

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

    // Lazily pre-baked frozen brush lookup tables [colorIndex, alphaBucket] for zero per-frame allocations
    private static SolidColorBrush[,]? _snowSolidDark;
    private static RadialGradientBrush[,]? _snowGlowDark;
    private static SolidColorBrush[,]? _snowSolidLight;
    private static RadialGradientBrush[,]? _snowGlowLight;
    private static SolidColorBrush[,]? _blossomSolid;
    private static RadialGradientBrush[,]? _summerGlow;
    private static SolidColorBrush[,]? _autumnSolid;

    public SeasonalEffectsCanvas()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public void Configure(SeasonKind season, bool isDark, bool enabled)
    {
        GraphicsPerformanceProfile profile = GraphicsPerformanceService.CurrentProfile;
        bool effectiveEnabled = enabled && profile != GraphicsPerformanceProfile.SoftwareLowEnd;
        SeasonKind targetSeason = effectiveEnabled ? season : SeasonKind.None;

        bool changed = _season != targetSeason || _isDark != isDark || _activeProfile != profile;
        _activeProfile = profile;
        _minFrameIntervalSec = GraphicsPerformanceService.GetParticleFrameIntervalSeconds(profile);
        _season = targetSeason;
        _isDark = isDark;

        if (_season == SeasonKind.None)
        {
            _particles = [];
            _transforms = [];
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
        if (_season == SeasonKind.None || _activeProfile == GraphicsPerformanceProfile.SoftwareLowEnd)
            return;
        if (_particles.Length == 0)
            InitializeParticles();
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

        int baseCount = _season switch
        {
            SeasonKind.Winter => 24,
            SeasonKind.Spring => 16,
            SeasonKind.Summer => 16,
            SeasonKind.Autumn => 15,
            _ => 0
        };

        double scale = GraphicsPerformanceService.GetParticleCountScale(_activeProfile);
        int count = baseCount > 0 ? Math.Max(6, (int)Math.Round(baseCount * scale)) : 0;

        _particles = new Particle[count];
        _transforms = new MatrixTransform[count];
        for (int i = 0; i < count; i++)
        {
            _particles[i] = SpawnParticle(w, h, randomY: true);
            _transforms[i] = new MatrixTransform();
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
                p.Spin = -20 + _rng.NextDouble() * 40;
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
        if (dt < _minFrameIntervalSec) return;
        if (dt > 0.09) dt = _minFrameIntervalSec;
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

        switch (_season)
        {
            case SeasonKind.Winter:
                {
                    SolidColorBrush[,] solidTable = _isDark
                        ? (_snowSolidDark ??= BuildSolidTable(SnowColorsDark))
                        : (_snowSolidLight ??= BuildSolidTable(SnowColorsLight));
                    RadialGradientBrush[,] glowTable = _isDark
                        ? (_snowGlowDark ??= BuildGlowTable(SnowColorsDark))
                        : (_snowGlowLight ??= BuildGlowTable(SnowColorsLight));
                    int colorCount = solidTable.GetLength(0);

                    for (int i = 0; i < _particles.Length; i++)
                    {
                        ref readonly var p = ref _particles[i];
                        int ci = p.ColorIndex % colorCount;
                        int bi = ToAlphaBucket(p.Alpha);
                        var center = new Point(p.X, p.Y);

                        if (p.Size > 3.0)
                        {
                            dc.DrawEllipse(glowTable[ci, bi], null, center, p.Size * 1.45, p.Size * 1.45);
                            dc.DrawEllipse(solidTable[ci, bi], null, center, p.Size * 0.48, p.Size * 0.48);
                        }
                        else
                        {
                            dc.DrawEllipse(solidTable[ci, bi], null, center, p.Size, p.Size);
                        }
                    }
                    break;
                }

            case SeasonKind.Spring:
                {
                    SolidColorBrush[,] solidTable = _blossomSolid ??= BuildSolidTable(BlossomColors);
                    int colorCount = solidTable.GetLength(0);

                    for (int i = 0; i < _particles.Length; i++)
                    {
                        ref readonly var p = ref _particles[i];
                        double scale = p.Size / 10.0;
                        Matrix m = Matrix.Identity;
                        m.Scale(scale, scale);
                        m.Rotate(p.Angle);
                        m.Translate(p.X, p.Y);
                        _transforms[i].Matrix = m;

                        dc.PushTransform(_transforms[i]);
                        dc.DrawGeometry(solidTable[p.ColorIndex % colorCount, ToAlphaBucket(p.Alpha)], null, PetalGeometry);
                        dc.Pop();
                    }
                    break;
                }

            case SeasonKind.Summer:
                {
                    RadialGradientBrush[,] glowTable = _summerGlow ??= BuildGlowTable(SummerColors);
                    int colorCount = glowTable.GetLength(0);

                    for (int i = 0; i < _particles.Length; i++)
                    {
                        ref readonly var p = ref _particles[i];
                        double pulse = 0.65 + 0.35 * Math.Sin(now * 1.4 + p.Phase);
                        int bi = ToAlphaBucket(p.Alpha * pulse);
                        dc.DrawEllipse(glowTable[p.ColorIndex % colorCount, bi], null, new Point(p.X, p.Y), p.Size * 1.9, p.Size * 1.9);
                    }
                    break;
                }

            case SeasonKind.Autumn:
                {
                    SolidColorBrush[,] solidTable = _autumnSolid ??= BuildSolidTable(AutumnColors);
                    int colorCount = solidTable.GetLength(0);

                    for (int i = 0; i < _particles.Length; i++)
                    {
                        ref readonly var p = ref _particles[i];
                        double scale = p.Size / 10.0;
                        Matrix m = Matrix.Identity;
                        m.Scale(scale, scale);
                        m.Rotate(p.Angle);
                        m.Translate(p.X, p.Y);
                        _transforms[i].Matrix = m;

                        dc.PushTransform(_transforms[i]);
                        dc.DrawGeometry(solidTable[p.ColorIndex % colorCount, ToAlphaBucket(p.Alpha)], null, LeafGeometry);
                        dc.Pop();
                    }
                    break;
                }
        }
    }

    private static int ToAlphaBucket(double alpha)
    {
        int idx = (int)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * (AlphaBuckets - 1));
        return Math.Clamp(idx, 0, AlphaBuckets - 1);
    }

    private static SolidColorBrush[,] BuildSolidTable(Color[] palette)
    {
        var table = new SolidColorBrush[palette.Length, AlphaBuckets];
        for (int c = 0; c < palette.Length; c++)
        {
            Color col = palette[c];
            for (int b = 0; b < AlphaBuckets; b++)
            {
                byte a = (byte)Math.Round((b / (double)(AlphaBuckets - 1)) * 255.0);
                var brush = new SolidColorBrush(Color.FromArgb(a, col.R, col.G, col.B));
                brush.Freeze();
                table[c, b] = brush;
            }
        }
        return table;
    }

    private static RadialGradientBrush[,] BuildGlowTable(Color[] palette)
    {
        var table = new RadialGradientBrush[palette.Length, AlphaBuckets];
        for (int c = 0; c < palette.Length; c++)
        {
            Color col = palette[c];
            for (int b = 0; b < AlphaBuckets; b++)
            {
                byte a = (byte)Math.Round((b / (double)(AlphaBuckets - 1)) * 255.0);
                var brush = new RadialGradientBrush(
                    Color.FromArgb(a, col.R, col.G, col.B),
                    Color.FromArgb(0, col.R, col.G, col.B));
                brush.Freeze();
                table[c, b] = brush;
            }
        }
        return table;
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
