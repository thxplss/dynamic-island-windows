using System.IO;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>One line of the network tile: what it is called, whether it is up (null: not known), and a short detail.</summary>
public sealed record NetItem(string Label, bool? Up, string Detail, string Address = "", string Os = "");

/// <summary>A device of the Tailscale network.</summary>
public sealed record NetPeerInfo(string Name, string Dns, string Ip, string Os, bool Online);

/// <summary>Something that went down or came back.</summary>
public sealed record NetAlert(string Name, bool Up);

public sealed class NetSnapshot
{
    public NetItem? Tailscale { get; init; }
    public NetItem? ZeroTier { get; init; }
    public List<NetItem> Hosts { get; init; } = [];
    /// <summary>The Tailscale peers (for the tooltip and the menu).</summary>
    public List<NetPeerInfo> Peers { get; init; } = [];
    public DateTime At { get; init; } = DateTime.Now;
    public bool Any => Tailscale != null || ZeroTier != null || Hosts.Count > 0;
}

/// <summary>
/// The state of the networks the island's owner works over: Tailscale (its own command line), ZeroTier (its adapter) and
/// a list of hosts to watch — a Tailscale peer by name or address (its own "online"), anything else by ping.
/// One poll every 10 seconds off the UI thread; changes come with short lines the island can say out loud.
/// </summary>
public static class NetStatus
{
    public static NetSnapshot? Latest { get; private set; }
    /// <summary>Raised on a background thread: the new state and what went down or came back (empty on the first poll).</summary>
    public static event Action<NetSnapshot, List<NetAlert>>? Changed;

    private static CancellationTokenSource? _cts;
    private static Func<IReadOnlyList<string>> _hosts = () => [];
    private static readonly SemaphoreSlim Wake = new(0);

    // per watched thing: consecutive failures, whether "lost" was already said, and when
    private static readonly Dictionary<string, (int Fails, bool Said, DateTime SaidAt)> State = [];
    private static bool? _tsUp, _ztUp;
    /// <summary>The first look only learns how things are: a host that is down when the island starts is not news.</summary>
    internal static bool _seeding = true;
    /// <summary>Failed looks in a row (10 s apart) before "lost", and the quiet time after one: a flapping device is told once.</summary>
    private const int LostAfter = 3;
    private static readonly TimeSpan LostCooldown = TimeSpan.FromMinutes(10);
    // the peers seen while Tailscale answered: when it does not (a slow answer, stopped), they are not "down", just not known
    private static readonly HashSet<string> KnownPeers = new(StringComparer.OrdinalIgnoreCase);

    public static void Start(Func<IReadOnlyList<string>> hosts)
    {
        _hosts = hosts;
        if (_cts != null) { Poke(); return; }
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(() => Loop(cts.Token));
    }

    /// <summary>Tests: forget everything learned.</summary>
    internal static void Forget()
    {
        lock (State) State.Clear();
        _seeding = true; _tsUp = _ztUp = null;
        KnownPeers.Clear();
    }

