using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Home: the git repositories the owner listed: branch, what is not sent, what is not committed, and from GitHub
/// the newest run of the branch and its open pull request.</summary>
public partial class MainWindow
{
    private void InitGit()
    {
        Action changed = () => Dispatcher.BeginInvoke(RenderGit);
        GitStatus.Changed += changed;
        GitHubChecks.Changed += changed;
        Action<RunFinished> finished = f => Dispatcher.BeginInvoke(() => OnRunFinished(f));
        // the notice comes once, on the first island
        if (!IsSecond) GitHubChecks.Finished += finished;
        Closed += (_, _) => { GitStatus.Changed -= changed; GitHubChecks.Changed -= changed; GitHubChecks.Finished -= finished; };
        ApplyGitSetting();
    }

    private void GitHubChecks_Click(object sender, RoutedEventArgs e)
    {
        _settings.GitHubChecks = GitHubChecksSwitch.IsChecked == true;
        _settings.Save();
        ApplyGitSetting();
    }

    private void OnRunFinished(RunFinished f)
    {
        if (_shutDown || !_settings.HomeGit || !_settings.GitHubChecks) return;
        bool ok = f.Ci == "ok";
        ShowToast("", ok ? L.T("Сборка прошла") : L.T("Сборка упала"), $"{f.Repo} · {f.Branch}",
            f.Url.Length > 0 ? () => SafeShell.OpenUrl(f.Url) : null, ok ? NetGreen : NetRed, ms: ok ? 3500 : 6000, keep: !ok);
    }

    private void ApplyGitSetting()
    {
        if (_settings.HomeGit && _settings.GitRepos.Count > 0) GitStatus.Start(() => _settings.GitRepos);
        else if (!IsSecond) GitStatus.Stop();
        if (_settings.HomeGit && _settings.GitRepos.Count > 0 && _settings.GitHubChecks) GitHubChecks.Start();
        else if (!IsSecond) GitHubChecks.Stop();
        RenderGit();
    }

    private void GitReposBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var lines = GitReposBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (lines.SequenceEqual(_settings.GitRepos)) return;
        _settings.GitRepos = lines;
        _settings.Save();
        ApplyGitSetting();
    }

    private void RenderGit()
    {
        if (_shutDown) return;
        var list = _settings.HomeGit ? GitStatus.Latest : [];
        if (list.Count == 0) { HomeGit.Visibility = Visibility.Collapsed; return; }
        bool wasHidden = HomeGit.Visibility != Visibility.Visible;
        HomeGitRows.Children.Clear();
        foreach (var r in list)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.Inlines.Add(new System.Windows.Documents.Run(r.Name));
            if (r.Ok && r.Branch.Length > 0)
            {
                var b = new System.Windows.Documents.Run("  " + r.Branch) { FontSize = 11 };
                b.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Fg2");
                name.Inlines.Add(b);
            }
            name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            var state = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            void Add(string text, Brush brush)
            {
                var tb = new TextBlock { Text = text, FontSize = 11.5, Foreground = brush, Margin = new Thickness(10, 0, 0, 0) };
                state.Children.Add(tb);
            }
            if (!r.Ok) Add(L.T("нет репозитория"), NetGrey);
            else
            {
                if (r.Ahead > 0) Add("↑" + r.Ahead, (Brush)FindResource("ClaudeOrange"));
                if (r.Behind > 0) Add("↓" + r.Behind, (Brush)FindResource("AccentBlue"));
                if (r.Dirty > 0) Add("● " + r.Dirty, new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)));
                if (r.Ahead == 0 && r.Behind == 0 && r.Dirty == 0) Add("✓", NetGreen);
                if (_settings.GitHubChecks) AddGitHub(state, r);
            }
            Grid.SetColumn(state, 1);
            grid.Children.Add(name); grid.Children.Add(state);
            grid.ToolTip = r.Path;
            HomeGitRows.Children.Add(grid);
        }
        HomeGit.Visibility = Visibility.Visible;
        if (wasHidden && _mode == Mode.Expanded) RefitIsland();
    }

    /// <summary>The run's mark (a click opens it) and "PR #n" (a click opens the pull request).</summary>
    private void AddGitHub(StackPanel state, RepoInfo r)
    {
        var slug = GitHubChecks.Slug(r.Remote);
        if (slug.Length == 0 || !GitHubChecks.Latest.TryGetValue(GitHubChecks.Key(slug, r.Branch), out var c)) return;
        TextBlock Link(string text, Brush brush, string url, string tip)
        {
            var tb = new TextBlock { Text = text, FontSize = 11.5, Foreground = brush, Margin = new Thickness(10, 0, 0, 0), ToolTip = tip };
            if (url.Length > 0)
            {
                tb.Cursor = System.Windows.Input.Cursors.Hand;
                tb.MouseLeftButtonUp += (_, e) => { e.Handled = true; SafeShell.OpenUrl(url); };
            }
            state.Children.Add(tb);
            return tb;
        }
        var name = c.RunName.Length > 0 ? c.RunName : "GitHub Actions";
        switch (c.Ci)
        {
            case "ok": Link("CI ✓", NetGreen, c.RunUrl, L.F("{0}: прошла", name)); break;
            case "failed": Link("CI ✗", NetRed, c.RunUrl, L.F("{0}: упала", name)); break;
            case "cancelled": Link("CI –", NetGrey, c.RunUrl, L.F("{0}: отменена", name)); break;
            case "running": Link("CI …", new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)), c.RunUrl, L.F("{0}: идёт", name)); break;
        }
        if (c.PrNumber > 0)
            Link("PR #" + c.PrNumber, (Brush)FindResource("AccentBlue"), c.PrUrl, c.PrDraft ? L.T("Черновик pull request") : L.T("Открытый pull request"));
    }
}
