using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland.Views;

/// <summary>
/// New Year snow falling on the desktop of the island's screen: three depths of flakes (far ones small, faint and
/// slow, near ones bigger, with a few six-pointed crystals) drifting in a soft wind. The window lies just above the
/// wallpaper, under every program's window, so the snow shows only where the desktop does. The near two depths land
/// on the island when they reach its top (<see cref="Land"/> asks the island). It lets every click through, never
/// takes the keyboard, and draws only while it is stepped.
/// </summary>
public sealed class SnowfallWindow : Window
{
    private struct Flake { public double X, Y, Vy, Phase, Size, Spin; public int Depth; public bool Crystal; }

    private sealed class Sky : FrameworkElement
    {
        public readonly List<Flake> Flakes = [];
        protected override void OnRender(DrawingContext dc)
        {
            foreach (var f in Flakes)
            {
                if (f.Crystal)
                {
                    double h = f.Size * 1.1;
                    dc.DrawImage(CrystalHalo, new Rect(f.X - h, f.Y - h, h * 2, h * 2));
                    dc.PushTransform(new MatrixTransform(f.Size * Math.Cos(f.Spin), f.Size * Math.Sin(f.Spin), -f.Size * Math.Sin(f.Spin), f.Size * Math.Cos(f.Spin), f.X, f.Y));
                    dc.DrawGeometry(null, CrystalPen, Crystal);
                    dc.Pop();
                }
                else dc.DrawImage(Soft[f.Depth], new Rect(f.X - f.Size, f.Y - f.Size, f.Size * 2, f.Size * 2));
            }
        }
    }

