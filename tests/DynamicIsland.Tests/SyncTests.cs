using System.IO;
using System.Net.Http;
using System.Net;
using System.Text;
using DynamicIsland.Services.Sync;
using Xunit;

namespace DynamicIsland.Tests;

public class SyncTests
{
    private sealed class Mem : ISyncSource
    {
        public Dictionary<string, string> Data = new() { ["look"] = "{}", ["notes"] = "[]" };
        public int Writes;
        public IReadOnlyList<string> Sections => Data.Keys.ToList();
        public string Read(string s) => Data[s];
        public void Write(string s, string json) { Data[s] = json; Writes++; }
    }

    private static readonly DateTime T0 = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Pair
    {
        public Mem A = new(), B = new();
        public DateTime Now = T0;
        public List<(string, string)> BackupsA = [], BackupsB = [];
        public SyncNode Host, Guest;
        public Pair()
        {
            // A made the pairing code (its data wins the first time), B entered it
            Host = new SyncNode(A, new SyncState { InitialStamp = T0 }, () => Now, (n, j) => BackupsA.Add((n, j)));
            Guest = new SyncNode(B, new SyncState { InitialStamp = DateTime.MinValue }, () => Now, (n, j) => BackupsB.Add((n, j)));
        }
        /// <summary>The guest asks the host: the same two calls the network does.</summary>
        public void Round()
        {
            var offer = Guest.Offer("b");
            var reply = Host.Exchange(offer, "a");
            Guest.Take(reply);
        }
        public void Tick(int seconds = 30) => Now = Now.AddSeconds(seconds);
    }

    [Fact]
    public void TheHostsDataWinsTheFirstTime()
    {
        var p = new Pair();
        p.A.Data["look"] = "{\"Accent\":\"#B9A4FF\"}";
        p.B.Data["look"] = "{\"Accent\":\"#FF0000\"}";
        p.Round();
        Assert.Equal("{\"Accent\":\"#B9A4FF\"}", p.B.Data["look"]);
        // what the guest had is kept aside before it was replaced
        Assert.Contains(p.BackupsB, b => b.Item1 == "look" && b.Item2 == "{\"Accent\":\"#FF0000\"}");
        Assert.Empty(p.BackupsA);
    }

    [Fact]
    public void AChangeOnEitherSideReachesTheOther()
    {
        var p = new Pair();
        p.Round();
        p.Tick();
        p.B.Data["notes"] = "[\"from b\"]";
        p.Round();
        Assert.Equal("[\"from b\"]", p.A.Data["notes"]);
        p.Tick();
        p.A.Data["look"] = "{\"Glass\":false}";
        p.Round();
        Assert.Equal("{\"Glass\":false}", p.B.Data["look"]);
    }

    [Fact]
    public void TheLaterChangeWinsAsAWholeSectionAndTheOtherIsKept()
    {
        var p = new Pair();
        p.Round();
        p.Tick();
        p.A.Data["notes"] = "[\"a1\"]";
        p.Host.Refresh();                // a changed it first
        p.Tick();
        p.B.Data["notes"] = "[\"b1\"]";
        p.Guest.Refresh();               // b changed it later, before they met
        p.Round();
        Assert.Equal("[\"b1\"]", p.A.Data["notes"]);
        Assert.Equal("[\"b1\"]", p.B.Data["notes"]);
        Assert.Contains(p.BackupsA, b => b.Item1 == "notes" && b.Item2 == "[\"a1\"]");
    }

    [Fact]
    public void WhenNothingChangedNothingIsCopiedAndNothingBouncesBack()
    {
        var p = new Pair();
        p.A.Data["look"] = "{\"x\":1}";
        p.Round();
        int writes = p.A.Writes + p.B.Writes;
        for (int i = 0; i < 5; i++) { p.Tick(); p.Round(); }
        Assert.Equal(writes, p.A.Writes + p.B.Writes);
    }

    [Fact]
    public void ACopyThatComesBackSlightlyDifferentDoesNotStartAPingPong()
    {
        // the other side's text for the same content may not be byte for byte the same after it was written and read again
        var p = new Pair();
        p.A.Data["look"] = "{\"a\":1}";
        p.Round();
        p.B.Data["look"] = "{ \"a\": 1 }";      // B normalises differently from now on; a change only by form
        p.Guest.Refresh();
        p.Tick();
        p.Round();                              // this counts as B's edit and goes to A once
        int w = p.A.Writes + p.B.Writes;
        for (int i = 0; i < 4; i++) { p.Tick(); p.Round(); }
        Assert.Equal(w, p.A.Writes + p.B.Writes);
    }

    [Fact]
    public void ASectionTheOtherSideDoesNotKnowIsLeftAlone()
    {
        var p = new Pair();
        p.A.Data["newer"] = "[1]";
        p.Round();
        Assert.False(p.B.Data.ContainsKey("newer"));
    }

