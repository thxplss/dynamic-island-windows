using System.Windows;
using System.Windows.Controls;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// The New Year mood (Settings > Appearance > New Year): by itself from 1 December to the Old New Year (14 January),
/// always, or never. While it is on: the garland round the pill (fairy lights unless another is chosen), snow
/// settling on it, frost in its corners when it is freezing outside, Santa hats on the characters (waving now
/// and then in the last week of the year), fireworks at midnight, and — if asked for — sleigh bells when the
/// island opens in December. Each can be switched off on its own.
/// </summary>
public partial class MainWindow
{
    private bool _newYearOn;
    private int _newYearMinute = -1;
    private DateTime _nextWave;
    private readonly DateTime _startedAt = DateTime.Now;   // the early-offer waits a minute after start

    private bool NewYearOn => NewYear.On(_settings.NewYearMode, DateTime.Today, _settings.NewYearEarlyYear);

    /// <summary>"Switch it on already": on now, and off by itself after the Old New Year.</summary>
    private void NewYearEarly()
    {
        if (_settings.NewYearMode == "off") _settings.NewYearMode = "auto";
        if (!NewYearOn) _settings.NewYearEarlyYear = DateTime.Today.Year;
        if (!NewYearOn) _settings.NewYearMode = "on";   // far from December: just on
        _settings.Save();
        ApplyNewYear();
        if (_layoutBuilt) BuildNewYearTile();
    }

    /// <summary>The garland that shows now: the chosen one (fairy lights by default) while the mood is on, else none.</summary>
    // (not on a side or in the taskbar: no room round the column, and its strands would hang over the taskbar's buttons)
    private string GarlandKind => NewYearOn && !Vertical ? _settings.Garland ?? "lights" : "";   // in the taskbar too

    private void ApplyNewYear()
    {
        _newYearOn = NewYearOn;
        bool hats = _newYearOn && _settings.NewYearHats;
        Character.Hat = hats;
        MenuBuddy.Hat = hats;
        Character.InvalidateVisual();
        MenuBuddy.InvalidateVisual();
        UpdateFrost();
        ApplySnow();
        ApplyGarland();
    }

    // ---------------------------------------------------------------- snow

    // below input: a click or a key is never kept waiting for the snow (it ran before them, and with the screen-wide
    // snowfall a slower PC "froze")
    private readonly System.Windows.Threading.DispatcherTimer _snowTimer = new(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    private DateTime _snowLast;
    private Views.SnowfallWindow? _snowfall;

    /// <summary>Snow settles on the island (its own switch).</summary>
    private bool SnowOn => _newYearOn && _settings.NewYearSnow;
    /// <summary>Snow falls on the desktop (its own switch; light graphics: none).</summary>
    private bool SnowfallOn => _newYearOn && _settings.NewYearSnowfall && !Lite;

    private void ApplySnow()
    {
        // without the snowfall (or while it can't reach the island), a few flakes of the island's own fall onto it
        SnowLayer.Snow = SnowOn && !SnowfallReaches;
        if (!SnowOn) SnowLayer.Clear();
        SnowLayer.Visibility = _newYearOn && (_settings.NewYearSnow || _settings.NewYearFrost) ? Visibility.Visible : Visibility.Collapsed;
        if (!SnowfallOn) CloseSnowfall();
        else if (_snowfall != null) _snowfall.Density = _settings.NewYearSnowfallLight ? 0.5 : 1;
        if (IsLoaded && Math.Abs(Island.Margin.Top - IslandTopMargin) > 0.1) ApplyDock(animate: false);   // room above for the drift
        if (_snowTimer.Tag == null)
        {
            _snowTimer.Tag = true;
            _snowTimer.Tick += (_, _) => Measure("snow", SnowTick);
        }
        _snowLast = DateTime.UtcNow;
        // the timer moves the island's snow AND the snowfall on the desktop: on while either is (beta 1: the snowfall froze with the island's snow and frost off)
        if (SnowLayer.Visibility == Visibility.Visible || SnowfallOn) _snowTimer.Start(); else _snowTimer.Stop();
    }

    /// <summary>
    /// ~30 times a second while it snows: the snowfall over the screen moves on, flakes that reach the island land
    /// in its drift, and the drift follows the island's size. Nobody to see it (hidden, a game or anything full
    /// screen in front): the snowfall goes away and nothing is drawn.
    /// </summary>
    private void SnowTick()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Min((now - _snowLast).TotalSeconds, 0.1);
        _snowLast = now;
        bool seen = !_hidden && !_fullscreenHidden && !_fullscreenFront && !_gameMode && IsVisible && _hwnd != IntPtr.Zero;
        if (++_snowLook % 15 == 0 || _snowLook == 1) LookAtDesktop();
        if (SnowfallOn && seen && _desktopSeen) ShowSnowfall(); else _snowfall?.Hide();
        // "Snow settles on the island" works by itself: when the snowfall is off, hidden behind a maximized window or a
        // window is above the island, the island's own flakes fall (it used to wait for the snowfall's)
        SnowLayer.Snow = SnowOn && !SnowfallReaches;
        _snowTimer.Interval = TimeSpan.FromMilliseconds(_snowfall is { IsVisible: true } fall0 ? fall0.FrameMs : 66);
        if (!seen) return;
        ShapeSnow();
        SnowLayer.Warmed = Island.IsMouseOver;
        SnowLayer.Step(dt);
        if (_snowfall is { IsVisible: true } fall)
        {
            // while the island opens, folds or is dragged, every other frame: they draw on one thread, the island first
            _fallDt += dt;
            if (Morphing && ++_fallSkip % 2 == 1) return;
            fall.Island = IslandOnScreen();
            fall.Step(Math.Min(_fallDt, 0.15));
            _fallDt = 0;
        }
    }

