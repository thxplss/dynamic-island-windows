using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicIsland.Services;

/// <summary>
/// The player's own volume slider, not the Windows mixer: Atoll's browser extension (browser-extension/, for
/// Chrome, Edge and the like) and a Spicetify extension inside Spotify (spicetify/atoll-volume.js) connect here over
/// a WebSocket on 127.0.0.1:47813. The island sends {"type":"set-volume","value":0..1}; they move the page's or
/// Spotify's slider and report {"type":"volume","value":…} whenever it moves on their side.
/// Only this PC can connect, and only an extension or Spotify itself: a web page's Origin is refused.
/// </summary>
public static class MediaLink
{
    public const int Port = 47813;
    private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    public sealed class Client
    {
        internal Client(NetworkStream? stream) => Stream = stream;
        internal readonly NetworkStream? Stream;
        internal readonly SemaphoreSlim WriteLock = new(1, 1);
        /// <summary>"browser" or "spotify".</summary>
        public string Kind { get; internal set; } = "";
        /// <summary>The program: "chrome", "msedge", "spotify"…</summary>
        public string App { get; internal set; } = "";
        public double? Volume { get; internal set; }
        public string Site { get; internal set; } = "";
        public DateTime VolumeAt { get; internal set; }
        /// <summary>When the island last moved it.</summary>
        public DateTime SetAt { get; internal set; }
        /// <summary>The island moved it a moment ago: what comes back now is its own echo.</summary>
        public bool JustSet => DateTime.Now - SetAt < EchoWindow;
    }

    internal static readonly TimeSpan EchoWindow = TimeSpan.FromMilliseconds(600);

    private static readonly ConcurrentDictionary<Client, byte> _clients = new();
    private static TcpListener? _listener;
    private static Timer? _ping;
    private static DateTime _loggedOwnAt;

    /// <summary>A client came or went, or reported a volume (on a pool thread).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<Client> Clients => _clients.Keys.Where(c => c.Kind.Length > 0).ToList();

    public static void Start()
    {
        if (_listener != null) return;
        try
        {
            var l = new TcpListener(IPAddress.Loopback, Port);
            l.Start();
            _listener = l;
            _ = Task.Run(() => AcceptLoop(l));
            // a browser's service worker sleeps after 30 s of quiet; a message every 20 s keeps the link up
            _ping = new Timer(_ => { foreach (var c in _clients.Keys) _ = SendAsync(c, "{\"type\":\"ping\"}"); }, null, 20000, 20000);
            Log.Write($"media link: listening on 127.0.0.1:{Port}");
        }
        catch (Exception e) { Log.Write("media link: can't listen: " + e.Message); }
    }

    /// <summary>The link that owns this player's volume, if one is connected: the browser it plays in, or Spotify.</summary>
    public static Client? For(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return null;
        var clients = Clients;
        return clients.FirstOrDefault(c => Matches(appId, c.App))
               ?? (IsBrowser(appId) ? clients.Where(c => c.Kind == "browser").OrderByDescending(c => c.VolumeAt).FirstOrDefault() : null);
    }

    /// <summary>Move the player's own slider. False: nothing connected for it (use the mixer instead).</summary>
    public static bool SetVolume(string appId, double value)
    {
        var c = For(appId);
        if (c == null) return false;
        value = Math.Clamp(value, 0, 1);
        c.Volume = value;
        c.SetAt = c.VolumeAt = DateTime.Now;
        _ = SendAsync(c, "{\"type\":\"set-volume\",\"value\":" + value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}");
        return true;
    }

    // ------------------------------------------------------------------ matching

    private static readonly string[] Browsers = ["chrome", "msedge", "edge", "brave", "opera", "vivaldi", "yandex", "browser", "arc", "thorium"];

    internal static bool IsBrowser(string appId)
    {
        var id = appId.ToLowerInvariant();
        return Browsers.Any(b => id.Contains(b));
    }

