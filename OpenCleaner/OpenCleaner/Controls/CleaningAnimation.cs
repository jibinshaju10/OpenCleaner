using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace WpfApp1.Controls
{
    // Shown while files are deleted: small "files" swirl into a progress ring, which ends in a tick and a ripple
    public class CleaningAnimation : FrameworkElement
    {
        private const double Radius = 64;
        private const double FinishSeconds = 0.8;

        private record Particle(double Angle, double Distance, double Speed, double Phase, double Size, Brush Brush);

        private static readonly Brush Accent = Frozen("#0B7A5B");
        private static readonly Brush Mint = Frozen("#67D3AE");
        private static readonly Brush Soft = Frozen("#E0F0EA");
        private static readonly Brush Ink = Frozen("#14211C");
        private static readonly Pen Track = FrozenPen(Frozen("#C9DDD5"), 6);
        private static readonly Pen Ring = FrozenPen(Accent, 6);
        private static readonly Pen Tick = FrozenPen(Accent, 7);

        private readonly Particle[] _particles;
        private TimeSpan _lastFrame;
        private double _time;
        private double _target;
        private double _shown;
        private double? _finishedAt;
        private bool _running;

        public CleaningAnimation()
        {
            var random = new Random();
            _particles = Enumerable.Range(0, 34).Select(i => new Particle(
                random.NextDouble() * Math.PI * 2,
                140 + random.NextDouble() * 90,
                0.35 + random.NextDouble() * 0.35,
                random.NextDouble(),
                7 + random.NextDouble() * 7,
                i % 3 == 0 ? Accent : Mint)).ToArray();
            Unloaded += (_, _) => Stop();
        }

        public void Start()
        {
            Stop();
            _time = _target = _shown = 0;
            _finishedAt = null;
            _lastFrame = TimeSpan.Zero;
            _running = true;
            if (SystemParameters.ClientAreaAnimation)
                CompositionTarget.Rendering += OnFrame;
            InvalidateVisual();
        }

        public void SetProgress(double value)
        {
            _target = value;
            if (!SystemParameters.ClientAreaAnimation)
            {
                _shown = value;
                InvalidateVisual();
            }
        }

        // Plays the ending, and returns when it has been on screen long enough to read
        public async Task FinishAsync()
        {
            _target = 1;
            if (SystemParameters.ClientAreaAnimation)
            {
                while (_running && _shown < 0.995)
                    await Task.Delay(30);
                _finishedAt = _time;
            }
            else
            {
                _shown = 1;
                _finishedAt = -FinishSeconds;
                InvalidateVisual();
            }
            await Task.Delay(1300);
        }

        public void Stop()
        {
            CompositionTarget.Rendering -= OnFrame;
            _running = false;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _lastFrame) return;
            double elapsed = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.1, (now - _lastFrame).TotalSeconds);
            _lastFrame = now;
            _time += elapsed;
            _shown += (_target - _shown) * (1 - Math.Exp(-7 * elapsed));
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            double finish = _finishedAt is double start ? Math.Clamp((_time - start) / FinishSeconds, 0, 1) : 0;

            if (SystemParameters.ClientAreaAnimation && finish < 1)
                DrawParticles(dc, center, 1 - finish);

            if (finish > 0 && finish < 1)
            {
                var ripple = new Pen(Mint, 4 * (1 - finish));
                double size = Radius + 70 * (1 - Math.Pow(1 - finish, 3));
                dc.DrawEllipse(null, ripple, center, size, size);
            }

            // The disc pops slightly as the tick appears
            double pop = 1 + 0.08 * Math.Sin(Math.PI * finish);
            dc.PushTransform(new ScaleTransform(pop, pop, center.X, center.Y));
            dc.DrawEllipse(Soft, Track, center, Radius, Radius);
            DrawRing(dc, center, _finishedAt != null ? 1 : _shown);

            if (_finishedAt != null)
                DrawTick(dc, center, Math.Min(1, finish * 1.8));
            else
                DrawPercent(dc, center);
            dc.Pop();
        }

        private void DrawParticles(DrawingContext dc, Point center, double opacity)
        {
            foreach (var p in _particles)
            {
                double t = (_time * p.Speed + p.Phase) % 1;
                double pull = t * t;
                double distance = p.Distance * (1 - pull) + Radius * 0.6 * pull;
                double angle = p.Angle + pull * 2.2;
                double size = p.Size * (1 - 0.6 * pull);
                var at = new Point(center.X + Math.Cos(angle) * distance, center.Y + Math.Sin(angle) * distance);

                dc.PushOpacity(opacity * Math.Min(1, t * 5));
                dc.PushTransform(new RotateTransform(angle * 180 / Math.PI, at.X, at.Y));
                dc.DrawRoundedRectangle(p.Brush, null, new Rect(at.X - size / 2, at.Y - size * 0.65, size, size * 1.3), 2, 2);
                dc.Pop();
                dc.Pop();
            }
        }

        private static void DrawRing(DrawingContext dc, Point center, double value)
        {
            if (value <= 0.001) return;
            if (value >= 0.999)
            {
                dc.DrawEllipse(null, Ring, center, Radius, Radius);
                return;
            }

            double angle = value * Math.PI * 2;
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(new Point(center.X, center.Y - Radius), false, false);
                g.ArcTo(new Point(center.X + Math.Sin(angle) * Radius, center.Y - Math.Cos(angle) * Radius),
                    new Size(Radius, Radius), 0, value > 0.5, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, Ring, arc);
        }

        private static void DrawTick(DrawingContext dc, Point center, double amount)
        {
            var a = center + new Vector(-24, 2);
            var b = center + new Vector(-7, 19);
            var c = center + new Vector(26, -17);
            if (amount > 0)
                dc.DrawLine(Tick, a, a + (b - a) * Math.Min(1, amount / 0.35));
            if (amount > 0.35)
                dc.DrawLine(Tick, b, b + (c - b) * ((amount - 0.35) / 0.65));
        }

        private void DrawPercent(DrawingContext dc, Point center)
        {
            var text = new FormattedText(_shown.ToString("P0"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                30, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        private static Pen FrozenPen(Brush brush, double width)
        {
            var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            return pen;
        }
    }
}
