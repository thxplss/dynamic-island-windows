using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

[Collection("settings file")]
public class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "atoll-settings-" + Guid.NewGuid().ToString("N"));
    private readonly string _was = Settings.FilePath, _logWas = Log.FilePath;

    public SettingsTests()
    {
        Directory.CreateDirectory(_dir);
        Settings.FilePath = Path.Combine(_dir, "settings.json");
        Log.FilePath = Path.Combine(_dir, "log.txt");   // never the user's own log
    }

    public void Dispose()
    {
        Settings.Untouchable = false;
        Settings.FilePath = _was;
        Log.FilePath = _logWas;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void AFileHeldAtStartIsNeverWrittenOverWithDefaults()
    {
        var mine = new Settings { Font = "Одесса" };
        mine.Reminders.Add(new Reminder { Title = "Позвонить", When = new DateTime(2030, 1, 1, 9, 0, 0) });
        mine.Save();
        Settings fresh;
        using (new FileStream(Settings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) fresh = Settings.Load();
        Assert.Empty(fresh.Reminders);
        Assert.False(fresh.Save());   // on exit, as the app does
        var back = Settings.Load();
        Assert.Equal("Одесса", back.Font);
        Assert.Single(back.Reminders);
    }

    [Fact]
    public void ASaveThatFailsSaysSoAndIsWrittenOnceTheFileIsFree()
    {
        var s = new Settings { Font = "Lviv" };
        s.Save();
        s.Reminders.Add(new Reminder { Title = "Позвонить", When = new DateTime(2030, 1, 1, 9, 0, 0) });
        using (new FileStream(Settings.FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.False(s.Save());
        s.Flush();
        Assert.Single(Settings.Load().Reminders);
    }

    [Fact]
    public void SaveGoesThroughATempFileAndLeavesNoneBehind()
    {
        var s = new Settings { Font = "Одесса" };
        s.Save();
        Assert.True(File.Exists(Settings.FilePath));
        Assert.False(File.Exists(Settings.FilePath + ".tmp"));
        Assert.Equal("Одесса", Settings.Load().Font);
    }

    [Fact]
    public void ALeftoverTempFileDoesNotStopTheNextSave()
    {
        File.WriteAllText(Settings.FilePath + ".tmp", "{ half written");
        new Settings { Font = "Kyiv" }.Save();
        Assert.Equal("Kyiv", Settings.Load().Font);
        Assert.False(File.Exists(Settings.FilePath + ".tmp"));
    }

    [Fact]
    public void SaveSoonWritesTheLastValueOnceTheSliderStops()
    {
        var s = new Settings();
        for (int i = 80; i <= 120; i += 5) { s.IslandScale = i; s.SaveSoon(); }
        Assert.False(File.Exists(Settings.FilePath));
        for (int t = 0; t < 40 && !File.Exists(Settings.FilePath); t++) Thread.Sleep(50);
        Assert.Equal(120, Settings.Load().IslandScale);
    }

    [Fact]
    public void FlushWritesAPendingSaveAtOnce()
    {
        var s = new Settings { IslandScale = 110 };
        s.SaveSoon();
        s.Flush();
        Assert.Equal(110, Settings.Load().IslandScale);
    }

    [Fact]
    public void SafeModeKeepsTheUsersOwnValuesInTheFile()
    {
        var s = new Settings { Karaoke = true, Roundness = 40 };
        s.EnterSafeMode();
        Assert.False(s.Karaoke);
        s.Font = "Lviv";   // changed during the safe run: kept
        s.Save();
        var back = Settings.Load();
        Assert.True(back.Karaoke);
        Assert.Equal(40, back.Roundness);
        Assert.Equal("Lviv", back.Font);
    }
}