    private double _fallDt;
    private int _fallSkip;

    /// <summary>The snowfall is up and flakes can reach the island (the desktop, not a window, right above it).</summary>
    private bool SnowfallReaches => _snowfall is { IsVisible: true } && _snowOverDesktop;

    /// <summary>Tells the drift the island's shape: its top corners, where it is on the screen, whether it has a top at all.</summary>
    private void ShapeSnow()
    {
        double w = Island.Width, h = Island.Height;
        if (double.IsNaN(w) || double.IsNaN(h)) return;
        double r = Radius(Vertical ? w : h);
        SnowLayer.CornerLeft = _edge == Edge.Left ? 0 : r;
        SnowLayer.CornerRight = _edge == Edge.Right ? 0 : r;
        SnowLayer.Docked = TopNotch || (_inBar && _edge == Edge.Top);
        SnowLayer.FrostShape = _mode is Mode.Compact or Mode.Toast && !Vertical;
        try { SnowLayer.ScreenLeft = Island.PointToScreen(new Point(0, 0)).X / Dpi / UiScale; }
        catch (InvalidOperationException) { }
    }

    /// <summary>The island's box on the screen (DIP).</summary>
    private Rect IslandOnScreen()
    {
        try
        {
            var tl = Island.PointToScreen(new Point(0, 0));
            var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
            double k = Dpi;
            return new Rect(new Point(tl.X / k, tl.Y / k), new Point(br.X / k, br.Y / k));
        }
        catch (InvalidOperationException) { return Rect.Empty; }
    }

