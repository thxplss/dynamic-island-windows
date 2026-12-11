using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>
/// Spotify's own volume, through Spotify's official Web API (the slider inside the Spotify app, not the Windows mixer).
/// It needs Spotify Premium and an app of the user's own at developer.spotify.com (its Client ID, which is not a secret);
/// the sign-in is the user's, in the browser (authorisation code with PKCE: no secret and no password ever reaches this
/// program). The refresh token is kept encrypted for this Windows user next to the settings.
/// </summary>
public static class SpotifyApi
{
    public const int CallbackPort = 47814;
    public static string RedirectUri => $"http://127.0.0.1:{CallbackPort}/callback";
    private const string Scopes = "user-read-playback-state user-modify-playback-state";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly object Gate = new();
    private static string _access = "", _refresh = "";
    private static DateTime _accessUntil;
    private static bool _loaded;

    public static string ClientId => Settings.Current.SpotifyClientId.Trim();
    public static bool Connected { get { Load(); return ClientId.Length > 0 && _refresh.Length > 0; } }

    /// <summary>The volume of the device Spotify plays on now, 0..1 (null: not known yet).</summary>
    public static double? Volume { get; private set; }
    /// <summary>What to tell the person in Settings.</summary>
    public static string Status { get; private set; } = "";
    public static event Action? Changed;

