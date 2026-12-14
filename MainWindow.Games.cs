using System.Runtime.InteropServices;
using System.Windows;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Telling a game in front from a video, and folding the open island away when you click somewhere else.
/// </summary>
public partial class MainWindow
{
    private uint _gamePid;
    private string _gamePidName = "";

    /// <summary>Is the full-screen window in front a game (not a browser, Explorer or the island itself)?</summary>
    private bool IsGameWindow(IntPtr fg)
    {
        if (fg == IntPtr.Zero || Native.GetWindowThreadProcessId(fg, out uint pid) == 0) return true;
        if (pid != _gamePid)
        {
            _gamePid = pid;
            try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); _gamePidName = p.ProcessName; }
            catch (Exception e) { _gamePidName = ""; Log.Write($"game: no name for pid {pid}: {e.Message}"); }
        }
        return GameDetect.CountsAsGame(_gamePidName);
    }

    /// <summary>
    /// A game fills the screen in front, whatever the settings. Anything the island takes from the screen or redraws
    /// goes through the same composition as the game's frames: no pictures for the glass, no waves, no equaliser.
    /// </summary>
    private bool _gameFront;

    private void SetGameFront(bool on)
    {
        if (on == _gameFront) return;
        _gameFront = on;
        Log.Write("game in front: " + (on ? "glass and music effects rest" : "back to normal"));
        CaptureFrost();
        SetEqualizer(!on && _lastMedia?.IsPlaying == true);
        if (!on && _lastMedia?.IsPlaying == true) StartRendering();
    }

    // ------------------------------------------------------------------ click outside to close

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.POINT p);

    private bool _mouseWasDown;
    /// <summary>Test runs that hold the island open while you keep using the mouse (--run glassbench).</summary>
    private static bool NoClickOutside;

    /// <summary>~30 times a second: a click anywhere outside the open island folds it back.</summary>
    private void CheckClickOutside(Native.POINT cursor)
    {
        bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
        bool pressed = down && !_mouseWasDown;
        _mouseWasDown = down;
        if (!pressed || NoClickOutside || _mode != Mode.Expanded || _dragging || _fakeCursor != null || !IsLoaded || _atelier || _userPinned) return;   // the Atelier keeps it open till "Done", a pin till unpinned

        Point tl, br;
        try
        {
            tl = Island.PointToScreen(new Point(0, 0));
            br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
        }
        catch { return; }
        if (cursor.X >= tl.X && cursor.X <= br.X && cursor.Y >= tl.Y && cursor.Y <= br.Y) return;

        // our own pop-ups (menus, dialogs, the screenshot editor) don't count as "elsewhere"
        var under = WindowFromPoint(cursor);
        if (under != IntPtr.Zero && Native.GetWindowThreadProcessId(under, out var pid) != 0 && pid == Environment.ProcessId) return;

        if (AppSearchPanel.Visibility == Visibility.Visible) _ = ToggleAppSearch(false);
        _pinnedOpen = false;
        SetMode(Mode.Compact);
    }
}
