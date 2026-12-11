using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Home: the git repositories the owner listed: branch, what is not sent, what is not committed.</summary>
public partial class MainWindow
{
    private void InitGit()
    {
        Action changed = () => Dispatcher.BeginInvoke(RenderGit);
        GitStatus.Changed += changed;
        Closed += (_, _) => GitStatus.Changed -= changed;
        ApplyGitSetting();
    }

    private void ApplyGitSetting()
    {
        if (_settings.HomeGit && _settings.GitRepos.Count > 0) GitStatus.Start(() => _settings.GitRepos);
        else if (!IsSecond) GitStatus.Stop();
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
            }
            Grid.SetColumn(state, 1);
            grid.Children.Add(name); grid.Children.Add(state);
            grid.ToolTip = r.Path;
            HomeGitRows.Children.Add(grid);
        }
        HomeGit.Visibility = Visibility.Visible;
        if (wasHidden && _mode == Mode.Expanded) RefitIsland();
    }
}
