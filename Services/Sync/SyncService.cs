using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services.Sync;

/// <summary>What is remembered about the pairing: whether it is on, which PC, the code (sealed for this Windows user), and the state of the sections.</summary>
public sealed class SyncConfig
{
    public bool Enabled { get; set; }
    public string Peer { get; set; } = "";
    /// <summary>The pairing code, protected with Windows' data protection for this user (never written as it is).</summary>
    public string SealedKey { get; set; } = "";
    public string Device { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTime LastOk { get; set; }
    public SyncState State { get; set; } = new();
}

/// <summary>
/// Keeps Atoll the same on two PCs of one tailnet. Both listen on their Tailscale address and ask each other every 20 s (at once after
/// a change): whatever was changed later wins, whole sections at a time, and what is replaced is first copied to sync-backups.
/// Nothing leaves the tailnet: only Tailscale addresses (100.64.0.0/10) are listened on and asked.
/// </summary>
public static class SyncService
{
    public const string Fine = "ok", Off = "off", NoTailscale = "no-tailscale", NoPeer = "no-peer", PeerOffline = "peer-offline", WrongCode = "wrong-code", Failed = "failed", Waiting = "waiting";

    private static readonly object Gate = new();
    private static SyncConfig _config = new();
    private static SyncNode? _node;
    private static SyncServer? _server;
    private static IPAddress? _serverIp;
    private static byte[]? _key;
    private static Timer? _timer;
    private static int _busy;
    private static string _lastSaved = "";
    private static System.Windows.Threading.Dispatcher? _ui;
    private static DateTime _askAgainAt = DateTime.MinValue;

    public static string StatusKey { get; private set; } = Off;
    public static string StatusArg { get; private set; } = "";
    public static event Action? StatusChanged;
    /// <summary>Sections the other PC replaced here (on a background thread).</summary>
    public static event Action<IReadOnlyList<string>>? SectionsApplied;

    private static string Folder => Path.GetDirectoryName(Settings.FilePath)!;
    private static string ConfigFile => Path.Combine(Folder, "sync.json");
    private static string BackupFolder => Path.Combine(Folder, "sync-backups");

    public static bool Enabled => _config.Enabled && _key != null;
    public static bool HasCode => !string.IsNullOrEmpty(_config.SealedKey);
    public static string Peer => _config.Peer;
    public static DateTime LastOk => _config.LastOk;

    // ------------------------------------------------------------------ start / stop

    public static void Start(System.Windows.Threading.Dispatcher ui)
    {
        lock (Gate)
        {
            if (_timer != null) return;
            _ui = ui;
            LoadConfig();
            BuildNode();
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(20));
            SetStatus(Enabled ? Waiting : Off);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _timer?.Dispose(); _timer = null;
            _server?.Dispose(); _server = null; _serverIp = null;
        }
    }