    [Fact]
    public void WhenTheBackupFailsNothingIsReplaced()
    {
        var a = new Mem { Data = { ["look"] = "{\"v\":\"host\"}" } };
        var b = new Mem { Data = { ["look"] = "{\"v\":\"guest\"}" } };
        var host = new SyncNode(a, new SyncState { InitialStamp = T0 }, () => T0);
        var guest = new SyncNode(b, new SyncState { InitialStamp = DateTime.MinValue }, () => T0, (_, _) => throw new IOException("disk full"));
        Assert.Throws<IOException>(() => guest.Take(host.Exchange(guest.Offer("b"), "a")));
        Assert.Equal("{\"v\":\"guest\"}", b.Data["look"]);
    }

    [Fact]
    public void AppliedIsRaisedWithTheSectionsThatChanged()
    {
        var p = new Pair();
        p.A.Data["notes"] = "[\"x\"]";
        var got = new List<string>();
        p.Guest.Applied += s => got.AddRange(s);
        p.Round();
        Assert.Contains("notes", got);
    }

    // ------------------------------------------------------------------ signing

    [Fact]
    public void ASignedRequestChecksOutAndAChangedOneDoesNot()
    {
        var key = SyncAuth.NewKey();
        var body = Encoding.UTF8.GetBytes("{\"a\":1}");
        var sig = SyncAuth.Sign(key, 1000, "request", body);
        Assert.True(SyncAuth.Check(key, 1000, "request", body, sig, 1010));
        Assert.False(SyncAuth.Check(key, 1000, "request", Encoding.UTF8.GetBytes("{\"a\":2}"), sig, 1010));   // the body was changed
        Assert.False(SyncAuth.Check(key, 1000, "reply", body, sig, 1010));                                     // a request is not taken for a reply
        Assert.False(SyncAuth.Check(SyncAuth.NewKey(), 1000, "request", body, sig, 1010));                    // another code
        Assert.False(SyncAuth.Check(key, 1000, "request", body, sig, 1000 + SyncAuth.MaxAgeSeconds + 1));    // too old: a recording replayed later
        Assert.False(SyncAuth.Check(key, 1000, "request", body, null, 1010));
        Assert.False(SyncAuth.Check(key, 1000, "request", body, "not base64!", 1010));
    }

    [Fact]
    public void ThePairingCodeRoundTripsAndBadOnesAreRefused()
    {
        var key = SyncAuth.NewKey();
        Assert.True(SyncAuth.TryKeyFromCode(" " + SyncAuth.KeyToCode(key) + " ", out var back));
        Assert.Equal(key, back);
        Assert.False(SyncAuth.TryKeyFromCode("hello", out _));
        Assert.False(SyncAuth.TryKeyFromCode("", out _));
        Assert.False(SyncAuth.TryKeyFromCode(Convert.ToBase64String(new byte[10]), out _));
    }

    // ------------------------------------------------------------------ over a real socket

    private static (SyncServer, Pair) Serving(byte[] key)
    {
        var p = new Pair();
        var server = new SyncServer(p.Host, key, "a");
        server.Start(IPAddress.Loopback, 0);
        return (server, p);
    }

    [Fact]
    public async Task TwoNodesExchangeOverTheNetwork()
    {
        var key = SyncAuth.NewKey();
        var (server, p) = Serving(key);
        using (server)
        {
            p.A.Data["notes"] = "[\"hello from the host\"]";
            await SyncClient.ExchangeAsync(p.Guest, key, "b", "127.0.0.1", server.Port);
            Assert.Equal("[\"hello from the host\"]", p.B.Data["notes"]);

            p.Tick();
            p.B.Data["look"] = "{\"Glass\":false}";
            await SyncClient.ExchangeAsync(p.Guest, key, "b", "127.0.0.1", server.Port);
            Assert.Equal("{\"Glass\":false}", p.A.Data["look"]);
        }
    }

    [Fact]
    public async Task AWrongCodeIsRefusedAndChangesNothing()
    {
        var (server, p) = Serving(SyncAuth.NewKey());
        using (server)
        {
            p.A.Data["notes"] = "[\"secret\"]";
            await Assert.ThrowsAsync<InvalidOperationException>(() => SyncClient.ExchangeAsync(p.Guest, SyncAuth.NewKey(), "b", "127.0.0.1", server.Port));
            Assert.Equal("[]", p.B.Data["notes"]);
        }
    }

