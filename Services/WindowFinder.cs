using System.Runtime.InteropServices;
using System.Text;

namespace DynamicIsland.Services;

/// <summary>Finds the window an agent session works in, by the project's name in its title: the terminal or the app it runs in.</summary>
public static class WindowFinder
{
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);

    /// <summary>Programs a session runs in (the first words of their process names), best match first.</summary>
    private static readonly string[] Hosts = ["WindowsTerminal", "claude", "Code", "pwsh", "powershell", "cmd", "mintty", "alacritty", "wezterm", "kitty", "ConEmu"];

    /// <summary>The window whose title holds <paramref name="project"/> (not Atoll's own); 0 when there is none.</summary>
    public static IntPtr Find(string project)
    {
        if (project.Length < 2) return IntPtr.Zero;
        var found = new List<(IntPtr H, int Rank)>();
        EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256);
            Native.GetWindowText(h, sb, sb.Capacity);
            if (sb.Length == 0 || !sb.ToString().Contains(project, StringComparison.OrdinalIgnoreCase)) return true;
            if (Native.GetWindowThreadProcessId(h, out uint pid) == 0 || pid == Environment.ProcessId) return true;
            int rank = 50;
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                int i = Array.FindIndex(Hosts, x => p.ProcessName.StartsWith(x, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) rank = i;
            }
            catch { /* gone meanwhile */ }
            found.Add((h, rank));
            return true;
        }, IntPtr.Zero);
        return found.OrderBy(f => f.Rank).Select(f => f.H).FirstOrDefault();
    }

    /// <summary>Brings the window forward (out of the taskbar if it was minimised).</summary>
    public static void Show(IntPtr h)
    {
        if (Native.IsIconic(h)) ShowWindow(h, 9);   // SW_RESTORE
        Native.SetForegroundWindow(h);
    }
}
