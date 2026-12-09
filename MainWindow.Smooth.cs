using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Services;

namespace DynamicIsland;

public partial class MainWindow
{
    /// <summary>
    /// The island is changing shape, being pressed or dragged, or floating to a place: every frame should go to that
    /// now. The garland's twinkle, the season scene, the widgets and the periodic checks wait those few tenths of a
    /// second (measured with everything on: 35 frames a second opening without the wait, 44-50 with it).
    /// </summary>
    private bool Morphing
    {
        get
        {
            bool now = !TestNoGates && (!(_w.IsSettled && _h.IsSettled) || !_press.IsSettled || !_sx.IsSettled || !_sy.IsSettled || _dragging || _posActive);
            if (!now) { _morphSince = default; return false; }
            if (_morphSince == default) _morphSince = DateTime.UtcNow;
            // at most 1.5 s: whatever keeps it "moving" (music, a stuck drag), the widgets, the garland and the checks
            // never wait longer (in beta 1 a widget could stop changing altogether)
            return (DateTime.UtcNow - _morphSince).TotalSeconds < 1.5;
        }
    }
    private DateTime _morphSince;
    private static bool TestNoGates;

    /// <summary>
    /// A drag of the island whose mouse-up never came (another window took the mouse, the island hid mid-drag): it
    /// ends as if let go. Otherwise it stayed "dragged" — redrawing without end, and everything waiting on it waited.
    /// </summary>
    private void EndLostDrag()
    {
        if (!_dragging) return;
        Log.Write("island: a drag lost its mouse-up, ended");
        _dragging = false;
        _pressed = false;
        _px.Stiffness = _py.Stiffness = 560;
        _px.Damping = _py.Damping = 38;
        _skew.Target = 0;
        _sx.Target = _sy.Target = 1;
        if (Island.IsMouseCaptured) Island.ReleaseMouseCapture();
        DropAt(default);
        StartRendering();
    }