    private static void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigFile)) _config = JsonSerializer.Deserialize<SyncConfig>(File.ReadAllText(ConfigFile)) ?? new SyncConfig();
        }
        catch (Exception ex) { Log.Write("sync: the saved pairing can't be read (" + ex.GetType().Name + ")"); _config = new SyncConfig(); }
        _key = null;
        if (HasCode)
        {
            try { _key = ProtectedData.Unprotect(Convert.FromBase64String(_config.SealedKey), null, DataProtectionScope.CurrentUser); }
            catch (Exception ex) { Log.Write("sync: the saved code can't be opened (" + ex.GetType().Name + ")"); _config.SealedKey = ""; _config.Enabled = false; }
        }
    }

    private static void BuildNode()
    {
        _node = null;
        if (_ui == null) return;
        var ui = _ui;
        var source = new AtollSyncSource(onUi: a => ui.InvokeAsync(a).Task);
        _node = new SyncNode(source, _config.State, null, Backup);
        _node.Applied += sections =>
        {
            Log.Write("sync: replaced here by the other PC's: " + string.Join(", ", sections));
            SectionsApplied?.Invoke(sections);
        };
    }

    // ------------------------------------------------------------------ pairing

    /// <summary>This PC makes the code: its data wins the first time. The code is shown to the user to type in on the other PC.</summary>
    public static string CreateCode(string peer)
    {
        lock (Gate)
        {
            var key = SyncAuth.NewKey();
            Pair(key, peer, DateTime.UtcNow);
            return SyncAuth.KeyToCode(key);
        }
    }

    /// <summary>This PC takes the code made on the other one: what differs here is replaced the first time (and kept in sync-backups).</summary>
    public static bool Join(string code, string peer)
    {
        if (!SyncAuth.TryKeyFromCode(code, out var key)) return false;
        lock (Gate) Pair(key, peer, DateTime.MinValue);
        return true;
    }

    private static void Pair(byte[] key, string peer, DateTime initialStamp)
    {
        _key = key;
        _config.Peer = (peer ?? "").Trim();
        _config.SealedKey = Convert.ToBase64String(ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        _config.Enabled = true;
        _config.LastOk = default;
        _config.State = new SyncState { InitialStamp = initialStamp };
        _server?.Dispose(); _server = null; _serverIp = null;
        BuildNode();
        SaveConfig(force: true);
        SetStatus(Waiting);
        Wake();
    }

    public static void SetPeer(string peer)
    {
        lock (Gate) { _config.Peer = (peer ?? "").Trim(); SaveConfig(force: true); }
        Wake();
    }

    public static void SetEnabled(bool on)
    {
        lock (Gate)
        {
            _config.Enabled = on && _key != null;
            if (!_config.Enabled) { _server?.Dispose(); _server = null; _serverIp = null; }
            SaveConfig(force: true);
            SetStatus(_config.Enabled ? Waiting : Off);
        }
        Wake();
    }

    /// <summary>Forgets the pairing: the code and the state go, the data stays as it is.</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            _server?.Dispose(); _server = null; _serverIp = null;
            _key = null;
            _node = null;
            _config = new SyncConfig();
            SaveConfig(force: true);
            SetStatus(Off);
        }
    }

    // ------------------------------------------------------------------ the loop

    public static void Wake() => Task.Run(() => Tick());

    public static async Task SyncNowAsync()
    {
        _askAgainAt = DateTime.MinValue;
        await Task.Run(() => Tick(force: true));
    }

    private static void Tick(bool force = false)
    {
        if (!Enabled || _node == null) { if (StatusKey != Off) SetStatus(Off); return; }
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try { TickAsync(force).GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Write("sync: " + ex.GetType().Name + ": " + ex.Message); SetStatus(Failed, ex.Message); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private static async Task TickAsync(bool force)
    {
        var node = _node!;
        var key = _key!;
        var self = OwnTailscaleAddress();
        if (self == null) { SetStatus(NoTailscale); return; }
        EnsureServer(self, node, key);

        node.Refresh();
        bool changedHere = node.State.Sections.Values.Any(s => s.Stamp > node.State.LastSync);
        if (!force && !changedHere && DateTime.UtcNow - node.State.LastSync < TimeSpan.FromMinutes(2)) { SaveConfig(); return; }
        if (!force && DateTime.UtcNow < _askAgainAt) return;

        if (string.IsNullOrWhiteSpace(_config.Peer)) { SetStatus(NoPeer); return; }
        var peer = ResolvePeer(_config.Peer);
        if (peer == null) { SetStatus(PeerOffline, _config.Peer); _askAgainAt = DateTime.UtcNow.AddSeconds(40); return; }

        try
        {
            await SyncClient.ExchangeAsync(node, key, _config.Device, peer.ToString(), SyncServer.DefaultPort);
            _config.LastOk = DateTime.Now;
            SaveConfig(force: true);
            SetStatus(Fine);
        }
        catch (InvalidOperationException ex)
        {
            Log.Write("sync: " + ex.Message);
            SetStatus(WrongCode);
            _askAgainAt = DateTime.UtcNow.AddMinutes(2);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SocketException or IOException)
        {
            // the other PC is off, or Atoll is not running there: not an error, it is tried again
            SetStatus(PeerOffline, _config.Peer);
            _askAgainAt = DateTime.UtcNow.AddSeconds(40);
        }
    }

    private static void EnsureServer(IPAddress self, SyncNode node, byte[] key)
    {
        lock (Gate)
        {
            if (_server != null && Equals(_serverIp, self)) return;
            _server?.Dispose(); _server = null;
            try
            {
                var s = new SyncServer(node, key, _config.Device, m => Log.Write("sync: " + m));
                s.Start(self);
                _server = s; _serverIp = self;
                Log.Write($"sync: listening on {self}:{SyncServer.DefaultPort} (the Tailscale address only)");
            }
            catch (Exception ex) { Log.Write("sync: can't listen on " + self + ": " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ addresses

    /// <summary>Tailscale's 100.64.0.0/10.</summary>
    internal static bool IsTailscale(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return a.AddressFamily == AddressFamily.InterNetwork && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    internal static IPAddress? OwnTailscaleAddress()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var u in nic.GetIPProperties().UnicastAddresses)
                    if (IsTailscale(u.Address)) return u.Address;
            }
        }
        catch { /* no network information */ }
        return null;
    }

    /// <summary>The other PC: a Tailscale address typed as it is, a name from the tailnet's list, or a name Tailscale's DNS knows. Always a Tailscale address.</summary>
    internal static IPAddress? ResolvePeer(string peer)
    {
        peer = peer.Trim();
        if (IPAddress.TryParse(peer, out var typed)) return IsTailscale(typed) ? typed : null;
        var hit = NetStatus.Latest?.Peers.FirstOrDefault(p =>
            p.Name.Equals(peer, StringComparison.OrdinalIgnoreCase) || p.Dns.StartsWith(peer + ".", StringComparison.OrdinalIgnoreCase));
        if (hit != null)
            return hit.Online && IPAddress.TryParse(hit.Ip, out var ip) && IsTailscale(ip) ? ip : null;
        try { return Dns.GetHostAddresses(peer).FirstOrDefault(IsTailscale); }
        catch { return null; }
    }

    // ------------------------------------------------------------------ files

    private static void Backup(string section, string json)
    {
        Directory.CreateDirectory(BackupFolder);
        File.WriteAllText(Path.Combine(BackupFolder, $"{section}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), json, new UTF8Encoding(false));
        foreach (var old in new DirectoryInfo(BackupFolder).GetFiles(section + "-*.json").OrderByDescending(f => f.Name).Skip(20))
            try { old.Delete(); } catch { /* kept one more */ }
    }

    private static void SaveConfig(bool force = false)
    {
        try
        {
            string text;
            lock (Gate) text = JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true });
            if (!force && text == _lastSaved) return;
            if (Settings.ReadOnly) return;
            Directory.CreateDirectory(Folder);
            var tmp = ConfigFile + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, ConfigFile, overwrite: true);
            _lastSaved = text;
        }
        catch (Exception ex) { Log.Write("sync: the pairing is not saved (" + ex.GetType().Name + ")"); }
    }

    private static void SetStatus(string key, string arg = "")
    {
        if (StatusKey == key && StatusArg == arg) return;
        StatusKey = key; StatusArg = arg;
        Log.Write("sync: " + key + (arg == "" ? "" : " (" + arg + ")"));
        StatusChanged?.Invoke();
    }
}
