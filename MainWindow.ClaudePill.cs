using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Claude Code (and Codex) at work as its own little island to the right of the main one, the way a Discord call is: the main
/// island keeps its music, time or timer, and the work sits beside it — orange while a session works, yellow when one
/// waits for you, with how long and how many. A click brings the session's window forward.
/// </summary>
public partial class MainWindow
{
    private Border? _claudePill, _claudeBadge;
    private TextBlock? _claudeText;
    private bool _claudeShown;
    private SessionInfo? _claudeTarget;

    /// <summary>Every 250 ms (from UpdateLive): show, update or hide the Claude island.</summary>
    private void UpdateClaudePill()
    {
        var list = _settings.ClaudeSidePill ? ClaudeSessions.Snapshot() : [];
        var busy = list.Where(s => s.State != SessionState.Done).ToList();
        bool want = busy.Count > 0 && !_hidden && !_fullscreenHidden && !_recording.IsRecording && IsLoaded && _mode != Mode.Claude;
        if (!want)
        {
            if (_claudeShown) FadeClaudePill(false);
            return;
        }
        EnsureClaudePill();
        // the one that waits for you comes first: that is the one a click opens
        var waiting = busy.Where(s => s.State == SessionState.Waiting).ToList();
        _claudeTarget = waiting.Count > 0 ? waiting[0] : busy.OrderBy(s => s.Since).First();
        bool wait = waiting.Count > 0;
        var color = wait ? Color.FromRgb(0xFF, 0xD6, 0x0A) : ((SolidColorBrush)FindResource("ClaudeOrange")).Color;
        _claudeBadge!.Background = new SolidColorBrush(color);
        var since = (wait ? waiting : busy).Min(s => s.Since);
        _claudeText!.Text = (wait ? L.T("ждёт вас") : L.T("работает")) + " · " + SpanText(DateTime.Now - since) + (busy.Count > 1 ? $" ×{busy.Count}" : "");
        _claudePill!.ToolTip = (_claudeTarget.Project.Length > 0 ? _claudeTarget.Project + " · " : "") + L.T("нажмите, чтобы открыть окно сессии");

        if (!PlaceBeside(_claudePill, CallTaken)) { if (_claudeShown) FadeClaudePill(false); return; }
        if (!_claudeShown) FadeClaudePill(true);
    }

    private void EnsureClaudePill()
    {
        if (_claudePill != null) return;
        if (_sideLayer == null) { _sideLayer = new Canvas(); Root.Children.Add(_sideLayer); }
        var icon = new TextBlock { Text = "✳", FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _claudeBadge = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Child = icon, Margin = new Thickness(0, 0, 7, 0) };
        _claudeText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        _claudeText.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_claudeBadge); row.Children.Add(_claudeText);
        _claudePill = new Border
        {
            CornerRadius = new CornerRadius(20), Padding = new Thickness(5, 3, 10, 3), Child = row, Opacity = 0, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0.6, 0.6), Visibility = Visibility.Collapsed,
        };
        _claudePill.SetResourceReference(Border.BackgroundProperty, "IslandBg");
        _claudePill.SetResourceReference(Border.BorderBrushProperty, "GlassRim");
        _claudePill.MouseLeftButtonUp += (_, e) => { if (!e.Handled && _claudeTarget != null) OpenSessionWindow(_claudeTarget); };
        _sideLayer.Children.Add(_claudePill);
    }

    private void FadeClaudePill(bool show)
    {
        if (_claudePill == null) return;
        _claudeShown = show;
        if (show) _claudePill.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 200 : 160));
        if (!show) fade.Completed += (_, _) => { if (!_claudeShown) _claudePill.Visibility = Visibility.Collapsed; };
        _claudePill.BeginAnimation(OpacityProperty, fade);
        var pop = new DoubleAnimation(show ? 1 : 0.7, TimeSpan.FromMilliseconds(show ? 380 : 160))
        { EasingFunction = show ? new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } : null };
        ((ScaleTransform)_claudePill.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ((ScaleTransform)_claudePill.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }
}
