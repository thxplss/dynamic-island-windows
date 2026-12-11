using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// The New Year garland around the folded pill (Settings > Appearance > New Year). It twinkles ~10 times a
/// second only while the pill is folded and can be seen; the open island, a game, a full-screen program or
/// light graphics stop it (light graphics keep it, shining steadily).
/// </summary>
public partial class MainWindow
{
    // below input: a click or a key is never kept waiting for the lights
    private readonly DispatcherTimer _garlandTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private DateTime _garlandLast;
    private bool _garlandShown;

    private void ApplyGarland()
    {
        var kind = Array.IndexOf(Views.GarlandView.Kinds, GarlandKind) >= 0 ? GarlandKind : "";
        Garland.Kind = kind;
        Garland.Docked = TopNotch;
        Garland.NoStrands = _edge == Edge.Bottom;   // in a taskbar along the bottom (or at the bottom edge) they would hang off the screen
        Garland.Still = Lite;
        Garland.BeginAnimation(OpacityProperty, null);
        Garland.Visibility = Visibility.Collapsed;   // shown by GarlandTick when the folded pill can be seen
        if (Math.Abs(Island.Margin.Top - IslandTopMargin) > 0.1) ApplyDock(animate: false);   // room above for its upper lights
        if (_garlandTimer.Tag == null)
        {
            _garlandTimer.Tag = true;
            _garlandTimer.Tick += (_, _) => Measure("garland", GarlandTick);
        }
        _garlandShown = false;
        Garland.Opacity = 0;
        _garlandLast = DateTime.UtcNow;
        if (kind.Length > 0) _garlandTimer.Start(); else _garlandTimer.Stop();
        GarlandTick();
    }

    private void GarlandTick()
    {
        if (Garland.Kind.Length == 0) { _garlandTimer.Stop(); return; }
        if (Ambient.Moving && _garlandShown) return;   // an island is moving: its frames first
        var now = DateTime.UtcNow;
        double dt = Math.Min((now - _garlandLast).TotalSeconds, 0.2);
        _garlandLast = now;
        bool show = _mode is Mode.Compact or Mode.Toast && !_hidden && !_fullscreenHidden && !_gameMode && IsVisible;
        // away at once as the island opens: it used to wait for the island to stop moving, stretched round the whole
        // open island (built again for every size on the way) and only then went
        if (!show && _garlandShown)
        {
            _garlandShown = false;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(90));
            fade.Completed += (_, _) => { if (!_garlandShown) Garland.Visibility = Visibility.Collapsed; };   // not drawn while it can't be seen
            Garland.BeginAnimation(OpacityProperty, fade);
        }
        if (Morphing) return;   // frames go to the island while it moves; back (and twinkling) once it has folded
        if (show && !_garlandShown)
        {
            _garlandShown = true;
            Garland.Visibility = Visibility.Visible;
            Garland.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)) { BeginTime = TimeSpan.FromMilliseconds(150) });
        }
        if (!show) return;
        Garland.Still = Lite;
        if (Lite) { _garlandTimer.Interval = TimeSpan.FromMilliseconds(500); Garland.InvalidateVisual(); return; }
        _garlandTimer.Interval = TimeSpan.FromMilliseconds(140);   // a slow twinkle: seven pictures a second are plenty
        if (Garland.Kind.Length > 0) Garland.Step(dt);
    }
}