    /// <summary>The snowfall over the island's screen (moves along when the island goes to another one).</summary>
    private void ShowSnowfall()
    {
        var box = IslandOnScreen();
        if (box.IsEmpty) return;
        double k = Dpi;
        var b = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)((box.Left + box.Width / 2) * k), (int)((box.Top + box.Height / 2) * k))).Bounds;
        var monitor = new Rect(b.X / k, b.Y / k, b.Width / k, b.Height / k);
        if (_snowfall == null)
        {
            _snowfall = new Views.SnowfallWindow(monitor) { HideFromCapture = HideFromCapture, Density = _settings.NewYearSnowfallLight ? 0.5 : 1 };
            // a flake lands on the island only when snow settles there and the desktop (not a window) is above it
            _snowfall.Land = (p, size) =>
            {
                if (!SnowOn || !_snowOverDesktop) return false;
                try { return SnowLayer.TryLand(SnowLayer.PointFromScreen(new Point(p.X * Dpi, p.Y * Dpi)), size); }
                catch (InvalidOperationException) { return false; }
            };
            _snowfall.Closed += (_, _) => { _snowfall = null; MagCapture.Also = IntPtr.Zero; };
        }
        else if (!SameRect(_snowfall.Monitor, monitor)) _snowfall.MoveTo(monitor);
        if (_snowfall.IsVisible) return;
        _snowfall.Show();
        _snowfall.KeepOnDesktop();
        MagCapture.Also = _snowfall.Handle;   // the glass looks through the snow: it would retake its picture for every flake
    }

    private static bool SameRect(Rect a, Rect b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Height - b.Height) < 1;

    private int _snowLook;
    private bool _desktopSeen = true, _snowOverDesktop = true;

    /// <summary>
    /// Twice a second: can the desktop be seen at all (a maximized program in front hides it: no snowfall then, nothing
    /// to draw), and is it the desktop right above the island (else no snow reaches the island: a window is in the way)?
    /// The snowfall is put back just above the wallpaper in case "show the desktop" or a new window moved it.
    /// </summary>
    private void LookAtDesktop()
    {
        var fg = Native.GetForegroundWindow();
        bool desk(IntPtr w)
        {
            if (w == IntPtr.Zero) return true;
            if (Native.RootWindow(w) is var root && root != IntPtr.Zero) w = root;
            return Native.ClassName(w) is "Progman" or "WorkerW" or "Shell_TrayWnd" || w == _hwnd || OwnsWindow(w) || (_snowfall != null && w == _snowfall.Handle);
        }
        _desktopSeen = desk(fg) || !(Native.IsZoomed(fg) || Native.IsFullscreenAppActive(_hwnd));
        var box = IslandOnScreen();
        if (!box.IsEmpty)
        {
            double k = Dpi, y = (box.Top - 6) * k;
            _snowOverDesktop = Enumerable.Range(1, 3).All(i => desk(Native.WindowFromPoint(new Native.POINT { X = (int)((box.Left + box.Width * i / 4) * k), Y = (int)y })));
        }
        if (_snowfall is { IsVisible: true } fall) fall.KeepOnDesktop();
    }

    private void CloseSnowfall()
    {
        _snowfall?.Close();
        _snowfall = null;
    }

    /// <summary>Frost: always, or while it is freezing outside (the weather's temperature at or below 0°).</summary>
    private void UpdateFrost() =>
        SnowLayer.Freezing = NewYearOn && _settings.NewYearFrost && (_settings.NewYearFrostAlways || _lastWeather is { } w && w.Temp <= 0);

    /// <summary>What the frost does now, for Settings: "freezing: it's on the ends", "+3°: it comes when it freezes"…</summary>
    private string FrostNow()
    {
        if (!_settings.NewYearFrost) return "";
        if (_settings.NewYearFrostAlways) return L.T("Иней на краях свёрнутого острова; наведите курсор — тает");
        if (_lastWeather is not { } w) return L.T("Погода ещё не загружена: иней появится, когда станет известно, что на улице мороз. Или выберите «Всегда»");
        return w.Temp <= 0 ? L.F("Сейчас {0}° — иней на краях свёрнутого острова", Math.Round(w.Temp))
                           : L.F("Сейчас +{0}° — иней появится в мороз. Чтобы видеть его сейчас, выберите «Всегда»", Math.Round(w.Temp));
    }

    /// <summary>Once a second from the slow tick; does its work once a minute.</summary>
    private void NewYearMinute()
    {
        var now = DateTime.Now;
        int minute = now.Hour * 60 + now.Minute;
        if (minute == _newYearMinute) return;
        _newYearMinute = minute;
        if (NewYearOn != _newYearOn) ApplyNewYear();   // 1 December, 15 January
        UpdateFrost();
        // from 15 November, once: "it's here already — switch it on?"
        if (!_newYearOn && (_settings.NewYearMode ?? "auto") == "auto" && NewYear.OfferEarly(now, _settings.NewYearOffered)
            && _mode == Mode.Compact && !_fullscreenFront && !_hidden && (DateTime.Now - _startedAt).TotalMinutes > 1)
        {
            _settings.NewYearOffered = now.Year;
            _settings.Save();
            ShowToast("\uE734", L.T("Новогоднее настроение уже можно включить"), L.T("Нажмите — гирлянда, снег и шапки появятся сейчас"),
                NewYearEarly, (System.Windows.Media.Brush)FindResource("Accent"), ms: 12000);
        }
        if (!_newYearOn) return;
        if (_settings.NewYearFireworks && NewYear.FireworksYear(now) is int year && _settings.FireworksYear != year && !_fullscreenFront && !_hidden)
        {
            _settings.FireworksYear = year;
            _settings.Save();
            ShowFireworks();
            ShowToast("", L.F("С Новым {0} годом!", year), L.T("Пусть он будет добрым"), null, (System.Windows.Media.Brush)FindResource("Accent"), ms: 9000);
        }
        // the last week of the year: the character waves now and then
        if (_settings.NewYearHats && NewYear.LastWeek(now) && now >= _nextWave && _mode == Mode.Compact)
        {
            _nextWave = now.AddMinutes(6 + Random.Shared.Next(6));
            Character.Greet();
        }
    }

    /// <summary>Fireworks from the island over its whole screen (also the preview button in Settings).</summary>
    private void ShowFireworks()
    {
        try
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var c = Island.PointToScreen(new Point(Island.ActualWidth / 2, Island.ActualHeight));
            var b = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)c.X, (int)c.Y)).Bounds;
            var monitor = new Rect(b.X / dpi.DpiScaleX, b.Y / dpi.DpiScaleY, b.Width / dpi.DpiScaleX, b.Height / dpi.DpiScaleY);
            _fireworks = new Views.FireworksWindow(monitor, new Point(c.X / dpi.DpiScaleX, c.Y / dpi.DpiScaleY));
            _fireworks.Closed += (_, _) => _fireworks = null;
            _fireworks.Show();
        }
        catch (Exception e) { Log.Write("fireworks: " + e.Message); }
    }

    private Views.FireworksWindow? _fireworks;

    /// <summary>The island opened: bells, in December, if asked for.</summary>
    private void NewYearOpened()
    {
        if (_newYearOn && _settings.NewYearBells && DateTime.Today.Month == 12 && !Settings.ReadOnly) Jingle.Play();
    }

    /// <summary>Settings > Appearance: the New Year tile (made again when the mood is switched on early).</summary>
    private void BuildNewYearTile()
    {
        NewYearHost.Children.Clear();
        NewYearHost.Children.Add(NewYearTile());
    }

    /// <summary>
    /// The mood, then what it brings, each switch doing only what it says: the garland, the snowfall on the desktop
    /// (none, light, usual), snow settling on the island, frost (none, while it freezes, always — with what it does
    /// right now), hats, fireworks, bells. While the mood is off they are dimmed: they wait for it.
    /// </summary>
    private UIElement NewYearTile()
    {
        var details = new StackPanel();
        var early = new Button
        {
            Style = (Style)FindResource("AccentPill"), Content = L.T("Включить уже сейчас"), Padding = new Thickness(14, 6, 14, 6),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10),
            ToolTip = L.T("До праздников; 15 января выключится само"),
        };
        early.Click += (_, _) => NewYearEarly();
        var fallHint = SettingsHint("");
        fallHint.Margin = new Thickness(92, -4, 0, 8);
        var frostHint = SettingsHint("");
        frostHint.Margin = new Thickness(92, -4, 0, 8);
        void Refresh()
        {
            bool on = NewYearOn;
            early.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            details.IsEnabled = on;
            details.Opacity = on ? 1 : 0.45;
            fallHint.Text = !_settings.NewYearSnowfall ? "" : Lite ? L.T("В облегчённой графике снегопада нет")
                          : L.T("Падает на обои, за окнами программ; не мешает кликам");
            fallHint.Visibility = fallHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            frostHint.Text = FrostNow();
            frostHint.Visibility = frostHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Changed() { _settings.Save(); ApplyNewYear(); Refresh(); }
        CheckBox Toggle(string text, Func<bool> get, Action<bool> set)
        {
            var c = new CheckBox { Style = (Style)FindResource("Switch"), Content = text, IsChecked = get() };
            c.Click += (_, _) => { set(c.IsChecked == true); Changed(); };
            return c;
        }
        UIElement Choice(string label, string group, (string, string)[] options, Func<string> get, Action<string> set) =>
            SettingsChoice(label, group, options, get, v => { set(v); Changed(); });

        var preview = new Button { Style = (Style)FindResource("GhostPill"), Content = L.T("Показать салют"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 4, 0, 0) };
        preview.Click += (_, _) => { if (_fireworks == null) ShowFireworks(); };
        var bells = new Button { Style = (Style)FindResource("GhostPill"), Content = L.T("Послушать"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 4, 0, 0) };
        bells.Click += (_, _) => Jingle.Play(0.3f);

        foreach (var row in new UIElement[]
        {
            Choice(L.T("Гирлянда"), "IslandGarland",
                [("", L.T("Нет")), ("lights", L.T("Огоньки")), ("tinsel", L.T("Мишура")), ("bulbs", L.T("Цветные лампы")), ("stars", L.T("Звёзды"))],
                () => _settings.Garland ?? "lights", v => { _settings.Garland = v; ApplyGarland(); }),
            Choice(L.T("Снегопад"), "NewYearSnowfall", [("off", L.T("Нет")), ("light", L.T("Лёгкий")), ("on", L.T("Обычный"))],
                () => !_settings.NewYearSnowfall ? "off" : _settings.NewYearSnowfallLight ? "light" : "on",
                v => { _settings.NewYearSnowfall = v != "off"; _settings.NewYearSnowfallLight = v == "light"; }),
            fallHint,
            Choice(L.T("Иней"), "NewYearFrost", [("off", L.T("Нет")), ("cold", L.T("В мороз")), ("always", L.T("Всегда"))],
                () => !_settings.NewYearFrost ? "off" : _settings.NewYearFrostAlways ? "always" : "cold",
                v => { _settings.NewYearFrost = v != "off"; _settings.NewYearFrostAlways = v == "always"; }),
            frostHint,
            Toggle(L.T("Снег оседает на острове (встряхните — осыплется)"), () => _settings.NewYearSnow, v => _settings.NewYearSnow = v),
            Toggle(L.T("Шапки Деда Мороза на персонажах"), () => _settings.NewYearHats, v => _settings.NewYearHats = v),
            Toggle(L.T("Салют в полночь 1 января"), () => _settings.NewYearFireworks, v => _settings.NewYearFireworks = v),
            Toggle(L.T("Бубенцы, когда остров открывается (в декабре)"), () => _settings.NewYearBells, v => _settings.NewYearBells = v),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { preview, bells } },
        }) details.Children.Add(row);

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Style = (Style)FindResource("Caption"), Text = SentenceCase(L.T("НОВЫЙ ГОД")), Margin = new Thickness(0, 0, 0, 10) });
        stack.Children.Add(early);
        stack.Children.Add(Choice(L.T("Настроение"), "NewYearMode",
            [("auto", L.T("Само с 1 декабря по 14 января")), ("on", L.T("Всегда")), ("off", L.T("Выключено"))],
            () => _settings.NewYearMode ?? "auto", v => _settings.NewYearMode = v));
        stack.Children.Add(details);
        Refresh();
        return new Border { Style = (Style)FindResource("Tile"), Margin = new Thickness(0, 0, 0, 10), Child = stack };
    }

