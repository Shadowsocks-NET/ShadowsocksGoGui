using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>
/// Crisp 12x12 Minecraft-style pixel art badge rendered with aliased vector rectangles
/// (no extra image assets required, trims cleanly to almost nothing).
/// </summary>
public sealed class SeasonalPixelIcon : Control
{
    private SeasonalKind _kind = SeasonalKind.None;

    public SeasonalPixelIcon()
    {
        Width = 30;
        Height = 30;
        IsVisible = false;
        IsHitTestVisible = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public SeasonalKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value)
                return;
            _kind = value;
            IsVisible = value != SeasonalKind.None;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_kind == SeasonalKind.None)
            return;

        var (grid, palette) = SeasonalPixelArt.GetBrushes(_kind);
        if (grid is null || palette is null)
            return;

        var cellW = Bounds.Width / SeasonalPixelArt.GridSize;
        var cellH = Bounds.Height / SeasonalPixelArt.GridSize;
        for (var y = 0; y < grid.Length && y < SeasonalPixelArt.GridSize; y++)
        {
            var row = grid[y];
            var len = Math.Min(row.Length, SeasonalPixelArt.GridSize);
            for (var x = 0; x < len; x++)
            {
                var ch = row[x];
                if (ch is '.' or ' ' || !palette.TryGetValue(ch, out var brush))
                    continue;
                context.FillRectangle(brush, new Rect(x * cellW, y * cellH, cellW + 0.3, cellH + 0.3));
            }
        }
    }
}

/// <summary>
/// Lightweight ambient Minecraft-style square pixel particle layer drawn inside the header card.
/// Uses a pre-allocated particle array and stops automatically when hidden or minimized.
/// </summary>
public sealed class SeasonalParticleCanvas : Control, IDisposable
{
    private struct Particle
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Size;
        public double Phase;
        public int ColorIndex;
    }

    private const int ParticleCount = 16;

    private readonly Particle[] _particles = new Particle[ParticleCount];
    private readonly DispatcherTimer _timer;
    private readonly Random _rng = new();
    private IBrush[] _brushes = [];
    private SeasonalKind _kind = SeasonalKind.None;
    private double _elapsed;
    private bool _hostActive = true;
    private bool _disposed;

    public SeasonalParticleCanvas()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _timer.Tick += OnTick;
        AttachedToVisualTree += (_, _) => SyncTimer();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    public void Configure(SeasonalKind kind, bool isDark)
    {
        _kind = kind;
        IsVisible = kind != SeasonalKind.None;
        if (kind == SeasonalKind.None)
        {
            _brushes = [];
            _timer.Stop();
            InvalidateVisual();
            return;
        }

        var palette = SeasonalTheme.GetPalette(kind);
        var colors = palette.ParticleColors;
        _brushes = new IBrush[colors.Length];
        var alpha = isDark ? (byte)165 : (byte)150;
        for (var i = 0; i < colors.Length; i++)
        {
            var c = Color.Parse(colors[i]);
            // Keep snowflakes slightly softer on light backgrounds so text stays crisp.
            if (!isDark && kind == SeasonalKind.Christmas && i <= 1)
                c = Color.Parse("#CBD5E1");
            _brushes[i] = new ImmutableSolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        }

        SeedParticles();
        SyncTimer();
        InvalidateVisual();
    }

    public void SetHostActive(bool active)
    {
        _hostActive = active;
        SyncTimer();
    }

    private void SyncTimer()
    {
        if (!_disposed && _hostActive && IsVisible && _kind != SeasonalKind.None && VisualRoot is not null)
            _timer.Start();
        else
            _timer.Stop();
    }

    private void SeedParticles()
    {
        var w = Bounds.Width > 10 ? Bounds.Width : 900;
        var h = Bounds.Height > 10 ? Bounds.Height : 80;
        var falling = IsFallingKind(_kind);
        for (var i = 0; i < _particles.Length; i++)
        {
            _particles[i] = new Particle
            {
                X = _rng.NextDouble() * w,
                Y = _rng.NextDouble() * h,
                Vx = (_rng.NextDouble() - 0.5) * 14,
                Vy = falling ? 12 + _rng.NextDouble() * 14 : -(7 + _rng.NextDouble() * 12),
                Size = 3 + _rng.Next(0, 3),
                Phase = _rng.NextDouble() * Math.PI * 2,
                ColorIndex = _rng.Next(Math.Max(1, _brushes.Length)),
            };
        }
    }

    private static bool IsFallingKind(SeasonalKind kind) =>
        kind is SeasonalKind.Christmas or SeasonalKind.DragonBoat or SeasonalKind.AprilFools or SeasonalKind.Secret;

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || _kind == SeasonalKind.None || Bounds.Width < 10 || Bounds.Height < 10)
            return;

        const double dt = 0.055;
        _elapsed += dt;
        var w = Bounds.Width;
        var h = Bounds.Height;
        var falling = IsFallingKind(_kind);

        for (var i = 0; i < _particles.Length; i++)
        {
            ref var p = ref _particles[i];
            p.X += (p.Vx + Math.Sin(_elapsed * 1.4 + p.Phase) * 8) * dt;
            p.Y += p.Vy * dt;

            if (falling && p.Y > h + p.Size)
            {
                p.Y = -p.Size;
                p.X = _rng.NextDouble() * w;
            }
            else if (!falling && p.Y < -p.Size)
            {
                p.Y = h + p.Size;
                p.X = _rng.NextDouble() * w;
            }

            if (p.X < -p.Size)
                p.X = w + p.Size;
            else if (p.X > w + p.Size)
                p.X = -p.Size;
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_kind == SeasonalKind.None || _brushes.Length == 0)
            return;

        for (var i = 0; i < _particles.Length; i++)
        {
            var p = _particles[i];
            var brush = _brushes[p.ColorIndex % _brushes.Length];
            context.FillRectangle(brush, new Rect(p.X, p.Y, p.Size, p.Size));
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