    [Fact]
    public async Task AnUnsignedRequestAndAHugeOneAreTurnedAway()
    {
        var (server, _) = Serving(SyncAuth.NewKey());
        using (server)
        {
            using var http = new HttpClient();
            var r = await http.PostAsync($"http://127.0.0.1:{server.Port}{SyncServer.Path}", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            var wrongPath = await http.PostAsync($"http://127.0.0.1:{server.Port}/other", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.NotFound, wrongPath.StatusCode);
            var get = await http.GetAsync($"http://127.0.0.1:{server.Port}{SyncServer.Path}");
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            try
            {
                var big = await http.PostAsync($"http://127.0.0.1:{server.Port}{SyncServer.Path}", new ByteArrayContent(new byte[5 * 1024 * 1024]));
                Assert.NotEqual(HttpStatusCode.OK, big.StatusCode);
            }
            catch (HttpRequestException) { /* the server closed the connection: also a refusal */ }
        }
    }
}

public class SyncSourceTests
{
    [Fact]
    public void EveryListedKeyIsARealSettingAndNoneIsSensitiveOrBelongsToThisPc()
    {
        var all = AtollSyncSource.LookKeys.Concat(AtollSyncSource.AlarmKeys).Concat(AtollSyncSource.KeptKeys).ToList();
        foreach (var k in all)
            Assert.NotNull(typeof(DynamicIsland.Services.Settings).GetProperty(k));
        Assert.Equal(all.Count, all.Distinct().Count());       // no key in two sections
        string[] never =
        [
            "CenterX", "Top", "Hidden", "Attach", "AttachAt", "AppPlaces", "Second", "DualMonitor", "FollowMonitor", "Docked", "PlacePerApp",
            "PhotoFolder", "PhotoFile", "MusicFolder", "GitRepos", "Shelf", "CalendarIcs", "SpotifyClientId", "ChatProvider", "Language",
            "OpenHotkey", "CommandHotkey", "HideInApps", "DockApps", "FolderApps", "DesktopWidgets", "WidgetPlaces", "CaptureHidden",
            "LiteGraphics", "WindowMode", "LockPosition", "Onboarded", "SeenVersion", "AutoUpdateCheck", "Sounds", "MotionLevel", "FastAnimations",
        ];
        foreach (var k in never) Assert.DoesNotContain(k, all);
        // by name too: nothing that looks like a key or a token or a password
        Assert.DoesNotContain(all, k => k.Contains("Token", StringComparison.OrdinalIgnoreCase) || k.Contains("Secret", StringComparison.OrdinalIgnoreCase)
            || k.Contains("Password", StringComparison.OrdinalIgnoreCase) || k.Contains("Key", StringComparison.OrdinalIgnoreCase) && k != "ShowKeyboardLayout");
    }

    [Fact]
    public void OnlyTheListedKeysAreWrittenWhateverTheOtherPcSends()
    {
        var s = new DynamicIsland.Services.Settings { ClipProtect = true, PhotoFolder = @"C:\mine", Language = "uk" };
        var src = new AtollSyncSource(() => s, null, () => [], () => { }, _ => { });
        {
            src.Write(AtollSyncSource.Look, "{\"ClipProtect\":false,\"PhotoFolder\":\"D:\\\\theirs\",\"Language\":\"en\",\"Shelf\":[\"x\"],\"SpotifyClientId\":\"abc\"}");
        }
        Assert.False(s.ClipProtect);                 // a listed one is taken
        Assert.Equal(@"C:\mine", s.PhotoFolder);     // this PC's own are not
        Assert.Equal("uk", s.Language);
        Assert.Empty(s.Shelf);
        Assert.Equal("", s.SpotifyClientId);
    }

    [Fact]
    public void ASectionReadsBackAsWhatWasWrittenAndNotesRoundTrip()
    {
        var s = new DynamicIsland.Services.Settings();
        var notes = new List<DynamicIsland.Services.Note>();
        var src = new AtollSyncSource(() => s, null, () => notes, () => { }, _ => { });
        {
            src.Write(AtollSyncSource.Look, "{\"Glass\":false,\"Roundness\":42,\"TabOrder\":[\"a\",\"b\"]}");
            var back = src.Read(AtollSyncSource.Look);
            Assert.Contains("\"Roundness\":42", back);
            Assert.Contains("\"TabOrder\":[\"a\",\"b\"]", back);
            src.Write(AtollSyncSource.Notes, "[{\"Text\":\"one\",\"Created\":\"2026-12-17T10:00:00\"},{\"Text\":\"two\",\"Created\":\"2026-12-17T11:00:00\"}]");
        }
        Assert.Equal(["one", "two"], notes.Select(n => n.Text));
        Assert.DoesNotContain("PhotoFolder", src.Read(AtollSyncSource.Look));
        Assert.DoesNotContain("Shelf", src.Read(AtollSyncSource.Kept));
    }

    [Fact]
    public void ABadSectionFailsWithoutTouchingAnything()
    {
        var s = new DynamicIsland.Services.Settings { Roundness = 77 };
        var src = new AtollSyncSource(() => s, null, () => [], () => { }, _ => { });
        Assert.ThrowsAny<Exception>(() => src.Write(AtollSyncSource.Look, "[1,2,3]"));
        Assert.Equal(77, s.Roundness);
    }
}
