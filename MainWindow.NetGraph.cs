using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>The "Station" part of the network tile: the last hour of a watched thing as a small graph, its numbers and its outages (see <see cref="NetHistory"/>).</summary>
public partial class MainWindow
{
    private static readonly TimeSpan NetWindow = TimeSpan.FromHours(1);

    private static string Ms(int ms) => ms < 0 ? "—" : L.F("{0} мс", ms);

    private static string Span(TimeSpan t) =>
        t.TotalMinutes < 1 ? L.F("{0} с", Math.Max(1, (int)t.TotalSeconds))
        : t.TotalHours < 1 ? L.F("{0} мин", (int)t.TotalMinutes)
        : L.F("{0} ч {1} мин", (int)t.TotalHours, t.Minutes);

    /// <summary>One line of numbers for a tooltip, or null when nothing has been looked at yet.</summary>
    private static string? NetNumbers(string label)
    {
        var s = NetHistory.Summary(label, NetWindow);
        if (s == null) return null;
        if (s.AvgMs < 0) return L.F("за час: потери {0:0}%", s.LossPercent);
        return L.F("за час: {0} · среднее {1} · потери {2:0}%", Ms(s.LastMs), Ms(s.AvgMs), s.LossPercent);
    }

    // the menus of the island are dark whatever the theme (App.xaml: MenuItem, Popup background #F2202028), so the graph uses fixed light colours
    private static readonly Brush MenuFg = Frozen(Colors.White);
    private static readonly Brush MenuFg2 = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly ControlTemplate PlainItem = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='MenuItem'><ContentPresenter ContentSource='Header'/></ControlTemplate>");
    private static readonly Brush MenuPlate = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

    /// <summary>A menu entry that is the graph itself: a title, the numbers, the line, and the last outages. Null when nothing is known yet.</summary>
    private MenuItem? NetGraphItem(string label)
    {
        var sum = NetHistory.Summary(label, NetWindow);
        if (sum == null) return null;

        var panel = new StackPanel { Width = 300, Margin = new Thickness(0, 2, 0, 2) };
        var head = new DockPanel();
        var status = new TextBlock { Text = sum.Up ? L.T("на связи") : L.T("нет связи"), FontSize = 11.5, Foreground = sum.Up ? NetGreen : NetRed };
        DockPanel.SetDock(status, Dock.Right);
        head.Children.Add(status);
        var title = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, FontSize = 13 };
        title.Foreground = MenuFg;
        head.Children.Add(title);
        panel.Children.Add(head);

        var numbers = new TextBlock { Text = NetNumbers(label) ?? "", FontSize = 11.5, Margin = new Thickness(0, 3, 0, 6), TextWrapping = TextWrapping.Wrap };
        numbers.Foreground = MenuFg2;
        panel.Children.Add(numbers);

        // the graph shows what has been looked at: a few minutes at first, up to the hour
        var window = TimeSpan.FromMinutes(Math.Clamp(Math.Ceiling(NetHistory.Span(label).TotalMinutes * 1.05), 10, 60));
        panel.Children.Add(NetGraphCanvas(label, window, 300, 56));
        var cap = new TextBlock { Text = window.TotalMinutes >= 59 ? L.T("последний час") : L.F("последние {0}", Span(window)), FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) };
        cap.Foreground = MenuFg2;
        panel.Children.Add(cap);

        var outages = NetHistory.Outages(label, 3);
        if (outages.Count > 0)
        {
            var j = new TextBlock { Text = L.T("Сбои"), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) };
            j.Foreground = MenuFg;
            panel.Children.Add(j);
            foreach (var o in outages)
            {
                var when = o.From.Date == DateTime.Today ? o.From.ToString("HH:mm") : o.From.ToString("d MMM HH:mm");
                var line = new TextBlock { FontSize = 11.5, Text = o.To is { } to ? L.F("{0} · пропала на {1}", when, Span(to - o.From)) : L.F("{0} · связи ещё нет", when) };
                line.Foreground = MenuFg2;
                panel.Children.Add(line);
            }
        }
        // a menu wraps anything that is not a MenuItem in one, and the island's MenuItem is 34 px high with a highlight: this one gets a template of its own
        panel.Margin = new Thickness(12, 8, 12, 8);
        return new MenuItem { Header = panel, Template = PlainItem, StaysOpenOnClick = true, Focusable = false, Cursor = System.Windows.Input.Cursors.Arrow };
    }

    private static FrameworkElement NetGraphCanvas(string label, TimeSpan window, double w, double h)
    {
        const int points = 60;
        var g = NetHistory.Graph(label, window, points);
        var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
        double dx = w / points;
        int top = Math.Max(20, g.Where(p => p.Up && p.Ms >= 0).Select(p => p.Ms).DefaultIfEmpty(20).Max());
        double Y(int ms) => h - 3 - (h - 8) * Math.Min(ms, top) / top;

        // a part that was down is a red band over the whole height; the line is broken there and where nothing was looked at
        PointCollection run = [];
        void Flush()
        {
            if (run.Count >= 2) canvas.Children.Add(new Polyline { Points = run, Stroke = NetGreen, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round });
            else if (run.Count == 1) canvas.Children.Add(new Ellipse { Width = 3, Height = 3, Fill = NetGreen, Margin = new Thickness(run[0].X - 1.5, run[0].Y - 1.5, 0, 0) });
            run = [];
        }
        for (int i = 0; i < g.Count; i++)
        {
            var p = g[i];
            double x = i * dx + dx / 2;
            if (p.Ms < NetHistory.NoMs) { Flush(); continue; }                       // nothing was looked at then
            if (!p.Up)
            {
                Flush();
                canvas.Children.Add(new Rectangle { Width = Math.Max(2, dx - 0.5), Height = h, Fill = NetRed, Opacity = 0.35, Margin = new Thickness(i * dx, 0, 0, 0) });
                continue;
            }
            if (p.Ms >= 0) run.Add(new Point(x, Y(p.Ms)));
            else Flush();                                                            // up, but no time known
        }
        Flush();
        var frame = new Border { Child = canvas, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), ClipToBounds = true };
        frame.Background = MenuPlate;
        return frame;
    }
}
