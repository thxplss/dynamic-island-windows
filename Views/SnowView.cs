using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Views;

/// <summary>
/// Winter on the island. Snow that lands on its top (from the snowfall over the screen, or — without it — a few
/// flakes of its own) settles into a drift. The drift keeps its place on the screen while the island changes:
/// grown wider (opened, a long sung line), the snow spills out over the new top; narrower, what is left beyond
/// its edges falls off; the rounded ends shed whatever slides onto them; shaken (dragged), it all slides off in
/// a puff. Upright on a side, only its small top catches a handful. Frost grows into the folded pill's two ends
/// while it is freezing outside and melts under the cursor.
/// It sits inside the island with negative margins (the island is the element's box minus those margins).
/// </summary>
public sealed class SnowView : FrameworkElement
{
    private struct Flake { public double X, Y, Vx, Vy, Phase, Size, Alpha; public bool Loose; }

    private readonly List<Flake> _flakes = [];
    private double[] _drift = [];       // the drift's height over each DIP of the island's top
    private double _driftLeft = double.NaN;   // where on the screen the drift's first column was (DIP)
    private readonly Random _rnd = new(17);
    private double _t, _spawn, _frost, _spill, _calm;
    private Drawing? _frostLines;
    private Size _frostFor;
    private bool _dirty;

    /// <summary>A few flakes of its own fall onto it (when the snowfall over the screen is off).</summary>
    public bool Snow { get; set; }
    /// <summary>No top to settle on (the notch at the top edge): nothing lands.</summary>
    public bool Docked { get; set; }
    /// <summary>The radius of its top corners; 0 on a side where it meets the screen's edge square.</summary>
    public double CornerLeft { get; set; } = 18;
    public double CornerRight { get; set; } = 18;
    /// <summary>Its left edge on the screen (DIP): when the island grows or shrinks, the drift stays where it lies.</summary>
    public double ScreenLeft { get; set; } = double.NaN;
    /// <summary>Frost can grow into its ends (the folded pill, lying along a top or bottom edge).</summary>
    public bool FrostShape { get; set; } = true;
    /// <summary>It is freezing outside: the frost grows (else it melts).</summary>
    public bool Freezing { get; set; }
    /// <summary>The cursor is over the island: the frost melts.</summary>
    public bool Warmed { get; set; }

    public bool Busy => Snow || _frost > 0.002 || Freezing || _flakes.Count > 0 || _drift.Any(v => v > 0.05);

    private const double MaxDrift = 7, Rest = 0.45;

    private Rect Pill => new(-Margin.Left, -Margin.Top,
        Math.Max(1, ActualWidth + Margin.Left + Margin.Right), Math.Max(1, ActualHeight + Margin.Top + Margin.Bottom));

    /// <summary>Snow on the island switched off: the drift and the flakes are gone at once.</summary>
    public void Clear()
    {
        Array.Clear(_drift);
        _flakes.Clear();
        _dirty = false;
        InvalidateVisual();
    }

    /// <summary>Shaken: the drift slides off as a puff of loose snow.</summary>
    public void Shake()
    {
        var pill = Pill;
        for (int i = 0; i < _drift.Length; i += 2)
            for (int k = 0; k < (int)(_drift[i] * 0.8); k++)
                AddLoose(pill.Left + i, Top(pill, pill.Left + i) - _drift[i] * _rnd.NextDouble(), (_rnd.NextDouble() - 0.5) * 60, -20 - _rnd.NextDouble() * 30);
        Array.Clear(_drift);
        _dirty = true;
        InvalidateVisual();
    }

    /// <summary>
    /// A flake from the snowfall at this point (in this element's coordinates): true when it lands on the island's
    /// top — it then settles into the drift (or, on a rounded end, just melts in).
    /// </summary>
    public bool TryLand(Point p, double size)
    {
        if (Docked || _drift.Length == 0) return false;
        var pill = Pill;
        int col = (int)(p.X - pill.Left);
        if (col < 0 || col >= _drift.Length) return false;
        double edge = Top(pill, p.X);
        if (p.Y < edge - _drift[col] - 1.5 || p.Y > edge + 4) return false;
        if (Holds(pill, col)) Settle(col, size);
        return true;
    }

