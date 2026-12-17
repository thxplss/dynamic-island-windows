using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class IslandsToolsTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 12, 0, 0);

    [Fact]
    public void SessionWorksThenWaitsThenFinishes()
    {
        ClaudeSessions.Clear();
        ClaudeSessions.Apply("s1", "atoll", "Claude Code", "UserPromptSubmit", at: T0);
        Assert.Equal(SessionState.Working, ClaudeSessions.Snapshot(T0).Single().State);

        ClaudeSessions.Apply("s1", "atoll", "Claude Code", "PermissionRequest", at: T0.AddSeconds(30));
        var waiting = ClaudeSessions.Snapshot(T0.AddSeconds(31)).Single();
        Assert.Equal(SessionState.Waiting, waiting.State);
        Assert.Equal(T0.AddSeconds(30), waiting.Since);

        ClaudeSessions.Apply("s1", "atoll", "Claude Code", "PermissionAnswered", at: T0.AddSeconds(40));
        Assert.Equal(SessionState.Working, ClaudeSessions.Snapshot(T0.AddSeconds(41)).Single().State);

        ClaudeSessions.Apply("s1", "atoll", "Claude Code", "Stop", at: T0.AddMinutes(2));
        Assert.Equal(SessionState.Done, ClaudeSessions.Snapshot(T0.AddMinutes(2)).Single().State);
    }

    [Fact]
    public void WaitingSessionsComeFirstAndOldFinishedOnesGo()
    {
        ClaudeSessions.Clear();
        ClaudeSessions.Apply("a", "alpha", "Claude Code", "Stop", at: T0);
        ClaudeSessions.Apply("b", "beta", "Claude Code", "UserPromptSubmit", at: T0);
        ClaudeSessions.Apply("c", "gamma", "Claude Code", "Notification", "idle_prompt", at: T0);
        Assert.Equal(["gamma", "beta", "alpha"], ClaudeSessions.Snapshot(T0.AddMinutes(1)).Select(s => s.Project));
        // a finished session leaves after half an hour, one that works stays
        Assert.Equal(["gamma", "beta"], ClaudeSessions.Snapshot(T0.AddMinutes(31)).Select(s => s.Project));
        ClaudeSessions.Apply("b", "beta", "Claude Code", "Gone", at: T0.AddMinutes(32));
        Assert.Equal(["gamma"], ClaudeSessions.Snapshot(T0.AddMinutes(32)).Select(s => s.Project));
    }

    [Fact]
    public void AnOtherNotificationDoesNotChangeTheState()
    {
        ClaudeSessions.Clear();
        ClaudeSessions.Apply("s", "p", "Claude Code", "UserPromptSubmit", at: T0);
        ClaudeSessions.Apply("s", "p", "Claude Code", "Notification", "auth_success", at: T0.AddSeconds(5));
        Assert.Equal(SessionState.Working, ClaudeSessions.Snapshot(T0.AddSeconds(6)).Single().State);
    }

    [Theory]
    [InlineData(@"\\?\USB#VID_0483&PID_5740#8D9C4E5D5231#{a5dcbf10-6530-11d2-901f-00c04fb951ed}", "0483", "5740", "8D9C4E5D5231")]
    [InlineData(@"\\?\USB#VID_303a&PID_1001&MI_02#7&2a9b1f#{a5dcbf10-6530-11d2-901f-00c04fb951ed}", "303A", "1001", "7&2a9b1f")]
    public void UsbPathGivesTheDevice(string path, string vid, string pid, string instance)
    {
        Assert.True(UsbWatch.ParsePath(path, out var v, out var p, out var i));
        Assert.Equal((vid, pid, instance), (v, p, i));
    }

    [Fact]
    public void ARandomPathIsNotADevice() => Assert.False(UsbWatch.ParsePath(@"\\?\HID#nothing", out _, out _, out _));

    [Theory]
    [InlineData("100.70.1.2", true)]
    [InlineData("ardal-kb", true)]
    [InlineData("host.example.com", true)]
    [InlineData("fd7a:115c::1", true)]
    [InlineData("a & calc", false)]
    [InlineData("x;y", false)]
    [InlineData("", false)]
    public void OnlyHostNamesGoIntoCommands(string host, bool safe) => Assert.Equal(safe, MainWindow.SafeHost(host));

    [Fact]
    public void SecondIslandHasItsOwnPlace()
    {
        var s = new Settings { CenterX = 10, Top = 1 };
        var first = new WindowPlace(s, false);
        var second = new WindowPlace(s, true);
        second.CenterX = 2000;
        second.Hidden = true;
        Assert.Equal(10, first.CenterX);
        Assert.False(first.Hidden);
        Assert.Equal(2000, s.Second.CenterX);
        Assert.False(second.PlacePerApp);
    }
}

