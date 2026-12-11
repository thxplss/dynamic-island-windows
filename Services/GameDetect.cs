namespace DynamicIsland.Services;

/// <summary>Which full-screen program is a game (and not a video or a slideshow): the island's effects rest while one is in front.</summary>
public static class GameDetect
{
    /// <summary>Full-screen programs that are never games: a full-screen video or a slideshow (Yandex Browser runs as browser.exe).</summary>
    public static readonly string[] NotGames = ["chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "yandex", "browser", "explorer", "DynamicIsland"];

    /// <summary><paramref name="processName"/> is the exe name without .exe ("" when unknown).</summary>
    public static bool CountsAsGame(string processName) => !NotGames.Contains(processName, StringComparer.OrdinalIgnoreCase);
}
