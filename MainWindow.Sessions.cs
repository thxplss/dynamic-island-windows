using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Home: which Claude Code / Codex sessions are working, waiting for you or done.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _sessionsTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private void InitSessions()
    {
        Action changed = () => Dispatcher.BeginInvoke(RenderSessions);
        ClaudeSessions.Changed += changed;
        _sessionsTimer.Tick += (_, _) => RenderSessions();
        Closed += (_, _) => { ClaudeSessions.Changed -= changed; _sessionsTimer.Stop(); };
        RenderSessions();
    }

    private static string SpanText(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static string AgoText(TimeSpan t) =>
        t.TotalMinutes < 1 ? L.T("только что") : t.TotalHours < 1 ? L.F("{0} мин назад", (int)t.TotalMinutes) : L.F("{0} ч назад", (int)t.TotalHours);

    /// <summary>A click on a session: its terminal (or app) comes forward, found by the project's name in the window title.</summary>
    private void OpenSessionWindow(SessionInfo s)
    {
        var h = WindowFinder.Find(s.Project);
        if (h == IntPtr.Zero)
        {
            ShowToast("", L.T("Окно не найдено"), L.F("В заголовках окон нет «{0}»", s.Project));
            return;
        }
        WindowFinder.Show(h);
    }

    private void RenderSessions()
    {
        if (_shutDown) return;
        var list = _settings.HomeClaude ? ClaudeSessions.Snapshot() : [];
        if (list.Count == 0)
        {
            HomeSessions.Visibility = Visibility.Collapsed;
            _sessionsTimer.Stop();
            return;
        }
        bool wasHidden = HomeSessions.Visibility != Visibility.Visible;
        HomeSessionRows.Children.Clear();
        var now = DateTime.Now;
        foreach (var s in list.Take(5))
        {
            var (color, word, time) = s.State switch
            {
                SessionState.Working => ((Brush)FindResource("ClaudeOrange"), L.T("работает"), SpanText(now - s.Since)),
                SessionState.Waiting => ((Brush)new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)), L.T("ждёт вас"), SpanText(now - s.Since)),
                _ => ((Brush)NetGreen, L.T("готово"), AgoText(now - s.Since)),
            };
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var name = new TextBlock { Text = (s.Agent == "Codex" ? "◎ " : "✳ ") + (s.Project.Length > 0 ? s.Project : s.Agent), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            var state = new TextBlock { Text = word + " · " + time, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            state.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = L.T("Нажмите, чтобы открыть окно сессии") };
            var session = s;
            grid.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenSessionWindow(session); };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(name, 1); Grid.SetColumn(state, 2);
            grid.Children.Add(dot); grid.Children.Add(name); grid.Children.Add(state);
            HomeSessionRows.Children.Add(grid);
        }
        HomeSessions.Visibility = Visibility.Visible;
        if (!_sessionsTimer.IsEnabled) _sessionsTimer.Start();
        if (wasHidden && _mode == Mode.Expanded) RefitIsland();
    }
}