public class AmbientTests
{
    [Fact]
    public void LooksStepAsideWhileAnIslandMovesAndComeBackAfter()
    {
        Assert.False(Services.Ambient.Moving);
        Services.Ambient.MoveStarted();
        Services.Ambient.MoveStarted();   // both islands
        Assert.True(Services.Ambient.Moving);
        Services.Ambient.MoveEnded();
        Assert.True(Services.Ambient.Moving);
        Services.Ambient.MoveEnded();
        Assert.False(Services.Ambient.Moving);
        Services.Ambient.MoveEnded();     // one too many never leaves it negative
        Services.Ambient.MoveStarted();
        Assert.True(Services.Ambient.Moving);
        Services.Ambient.MoveEnded();
    }
}

[Collection("NetStatus")]
public class NetAlertTests
{
    private static List<NetAlert> Look(string label, bool ok)
    {
        var alerts = new List<NetAlert>();
        NetStatus.Judge(label, ok, "", alerts);
        return alerts;
    }

    [Fact]
    public void AHostThatIsDownWhenTheIslandStartsIsNotNews()
    {
        NetStatus.Forget();
        Assert.Empty(Look("kb", false));          // the first look: it only learns
        NetStatus._seeding = false;
        for (int i = 0; i < 6; i++) Assert.Empty(Look("kb", false));   // and stays quiet while it stays down
        var back = Look("kb", true);
        Assert.Equal([new NetAlert("kb", true)], back);   // coming back is told
    }

    [Fact]
    public void LostIsToldAfterThreeFailedLooksOnce()
    {
        NetStatus.Forget();
        NetStatus._seeding = false;
        Assert.Empty(Look("a", false));
        Assert.Empty(Look("a", false));
        Assert.Equal([new NetAlert("a", false)], Look("a", false));
        Assert.Empty(Look("a", false));           // not again while it stays down
    }

    [Fact]
    public void ADeviceThatComesAndGoesIsNotToldAgainAndAgain()
    {
        NetStatus.Forget();
        NetStatus._seeding = false;
        for (int i = 0; i < 3; i++) Look("flaky", false);          // lost: told
        Assert.Equal([new NetAlert("flaky", true)], Look("flaky", true));   // back: told
        for (int i = 0; i < 3; i++) Assert.Empty(Look("flaky", false));    // down again within ten minutes: quiet
        Assert.Empty(Look("flaky", true));                          // and nothing to take back
    }
}

public class GitStatusTests
{
    [Fact]
    public void ReadsBranchAheadBehindAndDirtyFiles()
    {
        const string text = "# branch.oid abc\n# branch.head dual-monitor\n# branch.upstream origin/dual-monitor\n# branch.ab +5 -2\n1 .M N... 100644 100644 100644 a b MainWindow.cs\n? new.txt\n";
        var r = GitStatus.Parse("atoll", @"C:\x\atoll", text);
        Assert.Equal(("dual-monitor", 5, 2, 2, true), (r.Branch, r.Ahead, r.Behind, r.Dirty, r.Ok));
    }

    [Fact]
    public void ACleanBranchWithoutAnUpstreamIsJustItsName()
    {
        var r = GitStatus.Parse("x", @"C:\x", "# branch.oid abc\n# branch.head main\n");
        Assert.Equal(("main", 0, 0, 0, "abc"), (r.Branch, r.Ahead, r.Behind, r.Dirty, r.Head));
    }
}

public class GitHubChecksTests
{
    [Theory]
    [InlineData("https://github.com/thxplss/dynamic-island-windows.git", "thxplss/dynamic-island-windows")]
    [InlineData("https://github.com/thxplss/dynamic-island-windows", "thxplss/dynamic-island-windows")]
    [InlineData("git@github.com:thxplss/dynamic-island-windows.git", "thxplss/dynamic-island-windows")]
    [InlineData("ssh://git@github.com/owner/repo.git", "owner/repo")]
    [InlineData("https://gitlab.com/owner/repo.git", "")]
    [InlineData("https://github.com.evil.example/owner/repo", "")]
    [InlineData("https://github.com/owner/repo/extra", "")]
    [InlineData("C:\\repos\\local", "")]
    [InlineData("", "")]
    public void OnlyGitHubRemotesGiveASlug(string remote, string slug) => Assert.Equal(slug, GitHubChecks.Slug(remote));

