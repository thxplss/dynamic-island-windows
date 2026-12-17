using System.Windows;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>A notice when a USB device is plugged in or taken out; a click opens the program that goes with it, or the log of its COM port.</summary>
public partial class MainWindow
{
    private void InitUsb()
    {
        Action<UsbEvent> onUsb = e => Dispatcher.BeginInvoke(() => ShowUsb(e));
        UsbWatch.Changed += onUsb;
        Closed += (_, _) => UsbWatch.Changed -= onUsb;
    }

    private void ShowUsb(UsbEvent e)
    {
        if (_shutDown || !_settings.UsbAlerts || FocusMode.IsOn) return;
        Action? open = null;
        string? programName = null;
        if (e.Arrived)
            foreach (var word in e.Programs)
                if (_apps.Search(word, 1).FirstOrDefault() is { } app) { open = () => AppIndex.Launch(app.Path); programName = app.Name; break; }
        string? hint = programName != null ? L.F("нажмите, чтобы открыть {0}", programName) : null;
        // a serial board with no program of its own here: the click opens its log
        if (e.Arrived && open == null && e.Port.Length > 0)
        {
            var port = e.Port;
            open = () => Views.SerialLog.Show(port);
            hint = L.T("нажмите, чтобы открыть лог порта");
        }
        string text = (e.Arrived ? L.T("Подключено") : L.T("Отключено")) + (e.Port.Length > 0 ? " · " + e.Port : "") + " · " + e.VidPid + (hint != null ? " · " + hint : "");
        ShowToast("\uE88E", e.Name, text, open, e.Arrived ? NetGreen : NetGrey, ms: open != null ? 8000 : 4000, keep: e.Arrived);
    }

    private void SerialLog_Click(object sender, RoutedEventArgs e) => Views.SerialLog.Show(null);

    private void ClipProtect_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClipProtect = ClipProtectSwitch.IsChecked == true;
        _settings.Save();
        if (!_settings.ClipProtect) return;
        // what is in the history already is looked at again
        for (int i = 0; i < _clips.Count; i++)
            if (_clips[i].Text != null && !_clips[i].Secret && SecretText.LooksSecret(_clips[i].Text)) _clips[i] = _clips[i] with { Secret = true };
        if (_mode == Mode.Expanded && TabClip.IsChecked == true && ClipSegHistory.IsChecked == true) RenderClipboard();
    }

    private void UsbAlerts_Click(object sender, RoutedEventArgs e)
    {
        _settings.UsbAlerts = UsbAlertsSwitch.IsChecked == true;
        _settings.Save();
    }
}
