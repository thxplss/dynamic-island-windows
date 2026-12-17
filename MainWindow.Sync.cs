using System.Windows;
using System.Windows.Controls;
using DynamicIsland.Services;
using DynamicIsland.Services.Sync;

namespace DynamicIsland;

/// <summary>Settings → Island → "Sync": the pairing with the other PC and what the other PC changed here (see <see cref="SyncService"/>).</summary>
public partial class MainWindow
{
    private void InitSync()
    {
        SyncService.StatusChanged += OnSyncStatus;
        SyncService.SectionsApplied += OnSyncApplied;
        Closed += (_, _) =>
        {
            SyncService.StatusChanged -= OnSyncStatus;
            SyncService.SectionsApplied -= OnSyncApplied;
            SyncService.Stop();
        };
        SyncService.Start(Dispatcher);
    }

    private void OnSyncStatus() => Dispatcher.BeginInvoke(RefreshSyncUi);

    private void OnSyncApplied(IReadOnlyList<string> sections) => Dispatcher.BeginInvoke(() =>
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.AfterSync(sections);
        var names = sections.Select(s => s switch
        {
            "look" => L.T("вид"), "notes" => L.T("заметки"), "alarms" => L.T("будильники"), _ => L.T("запомненное"),
        });
        ShowToast("", L.T("Обновлено с другого ПК"), string.Join(", ", names), null, null, ms: 2600);
    });

    /// <summary>What the other PC replaced, shown here without a restart.</summary>
    private void AfterSync(IReadOnlyList<string> sections)
    {
        if (sections.Contains("look")) LookAgain();
        if (sections.Contains("notes")) RenderNotes();
        if (sections.Contains("alarms") || sections.Contains("kept") || sections.Contains("look")) BuildHome();
        RefreshSettingsPage();
    }

    private void RefreshSyncUi()
    {
        if (SyncSwitch == null) return;
        SyncSwitch.IsChecked = SyncService.Enabled;
        SyncSwitch.IsEnabled = SyncService.HasCode;
        if (!SyncPeerBox.IsKeyboardFocused) SyncPeerBox.Text = SyncService.Peer;
        SyncNowButton.Visibility = SyncService.HasCode ? Visibility.Visible : Visibility.Collapsed;
        SyncForgetButton.Visibility = SyncService.HasCode ? Visibility.Visible : Visibility.Collapsed;
        SyncStatus.Text = SyncStatusText();
    }

    private static string SyncStatusText() => SyncService.StatusKey switch
    {
        SyncService.Fine => L.F("Синхронизировано · {0}", SyncService.LastOk.ToString("HH:mm:ss")),
        SyncService.Waiting => L.T("Запускается…"),
        SyncService.NoTailscale => L.T("Tailscale не запущен на этом ПК"),
        SyncService.NoPeer => L.T("Укажите второй ПК"),
        SyncService.PeerOffline => L.F("{0} не в сети или Atoll там не запущен", SyncService.StatusArg),
        SyncService.WrongCode => L.T("Второй ПК не принимает код: создайте новый и введите его там заново"),
        SyncService.Failed => L.F("Ошибка: {0}", SyncService.StatusArg),
        _ => SyncService.HasCode ? L.T("Выключена") : L.T("Не настроена: создайте код здесь и введите его на втором ПК"),
    };

    private void SyncSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (SyncPeerBox.Text.Trim() != SyncService.Peer) SyncService.SetPeer(SyncPeerBox.Text);
        SyncService.SetEnabled(SyncSwitch.IsChecked == true);
        RefreshSyncUi();
    }

    private void SyncPeerBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (SyncPeerBox.Text.Trim() != SyncService.Peer) SyncService.SetPeer(SyncPeerBox.Text);
        RefreshSyncUi();
    }

    private void SyncCreate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SyncPeerBox.Text)) { SyncStatus.Text = L.T("Сначала укажите второй ПК (имя в Tailscale или адрес)"); SyncPeerBox.Focus(); return; }
        var code = SyncService.CreateCode(SyncPeerBox.Text);
        SyncCodeBox.Text = code;
        SyncCodeBox.IsReadOnly = true;
        SyncCodePanel.Visibility = Visibility.Visible;
        SyncCodeCopy.Visibility = Visibility.Visible;
        SyncCodeJoin.Visibility = Visibility.Collapsed;
        SyncCodeHint.Text = L.T("Введите этот код на втором ПК (Настройки → Остров → Синхронизация → «Ввести код»). Данные этого ПК станут главными при первой синхронизации.");
        RefreshSyncUi();
    }

    private void SyncEnter_Click(object sender, RoutedEventArgs e)
    {
        SyncCodeBox.Text = "";
        SyncCodeBox.IsReadOnly = false;
        SyncCodePanel.Visibility = Visibility.Visible;
        SyncCodeCopy.Visibility = Visibility.Collapsed;
        SyncCodeJoin.Visibility = Visibility.Visible;
        SyncCodeHint.Text = L.T("Вставьте код, созданный на втором ПК. Всё, что отличается здесь, будет заменено данными того ПК (копия останется в папке sync-backups).");
        SyncCodeBox.Focus();
    }

    private void SyncJoin_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SyncPeerBox.Text)) { SyncStatus.Text = L.T("Сначала укажите второй ПК (имя в Tailscale или адрес)"); SyncPeerBox.Focus(); return; }
        if (!SyncAuth.TryKeyFromCode(SyncCodeBox.Text, out _)) { SyncStatus.Text = L.T("Это не похоже на код синхронизации"); return; }
        var ask = MessageBox.Show(
            L.T("Всё, что отличается на этом ПК (вид, заметки, будильники), будет заменено данными второго ПК. Копия останется в папке sync-backups. Продолжить?"),
            "Atoll", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;
        SyncService.Join(SyncCodeBox.Text, SyncPeerBox.Text);
        SyncCodeBox.Text = "";
        SyncCodePanel.Visibility = Visibility.Collapsed;
        RefreshSyncUi();
    }

    private void SyncCodeCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(SyncCodeBox.Text); ShowToast("", L.T("Код скопирован"), L.T("Вставьте его на втором ПК"), null, null, ms: 2000); }
        catch { ShowToast("", L.T("Буфер обмена занят"), null); }
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (SyncPeerBox.Text.Trim() != SyncService.Peer) SyncService.SetPeer(SyncPeerBox.Text);   // the box may still hold what was just typed
        SyncStatus.Text = L.T("Синхронизируется…");
        await SyncService.SyncNowAsync();
        RefreshSyncUi();
    }

    private void SyncForget_Click(object sender, RoutedEventArgs e)
    {
        var ask = MessageBox.Show(L.T("Забыть пару? Код удалится, данные на обоих ПК останутся как есть."), "Atoll", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;
        SyncService.Forget();
        SyncCodePanel.Visibility = Visibility.Collapsed;
        SyncCodeBox.Text = "";
        RefreshSyncUi();
    }
}