    [Fact]
    public void ARunningRunAndADraftPullRequest()
    {
        const string runs = """{"total_count":1,"workflow_runs":[{"id":42,"name":"Build","status":"in_progress","conclusion":null,"html_url":"https://github.com/o/r/actions/runs/42"}]}""";
        const string pulls = """[{"number":7,"draft":true,"html_url":"https://github.com/o/r/pull/7"}]""";
        var c = GitHubChecks.Parse(runs, pulls);
        Assert.Equal(("running", 42L, 7, true, "Build"), (c.Ci, c.RunId, c.PrNumber, c.PrDraft, c.RunName));
    }

    [Theory]
    [InlineData("success", "ok")]
    [InlineData("failure", "failed")]
    [InlineData("timed_out", "failed")]
    [InlineData("cancelled", "cancelled")]
    [InlineData("skipped", "ok")]
    public void AFinishedRunSaysHowItEnded(string conclusion, string ci)
    {
        var runs = "{\"workflow_runs\":[{\"id\":1,\"status\":\"completed\",\"conclusion\":\"" + conclusion + "\",\"html_url\":\"https://github.com/o/r/actions/runs/1\"}]}";
        Assert.Equal(ci, GitHubChecks.Parse(runs, "[]").Ci);
    }

    [Fact]
    public void NoRunsAndNoPullRequestIsNothing()
    {
        var c = GitHubChecks.Parse("""{"total_count":0,"workflow_runs":[]}""", null);
        Assert.Equal(("", 0), (c.Ci, c.PrNumber));
    }

    [Fact]
    public void OnlyGitHubPagesAreKeptAsLinks()
    {
        const string runs = """{"workflow_runs":[{"id":1,"status":"completed","conclusion":"success","html_url":"https://evil.example/x"}]}""";
        const string pulls = """[{"number":3,"html_url":"javascript:alert(1)"}]""";
        var c = GitHubChecks.Parse(runs, pulls);
        Assert.Equal(("", ""), (c.RunUrl, c.PrUrl));
    }
}

public class UsbPortTests
{
    [Fact]
    public void ARandomPathHasNoPort() => Assert.Equal("", UsbWatch.PortName(@"\\?\HID#nothing"));

    [Fact]
    public void ADeviceTheRegistryHasNeverSeenHasNoPort() =>
        Assert.Equal("", UsbWatch.PortName(@"\\?\USB#VID_FFFF&PID_FFFF#NOSUCHSERIAL#{a5dcbf10-6530-11d2-901f-00c04fb951ed}"));

    [Fact]
    public void ABoardThisPcHasSeenGivesItsComPort()
    {
        // an STM32 virtual COM port the owner has plugged in before (flight controllers): it is in the registry with a port name
        var port = UsbWatch.PortName(@"\\?\USB#VID_0483&PID_5740#205A348E5531#{a5dcbf10-6530-11d2-901f-00c04fb951ed}");
        if (port.Length == 0) return;   // another PC: nothing to check
        Assert.Matches("^COM[0-9]+$", port);
    }
}

public class SessionRunTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 12, 0, 0);

    [Fact]
    public void ARunRemembersHowLongItTookEvenAfterWaitingForYou()
    {
        ClaudeSessions.Clear();
        ClaudeSessions.Apply("s", "p", "Claude Code", "UserPromptSubmit", at: T0);
        ClaudeSessions.Apply("s", "p", "Claude Code", "PermissionRequest", at: T0.AddMinutes(3));
        ClaudeSessions.Apply("s", "p", "Claude Code", "PermissionAnswered", at: T0.AddMinutes(4));
        ClaudeSessions.Apply("s", "p", "Claude Code", "Stop", at: T0.AddMinutes(12));
        var s = ClaudeSessions.Snapshot(T0.AddMinutes(12)).Single();
        Assert.Equal(SessionState.Done, s.State);
        Assert.Equal(TimeSpan.FromMinutes(12), s.Ran);
    }

    [Fact]
    public void ANewPromptStartsANewRun()
    {
        ClaudeSessions.Clear();
        ClaudeSessions.Apply("s", "p", "Claude Code", "UserPromptSubmit", at: T0);
        ClaudeSessions.Apply("s", "p", "Claude Code", "Stop", at: T0.AddMinutes(5));
        ClaudeSessions.Apply("s", "p", "Claude Code", "UserPromptSubmit", at: T0.AddMinutes(20));
        ClaudeSessions.Apply("s", "p", "Claude Code", "Stop", at: T0.AddMinutes(21));
        Assert.Equal(TimeSpan.FromMinutes(1), ClaudeSessions.Snapshot(T0.AddMinutes(21)).Single().Ran);
    }
}