    private void AddLoose(double x, double y, double vx, double vy, double size = 1) =>
        _flakes.Add(new Flake { X = x, Y = y, Vx = vx, Vy = vy, Phase = _rnd.NextDouble() * 6, Size = (0.8 + _rnd.NextDouble() * 0.8) * size, Alpha = 1, Loose = true });

    /// <summary>Moves everything on by dt seconds. False when nothing changed (no need to draw again).</summary>
    public bool Step(double dt)
    {
        _t += dt;
        var pill = Pill;
        Follow(pill);
        double w = ActualWidth, h = ActualHeight;

        if (Snow && !Docked)
        {
            _spawn += dt * w / 34;   // ~1 flake a second per 34 DIP of width
            while (_spawn >= 1)
            {
                _spawn--;
                _flakes.Add(new Flake
                {
                    X = _rnd.NextDouble() * w, Y = -4, Vy = 12 + _rnd.NextDouble() * 16, Phase = _rnd.NextDouble() * 6,
                    Size = 0.7 + _rnd.NextDouble() * 1.5, Alpha = 0.55 + _rnd.NextDouble() * 0.4,
                });
            }
        }
        int flakesBefore = _flakes.Count;
        for (int i = _flakes.Count - 1; i >= 0; i--)
        {
            var f = _flakes[i];
            if (f.Loose) { f.Vy += 130 * dt; f.Vx *= 1 - dt; f.X += f.Vx * dt; f.Alpha -= dt * 0.45; }
            else f.X += Math.Sin(_t * 1.3 + f.Phase) * 9 * dt;
            f.Y += f.Vy * dt;
            if (!f.Loose && TryLand(new Point(f.X, f.Y), f.Size)) { _flakes.RemoveAt(i); continue; }
            if (f.Y > h + 4 || f.Alpha <= 0) { _flakes.RemoveAt(i); continue; }
            _flakes[i] = f;
        }
        // drawn again also when the last flake has just gone: else its last picture stayed on, flakes frozen in the
        // air beside the island (beta 1, after a change of character made the island narrower)
        if (_flakes.Count > 0 || flakesBefore > 0) _dirty = true;

        Relax(pill, dt);

        double target = Freezing && !Warmed && FrostShape ? 1 : 0;
        double was = _frost;
        _frost += (target - _frost) * Math.Min(1, dt * (target > _frost ? 1 / 40.0 : 1.6));
        if (Math.Abs(_frost - was) > 0.002) _dirty = true;

        if (!_dirty) return false;
        _dirty = false;
        InvalidateVisual();
        return true;
    }

    /// <summary>
    /// The island grew or shrank (or moved under the drift): the drift keeps its place on the screen. New top on a
    /// side starts bare (the snow spills out over it, see Relax); what is no longer over the island falls off.
    /// </summary>
    private void Follow(Rect pill)
    {
        int n = (int)Math.Max(1, pill.Width);
        double left = double.IsNaN(ScreenLeft) ? 0 : ScreenLeft;
        if (_drift.Length == n && (double.IsNaN(_driftLeft) || Math.Abs(left - _driftLeft) < 0.5)) { _driftLeft = left; return; }
        int shift = double.IsNaN(_driftLeft) || _drift.Length == 0 ? (n - _drift.Length) / 2 : (int)Math.Round(_driftLeft - left);   // new columns on the left
        var to = new double[n];
        for (int i = 0; i < _drift.Length; i++)
        {
            int j = i + shift;
            if (j >= 0 && j < n) { to[j] = _drift[i]; continue; }
            // past the island's new edge: off it goes
            double x = pill.Left + j, y = pill.Top - _drift[i];
            if (_rnd.NextDouble() < 0.65) continue;   // a clump here and there, crumbling: not a line of snow in the air
            AddLoose(x + (_rnd.NextDouble() - 0.5) * 4, y + _rnd.NextDouble() * (_drift[i] + 3), (j < 0 ? -1 : 1) * (6 + _rnd.NextDouble() * 30), 8 + _rnd.NextDouble() * 55, 1 + _drift[i] * 0.3);
        }
        if (n > _drift.Length && _drift.Length > 0) _spill = 1.4;   // grown: let it spread out for a while
        _drift = to;
        _driftLeft = left;
        _dirty = true;
    }