    // a soft round flake for each depth, a ready-made picture: a bright middle fading out, fainter the further away
    // (as ellipses filled with a radial gradient, three hundred of them were the costliest thing Atoll drew)
    private static readonly System.Windows.Media.Imaging.BitmapSource[] Soft = [SoftFlake(0x70), SoftFlake(0xB0), SoftFlake(0xF0)];
    private static System.Windows.Media.Imaging.BitmapSource SoftFlake(byte a) =>
        Sprites.Dot(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, 0xE8, 0xF1, 0xFF), a / 255.0);

    // a six-pointed crystal on a unit circle, drawn with a thin bright pen
    private static readonly Geometry Crystal = MakeCrystal();
    private static readonly Pen CrystalPen = MakePen();
    // a soft glow behind each crystal, so it reads against any wallpaper
    private static readonly System.Windows.Media.Imaging.BitmapSource CrystalHalo = SoftFlake(0x55);
    private static Geometry MakeCrystal()
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
            for (int i = 0; i < 6; i++)
            {
                double a = i * Math.PI / 3;
                Vector d = new(Math.Cos(a), Math.Sin(a)), n = new(-d.Y, d.X);
                c.BeginFigure(new Point(0, 0), false, false); c.LineTo((Point)d, true, false);
                var b = (Point)(d * 0.55);
                c.BeginFigure(b + n * 0.28 + d * 0.18, false, false); c.LineTo(b, true, false); c.LineTo(b - n * 0.28 + d * 0.18, true, false);
            }
        g.Freeze();
        return g;
    }
    private static Pen MakePen() { var p = new Pen(new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)), 0.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

    private readonly Sky _sky = new();
    private readonly Random _rnd = new();
    private double _t, _wind;
    private bool _hideFromCapture;

    /// <summary>How many flakes, 1 = the usual ("light" snowfall: half).</summary>
    public double Density { get; set; } = 1;

    /// <summary>
    /// How often it is drawn (ms). The whole screen-sized picture goes from the graphics card back to memory on every
    /// frame, on the one thread that draws the island too: a big screen gets fewer frames (beta: the PC stuttered).
    /// </summary>
    public int FrameMs
    {
        get
        {
            double mp = Monitor.Width * Monitor.Height * Dpi * Dpi / 1e6;
            int ms = mp <= 2.4 ? 50 : mp <= 4.5 ? 66 : 83;   // 20, 15, 12 a second: the flakes drift slowly and the whole screen-sized layer is redrawn each time
            return Density < 1 ? ms * 3 / 2 : ms;
        }
    }

    private double Dpi => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;

    /// <summary>The screen it covers, in DIPs.</summary>
    public Rect Monitor { get; private set; }

    /// <summary>
    /// A near flake has reached this point (screen DIPs, with its size): true when the island took it (it lands on
    /// the island's top and settles there).
    /// </summary>
    public Func<Point, double, bool>? Land { get; set; }

    /// <summary>The island's box on the screen (DIPs): only flakes inside it are offered to <see cref="Land"/>.</summary>
    public Rect Island { get; set; } = Rect.Empty;

    public SnowfallWindow(Rect monitor)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = false;
        Title = "Atoll snow";
        Content = _sky;
        _sky.IsHitTestVisible = false;
        MoveTo(monitor);
        SourceInitialized += (_, _) =>
        {
            // click-through and never activated: whatever is under the snow keeps working
            var h = Handle;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | 0x20 | Native.WS_EX_TOOLWINDOW | 0x08000000);
            HideFromCapture = _hideFromCapture;
        };
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>
    /// Down to just above the desktop (the wallpaper and its icons), under every program's window. Called now and
    /// then: "show the desktop" and new windows can change the order. Nothing about the desktop is changed.
    /// </summary>
    public void KeepOnDesktop()
    {
        var h = Handle;
        var desk = Native.DesktopWindow();
        if (h == IntPtr.Zero || desk == IntPtr.Zero || Native.NextWindow(h) == desk) return;
        var above = Native.PreviousWindow(desk);
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
        // under the window that is right above the desktop = right above the desktop
        Native.SetWindowPos(h, above == IntPtr.Zero || above == h ? new IntPtr(1) : above, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>Left out of screenshots and recordings together with the island.</summary>
    public bool HideFromCapture
    {
        get => _hideFromCapture;
        set
        {
            _hideFromCapture = value;
            var h = Handle;
            if (h != IntPtr.Zero) Native.SetWindowDisplayAffinity(h, value ? Native.WDA_EXCLUDEFROMCAPTURE : 0);
        }
    }

    /// <summary>Another screen (the island moved there): the snow goes along.</summary>
    public void MoveTo(Rect monitor)
    {
        Monitor = monitor;
        Left = monitor.Left; Top = monitor.Top; Width = monitor.Width; Height = monitor.Height;
        _sky.Flakes.Clear();
    }

    private Flake NewFlake(bool anywhere)
    {
        // more far flakes than near ones; the near ones are bigger and fall faster
        double r = _rnd.NextDouble();
        int depth = r < 0.5 ? 0 : r < 0.85 ? 1 : 2;
        double size = depth switch { 0 => 1.5 + _rnd.NextDouble() * 1.1, 1 => 2.4 + _rnd.NextDouble() * 1.6, _ => 3.6 + _rnd.NextDouble() * 2.4 };
        bool crystal = depth == 2 && _rnd.NextDouble() < 0.3;
        if (crystal) size = 6 + _rnd.NextDouble() * 4;
        return new Flake
        {
            X = _rnd.NextDouble() * Monitor.Width,
            Y = anywhere ? _rnd.NextDouble() * Monitor.Height : -8 - _rnd.NextDouble() * 30,
            Vy = depth switch { 0 => 18 + _rnd.NextDouble() * 12, 1 => 30 + _rnd.NextDouble() * 18, _ => 46 + _rnd.NextDouble() * 24 },
            Phase = _rnd.NextDouble() * 6.3, Size = size, Depth = depth, Crystal = crystal, Spin = _rnd.NextDouble() * 6.3,
        };
    }

    /// <summary>Moves the snow on by dt seconds and draws it.</summary>
    public void Step(double dt)
    {
        _t += dt;
        // a soft wind that turns now and then
        _wind = Math.Sin(_t * 0.11) * 14 + Math.Sin(_t * 0.37 + 1.3) * 6;
        int want = (int)Math.Clamp(Monitor.Width * Monitor.Height / 13000 * Density, 20, 220);
        var flakes = _sky.Flakes;
        while (flakes.Count < want) flakes.Add(NewFlake(anywhere: flakes.Count < want / 2 && _t < 1));
        if (flakes.Count > want) flakes.RemoveRange(want, flakes.Count - want);
        var island = Island;
        bool near = !island.IsEmpty && Land != null;
        for (int i = 0; i < flakes.Count; i++)
        {
            var f = flakes[i];
            double depth = 0.45 + f.Depth * 0.3;
            f.X += (_wind * depth + Math.Sin(_t * (0.8 + f.Depth * 0.2) + f.Phase) * (6 + f.Depth * 4)) * dt;
            f.Y += f.Vy * dt;
            if (f.Crystal) f.Spin += dt * 0.6;
            if (near && f.Depth > 0)
            {
                double sx = f.X + Monitor.Left, sy = f.Y + Monitor.Top;
                if (sx >= island.Left && sx <= island.Right && sy >= island.Top - 10 && sy <= island.Bottom && Land!(new Point(sx, sy), f.Size))
                {
                    flakes[i] = NewFlake(anywhere: false);
                    continue;
                }
            }
            if (f.Y > Monitor.Height + 10 || f.X < -30 || f.X > Monitor.Width + 30) f = NewFlake(anywhere: false);
            flakes[i] = f;
        }
        _sky.InvalidateVisual();
    }

    /// <summary>Tests: flakes in the air, and how many of them are near enough to land.</summary>
    internal (int Flakes, int Near) TestState => (_sky.Flakes.Count, _sky.Flakes.Count(f => f.Depth > 0));
}