    /// <summary>The slow tick (a second's checks) waits while the island moves and runs as soon as it is still.</summary>
    private bool _slowDue;

#if DEBUG
    /// <summary>
    /// Test (--run smoothbench [variant], with --cover): how smooth the island moves — opening, folding, switching
    /// tabs, a click on the pill — frame by frame, and where the UI thread's time goes meanwhile (layout and
    /// rendering, our own frame work, input, the rest), so a slow frame can be traced to what made it slow.
    /// "user+ab" takes one part out at a time, in turns ("user+ab+gates": the waits above on and off).
    /// </summary>
    private async Task RunSmoothBenchAsync(string variant)
    {
        var flags = variant.Split('+').Skip(1).ToHashSet();
        variant = variant.Split('+')[0];
        Settings.ReadOnly = true;
        Island.IsHitTestVisible = false; _settings.ExpandOnHover = false; NoClickOutside = true; _settings.LiteGraphics = false;
        var theme = variant switch { "liquid" => "liquid", "plain" => "midnight", _ => "clear" };
        ApplyThemePreset(BuiltInThemes.First(t => t.Id == theme));
        _settings.Glass = variant != "plain"; _settings.CaptureHidden = false; ApplyCaptureExclusion(); ApplyGlass();
        if (variant is "user" or "nosnow" or "widgets" or "music" or "calm")
            foreach (var id in variant == "music" ? ["music"] : variant == "calm" ? ["weather", "month"] : new[] { "music", "weather", "month" }) AddWidget(id, pop: false);
        if (variant is "user" or "nosnow" or "newyear" or "garland" or "islandsnow")
        {
            _settings.NewYearMode = "on"; _settings.NewYearSnow = variant != "garland"; _settings.NewYearFrost = false; _settings.NewYearSnowfall = variant == "user";
            _settings.Garland = variant == "islandsnow" ? "" : "lights"; ApplyNewYear();
        }
        await Task.Delay(6000);

        var busy = new Dictionary<DispatcherPriority, double>();
        var started = new Dictionary<DispatcherOperation, long>();
        DispatcherHookEventHandler begin = (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        DispatcherHookEventHandler end = (_, e) =>
        {
            if (!started.Remove(e.Operation, out var t0)) return;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            busy[e.Operation.Priority] = busy.GetValueOrDefault(e.Operation.Priority) + ms;
        };
        var gaps = new List<double>();
        TimeSpan last = default;
        EventHandler frame = (_, e) =>
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (_rendering && last != default && t != last) gaps.Add((t - last).TotalMilliseconds);
            last = _rendering ? t : default;
        };

        async Task Phase(string name, Func<Task> act)
        {
            busy.Clear(); gaps.Clear(); ResetCosts(); last = default;
            Dispatcher.Hooks.OperationStarted += begin; Dispatcher.Hooks.OperationCompleted += end;
            CompositionTarget.Rendering += frame;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await act();
            sw.Stop();
            CompositionTarget.Rendering -= frame;
            Dispatcher.Hooks.OperationStarted -= begin; Dispatcher.Hooks.OperationCompleted -= end;
            var g = gaps.Where(x => x < 300).OrderBy(x => x).ToList();
            double wall = sw.Elapsed.TotalMilliseconds;
            string Pr(params DispatcherPriority[] ps) => $"{ps.Sum(p => busy.GetValueOrDefault(p)) / wall * 100:0}%";
            Log.Write($"smoothbench {variant}: {name}: {g.Count} frames, {(g.Count > 0 ? 1000 / g.Average() : 0):0} fps, late >20 ms {(g.Count > 0 ? g.Count(x => x > 20) * 100.0 / g.Count : 0):0}%, " +
                      $"p95 {(g.Count > 0 ? g[(int)(g.Count * 0.95)] : 0):0} ms, worst {(g.Count > 0 ? g[^1] : 0):0} ms; UI thread busy: layout+render {Pr(DispatcherPriority.Render, DispatcherPriority.Loaded)}, " +
                      $"input {Pr(DispatcherPriority.Input)}, normal {Pr(DispatcherPriority.Normal, DispatcherPriority.Send)}, background {Pr(DispatcherPriority.Background, DispatcherPriority.ContextIdle, DispatcherPriority.ApplicationIdle)}");
            Log.Write($"smoothbench {variant}: {name}: " + TopCosts(_costs, (long)(wall / 1000 * System.Diagnostics.Stopwatch.Frequency), 0).Replace(Environment.NewLine, " | "));
        }

        if (flags.Contains("ab"))
        {
            // the same setup with one part taken out at a time, in turns, twice over: each part's cost measured under the
            // same load on the computer (single runs drift with whatever else the computer is doing)
            var parts = flags.Contains("gates") ? new (string Name, Action Off, Action On)[]
            {
                ("everything", () => { }, () => { }),
                ("everything, no waits", () => TestNoGates = true, () => TestNoGates = false),
                ("nothing", () => { _settings.NewYearSnowfall = false; ApplySnow(); foreach (var w in _widgets.Values) w.Hide(); Garland.Visibility = Visibility.Collapsed; SnowLayer.Visibility = Visibility.Collapsed; },
                            () => { _settings.NewYearSnowfall = true; ApplySnow(); foreach (var w in _widgets.Values) w.Show(); Garland.Visibility = Visibility.Visible; SnowLayer.Visibility = Visibility.Visible; }),
            } : new (string Name, Action Off, Action On)[]
            {
                ("everything", () => { }, () => { }),
                ("no snowfall", () => { _settings.NewYearSnowfall = false; ApplySnow(); }, () => { _settings.NewYearSnowfall = true; ApplySnow(); }),
                ("no widgets", () => { foreach (var w in _widgets.Values) w.Hide(); }, () => { foreach (var w in _widgets.Values) w.Show(); }),
                ("no garland", () => Garland.Visibility = Visibility.Collapsed, () => Garland.Visibility = Visibility.Visible),
                ("no island snow", () => SnowLayer.Visibility = Visibility.Collapsed, () => SnowLayer.Visibility = Visibility.Visible),
                ("nothing", () => { _settings.NewYearSnowfall = false; ApplySnow(); foreach (var w in _widgets.Values) w.Hide(); Garland.Visibility = Visibility.Collapsed; SnowLayer.Visibility = Visibility.Collapsed; },
                            () => { _settings.NewYearSnowfall = true; ApplySnow(); foreach (var w in _widgets.Values) w.Show(); Garland.Visibility = Visibility.Visible; SnowLayer.Visibility = Visibility.Visible; }),
            };
            for (int round = 0; round < (flags.Contains("gates") ? 3 : 2); round++)
                foreach (var (name, off, on) in parts)
                {
                    off(); await Task.Delay(1500);
                    await Phase($"{name}, open and fold x3", async () =>
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            TabMusic.IsChecked = true; _pinnedOpen = true; Expand(); await Task.Delay(800);
                            _pinnedOpen = false; SetMode(Mode.Compact); await Task.Delay(800);
                        }
                    });
                    await Phase($"{name}, clicks x4", async () =>
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            Squish(1 - 0.045 * LiquidK); _press.Target = 96; StartRendering(); await Task.Delay(120);
                            Unsquish(1.6); _press.Target = 100; StartRendering(); await Task.Delay(480);
                        }
                    });
                    on();
                }
            CloseSnowfall();
            Application.Current.Shutdown();
            return;
        }

        await Phase("open and fold x4", async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                TabMusic.IsChecked = true; _pinnedOpen = true; Expand(); await Task.Delay(900);
                _pinnedOpen = false; SetMode(Mode.Compact); await Task.Delay(900);
            }
        });
        _pinnedOpen = true; Expand(); await Task.Delay(1200);
        await Phase("switch tabs x8", async () =>
        {
            foreach (var t in new[] { TabHome, TabMusic, TabWeather, TabTimer, TabCalendar, TabSettings, TabMusic, TabHome }) { t.IsChecked = true; await Task.Delay(700); }
        });
        _pinnedOpen = false; SetMode(Mode.Compact); await Task.Delay(1500);
        await Phase("clicks on the pill x6", async () =>
        {
            for (int i = 0; i < 6; i++)
            {
                Squish(1 - 0.045 * LiquidK); _press.Target = 96; StartRendering(); await Task.Delay(120);
                Unsquish(1.6); _press.Target = 100; StartRendering(); await Task.Delay(500);
            }
        });
        CloseSnowfall();
        Application.Current.Shutdown();
    }
#endif
}
