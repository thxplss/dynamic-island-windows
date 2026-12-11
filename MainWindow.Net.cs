using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Home: the network tile (Tailscale, ZeroTier, watched hosts) and the notice when one is lost or back.</summary>
public partial class MainWindow
{
    private static readonly Brush NetGreen = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));
    private static readonly Brush NetRed = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));
    private static readonly Brush NetGrey = Frozen(Color.FromRgb(0x8E, 0x8E, 0x93));

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private void InitNet()
    {
        NetStatus.Changed += OnNetStatus;
        Closed += (_, _) => NetStatus.Changed -= OnNetStatus;
        ApplyNetSetting();
        if (NetStatus.Latest is { } now) RenderNet(now);
    }

    /// <summary>The tile and the polling follow the switch; the hosts come from the settings each time round.</summary>
    private void ApplyNetSetting()
    {
        if (_settings.HomeNet)
        {
            if (!IsSecond || NetStatus.Latest != null) NetStatus.Start(() => _settings.NetHosts);
            if (NetStatus.Latest is { } s) RenderNet(s);
        }
        else
        {
            if (!IsSecond) NetStatus.Stop();
            HomeNet.Visibility = Visibility.Collapsed;
        }
    }

    private void NetHostsBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var lines = NetHostsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (lines.SequenceEqual(_settings.NetHosts)) return;
        _settings.NetHosts = lines;
        _settings.Save();
        if (_settings.HomeNet) NetStatus.Poke();
    }

    private void NetAlerts_Click(object sender, RoutedEventArgs e)
    {
        _settings.NetAlerts = NetAlertsSwitch.IsChecked == true;
        _settings.Save();
    }

    private void OnNetStatus(NetSnapshot snap, List<NetAlert> alerts) => Dispatcher.BeginInvoke(() =>
    {
        if (_shutDown) return;
        RenderNet(snap);
        if (!_settings.NetAlerts || FocusMode.IsOn) return;
        foreach (var a in alerts)
            ShowToast(a.Up ? "" : "", a.Name, a.Up ? L.T("Связь вернулась") : L.T("Связь пропала"), null,
                a.Up ? NetGreen : NetRed, ms: a.Up ? 3500 : 6000, keep: true);
    });

    private void RenderNet(NetSnapshot snap)
    {
        if (!_settings.HomeNet || !snap.Any) { HomeNet.Visibility = Visibility.Collapsed; return; }
        HomeNetChips.Children.Clear();
        if (snap.Tailscale != null)
        {
            var tip = snap.Peers.Count == 0 ? null : string.Join("\n", snap.Peers.OrderByDescending(p => p.Online).ThenBy(p => p.Name).Select(p => (p.Online ? "● " : "○ ") + p.Name));
            HomeNetChips.Children.Add(NetChip(snap.Tailscale, tip));
        }
        if (snap.ZeroTier != null) HomeNetChips.Children.Add(NetChip(snap.ZeroTier, null));
        foreach (var h in snap.Hosts) HomeNetChips.Children.Add(NetChip(h, null));
        HomeNet.Visibility = Visibility.Visible;
        if (_mode == Mode.Expanded) RefitIsland();
    }

    private FrameworkElement NetChip(NetItem item, string? tip)
    {
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0),
            Background = item.Up == true ? NetGreen : item.Up == false ? NetRed : NetGrey };
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        text.Inlines.Add(new System.Windows.Documents.Run(item.Label));
        if (item.Detail.Length > 0)
        {
            var d = new System.Windows.Documents.Run("  " + item.Detail) { FontSize = 11 };
            d.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Fg2");
            text.Inlines.Add(d);
        }
        text.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(text);
        var chip = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 2, 6, 2), Child = row, ToolTip = tip };
        chip.SetResourceReference(Border.BackgroundProperty, "ChipBg");
        return chip;
    }
}
