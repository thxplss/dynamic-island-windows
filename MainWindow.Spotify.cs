using System.Windows;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Settings: Spotify's own volume slider through Spotify's Web API (sign in once, with the user's own Spotify app).</summary>
public partial class MainWindow
{
    private void InitSpotify()
    {
        Action changed = () => Dispatcher.BeginInvoke(RenderSpotify);
        SpotifyApi.Changed += changed;
        Closed += (_, _) => SpotifyApi.Changed -= changed;
        if (!IsSecond) SpotifyApi.Start();
        RenderSpotify();
    }

    private void RenderSpotify()
    {
        if (_shutDown) return;
        bool connected = SpotifyApi.Connected;
        if (SpotifyClientIdBox.Text != _settings.SpotifyClientId && !SpotifyClientIdBox.IsKeyboardFocusWithin) SpotifyClientIdBox.Text = _settings.SpotifyClientId;
        SpotifyConnectButton.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        SpotifyDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        SpotifyStatus.Text = SpotifyApi.Status.Length > 0 ? SpotifyApi.Status : connected ? L.T("Подключено") : L.T("Не подключено: ползунок меняет громкость Spotify в микшере Windows");
    }

    private void SpotifyClientIdBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var id = SpotifyClientIdBox.Text.Trim().Trim('"');
        if (id == _settings.SpotifyClientId) return;
        _settings.SpotifyClientId = id;
        _settings.Save();
        SpotifyApi.Disconnect();   // another app: another sign-in
        RenderSpotify();
    }

    private async void SpotifyConnect_Click(object sender, RoutedEventArgs e)
    {
        SpotifyClientIdBox_LostFocus(sender, e);
        SpotifyConnectButton.IsEnabled = false;
        try { await SpotifyApi.ConnectAsync(); }
        finally { SpotifyConnectButton.IsEnabled = true; RenderSpotify(); }
    }

    private void SpotifyDisconnect_Click(object sender, RoutedEventArgs e)
    {
        SpotifyApi.Disconnect();
        RenderSpotify();
    }

    private void SpotifyCopyRedirect_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(SpotifyApi.RedirectUri); ShowToast("", L.T("Скопировано"), SpotifyApi.RedirectUri); }
        catch (Exception ex) { Log.Write("spotify: clipboard: " + ex.Message); }
    }

    private void SpotifyDashboard_Click(object sender, RoutedEventArgs e) => SafeShell.OpenUrl("https://developer.spotify.com/dashboard");
}