    /// <summary>
    /// The drift settles like snow does: anything steeper than it can hold slides to its neighbour. Just after the
    /// island grew it holds almost no slope, so it spills out over the new top; a column that is no longer flat
    /// enough to hold snow (the rounded ends) sheds it.
    /// </summary>
    private void Relax(Rect pill, double dt)
    {
        int n = _drift.Length;
        if (n < 3) return;
        _spill = Math.Max(0, _spill - dt);
        double slope = _spill > 0 ? 0.04 : Rest;
        if (_spill > 0)
        {
            // just grown: the snow spreads out over the whole new top, evening out
            double sum = 0; int held = 0;
            for (int i = 0; i < n; i++) if (Holds(pill, i)) { sum += _drift[i]; held++; }
            if (held > 0)
            {
                double mean = sum / held, k = Math.Min(1, dt * 2.6);
                for (int i = 0; i < n; i++) if (Holds(pill, i)) _drift[i] += (mean - _drift[i]) * k;
            }
        }
        bool moved = false;
        for (int pass = 0; pass < (_spill > 0 ? 3 : 1); pass++)
            for (int i = 0; i < n - 1; i++)
            {
                double d = _drift[i] - _drift[i + 1];
                if (Math.Abs(d) <= slope) continue;
                double move = (Math.Abs(d) - slope) * 0.25 * Math.Sign(d);
                _drift[i] -= move; _drift[i + 1] += move;
                moved = true;
            }
        // the rounded ends hold nothing: what slides there falls off, a flake or two at a time
        _calm += dt;
        for (int i = 0; i < n; i++)
        {
            if (_drift[i] < 0.05) { _drift[i] = 0; continue; }
            if (Holds(pill, i)) { if (_drift[i] > MaxDrift) { _drift[i] = MaxDrift; moved = true; } continue; }
            double x = pill.Left + i;
            if (_drift[i] > 0.6) AddLoose(x, Top(pill, x) - _drift[i], (x < pill.Left + pill.Width / 2 ? -1 : 1) * (8 + _rnd.NextDouble() * 18), 5);
            _drift[i] = 0;
            moved = true;
        }
        if (moved) _dirty = true;
    }

    private void Settle(int col, double size)
    {
        double amount = size * 0.2;
        for (int d = -4; d <= 4; d++)
        {
            int j = col + d;
            if (j >= 0 && j < _drift.Length) _drift[j] = Math.Min(MaxDrift + 1, _drift[j] + amount * Math.Exp(-d * d / 6.0));
        }
        _dirty = true;
    }

    /// <summary>The island's top edge at x: flat between its corners, curving down round them.</summary>
    private double Top(Rect pill, double x)
    {
        double rl = Math.Min(CornerLeft, pill.Height / 2), rr = Math.Min(CornerRight, pill.Height / 2);
        double l = pill.Left + rl, r = pill.Right - rr;
        if (x >= l && x <= r) return pill.Top;
        double rad = x < l ? rl : rr, dx = x < l ? l - x : x - r;
        if (rad <= 0 || dx >= rad) return pill.Bottom;
        return pill.Top + rad - Math.Sqrt(rad * rad - dx * dx);
    }

    /// <summary>Flat enough to hold snow: the top between the corners and the very start of their curve.</summary>
    private bool Holds(Rect pill, int col)
    {
        double rl = Math.Min(CornerLeft, pill.Height / 2), rr = Math.Min(CornerRight, pill.Height / 2);
        return Top(pill, pill.Left + col) <= pill.Top + Math.Max(rl, rr) * 0.12 + 0.3;
    }