    /// <summary>Does the media app id (from Windows: "Chrome", "MSEdge", "Spotify.exe", a Store id…) name this client's program?</summary>
    internal static bool Matches(string appId, string app)
    {
        if (string.IsNullOrEmpty(app)) return false;
        var id = appId.ToLowerInvariant();
        app = app.ToLowerInvariant();
        if (app == "msedge") return id.Contains("msedge") || id.Contains("edge");
        if (app == "browser") return id.Contains("yandex") || id == "browser" || id.StartsWith("browser.");
        return id.Contains(app);
    }

    // ------------------------------------------------------------------ the WebSocket

    private static async Task AcceptLoop(TcpListener l)
    {
        while (true)
        {
            TcpClient tcp;
            try { tcp = await l.AcceptTcpClientAsync(); }
            catch { return; }
            _ = Task.Run(() => Serve(tcp));
        }
    }

    private static async Task Serve(TcpClient tcp)
    {
        using (tcp)
        {
            var s = tcp.GetStream();
            Client? client = null;
            try
            {
                string request = await ReadHeadAsync(s);
                var (status, accept) = Handshake(request);
                if (accept == null)
                {
                    await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    return;
                }
                await s.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"));
                client = new Client(s);
                _clients[client] = 0;

                while (true)
                {
                    var frame = await ReadFrameAsync(s);
                    if (frame == null) break;
                    if (frame.Value.Opcode == 8) { await SendFrameAsync(client, 8, frame.Value.Payload.Take(2).ToArray()); break; }   // closing: answer in kind
                    if (frame.Value.Opcode == 9) { await SendFrameAsync(client, 10, frame.Value.Payload); continue; }   // ping → pong
                    if (frame.Value.Opcode != 1) continue;
                    var text = Encoding.UTF8.GetString(frame.Value.Payload);
                    if (OnMessage(client, text, DateTime.Now)) Changed?.Invoke();
                    // what the player itself says after the island moved it (once in a while: a drag sends many)
                    if (text.Contains("\"own\":true") && DateTime.Now - _loggedOwnAt > TimeSpan.FromSeconds(2))
                    {
                        _loggedOwnAt = DateTime.Now;
                        Log.Write($"media link: {client.App} set to {client.Volume:0.00} on {client.Site}");
                    }
                }
            }
            catch { /* the browser went away */ }
            finally
            {
                if (client != null && _clients.TryRemove(client, out _))
                {
                    if (client.Kind.Length > 0) Log.Write($"media link: {client.App} left");
                    Changed?.Invoke();
                }
            }
        }
    }

