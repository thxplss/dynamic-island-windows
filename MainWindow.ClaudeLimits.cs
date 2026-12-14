using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Claude's plan limits (5 hours, the week) in the pill, a notice when the 5-hour window is nearly used up, and the
/// switch that makes Atoll Claude Code's status line (see <see cref="ClaudeUsage"/>).</summary>
public partial class MainWindow
{
    private const double NearLimit = 90, HighLimit = ClaudeUsage.High;
    private DateTime? _limitToldFor;

    private void InitClaudeLimits()
    {
        Action<ClaudeLimits> changed = l => Dispatcher.BeginInvoke(() => OnClaudeLimits(l));
        ClaudeUsage.Changed += changed;
        Closed += (_, _) => ClaudeUsage.Changed -= changed;
    }

    private void OnClaudeLimits(ClaudeLimits l)
    {
        if (_shutDown) return;
        UpdatePillRight();
        // once per 5-hour window, on the first island: the window that is nearly used up
        if (IsSecond || l.FiveHour is not { } h || h < NearLimit || _limitToldFor == l.FiveHourResets) return;
        _limitToldFor = l.FiveHourResets;
        ShowToast("✳", L.F("Лимит Claude: {0}%", Math.Round(h)),
            l.FiveHourResets is { } at ? L.F("Начнётся заново в {0}", at.ToString("t")) : null, null, NetRed, ms: 6000, keep: true);
    }

    private static string LimitTip(ClaudeLimits l)
    {
        var lines = new List<string>();
        if (l.FiveHour is { } h) lines.Add(L.F("5 часов: {0}%", Math.Round(h)) + (l.FiveHourResets is { } a ? ", " + L.F("заново в {0}", a.ToString("t")) : ""));
        if (l.Week is { } w) lines.Add(L.F("Неделя: {0}%", Math.Round(w)) + (l.WeekResets is { } b ? ", " + L.F("заново {0}", b.ToString("ddd t")) : ""));
        return "Claude\n" + string.Join("\n", lines);
    }

    private void FillPillLimit(System.Windows.Controls.TextBlock text, (string Window, double Percent) pick, ClaudeLimits l)
    {
        text.Inlines.Clear();
        var w = new Run((pick.Window == "5h" ? L.T("5ч") : L.T("нед")) + " ") { FontSize = 11 };
        w.SetResourceReference(TextElement.ForegroundProperty, "Fg2");
        text.Inlines.Add(w);
        text.Inlines.Add(new Run(Math.Round(pick.Percent) + "%"));
        text.Foreground = pick.Percent >= NearLimit ? NetRed
            : pick.Percent >= HighLimit ? new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3C))
            : (Brush)FindResource("ClaudeOrange");
        text.ToolTip = LimitTip(l.AsOf(DateTime.Now));
    }

    // ------------------------------------------------------------------ Settings: the status line

    private void RefreshClaudeLimitsUi()
    {
        if (!ClaudeUsage.CanInstall)
        {
            ClaudeLimitsButton.Visibility = Visibility.Collapsed;
            ClaudeLimitsStatus.Text = L.T("Лимиты плана может показывать только установленная версия Atoll (не из Microsoft Store).");
            return;
        }
        bool on = ClaudeUsage.IsInstalled;
        ClaudeLimitsButton.Visibility = Visibility.Visible;
        ClaudeLimitsButton.Content = on ? L.T("Отключить") : L.T("Подключить");
        ClaudeLimitsStatus.Text = on
            ? ClaudeUsage.Latest is { } l ? LimitTip(l.AsOf(DateTime.Now)).Replace("Claude\n", "").Replace("\n", " · ")
                : L.T("Подключено. Лимиты придут после первого ответа Claude в сессии (только с подпиской Claude, не с ключом API).")
            : L.T("Лимиты плана (5 часов и неделя) в пилюле. Atoll станет строкой состояния Claude Code в ~/.claude/settings.json и будет запускать вашу прежнюю строку, так что в терминале всё останется как было.");
    }

    private void ClaudeLimits_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ClaudeUsage.IsInstalled) ClaudeUsage.Uninstall();
            else ClaudeUsage.Install();
        }
        catch (Exception ex)
        {
            ClaudeLimitsStatus.Text = L.T("Не получилось: ") + ex.Message;
            return;
        }
        RefreshClaudeLimitsUi();
        Remeasure();
    }
}