    private static readonly Brush DriftFill = Frozen(new LinearGradientBrush(
        [new GradientStop(Color.FromRgb(0xFF, 0xFF, 0xFF), 0), new GradientStop(Color.FromRgb(0xEE, 0xF4, 0xFF), 0.55), new GradientStop(Color.FromRgb(0xC9, 0xD9, 0xF0), 1)], 90));
    private static readonly Pen DriftRim = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xB8, 0xCC, 0xE8)), 0.6));
    private static readonly System.Windows.Media.Imaging.BitmapSource[] LooseDots = Sprites.Dots(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xF0, 0xF6, 0xFF));
    private static readonly Brush[] Glint = Enumerable.Range(0, 9).Select(i => (Brush)Frozen(new SolidColorBrush(Color.FromArgb((byte)(0xFF * i / 8), 0xFF, 0xFF, 0xFF)))).ToArray();
    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        var pill = Pill;
        if (_frost > 0.01) DrawFrost(dc, pill, pill.Height / 2);
        // the drift: a soft white mound with a pale blue underside and a few glints of sun
        int n = _drift.Length;
        if (!Docked && n > 2 && _drift.Any(v => v > 0.3))
        {
            int a = 0, b = n - 1;
            while (a < b && _drift[a] < 0.15) a++;
            while (b > a && _drift[b] < 0.15) b--;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(pill.Left + a, Top(pill, pill.Left + a) + 0.8), true, true);
                for (int i = a; i <= b; i += 2)
                {
                    double x = pill.Left + i;
                    double v = (_drift[Math.Max(a, i - 1)] + 2 * _drift[i] + _drift[Math.Min(b, i + 1)]) / 4;   // a soft line, no steps
                    // lumpy like real snow: the same lumps stay in place on the screen
                    double col = i + (double.IsNaN(_driftLeft) ? 0 : _driftLeft);
                    v *= 0.78 + 0.22 * Math.Sin(col * 0.29) * Math.Sin(col * 0.071 + 1.3) + 0.12 * Math.Sin(col * 0.83);
                    ctx.LineTo(new Point(x, Top(pill, x) - Math.Max(0, v)), true, true);
                }
                // its underside follows the island's top (round its corners too), a hair below it
                for (int i = b; i >= a; i -= 3) ctx.LineTo(new Point(pill.Left + i, Top(pill, pill.Left + i) + 0.8), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(DriftFill, DriftRim, g);
            // glints: a few points on the drift that twinkle slowly
            for (int i = a + 6; i < b - 4; i += 23)
            {
                double tw = Math.Sin(_t * 1.7 + i * 0.9);
                if (tw < 0.55 || _drift[i] < 2) continue;
                double x = pill.Left + i, y = Top(pill, x) - _drift[i] + 1.2;
                dc.DrawEllipse(Glint[(int)Math.Round(Math.Clamp((tw - 0.55) / 0.45, 0, 1) * 8)], null, new Point(x, y), 0.8, 0.8);
            }
        }
        // each flake a small ready-made picture (as ellipses with a radial gradient, some seventy of them took the
        // island from 60 to 40 frames a second while it opened and folded)
        foreach (var f in _flakes)
        {
            double r = f.Size * 1.9;
            dc.DrawImage(LooseDots[(int)Math.Round(Math.Clamp(f.Alpha, 0, 1) * (Sprites.Levels - 1))], new Rect(f.X - r, f.Y - r, r * 2, r * 2));
        }
    }

    /// <summary>
    /// Frost on the folded pill's two rounded ends: a thin icy rim along the edge that fades towards the middle, and
    /// small six-pointed crystals of different sizes growing along it, with a couple of glints. Crisp lines, no haze.
    /// </summary>
    private void DrawFrost(DrawingContext dc, Rect pill, double rad)
    {
        if (_frostLines == null || _frostFor != pill.Size)
        {
            _frostFor = pill.Size;
            var rnd = new Random(23);
            var crystals = new StreamGeometry();
            var glints = new List<Point>();
            using (var ctx = crystals.Open())
            {
                void Crystal(Point c, double r, double turn)
                {
                    for (int i = 0; i < 6; i++)
                    {
                        double a = turn + i * Math.PI / 3;
                        Vector d = new(Math.Cos(a), Math.Sin(a)), n = new(-d.Y, d.X);
                        ctx.BeginFigure(c, false, false); ctx.LineTo(c + d * r, true, false);
                        if (r < 2.2) continue;
                        var b = c + d * r * 0.55;   // two little branches on each arm
                        ctx.BeginFigure(b + (d * 0.35 + n * 0.35) * r, false, false); ctx.LineTo(b, true, false); ctx.LineTo(b + (d * 0.35 - n * 0.35) * r, true, false);
                    }
                }
                // at each rounded end: one crystal near the end itself and a smaller one beside it, well apart (tiny and
                // many, they melt into grey noise on a pill this small)
                foreach (var (cx, dir, tilt) in new[] { (pill.Left + rad, Math.PI, -0.5), (pill.Right - rad, 0.0, 0.45) })
                {
                    var big = new Point(cx + Math.Cos(dir + tilt * 0.3) * rad * 0.52, pill.Top + rad + Math.Sin(dir + tilt * 0.3) * rad * 0.52);
                    var small = new Point(cx + Math.Cos(dir + tilt * 2) * rad * 0.62, pill.Top + rad + Math.Sin(dir + tilt * 2) * rad * 0.62);
                    Crystal(big, rad * 0.34, rnd.NextDouble() * Math.PI);
                    Crystal(small, rad * 0.2, rnd.NextDouble() * Math.PI);
                    glints.Add(big + new Vector(Math.Cos(dir) * rad * 0.3, -rad * 0.12));
                }
            }
            crystals.Freeze();
            var group = new DrawingGroup();
            using (var gdc = group.Open())
            {
                // the icy rim: the outline drawn wide and clipped inside, bright at the ends, gone by a third of the way in
                var rim = new LinearGradientBrush { StartPoint = new Point(pill.Left, 0), EndPoint = new Point(pill.Right, 0), MappingMode = BrushMappingMode.Absolute };
                double end = Math.Min(0.3, rad * 2.4 / Math.Max(1, pill.Width));
                rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x60, 0xE8, 0xF4, 0xFF), 0));
                rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE8, 0xF4, 0xFF), end));
                rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE8, 0xF4, 0xFF), 1 - end));
                rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x60, 0xE8, 0xF4, 0xFF), 1));
                // the pen is centred on the outline, so it is drawn on the pill shrunk by half its width: the same rim inside, no clip needed
                gdc.DrawRoundedRectangle(null, new Pen(rim, 3.2), new Rect(pill.Left + 1.6, pill.Top + 1.6, Math.Max(1, pill.Width - 3.2), Math.Max(1, pill.Height - 3.2)), rad - 1.6, rad - 1.6);
                gdc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xE8, 0xF4, 0xFA, 0xFF)), 0.75) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, crystals);
                foreach (var g in glints)
                {
                    gdc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, 0xFF, 0xFF, 0xFF)), null, g, 1.6, 1.6);
                }
            }
            group.Freeze();
            _frostLines = group;
        }
        // a clip and an opacity each make WPF draw through an extra layer, and the frost is redrawn with every flake that
        // lands on the drift: no clip at all, and an opacity only while the frost is still growing or melting
        if (_frost < 0.99) { dc.PushOpacity(Math.Clamp(_frost, 0, 1)); dc.DrawDrawing(_frostLines); dc.Pop(); }
        else dc.DrawDrawing(_frostLines);
    }

    /// <summary>Tests: flakes in the air, the drift's highest point, how much frost; and the snow lying on it.</summary>
    internal (int Flakes, double Drift, double Frost) TestState => (_flakes.Count, _drift.Length == 0 ? 0 : _drift.Max(), _frost);
    internal (double Volume, int Width, int Covered, int Falling) TestDrift => (_drift.Sum(), _drift.Length, _drift.Count(v => v > 0.3), _flakes.Count(f => f.Loose));
    internal void TestFrost(double f) { _frost = f; InvalidateVisual(); }
    internal void TestFill(double height) { for (int i = 0; i < _drift.Length; i++) if (Holds(Pill, i)) _drift[i] = height; _dirty = true; }
}