    /// <summary>One message from a client. True if something the island shows changed. Pure apart from the client.</summary>
    internal static bool OnMessage(Client c, string json, DateTime now)
    {
        JsonObject? m;
        try { m = JsonNode.Parse(json) as JsonObject; } catch { return false; }
        string type = m?["type"]?.GetValue<string>() ?? "";
        switch (type)
        {
            case "hello":
                c.Kind = m!["kind"]?.GetValue<string>() is "spotify" ? "spotify" : "browser";
                c.App = (m["app"]?.GetValue<string>() ?? c.Kind).ToLowerInvariant();
                if (c.App.Length > 20) c.App = c.App[..20];
                Log.Write($"media link: {c.App} connected ({c.Kind}, {m["version"]?.ToString() ?? "?"})");
                return true;
            case "volume":
                if (m!["value"] is not JsonValue v || !v.TryGetValue(out double value)) return false;
                bool own = m["own"] is JsonValue o && o.TryGetValue(out bool b) && b;
                // the page echoing what the island just set (a dragged slider sends many): the island already shows it
                if (!own && now - c.SetAt < EchoWindow) return false;
                c.Volume = Math.Clamp(value, 0, 1);
                c.Site = m["site"]?.GetValue<string>() ?? c.Site;
                c.VolumeAt = now;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Checks the upgrade request; the Sec-WebSocket-Accept to send, or null with the refusal.</summary>
    internal static (string Status, string? Accept) Handshake(string request)
    {
        var lines = request.Split("\r\n");
        if (lines.Length == 0 || !lines[0].StartsWith("GET ")) return ("400 Bad Request", null);
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) h[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        if (!h.TryGetValue("Upgrade", out var up) || !up.Equals("websocket", StringComparison.OrdinalIgnoreCase) ||
            !h.TryGetValue("Sec-WebSocket-Key", out var key) || key.Length == 0)
            return ("400 Bad Request", null);
        if (!AllowedOrigin(h.GetValueOrDefault("Origin", ""))) return ("403 Forbidden", null);
        return ("101", AcceptFor(key));
    }

    /// <summary>A browser extension or the Spotify app; never a web page (any site could otherwise talk to us).</summary>
    internal static bool AllowedOrigin(string origin) =>
        origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
        origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase) ||
        origin.Equals("https://xpui.app.spotify.com", StringComparison.OrdinalIgnoreCase);

    internal static string AcceptFor(string key) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WsGuid)));

    private static async Task<string> ReadHeadAsync(NetworkStream s)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buf = new byte[8192];
        int n = 0;
        while (n < buf.Length)
        {
            int r = await s.ReadAsync(buf.AsMemory(n, 1), cts.Token);   // byte by byte: nothing after the head may be eaten
            if (r == 0) break;
            n++;
            if (n >= 4 && buf[n - 4] == '\r' && buf[n - 3] == '\n' && buf[n - 2] == '\r' && buf[n - 1] == '\n') break;
        }
        return Encoding.ASCII.GetString(buf, 0, n);
    }

    private static async Task<(int Opcode, byte[] Payload)?> ReadFrameAsync(NetworkStream s)
    {
        var head = new byte[2];
        if (!await ReadExactly(s, head)) return null;
        int opcode = head[0] & 0x0F;
        bool masked = (head[1] & 0x80) != 0;
        long len = head[1] & 0x7F;
        if (len == 126) { var b = new byte[2]; if (!await ReadExactly(s, b)) return null; len = (b[0] << 8) | b[1]; }
        else if (len == 127) { var b = new byte[8]; if (!await ReadExactly(s, b)) return null; len = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(b); }
        if (len > 1 << 16) return null;   // our messages are tiny
        var mask = new byte[4];
        if (masked && !await ReadExactly(s, mask)) return null;
        var payload = new byte[len];
        if (!await ReadExactly(s, payload)) return null;
        if (masked) Unmask(payload, mask);
        return (opcode, payload);
    }

    internal static void Unmask(byte[] payload, byte[] mask)
    {
        for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
    }

    private static async Task<bool> ReadExactly(NetworkStream s, byte[] buf)
    {
        int n = 0;
        while (n < buf.Length)
        {
            int r = await s.ReadAsync(buf.AsMemory(n));
            if (r == 0) return false;
            n += r;
        }
        return true;
    }

    /// <summary>A server frame: final, unmasked.</summary>
    internal static byte[] Frame(int opcode, byte[] payload)
    {
        int extra = payload.Length < 126 ? 0 : payload.Length <= ushort.MaxValue ? 2 : 8;
        var f = new byte[2 + extra + payload.Length];
        f[0] = (byte)(0x80 | opcode);
        if (extra == 0) f[1] = (byte)payload.Length;
        else if (extra == 2) { f[1] = 126; f[2] = (byte)(payload.Length >> 8); f[3] = (byte)payload.Length; }
        else { f[1] = 127; System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(f.AsSpan(2), (ulong)payload.Length); }
        payload.CopyTo(f, 2 + extra);
        return f;
    }

    private static Task SendAsync(Client c, string text) => SendFrameAsync(c, 1, Encoding.UTF8.GetBytes(text));

    private static async Task SendFrameAsync(Client c, int opcode, byte[] payload)
    {
        await c.WriteLock.WaitAsync();
        try { if (c.Stream != null) await c.Stream.WriteAsync(Frame(opcode, payload)); }
        catch { /* gone: Serve cleans up */ }
        finally { c.WriteLock.Release(); }
    }
}
