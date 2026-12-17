using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Home: the network tile (Tailscale, ZeroTier and its networks, the router, watched hosts) and the notice when one is lost or back.</summary>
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
            NetStatus.RouterLabel = L.T("Роутер");
            if (!IsSecond || NetStatus.Latest != null) NetStatus.Start(() => _settings.NetHosts, () => _settings.NetRouter);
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

    private void NetRouter_Click(object sender, RoutedEventArgs e)
    {
        _settings.NetRouter = NetRouterSwitch.IsChecked == true;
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
        if (snap.Router != null) HomeNetChips.Children.Add(NetChip(snap.Router, snap.Router.Address));
        if (snap.ZeroTier != null)
        {
            var tip = snap.ZeroTierNets.Count == 0 ? null : string.Join("\n", snap.ZeroTierNets.Select(n =>
                (n.Up == true ? "● " : "○ ") + n.Label + (n.Address.Length > 0 ? "  " + n.Address : "") + (n.Detail.Length > 0 ? "  · " + n.Detail : "")));
            HomeNetChips.Children.Add(NetChip(snap.ZeroTier, tip));
        }
        foreach (var h in snap.Hosts)
        {
            var numbers = NetNumbers(h.Label);
            HomeNetChips.Children.Add(NetChip(h, h.Address.Length > 0 ? (numbers == null ? h.Address : h.Address + "\n" + numbers) : numbers));
        }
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
        if (item.Label == "Tailscale" && NetStatus.Latest?.Peers.Count > 0 || item.Label == "ZeroTier" && NetStatus.Latest?.ZeroTierNets.Any(n => n.Address.Length > 0) == true
            || item.Address.Length > 0 || NetHistory.Summary(item.Label, NetWindow) != null)
        {
            chip.Cursor = System.Windows.Input.Cursors.Hand;
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { ShowNetMenu(chip, item); }
                catch (Exception ex) { Log.Write("net menu: " + item.Label + ": " + ex.GetType().Name + ": " + ex.Message); }
            };
        }
        return chip;
    }

    private static NetSnapshot? NetLatest => NetStatus.Latest;

    // ------------------------------------------------------------------ what a click on a chip offers

    /// <summary>Only what is a host name or an address goes into a command: letters, digits and . : - _.</summary>
    internal static bool SafeHost(string s) => s.Length is > 0 and <= 253 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' or '_');

    private void ShowNetMenu(FrameworkElement chip, NetItem item)
    {
        var menu = new ContextMenu { PlacementTarget = chip, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (NetGraphItem(item.Label) is { } own) { menu.Items.Add(own); menu.Items.Add(new Separator()); }
        if (item.Label == "Tailscale" && NetLatest is { } snap)
        {
            foreach (var p in snap.Peers.OrderByDescending(p => p.Online).ThenBy(p => p.Name))
            {
                var sub = new MenuItem { Header = (p.Online ? "● " : "○ ") + p.Name + (p.Os.Length > 0 ? "  ·  " + p.Os : "") };
                if (NetGraphItem(p.Name) is { } g) { sub.Items.Add(g); sub.Items.Add(new Separator()); }   // a watched device has a graph
                AddNetActions(sub.Items, p.Ip.Length > 0 ? p.Ip : p.Name, p.Os);
                menu.Items.Add(sub);
            }
        }
        else if (item.Label == "ZeroTier" && NetLatest is { } zs)
        {
            foreach (var n in zs.ZeroTierNets.Where(n => n.Address.Length > 0))
            {
                var mi = new MenuItem { Header = L.F("Копировать мой адрес в {0}", n.Label) + "  ·  " + n.Address };
                var addr = n.Address;
                mi.Click += (_, _) => { try { Clipboard.SetText(addr); ShowToast("\uE8C8", L.T("Скопировано"), addr); } catch { } };
                menu.Items.Add(mi);
            }
        }
        else AddNetActions(menu.Items, item.Address, item.Os);
        if (menu.Items.Count == 0) return;
        menu.IsOpen = true;
    }

    private void AddNetActions(ItemCollection items, string host, string os)
    {
        if (!SafeHost(host)) return;
        bool windows = os.Equals("windows", StringComparison.OrdinalIgnoreCase);
        bool unix = os is "linux" or "macOS" or "freebsd" or "openbsd" or "android" or "iOS" or "router";
        void Add(string header, Action run)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => { try { run(); } catch (Exception ex) { Log.Write("net menu: " + ex.GetType().Name + ": " + ex.Message); } };
            items.Add(mi);
        }
        if (!windows) Add(L.T("Открыть SSH"), () => Process.Start(new ProcessStartInfo("cmd.exe", $"/k ssh {host}") { UseShellExecute = true }));
        if (windows || !unix) Add(L.T("Удалённый рабочий стол (RDP)"), () => Process.Start(new ProcessStartInfo("mstsc.exe", $"/v:{host}") { UseShellExecute = true }));
        Add(L.T("Открыть в браузере"), () => SafeShell.OpenUrl("http://" + host));
        Add(L.T("Пинговать"), () => Process.Start(new ProcessStartInfo("cmd.exe", $"/k ping -t {host}") { UseShellExecute = true }));
        Add(L.T("Копировать адрес"), () => { Clipboard.SetText(host); ShowToast("", L.T("Скопировано"), host); });
    }
}
