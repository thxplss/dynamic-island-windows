using System.Diagnostics;
using System.IO;
using System.Windows;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// The island's volume slider moves the player's own slider: YouTube's in the browser (Atoll's browser extension),
/// Spotify's (a Spicetify extension). Without them it stays the Windows mixer, as before. See <see cref="MediaLink"/>.
/// </summary>
public partial class MainWindow
{
    private static string ExtensionDir => Path.Combine(AppContext.BaseDirectory, "browser-extension");

    private void InitMediaLink()
    {
        MediaLink.Start();
        MediaLink.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            RefreshPlayerLinkStatus();
            // the page's own slider moved: show it, unless it is the island's own drag coming back
            var link = MediaLink.For(_lastMedia?.AppId ?? "");
            if (_mode == Mode.Expanded && TabMusic.IsChecked == true && !VolumeSlider.IsMouseCaptureWithin && link is { JustSet: false })
                RefreshVolume();
        });
    }

    private void RefreshPlayerLinkStatus()
    {
        if (PlayerVolumeStatus == null) return;
        var clients = MediaLink.Clients;
        PlayerVolumeStatus.Text = clients.Count > 0
            ? L.F("Подключено: {0}", string.Join(", ", clients.Select(c => AppTitle(c.App)).Distinct()))
            : L.T("Расширение не подключено: пока громкость меняется в микшере Windows (звук тише, а ползунок YouTube стоит на месте).");
    }

    private static string AppTitle(string app) => app switch
    {
        "chrome" => "Chrome",
        "msedge" => "Edge",
        "brave" => "Brave",
        "opera" => "Opera",
        "vivaldi" => "Vivaldi",
        "browser" => L.T("Яндекс Браузер"),
        "spotify" => "Spotify",
        _ => app,
    };

    private void BrowserExtension_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(ExtensionDir)) { ShowToast("", L.T("Папка расширения не найдена"), ExtensionDir, ms: 4000); return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ExtensionDir}\"") { UseShellExecute = true });
            Clipboard.SetText(ExtensionDir);
            ShowToast("", L.T("Расширение для браузера"),
                L.T("Путь скопирован. В браузере: chrome://extensions → «Режим разработчика» → «Загрузить распакованное» → вставьте путь"), ms: 9000);
        }
        catch (Exception ex) { Log.Write("browser extension: " + ex.Message); }
    }
}
