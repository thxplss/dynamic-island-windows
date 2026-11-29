using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>
/// Battery of phones and tablets sent over the home Wi-Fi. The device (an iPhone shortcut, an Android automation app)
/// opens http://PC:47812/battery?token=…&amp;name=iPhone&amp;level=82&amp;charging=1 and the island shows it under
/// "Device battery". A plain TCP listener (HttpListener would need administrator rights for a LAN address);
/// every request needs the secret token from Settings, anything else gets 403.
/// </summary>
public static class PhoneBattery
{
    public const int Port = 47812;

    public sealed record Reading(string Name, int Percent, bool Charging, DateTime At);

    private static readonly ConcurrentDictionary<string, Reading> _devices = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _fileLock = new();
    private static TcpListener? _listener;
    private static string _token = "";

    /// <summary>Kept for a few days: an old reading is still worth seeing, a forgotten device goes away.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(3);

    internal static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland", "phones.json");

    /// <summary>Something new arrived (called on a pool thread).</summary>
    public static event Action? Changed;

    public static bool Listening => _listener != null;

    public static IReadOnlyList<Reading> Devices =>
        _devices.Values.Where(d => DateTime.Now - d.At < KeepFor).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>A new random token: 8 letters and digits, easy to type into a phone.</summary>
    public static string NewToken()
    {
        const string abc = "abcdefghjkmnpqrstuvwxyz23456789";
        return string.Concat(Enumerable.Range(0, 8).Select(_ => abc[RandomNumberGenerator.GetInt32(abc.Length)]));
    }

    public static void Start(string token)
    {
        if (_listener != null || string.IsNullOrEmpty(token)) return;
        _token = token;
        Load();
        try
        {
            var l = new TcpListener(IPAddress.Any, Port);
            l.Start();
            _listener = l;
            _ = Task.Run(() => AcceptLoop(l));
            Log.Write($"phones: listening on port {Port}");
        }
        catch (Exception e) { Log.Write("phones: can't listen: " + e.Message); }
    }

    public static void Stop()
    {
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    public static void Forget(string name)
    {
        if (_devices.TryRemove(name, out _)) Save();
    }

    /// <summary>The address to type into the phone, with this PC's address on the home network.</summary>
    public static string Address(string token) => $"http://{LocalIp() ?? "IP-ПК"}:{Port}/battery?token={token}";

    private static async Task AcceptLoop(TcpListener l)
    {
        while (true)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(); }
            catch { return; }   // stopped
            _ = Task.Run(() => Serve(c));
        }
    }

    private static async Task Serve(TcpClient c)
    {
        using (c)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var s = c.GetStream();
                // only the first line matters: GET /battery?… HTTP/1.1
                var buf = new byte[8192];
                int n = 0;
                while (n < buf.Length)
                {
                    int r = await s.ReadAsync(buf.AsMemory(n), cts.Token);
                    if (r == 0) break;
                    n += r;
                    if (Array.IndexOf(buf, (byte)'\n', 0, n) >= 0) break;
                }
                string first = Encoding.UTF8.GetString(buf, 0, n).Split('\n')[0].Trim();
                var (status, body) = Handle(first, _token, DateTime.Now, out var reading);
                if (reading != null)
                {
                    _devices[reading.Name] = reading;
                    Save();
                    Changed?.Invoke();
                }
                var bytes = Encoding.UTF8.GetBytes(body);
                var head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await s.WriteAsync(head, cts.Token);
                await s.WriteAsync(bytes, cts.Token);
            }
            catch { /* a broken or slow request: nothing to answer */ }
        }
    }

    /// <summary>Answer one request line. Pure: no network, no files (for the tests).</summary>
    internal static (string Status, string Body) Handle(string requestLine, string token, DateTime now, out Reading? reading)
    {
        reading = null;
        var parts = requestLine.Split(' ');
        if (parts.Length < 2 || (parts[0] != "GET" && parts[0] != "POST")) return ("400 Bad Request", "bad request");
        var target = parts[1];
        int q = target.IndexOf('?');
        string path = q >= 0 ? target[..q] : target;
        if (!path.Equals("/battery", StringComparison.OrdinalIgnoreCase)) return ("404 Not Found", "not found");

        var args = ParseQuery(q >= 0 ? target[(q + 1)..] : "");
        if (string.IsNullOrEmpty(token) || !args.TryGetValue("token", out var t) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(t), Encoding.UTF8.GetBytes(token)))
            return ("403 Forbidden", "wrong token");

        if (!args.TryGetValue("level", out var lv) || ParseLevel(lv) is not int percent) return ("400 Bad Request", "level?");
        string name = args.TryGetValue("name", out var nm) ? nm.Trim() : "";
        if (name.Length == 0) name = "Phone";
        if (name.Length > 32) name = name[..32];
        bool charging = args.TryGetValue("charging", out var ch) && ParseBool(ch);
        reading = new Reading(name, percent, charging, now);
        return ("200 OK", "OK");
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string k = Uri.UnescapeDataString((eq >= 0 ? pair[..eq] : pair).Replace('+', ' '));
            string v = eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')) : "";
            d[k] = v;
        }
        return d;
    }

    /// <summary>"82", "82.0", "82%", "0.82" (a fraction, as some apps send it) → 82.</summary>
    internal static int? ParseLevel(string s)
    {
        s = s.Trim().TrimEnd('%').Replace(',', '.');
        if (!double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return null;
        if (v > 0 && v < 1 && s.Contains('.')) v *= 100;
        if (v < 0 || v > 100) return null;
        return (int)Math.Round(v);
    }

    /// <summary>Shortcuts sends Yes/No (or the phone's own language), other apps true/false or 1/0.</summary>
    internal static bool ParseBool(string s) =>
        s.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "y" or "on" or "charging" or "так" or "да" or "full";

    private static string? LocalIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = ni.GetIPProperties();
                if (!p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
                var a = p.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                if (a != null) return a.Address.ToString();
            }
        }
        catch { }
        return null;
    }

    private static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var list = JsonSerializer.Deserialize<List<Reading>>(File.ReadAllText(FilePath)) ?? [];
            foreach (var r in list) _devices[r.Name] = r;
        }
        catch (Exception e) { Log.Write("phones: load: " + e.Message); }
    }

    private static void Save()
    {
        lock (_fileLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Devices));
            }
            catch (Exception e) { Log.Write("phones: save: " + e.Message); }
        }
    }
}
