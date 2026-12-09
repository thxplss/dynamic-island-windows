using System.Text;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class MediaLinkTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0);

    [Fact]
    public void AcceptKeyIsTheOneFromTheWebSocketSpec()
    {
        // RFC 6455, section 1.3
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", MediaLink.AcceptFor("dGhlIHNhbXBsZSBub25jZQ=="));
    }

    private static string Upgrade(string origin) =>
        "GET /atoll HTTP/1.1\r\nHost: 127.0.0.1:47813\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
        $"Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nOrigin: {origin}\r\nSec-WebSocket-Version: 13\r\n\r\n";

    [Theory]
    [InlineData("chrome-extension://abcdefghijklmnop")]
    [InlineData("https://xpui.app.spotify.com")]
    public void LetsTheExtensionsIn(string origin)
    {
        var (_, accept) = MediaLink.Handshake(Upgrade(origin));
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", accept);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost")]
    [InlineData("")]
    public void KeepsWebPagesOut(string origin)
    {
        var (status, accept) = MediaLink.Handshake(Upgrade(origin));
        Assert.Null(accept);
        Assert.StartsWith("403", status);
    }

    [Fact]
    public void ANonUpgradeRequestIsRefused()
    {
        Assert.Null(MediaLink.Handshake("GET / HTTP/1.1\r\nHost: x\r\n\r\n").Accept);
    }

    [Fact]
    public void FramesShortAndLongTexts()
    {
        var shortFrame = MediaLink.Frame(1, Encoding.UTF8.GetBytes("hi"));
        Assert.Equal(new byte[] { 0x81, 2, (byte)'h', (byte)'i' }, shortFrame);
        var longFrame = MediaLink.Frame(1, new byte[300]);
        Assert.Equal(0x81, longFrame[0]);
        Assert.Equal(126, longFrame[1]);
        Assert.Equal(300, (longFrame[2] << 8) | longFrame[3]);
        Assert.Equal(304, longFrame.Length);
    }

    [Fact]
    public void UnmasksWhatTheBrowserSends()
    {
        var mask = new byte[] { 1, 2, 3, 4 };
        var data = Encoding.UTF8.GetBytes("{\"type\":\"pong\"}");
        var masked = data.ToArray();
        MediaLink.Unmask(masked, mask);   // xor both ways
        Assert.NotEqual(data, masked);
        MediaLink.Unmask(masked, mask);
        Assert.Equal(data, masked);
    }

    [Fact]
    public void HelloAndVolumeAreRemembered()
    {
        var c = new MediaLink.Client(null);
        Assert.True(MediaLink.OnMessage(c, "{\"type\":\"hello\",\"kind\":\"browser\",\"app\":\"msedge\",\"version\":\"1.0.0\"}", Now));
        Assert.Equal("browser", c.Kind);
        Assert.Equal("msedge", c.App);
        Assert.True(MediaLink.OnMessage(c, "{\"type\":\"volume\",\"value\":0.35,\"site\":\"www.youtube.com\"}", Now));
        Assert.Equal(0.35, c.Volume);
        Assert.Equal("www.youtube.com", c.Site);
    }

    [Fact]
    public void ThePagesEchoOfTheIslandsOwnDragIsIgnored()
    {
        var c = new MediaLink.Client(null) { SetAt = Now, Volume = 0.6 };
        Assert.False(MediaLink.OnMessage(c, "{\"type\":\"volume\",\"value\":0.58}", Now.AddMilliseconds(200)));
        Assert.Equal(0.6, c.Volume);
        Assert.True(MediaLink.OnMessage(c, "{\"type\":\"volume\",\"value\":0.6,\"own\":true}", Now.AddMilliseconds(200)));
        Assert.True(MediaLink.OnMessage(c, "{\"type\":\"volume\",\"value\":0.2}", Now.AddSeconds(2)));
        Assert.Equal(0.2, c.Volume);
    }

    [Fact]
    public void JunkMessagesChangeNothing()
    {
        var c = new MediaLink.Client(null);
        Assert.False(MediaLink.OnMessage(c, "not json", Now));
        Assert.False(MediaLink.OnMessage(c, "{\"type\":\"volume\",\"value\":\"loud\"}", Now));
        Assert.Null(c.Volume);
    }

    [Theory]
    [InlineData("Chrome", "chrome", true)]
    [InlineData("MSEdge", "msedge", true)]
    [InlineData("Spotify.exe", "spotify", true)]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "spotify", true)]
    [InlineData("Chrome", "msedge", false)]
    [InlineData("Spotify.exe", "chrome", false)]
    public void MatchesThePlayerToItsLink(string appId, string app, bool expected)
    {
        Assert.Equal(expected, MediaLink.Matches(appId, app));
    }
}
