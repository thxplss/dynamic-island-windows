using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

[Collection("net-history")]
public class NetHistoryTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 17, 14, 0, 0);
    private readonly string _file = Path.Combine(Path.GetTempPath(), "nethist-" + Guid.NewGuid().ToString("N") + ".json");

    public NetHistoryTests()
    {
        NetHistory.FilePath = _file;
        NetHistory.Reset();
    }

    public void Dispose()
    {
        NetHistory.Reset();
        try { File.Delete(_file); } catch { }
    }

    [Fact]
    public void ASummaryTellsTheLastTheAverageTheRangeAndTheLoss()
    {
        foreach (var (i, ms) in new[] { 20, 30, 40 }.Select((m, i) => (i, m))) NetHistory.Record("thx", true, ms, T0.AddSeconds(i * 10));
        NetHistory.Record("thx", false, at: T0.AddSeconds(30));
        var s = NetHistory.Summary("thx", TimeSpan.FromHours(1), T0.AddMinutes(1))!;
        Assert.Equal(4, s.Count);
        Assert.False(s.Up);
        Assert.Equal(30, s.AvgMs);
        Assert.Equal(20, s.MinMs);
        Assert.Equal(40, s.MaxMs);
        Assert.Equal(25, s.LossPercent);
        Assert.Null(NetHistory.Summary("nobody", TimeSpan.FromHours(1), T0));
    }

    [Fact]
    public void OnlyTheWindowCounts()
    {
        NetHistory.Record("a", false, at: T0);                        // an hour and a half ago
        NetHistory.Record("a", true, 10, T0.AddMinutes(85));
        var s = NetHistory.Summary("a", TimeSpan.FromMinutes(30), T0.AddMinutes(90))!;
        Assert.Equal(1, s.Count);
        Assert.Equal(0, s.LossPercent);
    }

    [Fact]
    public void TheBufferKeepsTwoHoursAndNoMore()
    {
        for (int i = 0; i < NetHistory.MaxSamples + 50; i++) NetHistory.Record("a", true, 5, T0.AddSeconds(i * 10));
        var s = NetHistory.Summary("a", TimeSpan.FromDays(1), T0.AddDays(1))!;
        Assert.Equal(NetHistory.MaxSamples, s.Count);
    }

    [Fact]
    public void AnOutageStartsAfterThreeFailedLooksAtTheFirstOneAndEndsAtTheFirstGoodOne()
    {
        NetHistory.Record("ardal-kb", true, 20, T0);
        NetHistory.Record("ardal-kb", false, at: T0.AddSeconds(10));
        NetHistory.Record("ardal-kb", false, at: T0.AddSeconds(20));
        Assert.Empty(NetHistory.Outages());                        // two lost looks are nothing
        NetHistory.Record("ardal-kb", false, at: T0.AddSeconds(30));
        var o = Assert.Single(NetHistory.Outages());
        Assert.Equal(T0.AddSeconds(10), o.From);                   // counted from the first that failed
        Assert.Null(o.To);
        NetHistory.Record("ardal-kb", false, at: T0.AddSeconds(40));
        Assert.Single(NetHistory.Outages());                       // still the same one
        NetHistory.Record("ardal-kb", true, 25, T0.AddSeconds(50));
        Assert.Equal(T0.AddSeconds(50), Assert.Single(NetHistory.Outages()).To);
    }

    [Fact]
    public void ALostLookNowAndThenIsNotAnOutage()
    {
        for (int i = 0; i < 12; i++) NetHistory.Record("a", i % 3 != 0, 10, T0.AddSeconds(i * 10));
        Assert.Empty(NetHistory.Outages());
    }

    [Fact]
    public void OutagesAreKeptByNameNewestFirstAndInAFileThatSurvivesARestart()
    {
        void Gap(string l, int from) { for (int i = 0; i < 3; i++) NetHistory.Record(l, false, at: T0.AddMinutes(from).AddSeconds(i * 10)); NetHistory.Record(l, true, 5, T0.AddMinutes(from + 1)); }
        Gap("a", 0); Gap("b", 5); Gap("a", 10);
        Assert.Equal([T0.AddMinutes(10), T0], NetHistory.Outages("a").Select(o => o.From));
        Assert.Equal("b", Assert.Single(NetHistory.Outages("B")).Label);       // a name is matched without regard to case
        Assert.True(File.Exists(_file));

        NetHistory.Reset(forgetFile: false);                       // as after a restart: memory empty, the file read again
        Assert.Equal(3, NetHistory.Outages(max: 10).Count);
    }

    [Fact]
    public void AnOutageStillOpenWhenTheIslandStoppedIsClosedAtTheLastWrite()
    {
        for (int i = 0; i < 3; i++) NetHistory.Record("a", false, at: DateTime.Now.AddMinutes(-5).AddSeconds(i * 10));
        Assert.Null(Assert.Single(NetHistory.Outages()).To);
        NetHistory.Reset(forgetFile: false);
        var o = Assert.Single(NetHistory.Outages());
        Assert.NotNull(o.To);
        Assert.True(o.To >= o.From);
    }

    [Fact]
    public void TheJournalKeepsTheLast200()
    {
        for (int k = 0; k < NetHistory.MaxOutages + 20; k++)
        {
            for (int i = 0; i < 3; i++) NetHistory.Record("a", false, at: T0.AddMinutes(k * 2).AddSeconds(i));
            NetHistory.Record("a", true, 5, T0.AddMinutes(k * 2).AddSeconds(30));
        }
        Assert.Equal(NetHistory.MaxOutages, NetHistory.Outages(max: 1000).Count);
    }

    [Fact]
    public void TheSpanIsHowLongAgoTheOldestLookWas()
    {
        Assert.Equal(TimeSpan.Zero, NetHistory.Span("a", T0));
        NetHistory.Record("a", true, 5, T0);
        NetHistory.Record("a", true, 5, T0.AddMinutes(3));
        Assert.Equal(TimeSpan.FromMinutes(7), NetHistory.Span("a", T0.AddMinutes(7)));
    }

    [Fact]
    public void AGraphCutsTheWindowIntoPartsAndMarksTheDownOnes()
    {
        var now = T0.AddMinutes(10);
        for (int i = 0; i < 60; i++)
            NetHistory.Record("a", !(i >= 30 && i < 45), 10 + i, T0.AddSeconds(i * 10));       // down in the middle quarter... 5 min..7.5 min
        var g = NetHistory.Graph("a", TimeSpan.FromMinutes(10), 4, now);
        Assert.Equal(4, g.Count);
        Assert.True(g[0].Up && g[0].Ms > 0);
        Assert.False(g[2].Up);                                      // the third quarter is mostly down
        Assert.True(g[3].Up);
        Assert.Empty(NetHistory.Graph("nobody", TimeSpan.FromMinutes(10), 4, now));
    }
}

[CollectionDefinition("net-history", DisableParallelization = true)]
public sealed class NetHistoryCollection;

public class NetPeerTests
{
    private static readonly NetPeerInfo[] Peers =
    [
        new("ardal-kb", "ardal-kb-1.tail.ts.net.", "100.101.63.72", "linux", false),    // the old twin, offline, listed first
        new("ardal-kb", "ardal-kb.tail.ts.net.", "100.114.97.49", "linux", true),
        new("thx", "thx.tail.ts.net.", "100.119.200.3", "windows", true),
    ];

    [Fact]
    public void ADeviceThatIsThereIsPreferredToItsOfflineTwin()
    {
        var p = NetStatus.PickPeer(Peers, "ardal-kb")!;
        Assert.True(p.Online);
        Assert.Equal("100.114.97.49", p.Ip);
    }

    [Fact]
    public void AnAddressOrADnsNameFindsItsDevice()
    {
        Assert.Equal("thx", NetStatus.PickPeer(Peers, "100.119.200.3")!.Name);
        Assert.Equal("thx", NetStatus.PickPeer(Peers, "THX")!.Name);
        Assert.Null(NetStatus.PickPeer(Peers, "nobody"));
    }
}
