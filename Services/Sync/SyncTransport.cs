using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services.Sync;

/// <summary>
/// The listening side: a minimal HTTP server (one POST, /atoll-sync) on the Tailscale address only, so only the PCs of the tailnet
/// can reach it at all; every request must also be signed with the pairing code and fresh.
/// </summary>
public sealed class SyncServer : IDisposable
{
    public const int DefaultPort = 47815;
    public const string Path = "/atoll-sync";
    private const int MaxBody = 4 * 1024 * 1024;

    private readonly SyncNode _node;
    private readonly byte[] _key;
    private readonly string _device;
    private readonly Action<string>? _log;
    private TcpListener? _listener;
    private CancellationTokenSource? _stop;

    public int Port { get; private set; }

    public SyncServer(SyncNode node, byte[] key, string device, Action<string>? log = null)
    {
        _node = node;
        _key = key;
        _device = device;
        _log = log;
    }

    public void Start(IPAddress bind, int port = DefaultPort)
    {
        _listener = new TcpListener(bind, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _stop = new CancellationTokenSource();
        _ = Task.Run(() => Loop(_stop.Token));
    }

    private async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener!.AcceptTcpClientAsync(ct); }
            catch { return; }
            _ = Task.Run(() => Serve(c, ct), ct);
        }
    }

    private async Task Serve(TcpClient c, CancellationToken ct)
    {
        using (c)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                var stream = c.GetStream();
                var (method, path, headers, body) = await ReadRequest(stream, cts.Token);
                if (method != "POST" || path != Path) { await Respond(stream, 404, "", null, cts.Token); return; }
                headers.TryGetValue("x-atoll-time", out var t);
                headers.TryGetValue("x-atoll-sig", out var sig);
                if (!long.TryParse(t, out var unix) || !SyncAuth.Check(_key, unix, "request", body, sig, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                {
                    _log?.Invoke("a request was refused (wrong code or old)");
                    await Respond(stream, 401, "", null, cts.Token);
                    return;
                }
                var theirs = JsonSerializer.Deserialize<WireMessage>(body) ?? new WireMessage();
                var reply = _node.Exchange(theirs, _device);
                var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply));
                await Respond(stream, 200, "application/json", json, cts.Token, _key);
            }
            catch (Exception ex) { _log?.Invoke("a request failed: " + ex.GetType().Name + ": " + ex.Message); }
        }
    }

    internal static async Task<(string Method, string Path, Dictionary<string, string> Headers, byte[] Body)> ReadRequest(Stream s, CancellationToken ct)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            if (await s.ReadAsync(one, ct) == 0) throw new IOException("closed");
            head.Add(one[0]);
            if (head.Count > 16 * 1024) throw new IOException("header too long");
            int n = head.Count;
            if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n') break;
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(1))
        {
            int i = l.IndexOf(':');
            if (i > 0) headers[l[..i].Trim().ToLowerInvariant()] = l[(i + 1)..].Trim();
        }
        int len = headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out var v) ? v : 0;
        if (len < 0 || len > MaxBody) throw new IOException("body too large");
        var body = new byte[len];
        int got = 0;
        while (got < len)
        {
            int r = await s.ReadAsync(body.AsMemory(got, len - got), ct);
            if (r == 0) throw new IOException("closed in the body");
            got += r;
        }
        return (first[0], first.Length > 1 ? first[1] : "", headers, body);
    }

    private static async Task Respond(Stream s, int code, string type, byte[]? body, CancellationToken ct, byte[]? key = null)
    {
        body ??= [];
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {code} {(code == 200 ? "OK" : code == 401 ? "Unauthorized" : "Not Found")}\r\n");
        if (type != "") sb.Append($"Content-Type: {type}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\nConnection: close\r\n");
        if (key != null)
        {
            long unix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            sb.Append($"X-Atoll-Time: {unix}\r\nX-Atoll-Sig: {SyncAuth.Sign(key, unix, "reply", body)}\r\n");
        }
        sb.Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
        await s.WriteAsync(body, ct);
        await s.FlushAsync(ct);
    }

    public void Dispose()
    {
        try { _stop?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
    }
}

/// <summary>The asking side: sends what this PC has, takes what the other had newer.</summary>
public static class SyncClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>One exchange. Throws when the other PC cannot be reached or does not accept the code.</summary>
    public static async Task ExchangeAsync(SyncNode node, byte[] key, string device, string host, int port, CancellationToken ct = default)
    {
        var offer = node.Offer(device);
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(offer));
        long unix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{host}:{port}{SyncServer.Path}") { Content = new ByteArrayContent(body) };
        req.Headers.Add("X-Atoll-Time", unix.ToString());
        req.Headers.Add("X-Atoll-Sig", SyncAuth.Sign(key, unix, "request", body));
        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("the other PC does not accept the pairing code");
        resp.EnsureSuccessStatusCode();
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        resp.Headers.TryGetValues("X-Atoll-Time", out var t);
        resp.Headers.TryGetValues("X-Atoll-Sig", out var sig);
        if (!long.TryParse(t?.FirstOrDefault(), out var ru) || !SyncAuth.Check(key, ru, "reply", bytes, sig?.FirstOrDefault(), DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            throw new InvalidOperationException("the answer is not signed with our pairing code");
        node.Take(JsonSerializer.Deserialize<WireMessage>(bytes) ?? new WireMessage());
    }
}