    public static void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        Latest = null;
    }

    /// <summary>Look now (the list of hosts was changed).</summary>
    public static void Poke() => Wake.Release();

    private static async Task Loop(CancellationToken ct)
    {
        bool first = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var alerts = new List<NetAlert>();
                var snap = await TakeAsync(alerts, ct);
                if (ct.IsCancellationRequested) return;
                Latest = snap;
                Changed?.Invoke(snap, first ? [] : alerts);
                first = false;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Write("net status: " + ex.GetType().Name + ": " + ex.Message); }
            try { await Wake.WaitAsync(TimeSpan.FromSeconds(10), ct); }
            catch (OperationCanceledException) { return; }
        }
    }


    private static async Task<NetSnapshot> TakeAsync(List<NetAlert> alerts, CancellationToken ct)
    {
        var (ts, peers) = await Task.Run(ReadTailscale, ct);
        var zt = ReadZeroTier();

        Transition(ref _tsUp, ts?.Up, "Tailscale", alerts);
        Transition(ref _ztUp, zt?.Up, "ZeroTier", alerts);

        bool tsAnswered = ts is { Up: true } || peers.Count > 0;
        foreach (var pe in peers) { KnownPeers.Add(pe.Name); if (pe.Ip.Length > 0) KnownPeers.Add(pe.Ip); }
        var hosts = new List<NetItem>();
        var pings = new List<(string Label, string Host)>();
        var watchedPeers = new List<(string Label, NetPeerInfo Peer)>();
        foreach (var raw in _hosts())
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            string label = line, host = line;
            int eq = line.IndexOf('=');
            if (eq > 0) { label = line[..eq].Trim(); host = line[(eq + 1)..].Trim(); }
            if (host.Length == 0) continue;
            var peer = PickPeer(peers, host);
            if (peer != null) { hosts.Add(Judge(label, peer.Online, "Tailscale", alerts, peer.Ip, peer.Os)); watchedPeers.Add((label, peer)); continue; }
            // Tailscale said nothing this time, and this is one of its devices: not known now, not "down", and never pinged by name
            if (!tsAnswered && KnownPeers.Contains(host)) { hosts.Add(new NetItem(label, null, "Tailscale ?", host)); continue; }
            pings.Add((label, host));
        }
        var results = await Task.WhenAll(pings.Select(async p => (p.Label, p.Host, Result: await PingAsync(p.Host, ct))));
        foreach (var (label, address, (ok, ms)) in results)
        {
            hosts.Add(Judge(label, ok, ok ? $"{ms} ms" : "ping", alerts, address));
            NetHistory.Record(label, ok, ok ? (int)ms : NetHistory.NoMs);
        }

        // Tailscale tells whether a device is there, not how fast: a device that is there is pinged for the time (blocked pings leave it "up", without a time)
        var rtts = await Task.WhenAll(watchedPeers.Select(async w =>
            (w.Label, w.Peer.Online, Rtt: w.Peer.Online && w.Peer.Ip.Length > 0 ? await PingAsync(w.Peer.Ip, ct) : (Ok: false, Ms: 0L))));
        foreach (var (label, online, rtt) in rtts)
            NetHistory.Record(label, online, rtt.Ok ? (int)rtt.Ms : NetHistory.NoMs);
        if (ts != null) NetHistory.Record("Tailscale", ts.Up == true);
        if (zt != null) NetHistory.Record("ZeroTier", zt.Up == true);

        _seeding = false;
        return new NetSnapshot
        {
            Tailscale = ts, ZeroTier = zt, Hosts = hosts,
            Peers = peers,
        };
    }

    /// <summary>The device a watched name means. Two devices can share a host name (the second is then "name-1" in DNS only), and the one that is
    /// there is the one meant: the offline twin must not make a device that is on look lost.</summary>
    internal static NetPeerInfo? PickPeer(IEnumerable<NetPeerInfo> peers, string host) =>
        peers.Where(p => p.Name.Equals(host, StringComparison.OrdinalIgnoreCase) || p.Ip == host
                         || p.Dns.StartsWith(host + ".", StringComparison.OrdinalIgnoreCase))
             .OrderByDescending(p => p.Online).FirstOrDefault();

    private static void Transition(ref bool? was, bool? now, string name, List<NetAlert> alerts)
    {
        if (was != null && now != null && was != now) alerts.Add(new NetAlert(name, now == true));
        if (now != null) was = now;
    }

    /// <summary>
    /// A watched host: "lost" after three failed looks in a row (one lost ping is nothing), at most once in ten minutes, and
    /// never for what was already down when the island started; "back" after one good look, if "lost" was said.
    /// </summary>
    internal static NetItem Judge(string label, bool ok, string detail, List<NetAlert> alerts, string address = "", string os = "")
    {
        lock (State)
        {
            var (fails, said, saidAt) = State.GetValueOrDefault(label);
            if (ok)
            {
                if (said) alerts.Add(new NetAlert(label, true));
                // a "lost" said a moment ago stays on the books: a device that comes and goes is not told again and again
                State[label] = (0, false, saidAt);
            }
            else
            {
                fails++;
                if (_seeding) { fails = LostAfter; said = true; saidAt = DateTime.Now; }   // down already: no news
                else if (fails >= LostAfter && !said)
                {
                    said = true;
                    if (DateTime.Now - saidAt > LostCooldown) { alerts.Add(new NetAlert(label, false)); saidAt = DateTime.Now; }
                    else said = false;   // still in the quiet time: nothing said, so nothing to take back
                }
                State[label] = (fails, said, saidAt);
            }
        }
        return new NetItem(label, ok, detail, address, os);
    }

    private static async Task<(bool Ok, long Ms)> PingAsync(string host, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var r = await ping.SendPingAsync(host, 1500).WaitAsync(ct);
            return (r.Status == IPStatus.Success, r.RoundtripTime);
        }
        catch (OperationCanceledException) { throw; }
        catch { return (false, 0); }
    }

    // ------------------------------------------------------------------ Tailscale

    private static string? TailscaleExe()
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var p = Path.Combine(root, "Tailscale", "tailscale.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static (NetItem? Item, List<NetPeerInfo> Peers) ReadTailscale()
    {
        var exe = TailscaleExe();
        if (exe == null) return (null, []);
        try
        {
            var psi = new ProcessStartInfo(exe, "status --json")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p == null) return (null, []);
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(4000)) { try { p.Kill(); } catch { } return (new NetItem("Tailscale", false, "no answer"), []); }
            using var doc = JsonDocument.Parse(outTask.GetAwaiter().GetResult());
            var root = doc.RootElement;
            string state = root.TryGetProperty("BackendState", out var bs) ? bs.GetString() ?? "" : "";
            var peers = new List<NetPeerInfo>();
            if (root.TryGetProperty("Peer", out var map) && map.ValueKind == JsonValueKind.Object)
                foreach (var pr in map.EnumerateObject())
                {
                    var v = pr.Value;
                    string name = v.TryGetProperty("HostName", out var hn) ? hn.GetString() ?? "" : "";
                    string dns = v.TryGetProperty("DNSName", out var dn) ? dn.GetString() ?? "" : "";
                    string ip = v.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array && ips.GetArrayLength() > 0 ? ips[0].GetString() ?? "" : "";
                    bool online = v.TryGetProperty("Online", out var on) && on.ValueKind == JsonValueKind.True;
                    string os = v.TryGetProperty("OS", out var osv) ? osv.GetString() ?? "" : "";
                    peers.Add(new NetPeerInfo(name, dns, ip, os, online));
                }
            bool up = state == "Running";
            int on2 = peers.Count(x => x.Online);
            string detail = up ? (peers.Count > 0 ? $"{on2}/{peers.Count}" : "") : state switch { "NeedsLogin" => "login", "Stopped" => "off", "" => "?", _ => state.ToLowerInvariant() };
            return (new NetItem("Tailscale", up, detail), peers);
        }
        catch (Exception ex)
        {
            Log.Write("net status: tailscale: " + ex.GetType().Name);
            return (new NetItem("Tailscale", false, "?"), []);
        }
    }

    // ------------------------------------------------------------------ ZeroTier

    private static NetItem? ReadZeroTier()
    {
        try
        {
            var zts = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.Description.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)).ToList();
            if (zts.Count == 0) return null;
            int up = zts.Count(n => n.OperationalStatus == OperationalStatus.Up
                && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                                                                 && !a.Address.ToString().StartsWith("169.254.")));
            return new NetItem("ZeroTier", up > 0, up > 0 ? (up == zts.Count ? "" : $"{up}/{zts.Count}") : "off");
        }
        catch { return null; }
    }
}
