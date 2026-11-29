using DynamicIsland.Services;
using DynamicIsland.Views;

namespace DynamicIsland;

/// <summary>
/// "While you were away": nothing can be drawn on the Windows lock screen, so the island catches up instead.
/// When the PC is unlocked it sums up the notifications that came while it was locked (messages, calls,
/// finished downloads…); a click opens Home, where they wait on the stack. Settings › Behavior.
/// </summary>
public partial class MainWindow
{
    private DateTime? _lockedAt;

    private void InitWhileAway()
    {
        Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) => Dispatcher.BeginInvoke(async () =>
        {
            if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock)
                _lockedAt = DateTime.Now;
            else if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock && _lockedAt is { } since)
            {
                _lockedAt = null;
                await Task.Delay(900);   // the desktop is still coming back
                ShowWhileAway(since);
            }
        });
    }

    private void ShowWhileAway(DateTime since)
    {
        if (!_settings.WhileAwaySummary) return;
        var missed = WhileAway(HomeMissed.Items, since);
        Log.Write($"while away: {missed.Count} notification(s) since {since:HH:mm}");
        if (missed.Count == 0) return;
        var first = missed[0];
        string text = missed.Count == 1
            ? (string.IsNullOrWhiteSpace(first.Body) ? first.Title : first.Title + ": " + first.Body)
            : L.F("Уведомлений: {0}", missed.Count) + " · " + string.Join(", ", missed.Select(i => i.Title).Distinct().Take(3));
        ShowToast(missed.Count == 1 ? first.Glyph : "", L.T("Пока вас не было"), text,
            () => OpenTab(TabHome), missed.Count == 1 ? first.Badge : null, ms: 6000);
    }

    /// <summary>The notifications that came after <paramref name="since"/>, newest first.</summary>
    internal static List<NotificationStack.Item> WhileAway(IEnumerable<NotificationStack.Item> items, DateTime since) =>
        items.Where(i => i.At >= since).OrderByDescending(i => i.At).ToList();
}
