using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Services;

namespace DynamicIsland.Views;

/// <summary>
/// A plain serial monitor for the boards the owner flashes: pick a COM port and a speed, read what the board prints,
/// send a line back. When the board is unplugged (a reflash, a reset into DFU) the window waits and opens the same
/// port again once it comes back. One window per port.
/// </summary>
public sealed class SerialLog : Window
{
    private static readonly Dictionary<string, SerialLog> Open = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly int[] Speeds = [9600, 57600, 115200, 230400, 420000, 921600];
    private const int MaxChars = 400_000;

    private readonly ComboBox _ports = new() { MinWidth = 90, Margin = new Thickness(0, 0, 6, 0) };
    private readonly ComboBox _speed = new() { MinWidth = 90, Margin = new Thickness(0, 0, 6, 0) };
    private readonly CheckBox _dtr = new() { Content = "DTR/RTS", IsChecked = true, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _time = new() { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _connect = new() { MinWidth = 96, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _pause = new() { Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, BorderThickness = new Thickness(0),
        Background = Brushes.Transparent, Padding = new Thickness(8),
    };
    private readonly TextBox _input = new() { Margin = new Thickness(0, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _ending = new() { MinWidth = 70, Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 6, 10, 8), TextTrimming = TextTrimming.CharacterEllipsis };

    private readonly StringBuilder _incoming = new();
    private readonly LineSplitter _splitter = new();
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private SerialPort? _port;
    private string _portName = "";
    private bool _want;      // the user wants it open: reopen when the board comes back
    private bool _paused;
    private readonly Action<UsbEvent> _onUsb;

    /// <summary>Shows the log for this port (or with no port picked yet), bringing an open one to the front.</summary>
    public static void Show(string? port)
    {
        if (!string.IsNullOrEmpty(port) && Open.TryGetValue(port, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var w = new SerialLog(port);
        w.Show();
        if (!string.IsNullOrEmpty(port)) w.Connect();
    }

    private SerialLog(string? port)
    {
        Width = 720; Height = 460; MinWidth = 520; MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "IslandBg");
        SetResourceReference(ForegroundProperty, "Fg");
        _log.SetResourceReference(ForegroundProperty, "Fg");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        TryStyle(_ports, "SoftCombo"); TryStyle(_speed, "SoftCombo"); TryStyle(_ending, "SoftCombo");
        TryStyle(_input, "SoftBox");
        foreach (var b in new[] { _connect, _pause }) TryStyle(b, "GhostPill");
        foreach (var c in new[] { _dtr, _time }) c.SetResourceReference(ForegroundProperty, "Fg2");

        _time.Content = L.T("Время");
        _dtr.ToolTip = L.T("Большинству плат с USB нужен DTR, чтобы они начали писать в порт. Выключите, если плата перезагружается при подключении.");
        foreach (var s in Speeds) _speed.Items.Add(s);
        _speed.SelectedItem = 115200;
        _speed.SelectionChanged += (_, _) => { if (_port is { IsOpen: true } p && _speed.SelectedItem is int baud) try { p.BaudRate = baud; } catch { } };
        _ending.Items.Add(new ComboBoxItem { Content = "LF", Tag = "\n" });
        _ending.Items.Add(new ComboBoxItem { Content = "CR LF", Tag = "\r\n" });
        _ending.Items.Add(new ComboBoxItem { Content = L.T("Без"), Tag = "" });
        _ending.SelectedIndex = 0;
        FillPorts(port);
        _ports.DropDownOpened += (_, _) => FillPorts(_ports.SelectedItem as string);

        _connect.Click += (_, _) => { if (_port is { IsOpen: true } || _want) Disconnect(); else Connect(); };
        _pause.Click += (_, _) => { _paused = !_paused; UpdateButtons(); if (!_paused) Append(""); };
        var clear = Btn(L.T("Очистить"), () => _log.Clear());
        var copy = Btn(L.T("Копировать"), () => { try { Clipboard.SetText(_log.Text); } catch { } });
        var save = Btn(L.T("Сохранить…"), Save);
        var send = Btn(L.T("Отправить"), Send);
        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Send(); e.Handled = true; } };

        var top = new WrapPanel { Margin = new Thickness(10, 10, 10, 6) };
        foreach (var el in new UIElement[] { _ports, _speed, _dtr, _connect, _pause, _time, clear, copy, save }) top.Children.Add(el);
        var bottom = new DockPanel { Margin = new Thickness(10, 6, 10, 0), LastChildFill = true };
        DockPanel.SetDock(send, Dock.Right); DockPanel.SetDock(_ending, Dock.Right);
        bottom.Children.Add(send); bottom.Children.Add(_ending); bottom.Children.Add(_input);
        var logHost = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(10, 0, 10, 0), Child = _log };
        logHost.SetResourceReference(Border.BackgroundProperty, "ChipBg");

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(_status, Dock.Bottom); DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top); root.Children.Add(_status); root.Children.Add(bottom); root.Children.Add(logHost);
        Content = root;

        _flush.Tick += (_, _) => Flush();
        _flush.Start();
        _onUsb = OnUsb;
        UsbWatch.Changed += _onUsb;
        Closed += (_, _) =>
        {
            UsbWatch.Changed -= _onUsb;
            _flush.Stop();
            _want = false;
            ClosePort();
            if (_portName.Length > 0 && Open.TryGetValue(_portName, out var me) && me == this) Open.Remove(_portName);
        };
        UpdateButtons();
        SetStatus(L.T("Пока лог подключён, порт занят: конфигуратор и прошивальщик его не увидят."));
    }

    private static void TryStyle(FrameworkElement e, string key)
    {
        if (Application.Current?.TryFindResource(key) is Style s && s.TargetType.IsInstanceOfType(e)) e.Style = s;
    }

    private static Button Btn(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) };
        TryStyle(b, "GhostPill");
        b.Click += (_, _) => click();
        return b;
    }

    private void FillPorts(string? pick)
    {
        string[] names;
        try { names = SerialPort.GetPortNames(); } catch { names = []; }
        var list = names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(PortNumber).ToList();
        if (!string.IsNullOrEmpty(pick) && !list.Contains(pick, StringComparer.OrdinalIgnoreCase)) list.Add(pick);
        _ports.Items.Clear();
        foreach (var n in list) _ports.Items.Add(n);
        _ports.SelectedItem = list.FirstOrDefault(n => string.Equals(n, pick, StringComparison.OrdinalIgnoreCase)) ?? list.LastOrDefault();
    }

    /// <summary>"COM12" → 12, so COM10 comes after COM9.</summary>
    internal static int PortNumber(string name) =>
        name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(3), out var n) ? n : int.MaxValue;

    private void Connect()
    {
        if (_ports.SelectedItem is not string name || name.Length == 0) { SetStatus(L.T("Нет COM-портов. Подключите плату.")); return; }
        if (!string.Equals(name, _portName, StringComparison.OrdinalIgnoreCase))
        {
            if (Open.TryGetValue(name, out var other) && other != this) { other.Activate(); return; }
            if (_portName.Length > 0) Open.Remove(_portName);
            _portName = name;
            Open[name] = this;
        }
        _want = true;
        TryOpen();
    }

    private void TryOpen()
    {
        ClosePort();
        int baud = _speed.SelectedItem is int b ? b : 115200;
        try
        {
            var p = new SerialPort(_portName, baud) { Encoding = Encoding.UTF8, ReadTimeout = 500, WriteTimeout = 1000 };
            p.DtrEnable = p.RtsEnable = _dtr.IsChecked == true;
            p.DataReceived += OnData;
            p.ErrorReceived += (_, _) => { };
            p.Open();
            _port = p;
            Title = L.F("Лог {0}", _portName);
            SetStatus(L.F("{0} открыт, {1} бод", _portName, baud));
        }
        catch (UnauthorizedAccessException) { SetStatus(L.F("{0} занят другой программой", _portName)); _want = false; }
        catch (Exception ex) { SetStatus(L.F("Не открылся {0}: {1}", _portName, ex.Message)); _want = false; }
        UpdateButtons();
    }

    private void Disconnect()
    {
        _want = false;
        ClosePort();
        SetStatus(L.F("{0} закрыт", _portName));
        UpdateButtons();
    }

    private void ClosePort()
    {
        var p = _port;
        _port = null;
        if (p == null) return;
        p.DataReceived -= OnData;
        // Close can hang on a port whose board is already gone: do it off the UI thread
        _ = Task.Run(() => { try { p.Close(); } catch { } try { p.Dispose(); } catch { } });
    }

    private void OnData(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            if (sender is not SerialPort p || !p.IsOpen) return;
            var text = p.ReadExisting();
            lock (_incoming) _incoming.Append(text);
        }
        catch { }
    }

    private void Flush()
    {
        string chunk;
        lock (_incoming)
        {
            if (_incoming.Length == 0) return;
            chunk = _incoming.ToString();
            _incoming.Clear();
        }
        var lines = _splitter.Push(chunk, _time.IsChecked == true ? DateTime.Now : null);
        if (lines.Length > 0) Append(lines);
    }

    private readonly StringBuilder _held = new();

    private void Append(string text)
    {
        if (_paused) { _held.Append(text); return; }
        if (_held.Length > 0) { text = _held + text; _held.Clear(); }
        if (text.Length == 0) return;
        _log.AppendText(text);
        if (_log.Text.Length > MaxChars)
        {
            int cut = _log.Text.IndexOf('\n', _log.Text.Length - MaxChars * 3 / 4);
            _log.Text = cut < 0 ? "" : _log.Text[(cut + 1)..];
        }
        _log.ScrollToEnd();
    }

    private void Send()
    {
        if (_port is not { IsOpen: true } p) { SetStatus(L.T("Сначала подключитесь к порту")); return; }
        var ending = (_ending.SelectedItem as ComboBoxItem)?.Tag as string ?? "\n";
        try
        {
            p.Write(_input.Text + ending);
            Append(_splitter.EndLine() + "> " + _input.Text + "\n");
            _input.Clear();
        }
        catch (Exception ex) { SetStatus(L.F("Не отправилось: {0}", ex.Message)); }
    }

    private void Save()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{(_portName.Length > 0 ? _portName : "serial")}-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            Filter = "Log (*.log)|*.log|Text (*.txt)|*.txt",
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, _log.Text, Encoding.UTF8); SetStatus(L.F("Сохранено: {0}", Path.GetFileName(dlg.FileName))); }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    /// <summary>The board went away (reflash, reset into DFU) or came back: close, then open the same port again.</summary>
    private void OnUsb(UsbEvent e)
    {
        if (_portName.Length == 0 || !string.Equals(e.Port, _portName, StringComparison.OrdinalIgnoreCase)) return;
        Dispatcher.BeginInvoke(async () =>
        {
            if (!e.Arrived)
            {
                if (_port == null) return;
                ClosePort();
                Append(_splitter.EndLine());
                SetStatus(L.F("Плата отключилась. {0} откроется снова, когда она вернётся.", _portName));
                UpdateButtons();
            }
            else if (_want && _port == null)
            {
                await Task.Delay(700);
                if (_want && _port == null) { Append("── " + L.T("плата снова на связи") + " ──\n"); TryOpen(); }
            }
        });
    }

    private void UpdateButtons()
    {
        bool on = _port is { IsOpen: true } || _want;
        _connect.Content = on ? L.T("Отключить") : L.T("Подключить");
        _pause.Content = _paused ? L.T("Продолжить") : L.T("Пауза");
        _ports.IsEnabled = !on;
        _dtr.IsEnabled = !on;
    }

    private void SetStatus(string text) => _status.Text = text;
}

/// <summary>Turns what comes off the wire into text to show as it comes: CR LF and a lone CR end a line, other control
/// bytes show as a dot, and with a time each line starts with the moment its first character came.</summary>
internal sealed class LineSplitter
{
    private bool _afterCr, _midLine;

    public string Push(string chunk, DateTime? stamp)
    {
        var sb = new StringBuilder();
        foreach (var ch in chunk)
        {
            if (ch == '\n' && _afterCr) { _afterCr = false; continue; }
            _afterCr = ch == '\r';
            if (ch is '\r' or '\n') { sb.Append('\n'); _midLine = false; continue; }
            if (!_midLine && stamp is { } t) sb.Append(t.ToString("HH:mm:ss.fff")).Append("  ");
            _midLine = true;
            sb.Append(ch == '\t' || !char.IsControl(ch) ? ch : '·');
        }
        return sb.ToString();
    }

    /// <summary>A break before a note of ours, if the board left a line unfinished (and start afresh).</summary>
    public string EndLine()
    {
        var s = _midLine ? "\n" : "";
        _midLine = _afterCr = false;
        return s;
    }
}