    private static string TokenFile => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "spotify.json");

    private static void Load()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(TokenFile)) return;
                var sealedText = JsonDocument.Parse(File.ReadAllText(TokenFile)).RootElement.GetProperty("refresh").GetString() ?? "";
                _refresh = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedText), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) { Log.Write("spotify: the saved sign-in can't be read (" + ex.GetType().Name + ")"); _refresh = ""; }
        }
    }

    private static void SaveRefresh(string refresh)
    {
        lock (Gate)
        {
            _refresh = refresh;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
                var sealedText = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(refresh), null, DataProtectionScope.CurrentUser));
                File.WriteAllText(TokenFile, JsonSerializer.Serialize(new { refresh = sealedText }));
            }
            catch (Exception ex) { Log.Write("spotify: sign-in not saved (" + ex.GetType().Name + ")"); }
        }
    }

    public static void Disconnect()
    {
        lock (Gate) { _refresh = ""; _access = ""; _accessUntil = default; Volume = null; }
        try { if (File.Exists(TokenFile)) File.Delete(TokenFile); } catch { /* gone */ }
        Say("");
    }

    private static void Say(string status) { Status = status; Changed?.Invoke(); }

    // ------------------------------------------------------------------ sign-in (authorisation code with PKCE)

    internal static string NewVerifier()
    {
        var bytes = RandomNumberGenerator.GetBytes(48);
        return Base64Url(bytes);   // 64 characters of the unreserved set
    }

    internal static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The query of the browser's return ("/callback?code=…&amp;state=…"): code and state, or the error.</summary>
    internal static (string? Code, string? State, string? Error) ParseCallback(string requestLine)
    {
        // "GET /callback?code=abc&state=xyz HTTP/1.1"
        var parts = requestLine.Split(' ');
        if (parts.Length < 2) return (null, null, "bad request");
        var uri = new Uri("http://127.0.0.1" + parts[1]);
        if (uri.AbsolutePath != "/callback") return (null, null, "bad path");
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return (q["code"], q["state"], q["error"]);
    }

    /// <summary>Opens the browser for the sign-in and waits (up to 3 minutes) for it to come back. True when signed in.</summary>
    public static async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        if (ClientId.Length == 0) { Say(L.T("Сначала вставьте Client ID")); return false; }
        var verifier = NewVerifier();
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var url = "https://accounts.spotify.com/authorize?" + string.Join("&",
            $"client_id={Uri.EscapeDataString(ClientId)}", "response_type=code", $"redirect_uri={Uri.EscapeDataString(RedirectUri)}",
            $"scope={Uri.EscapeDataString(Scopes)}", "code_challenge_method=S256", $"code_challenge={Challenge(verifier)}", $"state={state}");

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, CallbackPort);
            listener.Start();
        }
        catch (Exception ex)
        {
            Log.Write("spotify: sign-in port: " + ex.GetType().Name);
            Say(L.F("Порт {0} занят", CallbackPort));
            return false;
        }
        try
        {
            Say(L.T("Откройте браузер и разрешите доступ…"));
            SafeShell.OpenUrl(url);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            string? code = null, error = null;
            while (code == null && error == null)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                client.ReceiveTimeout = 3000;
                using var stream = client.GetStream();
                var buf = new byte[4096];
                int n = await stream.ReadAsync(buf, timeout.Token);
                var first = Encoding.ASCII.GetString(buf, 0, n).Split('\n')[0].TrimEnd('\r');
                var (c, s, err) = ParseCallback(first);
                bool ok = c != null && s == state;
                if (!first.Contains("/callback")) { await Reply(stream, 404, "Not found"); continue; }   // a favicon or the like: wait for the real one
                if (ok) code = c; else error = err ?? "state mismatch";
                await Reply(stream, ok ? 200 : 400, ok ? L.T("Готово: Spotify подключён. Это окно можно закрыть.") : L.T("Не получилось. Закройте это окно и попробуйте ещё раз."));
            }
            if (code == null) { Say(L.T("Spotify отказал: ") + error); return false; }
            var ok2 = await ExchangeAsync(new Dictionary<string, string>
            {
                ["client_id"] = ClientId, ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri, ["code_verifier"] = verifier,
            });
            if (ok2) { Say(L.T("Подключено")); _ = RefreshAsync(); }
            return ok2;
        }
        catch (OperationCanceledException) { Say(L.T("Время вышло: вход не завершён")); return false; }
        catch (Exception ex) { Log.Write("spotify: sign-in: " + ex.GetType().Name + ": " + ex.Message); Say(L.T("Не получилось: ") + ex.GetType().Name); return false; }
        finally { listener.Stop(); }
    }

    private static async Task Reply(NetworkStream stream, int status, string text)
    {
        var body = $"<!doctype html><meta charset=utf-8><body style=\"font:16px Segoe UI;background:#111;color:#eee;padding:40px\">{System.Net.WebUtility.HtmlEncode(text)}";
        var head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head + body));
    }

    private static async Task<bool> ExchangeAsync(Dictionary<string, string> form)
    {
        using var resp = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) { Log.Write("spotify: token " + (int)resp.StatusCode); Say(L.T("Spotify не принял вход (проверьте Client ID и адрес возврата)")); return false; }
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        lock (Gate)
        {
            _access = root.GetProperty("access_token").GetString() ?? "";
            _accessUntil = DateTime.UtcNow.AddSeconds(Math.Max(60, root.GetProperty("expires_in").GetInt32() - 60));
        }
        if (root.TryGetProperty("refresh_token", out var r) && r.GetString() is { Length: > 0 } rt) SaveRefresh(rt);
        return true;
    }

    private static async Task<string?> AccessAsync()
    {
        if (!Connected) return null;
        lock (Gate) if (_access.Length > 0 && DateTime.UtcNow < _accessUntil) return _access;
        string refresh;
        lock (Gate) refresh = _refresh;
        try
        {
            if (!await ExchangeAsync(new Dictionary<string, string> { ["client_id"] = ClientId, ["grant_type"] = "refresh_token", ["refresh_token"] = refresh })) return null;
            lock (Gate) return _access;
        }
        catch (Exception ex) { Log.Write("spotify: refresh: " + ex.GetType().Name); return null; }
    }

    // ------------------------------------------------------------------ the volume

    private static async Task<HttpResponseMessage?> CallAsync(HttpMethod method, string path)
    {
        var token = await AccessAsync();
        if (token == null) return null;
        using var req = new HttpRequestMessage(method, "https://api.spotify.com/v1" + path);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        try { return await Http.SendAsync(req); }
        catch (Exception ex) { Log.Write("spotify: " + ex.GetType().Name); return null; }
    }

    /// <summary>Looks at what plays where: the volume of the active device.</summary>
    public static async Task RefreshAsync()
    {
        using var resp = await CallAsync(HttpMethod.Get, "/me/player");
        if (resp == null) return;
        if (resp.StatusCode == HttpStatusCode.NoContent) { Volume = null; Say(L.T("Подключено, но Spotify сейчас нигде не играет")); return; }
        if (!resp.IsSuccessStatusCode) { Say(Describe(resp.StatusCode)); return; }
        try
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("device", out var d) && d.TryGetProperty("volume_percent", out var v) && v.ValueKind == JsonValueKind.Number)
            {
                var vol = v.GetInt32() / 100.0;
                // right after our own change the answer may still be the old one: keep what was just set
                if (DateTime.UtcNow - _setAt > TimeSpan.FromSeconds(3)) Volume = vol;
                Say(L.F("Подключено · {0}", d.TryGetProperty("name", out var n) ? n.GetString() : "Spotify"));
            }
        }
        catch (Exception ex) { Log.Write("spotify: read: " + ex.GetType().Name); }
    }

    private static string Describe(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized => L.T("Нужно войти заново"),
        HttpStatusCode.Forbidden => L.T("Spotify не разрешил: нужен Premium"),
        HttpStatusCode.TooManyRequests => L.T("Spotify просит подождать"),
        _ => L.F("Spotify ответил {0}", (int)code),
    };

    private static DateTime _setAt;
    private static int _pending = -1;
    private static int _sending;

    /// <summary>Moves Spotify's slider. Many calls a second collapse into one every 250 ms: the last value wins.</summary>
    public static void SetVolume(double value)
    {
        int pct = (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
        Volume = pct / 100.0;
        _setAt = DateTime.UtcNow;
        Interlocked.Exchange(ref _pending, pct);
        if (Interlocked.Exchange(ref _sending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    int p = Interlocked.Exchange(ref _pending, -1);
                    if (p < 0) break;
                    using var resp = await CallAsync(HttpMethod.Put, $"/me/player/volume?volume_percent={p}");
                    if (resp != null && !resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NoContent)
                        Say(resp.StatusCode == HttpStatusCode.NotFound ? L.T("Spotify сейчас нигде не играет") : Describe(resp.StatusCode));
                    await Task.Delay(250);
                }
            }
            finally { Interlocked.Exchange(ref _sending, 0); }
        });
    }

    // ------------------------------------------------------------------ looking now and then

    private static Timer? _timer;

    /// <summary>Every 5 seconds, while Spotify runs and the island is signed in: the volume as Spotify has it.</summary>
    public static void Start()
    {
        _timer ??= new Timer(async _ =>
        {
            try
            {
                if (!Connected || System.Diagnostics.Process.GetProcessesByName("Spotify").Length == 0) return;
                await RefreshAsync();
            }
            catch (Exception ex) { Log.Write("spotify: poll: " + ex.GetType().Name); }
        }, null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5));
    }
}