public class SpotifySignInTests
{
    [Fact]
    public void TheChallengeIsTheOneOfTheRfcExample()
    {
        // RFC 7636, appendix B
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", SpotifyApi.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void AVerifierIsLongEnoughAndUsesOnlyTheAllowedCharacters()
    {
        var v = SpotifyApi.NewVerifier();
        Assert.InRange(v.Length, 43, 128);
        Assert.Matches("^[A-Za-z0-9_-]+$", v);
        Assert.NotEqual(v, SpotifyApi.NewVerifier());
    }

    [Fact]
    public void TheReturnOfTheBrowserGivesCodeAndState()
    {
        var (code, state, error) = SpotifyApi.ParseCallback("GET /callback?code=abc123&state=xyz HTTP/1.1");
        Assert.Equal(("abc123", "xyz", null), (code, state, error));
        Assert.Equal("access_denied", SpotifyApi.ParseCallback("GET /callback?error=access_denied&state=xyz HTTP/1.1").Error);
    }
}

public class MouseBatteryTests
{
    [Fact]
    public void ACommandPacketIsReportEightWithItsCheckByte()
    {
        // as HATOR's own configurator sends it: report id 8, the command, zeros, and 85 − (sum) − 8 at the end
        var p = MouseBattery.Packet(4);
        Assert.Equal(17, p.Length);
        Assert.Equal((byte)8, p[0]);
        Assert.Equal((byte)4, p[1]);
        Assert.All(p[2..16], b => Assert.Equal(0, b));
        Assert.Equal((byte)(85 - 4 - 8), p[16]);
    }

    [Fact]
    public void TheOnlineQuestionHasItsOwnCheckByte() => Assert.Equal((byte)(85 - 3 - 8), MouseBattery.Packet(3)[16]);
}

public class SerialLogTests
{
    [Fact]
    public void LinesEndOnCrLfOrALoneCrAndAHalfLineShowsAtOnce()
    {
        var s = new DynamicIsland.Views.LineSplitter();
        Assert.Equal("boot\nready\n# ", s.Push("boot\r\nready\r# ", null));
        // the LF of a CR LF split across two reads ends nothing more
        Assert.Equal("ok\n", s.Push("ok\r", null));
        Assert.Equal("x", s.Push("\nx", null));
    }

    [Fact]
    public void ControlBytesShowAsDotsAndEachLineGetsItsTime()
    {
        var s = new DynamicIsland.Views.LineSplitter();
        var t = new DateTime(2026, 12, 14, 19, 5, 1, 250);
        Assert.Equal("19:05:01.250  a·\tb\n19:05:01.250  c", s.Push("a\u0001\tb\nc", t));
        Assert.Equal("\n", s.EndLine());
        Assert.Equal("", s.EndLine());
    }

    [Theory]
    [InlineData("COM3", 3)]
    [InlineData("COM12", 12)]
    [InlineData("/dev/ttyUSB0", int.MaxValue)]
    public void PortsSortByTheirNumber(string name, int n) => Assert.Equal(n, DynamicIsland.Views.SerialLog.PortNumber(name));
}

public class ZeroTierAndRouterTests
{
    [Fact]
    public void JoinedNetworksComeWithTheirNameStateAndIPv4()
    {
        const string json = """
        [
          {"id":"8056c2e21c000001","name":"home-lab","status":"OK","assignedAddresses":["fd80::1/88","10.147.17.5/24"]},
          {"id":"a09acf0233000002","name":"","status":"REQUESTING_CONFIGURATION","assignedAddresses":[]},
          {"id":"c0ffee0000000003","name":"drones","status":"ACCESS_DENIED"}
        ]
        """;
        var nets = NetStatus.ParseZeroTierNets(json);
        Assert.Equal(3, nets.Count);
        Assert.Equal(("home-lab", (bool?)true, "", "10.147.17.5"), (nets[0].Label, nets[0].Up, nets[0].Detail, nets[0].Address));
        Assert.Equal(("a09acf0233000002", (bool?)false, "…"), (nets[1].Label, nets[1].Up, nets[1].Detail));
        Assert.Equal("denied", nets[2].Detail);
    }

