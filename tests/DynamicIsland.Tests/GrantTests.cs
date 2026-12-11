using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

/// <summary>The administrator steps refuse quietly (an exit code and a log line) instead of failing.</summary>
[Collection("settings file")]
public class GrantTests
{
    private static int WithTempLog(Func<int> run, out string log)
    {
        var was = Log.FilePath;
        Log.FilePath = Path.Combine(Path.GetTempPath(), "atoll-grant-" + Guid.NewGuid().ToString("N") + ".txt");
        try { int r = run(); log = File.Exists(Log.FilePath) ? File.ReadAllText(Log.FilePath) : ""; return r; }
        finally { try { File.Delete(Log.FilePath); } catch (IOException) { } Log.FilePath = was; }
    }

    [Fact]
    public void ANonsenseSidIsRefused()
    {
        Assert.NotEqual(0, WithTempLog(() => EqualizerApo.RunGrant(["--eq-access", "not-a-sid"]), out _));
        Assert.NotEqual(0, WithTempLog(() => EqualizerApo.RunGrant(["--eq-access"]), out _));
    }
}
