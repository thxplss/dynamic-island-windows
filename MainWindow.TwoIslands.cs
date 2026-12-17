using System.Windows;
using System.Windows.Threading;
using DynamicIsland.Services;
using Forms = System.Windows.Forms;

namespace DynamicIsland;

/// <summary>
/// One island on every monitor (Settings → Behaviour → "An island on each monitor"). The second is a real window of
/// its own with its own place and its own swiping away; what exists once per PC (the tray, shortcuts, the servers
/// for Claude Code, phones and browsers, desktop widgets, updates) stays with the first. Look and behaviour are
/// common: what is changed in one island is looked at again by the other.
/// </summary>
public partial class MainWindow
{
    /// <summary>The top centre of the screen this island belongs to, in DIPs: the primary one, or for the second island another one.</summary>
    private (double Cx, double Top) DefaultPlace()
    {
        if (!IsSecond) return (SystemParameters.PrimaryScreenWidth / 2, 0);
        double k = Dpi;
        var first = Application.Current.MainWindow as MainWindow;
        var screens = Forms.Screen.AllScreens;
        // the screen the first island is on is not ours
        Forms.Screen? busy = null;
        if (first != null)
        {
            var c = first.IslandCenter();
            busy = Forms.Screen.FromPoint(new System.Drawing.Point((int)(c.X * k), (int)(c.Y * k)));
        }
        var mine = screens.FirstOrDefault(s => busy == null ? !s.Primary : s.DeviceName != busy.DeviceName) ?? screens[0];
        return ((mine.Bounds.Left + mine.Bounds.Width / 2.0) / k, mine.Bounds.Top / k);
    }

    private string _sharedLook = "";
    private readonly DispatcherTimer _relook = new() { Interval = TimeSpan.FromMilliseconds(350) };

    /// <summary>What both islands share, as one string: if it changes, the island that was not touched looks again.</summary>
    private string SharedLookKey()
    {
        var node = System.Text.Json.JsonSerializer.SerializeToNode(_settings) as System.Text.Json.Nodes.JsonObject;
        if (node == null) return "";
        foreach (var k in new[] { "Second", "CenterX", "Top", "Hidden", "Attach", "AttachAt", "AppPlaces", "TabHabits", "LikedTracks", "LikedFrom",
                                  "StickyNote", "Shelf", "Reminders", "Alarms", "WidgetTodos", "WaterDay", "WaterCount", "PomodoroDone", "PomodoroCountedOn",
                                  "ClaudeLastEvent", "CodexLastEvent", "RestoreToasts", "WidgetLayouts", "SeenVersion" })
            node.Remove(k);
        return node.ToJsonString();
    }

    private void InitFirstIsland() { WatchSharedSettings(); InitSync(); InitNet(); InitSessions(); InitUsb(); InitGit(); InitSpotify(); InitMouse(); InitClaudeLimits(); }

    private void InitSecondIsland() { WatchSharedSettings(); InitNet(); InitSessions(); InitUsb(); InitGit(); InitSpotify(); InitMouse(); InitClaudeLimits(); }

    private void WatchSharedSettings()
    {
        _sharedLook = SharedLookKey();
        _relook.Tick += (_, _) => { _relook.Stop(); Safely("look again", LookAgain); };
        _settings.Saved += OnSettingsSaved;
        Closed += (_, _) => _settings.Saved -= OnSettingsSaved;
    }

    private void OnSettingsSaved()
    {
        if (_shutDown || (!IsSecond && !_settings.DualMonitor)) return;
        // the island in use made the change itself; the other one has to catch up
        if (IsActive || _mode == Mode.Expanded || Island.IsMouseOver) return;
        var now = SharedLookKey();
        if (now == _sharedLook) return;
        _sharedLook = now;
        _relook.Stop(); _relook.Start();
    }

    private void LookAgain()
    {
        ApplyThemeLocal();
        Character.Kind = _settings.Character;
        ApplyGlass();
        UpdateShape(false);
        ApplyPhoto();
        ApplyScene();
        ApplyLook();
        ApplyIslandScale();
        ApplyTabLayout();
        ApplyTabIconsMode();
        RefitIsland();
        Log.Write("two islands: " + (IsSecond ? "the second" : "the first") + " looked at the shared settings again");
    }
}