    [Theory]
    [InlineData("[]", 0)]
    [InlineData("{\"error\":\"unauthorized\"}", 0)]
    [InlineData("not json", 0)]
    public void AnAnswerThatIsNotAListIsNoNetworks(string json, int n) => Assert.Equal(n, NetStatus.ParseZeroTierNets(json).Count);

    [Theory]
    [InlineData("ZeroTier Virtual Port", true)]
    [InlineData("Tailscale Tunnel", true)]
    [InlineData("vEthernet (Default Switch)", true)]
    [InlineData("Intel(R) Ethernet Controller I225-V", false)]
    [InlineData("Realtek RTL8852BE WiFi 6 802.11ax PCIe Adapter", false)]
    public void TunnelsAndVirtualSwitchesAreNotTheWayOut(string name, bool isVirtual) => Assert.Equal(isVirtual, NetStatus.IsVirtual(name));
}

public class ClaudeUsageTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 19, 0, 0, DateTimeKind.Local);
    private static long Unix(DateTime t) => new DateTimeOffset(t).ToUnixTimeSeconds();

    private static System.Text.Json.Nodes.JsonObject Line(string rateLimits) =>
        (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
            "{\"model\":{\"display_name\":\"Opus\"},\"workspace\":{\"current_dir\":\"C:\\\\code\\\\atoll\"}" + rateLimits + "}")!;

    [Fact]
    public void BothWindowsAreReadWithWhenTheyStartOver()
    {
        var l = ClaudeUsage.Parse(Line($",\"rate_limits\":{{\"five_hour\":{{\"used_percentage\":23.5,\"resets_at\":{Unix(Now.AddHours(2))}}},\"seven_day\":{{\"used_percentage\":41.2,\"resets_at\":{Unix(Now.AddDays(3))}}}}}"), Now)!;
        Assert.Equal(23.5, l.FiveHour);
        Assert.Equal(Now.AddHours(2), l.FiveHourResets);
        Assert.Equal(41.2, l.Week);
        Assert.Equal(Now.AddDays(3), l.WeekResets);
    }

    [Fact]
    public void NoLimitsOrOnlyPassedOnesIsNothing()
    {
        Assert.Null(ClaudeUsage.Parse(Line(""), Now));
        Assert.Null(ClaudeUsage.Parse(Line($",\"rate_limits\":{{\"five_hour\":{{\"used_percentage\":99,\"resets_at\":{Unix(Now.AddMinutes(-1))}}}}}"), Now));
    }

    [Fact]
    public void ThePillShowsTheBiggerWindowAndInHighModeOnlyFrom70()
    {
        var l = new ClaudeLimits(40, Now.AddHours(1), 75, Now.AddDays(2), Now);
        Assert.Equal(("7d", 75.0), ClaudeUsage.PillPick(l, "high", Now));
        Assert.Null(ClaudeUsage.PillPick(l with { Week = 50 }, "high", Now));
        Assert.Equal(("5h", 40.0), ClaudeUsage.PillPick(l with { Week = 10 }, "always", Now));
        Assert.Null(ClaudeUsage.PillPick(l, "off", Now));
        // the 5-hour window has started over: only the week is left
        Assert.Equal(("7d", 75.0), ClaudeUsage.PillPick(l with { FiveHour = 95 }, "high", Now.AddHours(2)));
    }

    [Fact]
    public void WithNoStatusLineOfItsOwnTheLineIsModelFolderAndLimits()
    {
        var line = ClaudeUsage.DefaultLine(Line($",\"rate_limits\":{{\"five_hour\":{{\"used_percentage\":23.5,\"resets_at\":{Unix(DateTime.Now.AddHours(2))}}}}}"));
        Assert.Equal("Opus · atoll · 5h 24%", line);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Atoll\\DynamicIsland.exe\" --statusline", true)]
    [InlineData("\"C:\\Program Files\\Atoll\\DynamicIsland.exe\" --hook Stop", false)]
    [InlineData("bash ~/.claude/statusline.sh", false)]
    public void OnlyOurStatusLineIsOurs(string command, bool ours) => Assert.Equal(ours, ClaudeUsage.IsOurs(command));
}