#if DEBUG
    /// <summary>
    /// Pictures (--run newyearshot &lt;dir&gt; [what], with --cover): over our own picture covering the screen — the
    /// season themes folded and open, the four garlands, the snow (falling, lying, spilling out as the island opens,
    /// falling off as it folds, on a side), the Santa hats. "what": seasons, garlands, snow or all.
    /// </summary>
    private async Task RunNewYearShotsAsync(string dir, string what)
    {
        Settings.ReadOnly = true;
        Island.IsHitTestVisible = false; _settings.ExpandOnHover = false; NoClickOutside = true;
        _settings.YieldToCursor = false; _settings.PlacePerApp = false; _settings.FollowMonitor = false; _settings.LiteGraphics = false;
        System.IO.Directory.CreateDirectory(dir);
        var scr = System.Windows.Forms.Screen.FromHandle(_hwnd).Bounds;
        double k = Dpi;
        var wall = new System.Windows.Media.Imaging.BitmapImage(new Uri(System.IO.Path.Combine(dir, "wall.png")));
        // our picture only round the top middle (the rest of the screen stays usable), and one at the left edge for the side
        Window Backdrop(double x, double y, double wd, double ht) => new()
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
            Left = x, Top = y, Width = wd, Height = ht, Background = new System.Windows.Media.ImageBrush(wall) { Stretch = System.Windows.Media.Stretch.UniformToFill },
        };
        var backdrop = Backdrop((scr.Left + scr.Width / 2.0) / k - 760, scr.Top / k, 1520, 820);
        backdrop.Show();
        await Task.Delay(5000);
        _demoMedia = _demoMedia! with { IsPlaying = true }; UpdateMediaUi();
        void Up() { if (_snowfall != null) Native.KeepTopmost(_snowfall.Handle); Native.KeepTopmost(_hwnd); }
        // only our own windows may be in the picture: anything else in front (a switcher, a notification) and it is skipped
        bool OnlyOurs(System.Drawing.Rectangle r)
        {
            for (int i = 0; i <= 10; i++)
                for (int j = 0; j <= 8; j++)
                {
                    var h = Native.WindowFromPoint(new Native.POINT { X = r.Left + r.Width * i / 10, Y = r.Top + r.Height * j / 8 });
                    if (h == IntPtr.Zero || Native.GetWindowThreadProcessId(h, out uint pid) == 0 || pid != (uint)Environment.ProcessId) return false;
                }
            return true;
        }
        void Shot(string name, System.Drawing.Rectangle r)
        {
            r.Intersect(scr);
            if (!OnlyOurs(r)) { Log.Write($"newyearshot: {name}: another program's window is in the way, no picture"); return; }
            using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size);
            bmp.Save(System.IO.Path.Combine(dir, name + ".png"));
        }
        System.Drawing.Rectangle Around(int padX = 60, int padTop = 50, int padBottom = 90)
        {
            var b = IslandOnScreen();
            return System.Drawing.Rectangle.FromLTRB((int)(b.Left * k) - padX, (int)(b.Top * k) - padTop, (int)(b.Right * k) + padX, (int)(b.Bottom * k) + padBottom);
        }
        async Task Open() { _pinnedOpen = true; TabMusic.IsChecked = true; Expand(); await Task.Delay(1500); }
        async Task Fold(int ms = 1700) { _pinnedOpen = false; SetMode(Mode.Compact); await Task.Delay(ms); }
        async Task Place(string attach, double x, double y)
        {
            _settings.Attach = attach; _settings.Docked = false;
            if (attach == "") { _settings.CenterX = x; _settings.Top = y; } else _settings.AttachAt = [x, y];
            ApplyDock(animate: false); ClampPosition(); Up(); await Task.Delay(1200);
        }
        double midX = (scr.Left + scr.Width / 2.0) / k, top = scr.Top / k + 60;
        await Place("", midX, top);

        if (what is "all" or "seasons")
        {
            foreach (var id in new[] { "spring", "summer", "autumn", "winter" })
            {
                ApplyThemePreset(BuiltInThemes.First(t => t.Id == id)); Up();
                await Task.Delay(2500); Shot($"season-{id}-folded", Around(120, 40, 60));
                await Open(); await Task.Delay(1500); Shot($"season-{id}-open", Around(40, 30, 30));
                await Fold();
            }
        }

        // the New Year theme turns the mood on
        ApplyThemePreset(BuiltInThemes.First(t => t.Id == "newyear"));
        _settings.NewYearMode = "on"; _settings.NewYearSnow = true; _settings.NewYearSnowfall = true; _settings.NewYearHats = true;
        ApplyNewYear(); Up();
        await Task.Delay(1500);

        if (what is "all" or "frost")
        {
            _settings.Garland = ""; ApplyGarland();
            for (int i = 0; i < 2; i++)
            {
                SnowLayer.Freezing = true; SnowLayer.TestFrost(1); await Task.Delay(900);
                Shot($"frost-{i}", Around(60, 40, 50));
                ApplyThemePreset(BuiltInThemes.First(t => t.Id == "midnight")); _settings.NewYearMode = "on"; ApplyNewYear(); Up();
            }
            ShowSnowfall(); await Task.Delay(1500);
            Log.Write($"newyearshot: snowfall right above the desktop: {(_snowfall != null && Native.NextWindow(_snowfall.Handle) == Native.DesktopWindow())}, desktop window '{Native.ClassName(Native.DesktopWindow())}'");
            _settings.Garland = "lights"; ApplyGarland();
        }
        if (what is "all" or "garlands")
            foreach (var g in Views.GarlandView.Kinds)
            {
                _settings.Garland = g; ApplyGarland(); Up();
                await Task.Delay(2200); Shot($"garland-{g}", Around(90, 60, 110));
            }
        _settings.Garland = "lights"; ApplyGarland();

        if (what is "all" or "snow")
        {
            // snow falling over the screen, some lying on the island already
            SnowLayer.TestFill(4.5); Up();
            await Task.Delay(4000);
            Log.Write($"newyearshot: snowfall {_snowfall?.TestState}, on the island {SnowLayer.TestDrift}");
            Shot("snow-screen", new System.Drawing.Rectangle(scr.Left + scr.Width / 2 - 700, scr.Top, 1400, 700));
            Shot("snow-folded", Around(90, 60, 110));
            var before = SnowLayer.TestDrift;
            await Open(); await Task.Delay(300); Shot("snow-opening", Around(30, 40, 30));
            await Task.Delay(1800); Shot("snow-open", Around(30, 40, 30));
            var open = SnowLayer.TestDrift;
            await Fold(160); Shot("snow-folding", Around(220, 60, 200));
            await Task.Delay(1500); Shot("snow-folded-again", Around(220, 60, 200));
            var after = SnowLayer.TestDrift;
            Log.Write($"newyearshot: drift folded {before} -> open {open} (spread over {open.Covered} of {open.Width}) -> folded again {after}");
            // upright on the left side: only its small top catches a handful
            var side = Backdrop(scr.Left / k, scr.Top / k + scr.Height / k * 0.2, 420, scr.Height / k * 0.5);
            side.Show();
            await Place("left", scr.Left / k + 30, scr.Top / k + scr.Height / k * 0.45);
            SnowLayer.TestFill(4.5);
            await Task.Delay(3000);
            var b = IslandOnScreen();
            Shot("snow-side", System.Drawing.Rectangle.FromLTRB(scr.Left, (int)(b.Top * k) - 120, scr.Left + 420, (int)(b.Bottom * k) + 60));
            Log.Write($"newyearshot: on the left side: {SnowLayer.TestDrift}");
            side.Close();
            await Place("", midX, top);
        }
        backdrop.Close();
        CloseSnowfall();
        Application.Current.Shutdown();
    }

    /// <summary>
    /// Test (--run snowfalltest dir, with --cover): the snowfall, usual and light, over our own calm picture against
    /// none: what it costs (Atoll's and DWM's processor and graphics card), that the snow shows and the picture shows
    /// through it (not black), and that clicks pass through it.
    /// </summary>
    private async Task RunSnowfallTestAsync(string dir)
    {
        Settings.ReadOnly = true;
        Island.IsHitTestVisible = false; _settings.ExpandOnHover = false; _settings.LiteGraphics = false;
        _settings.NewYearSnowfall = false; ApplySnow();
        System.IO.Directory.CreateDirectory(dir);
        await Task.Delay(4000);
        var scr = System.Windows.Forms.Screen.FromHandle(_hwnd).Bounds;
        double k = Dpi;
        var backColor = System.Windows.Media.Color.FromRgb(0x2B, 0x4A, 0x6F);
        var backdrop = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
            Left = scr.Left / k + 120, Top = scr.Top / k + 140, Width = 900, Height = 480, Background = new System.Windows.Media.SolidColorBrush(backColor),
        };
        backdrop.Show();
        var monitor = new Rect(scr.Left / k, scr.Top / k, scr.Width / k, scr.Height / k);
        var me = System.Diagnostics.Process.GetCurrentProcess();
        var dwm = System.Diagnostics.Process.GetProcessesByName("dwm").FirstOrDefault();
        double DwmMs() { try { dwm?.Refresh(); return dwm?.TotalProcessorTime.TotalMilliseconds ?? double.NaN; } catch { return double.NaN; } }
        int fails = 0;
        var variants = new (string Name, bool Layered, int Ms, double Density, double Height)[]
        {
            ("none (the island alone)", true, 0, 0, 0), ("snowfall", true, -1, 1, 1), ("light snowfall", true, -1, 0.5, 1),
            ("none again", true, 0, 0, 0), ("snowfall again", true, -1, 1, 1),
        };
        int dwmPid = dwm?.Id ?? 0;
        foreach (var (name, layered, msWanted, density, height) in variants)
        {
            int ms = msWanted;
            if (ms == 0)
            {
                await Task.Delay(2500);
                me.Refresh(); var b0 = me.TotalProcessorTime.TotalMilliseconds; double db0 = DwmMs(); var tb0 = DateTime.UtcNow;
                var bg = Services.SystemStats.GpuOf(Environment.ProcessId, 8000); var bgd = Services.SystemStats.GpuOf(dwmPid, 8000);
                await Task.WhenAll(bg, bgd);
                me.Refresh(); double bw = (DateTime.UtcNow - tb0).TotalMilliseconds;
                Log.Write($"snowfalltest: {name}: Atoll {(me.TotalProcessorTime.TotalMilliseconds - b0) / bw * 100:0.0}% of one core, GPU {bg.Result:0.0}%; DWM {(DwmMs() - db0) / bw * 100:0.0}% of one core, GPU {bgd.Result:0.0}%");
                continue;
            }
            var w = new Views.SnowfallWindow(new Rect(monitor.X, monitor.Y, monitor.Width, monitor.Height * height)) { Density = density };
            w.Show();
            if (msWanted < 0) ms = w.FrameMs;
            Native.KeepTopmost(w.Handle);
            var last = DateTime.UtcNow;
            var tick = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(ms) };
            tick.Tick += (_, _) => { var n = DateTime.UtcNow; w.Step(Math.Min(0.1, (n - last).TotalSeconds)); last = n; };
            tick.Start();
            await Task.Delay(2500);
            me.Refresh(); var c0 = me.TotalProcessorTime.TotalMilliseconds; double d0 = DwmMs(); var t0 = DateTime.UtcNow;
            var g1 = Services.SystemStats.GpuOf(Environment.ProcessId, 8000); var g2 = Services.SystemStats.GpuOf(dwmPid, 8000);
            await Task.WhenAll(g1, g2);
            me.Refresh(); double wall = (DateTime.UtcNow - t0).TotalMilliseconds, cpu = me.TotalProcessorTime.TotalMilliseconds - c0, dw = DwmMs() - d0;
            // the picture: only the backdrop's middle (ours: the backdrop, and the snow that clicks pass through)
            var r = new System.Drawing.Rectangle((int)((scr.Left / k + 140) * k), (int)((scr.Top / k + 160) * k), (int)(860 * k), (int)(440 * k));
            bool ours = true, through = true;
            for (int i = 0; i <= 10; i++)
                for (int j = 0; j <= 8; j++)
                {
                    var h = Native.WindowFromPoint(new Native.POINT { X = r.Left + r.Width * i / 10, Y = r.Top + r.Height * j / 8 });
                    if (h == w.Handle) through = false;
                    if (h == IntPtr.Zero || Native.GetWindowThreadProcessId(h, out uint pid) == 0 || pid != (uint)Environment.ProcessId) ours = false;
                }
            string look = "no picture: another program's window is in the way";
            if (ours)
            {
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size);
                bmp.Save(System.IO.Path.Combine(dir, $"snowfall-{ms}-{density}-{height}.png"));
                long back = 0, snow = 0, other = 0;
                for (int y = 0; y < bmp.Height; y += 2)
                    for (int x = 0; x < bmp.Width; x += 2)
                    {
                        var c = bmp.GetPixel(x, y);
                        int dist = Math.Abs(c.R - backColor.R) + Math.Abs(c.G - backColor.G) + Math.Abs(c.B - backColor.B);
                        if (dist < 12) back++;
                        else if (c.R > backColor.R + 20 && c.G > backColor.G + 20 && c.B > backColor.B + 10) snow++;
                        else other++;
                    }
                long all = back + snow + other;
                look = $"see-through {back * 100.0 / all:0.0}%, snow {snow * 100.0 / all:0.00}%, other {other * 100.0 / all:0.00}%";
                if (back * 100.0 / all < 80 || snow == 0 && height == 1) fails++;
            }
            if (!through) fails++;
            Log.Write($"snowfalltest: {name} ({1000 / ms} frames a second): Atoll {cpu / wall * 100:0.0}% of one core, GPU {g1.Result:0.0}%; DWM {dw / wall * 100:0.0}% of one core, GPU {g2.Result:0.0}%; {look}; clicks pass through: {through}; flakes {w.TestState.Flakes}");
            tick.Stop();
            w.Close();
            await Task.Delay(1500);
        }
        backdrop.Close();
        Log.Write($"snowfalltest: {(fails == 0 ? "all ok" : fails + " FAILED")}");
        Application.Current.Shutdown();
    }

    /// <summary>Test (--run snowbench, with --cover): what the snow costs — the whole process's CPU, without snow, with the island's own snow, with the snowfall over the screen.</summary>
    private async Task RunSnowBenchAsync()
    {
        Settings.ReadOnly = true;
        Island.IsHitTestVisible = false; _settings.ExpandOnHover = false; _settings.LiteGraphics = false;
        await Task.Delay(5000);
        var me = System.Diagnostics.Process.GetCurrentProcess();
        async Task Phase(string name)
        {
            await Task.Delay(2500);
            ResetCosts(); me.Refresh(); var c0 = me.TotalProcessorTime; var t0 = DateTime.Now;
            await Task.Delay(10000);
            me.Refresh();
            double wall = (DateTime.Now - t0).TotalMilliseconds, cpu = (me.TotalProcessorTime - c0).TotalMilliseconds;
            Log.Write($"snowbench: {name}: CPU {cpu / wall * 100 / Environment.ProcessorCount:0.00}% of the PC ({cpu / wall * 100:0.0}% of one core), snowfall {_snowfall?.TestState}");
            Log.Write($"snowbench: {name}: " + TopCosts(_costs, (long)(wall / 1000 * System.Diagnostics.Stopwatch.Frequency), cpu / wall * 100 / Environment.ProcessorCount).Replace(Environment.NewLine, " | "));
        }
        _settings.NewYearMode = "off"; ApplyNewYear();
        await Phase("no New Year");
        _settings.NewYearMode = "on"; _settings.NewYearSnow = true; _settings.NewYearSnowfall = false; _settings.Garland = "lights"; ApplyNewYear();
        await Phase("garland and the island's own snow");
        _settings.NewYearSnowfall = true; ApplyNewYear();
        await Phase("garland and snowfall over the screen");
        CloseSnowfall();
        Application.Current.Shutdown();
    }
#endif

#if DEBUG
    /// <summary>
    /// Test (--run memprobe, with --cover): what each part of Atoll holds in memory. Parts are switched on one by
    /// one, each time after a full garbage collection, and the private memory is logged with the change.
    /// </summary>
    private async Task RunMemProbeAsync()
    {
        Settings.ReadOnly = true;
        Island.IsHitTestVisible = false; _settings.ExpandOnHover = false; _settings.LiteGraphics = false;
        await Task.Delay(6000);
        var me = System.Diagnostics.Process.GetCurrentProcess();
        long last = 0;
        async Task Step(string what)
        {
            await Task.Delay(2500);
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            await Task.Delay(1500);
            me.Refresh();
            long p = me.PrivateMemorySize64 / 1048576;
            Log.Write($"memprobe: {what}: private {p} MB ({(last == 0 ? "" : (p - last).ToString("+0;-0"))}), working set {me.WorkingSet64 / 1048576} MB, managed {GC.GetTotalMemory(false) / 1048576} MB, windows {Application.Current.Windows.Count}, render tier {System.Windows.Media.RenderCapability.Tier >> 16}");
            last = p;
        }
        await Step("started (demo, no glass, no widgets)");
        ApplyThemePreset(BuiltInThemes.First(t => t.Id == "clear")); _settings.CaptureHidden = false; ApplyCaptureExclusion(); ApplyGlass();
        await Step("theme See-through (no pictures)");
        ApplyThemePreset(BuiltInThemes.First(t => t.Id == "liquid")); ApplyGlass();
        await Step("theme Liquid glass (magnifier pictures)");
        foreach (var id in new[] { "music", "weather", "month" }) AddWidget(id, pop: false);
        await Step($"3 desktop widgets (wallpaper: {string.Join(", ", _wallpaper.Monitors.Select(m => $"{m.Blurred.PixelWidth}x{m.Blurred.PixelHeight} + {m.Clear.PixelWidth}x{m.Clear.PixelHeight}, {m.Pixels.Length / 1048576} MB of pixels"))})");
        _pinnedOpen = true; TabMusic.IsChecked = true; Expand(); await Task.Delay(1500);
        foreach (var t in new[] { TabHome, TabWeather, TabTimer, TabClip, TabNotes, TabCalendar, TabSystem, TabWidgets, TabSettings }) { t.IsChecked = true; await Task.Delay(700); }
        _pinnedOpen = false; SetMode(Mode.Compact);
        await Step("opened, every tab but Chat looked at once");
        _settings.NewYearMode = "on"; _settings.Garland = "lights"; _settings.NewYearSnow = true; _settings.NewYearSnowfall = true; ApplyNewYear();
        await Step("New Year: garland, snow on the island, snowfall over the screen");
        await Task.Delay(60000);
        await Step("one minute later, everything still on");
        foreach (var id in _widgets.Keys.ToList()) RemoveWidget(id, undo: false);
        await Step("desktop widgets removed again");
        CloseSnowfall(); _settings.NewYearMode = "off"; ApplyNewYear();
        await Step("New Year off again");
        Application.Current.Shutdown();
    }
#endif
}
