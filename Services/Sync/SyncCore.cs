using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DynamicIsland.Services.Sync;

/// <summary>What there is to keep the same on two PCs, in named sections; each section is one JSON text.</summary>
public interface ISyncSource
{
    IReadOnlyList<string> Sections { get; }
    /// <summary>The section as it is on this PC (the same text for the same content).</summary>
    string Read(string section);
    /// <summary>Puts the other PC's version in its place.</summary>
    void Write(string section, string json);
}

/// <summary>One section on the wire: when it was last changed (UTC) and its text.</summary>
public sealed class WireSection
{
    public DateTime Stamp { get; set; }
    public string Json { get; set; } = "";
}

public sealed class WireMessage
{
    public string Device { get; set; } = "";
    public Dictionary<string, WireSection> Sections { get; set; } = [];
}

/// <summary>What this PC remembers between runs: for each section the hash of what it last saw and when that changed.</summary>
public sealed class SyncState
{
    public Dictionary<string, SectionState> Sections { get; set; } = [];
    /// <summary>The stamp a section gets when it is first seen: now on the PC that made the pairing code (its data wins the first time), the minimum on the one that entered it.</summary>
    public DateTime InitialStamp { get; set; } = DateTime.MinValue;
    public DateTime LastSync { get; set; }
}

public sealed class SectionState
{
    public string Hash { get; set; } = "";
    public DateTime Stamp { get; set; }
}

/// <summary>
/// The rule of the exchange: a section that was changed later wins as a whole. A stamp is the identity of a version: the same stamp
/// on both sides means the same content, so nothing is copied back and forth. Whatever is replaced is first handed to
/// <c>backup</c>, so no edit is lost for good.
/// </summary>
public sealed class SyncNode
{
    private readonly ISyncSource _source;
    private readonly Func<DateTime> _now;
    private readonly Action<string, string>? _backup;
    private readonly object _gate = new();

    public SyncState State { get; }
    /// <summary>Raised (on whatever thread) after sections were replaced by the other PC's: which ones.</summary>
    public event Action<IReadOnlyList<string>>? Applied;

    public SyncNode(ISyncSource source, SyncState state, Func<DateTime>? now = null, Action<string, string>? backup = null)
    {
        _source = source;
        State = state;
        _now = now ?? (() => DateTime.UtcNow);
        _backup = backup;
    }

    public static string HashOf(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    /// <summary>Looks at every section: one that differs from what was seen last is a change made here, now.</summary>
    public void Refresh()
    {
        lock (_gate) RefreshLocked();
    }

    private void RefreshLocked()
    {
        foreach (var name in _source.Sections)
        {
            var hash = HashOf(_source.Read(name));
            if (!State.Sections.TryGetValue(name, out var s))
                State.Sections[name] = new SectionState { Hash = hash, Stamp = State.InitialStamp };
            else if (s.Hash != hash)
            {
                s.Hash = hash;
                s.Stamp = _now();
            }
        }
    }

    /// <summary>Everything this PC has, for the other one to compare.</summary>
    public WireMessage Offer(string device)
    {
        lock (_gate)
        {
            RefreshLocked();
            var m = new WireMessage { Device = device };
            foreach (var name in _source.Sections) m.Sections[name] = new WireSection { Stamp = State.Sections[name].Stamp, Json = _source.Read(name) };
            return m;
        }
    }

    /// <summary>The other PC's offer arrives: what is newer there is taken, what is newer here is returned for it to take.</summary>
    public WireMessage Exchange(WireMessage theirs, string device)
    {
        var applied = new List<string>();
        WireMessage reply;
        lock (_gate)
        {
            RefreshLocked();
            reply = new WireMessage { Device = device };
            foreach (var name in _source.Sections)
            {
                if (!theirs.Sections.TryGetValue(name, out var t)) continue;      // the other one is an older version without this section
                var mine = State.Sections[name];
                if (t.Stamp > mine.Stamp) { ApplyLocked(name, t); applied.Add(name); }
                else if (mine.Stamp > t.Stamp) reply.Sections[name] = new WireSection { Stamp = mine.Stamp, Json = _source.Read(name) };
            }
            State.LastSync = _now();
        }
        if (applied.Count > 0) Applied?.Invoke(applied);
        return reply;
    }

    /// <summary>The answer to our offer: what the other PC had newer.</summary>
    public void Take(WireMessage reply)
    {
        var applied = new List<string>();
        lock (_gate)
        {
            foreach (var name in _source.Sections)
            {
                if (!reply.Sections.TryGetValue(name, out var t)) continue;
                if (!State.Sections.TryGetValue(name, out var mine) || t.Stamp > mine.Stamp) { ApplyLocked(name, t); applied.Add(name); }
            }
            State.LastSync = _now();
        }
        if (applied.Count > 0) Applied?.Invoke(applied);
    }

    private void ApplyLocked(string name, WireSection t)
    {
        _backup?.Invoke(name, _source.Read(name));      // if this fails nothing is replaced: the exception stops the exchange
        _source.Write(name, t.Json);
        State.Sections[name] = new SectionState { Hash = HashOf(_source.Read(name)), Stamp = t.Stamp };
    }
}

/// <summary>Signs and checks what goes between two PCs (HMAC with the pairing code, and the time against replay).</summary>
public static class SyncAuth
{
    public const int MaxAgeSeconds = 120;

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>The pairing code as shown to the user: the key in Base64, in groups for reading out.</summary>
    public static string KeyToCode(byte[] key) => Convert.ToBase64String(key);

    public static bool TryKeyFromCode(string? code, out byte[] key)
    {
        key = [];
        try
        {
            var k = Convert.FromBase64String((code ?? "").Trim());
            if (k.Length != 32) return false;
            key = k;
            return true;
        }
        catch { return false; }
    }

    public static string Sign(byte[] key, long unixSeconds, string what, byte[] body)
    {
        var head = Encoding.ASCII.GetBytes(unixSeconds + "\n" + what + "\n");
        var all = new byte[head.Length + body.Length];
        head.CopyTo(all, 0);
        body.CopyTo(all, head.Length);
        return Convert.ToBase64String(HMACSHA256.HashData(key, all));
    }

    public static bool Check(byte[] key, long unixSeconds, string what, byte[] body, string? signature, long nowUnix)
    {
        if (Math.Abs(nowUnix - unixSeconds) > MaxAgeSeconds) return false;
        if (string.IsNullOrEmpty(signature)) return false;
        byte[] given;
        try { given = Convert.FromBase64String(signature); } catch { return false; }
        var expected = Convert.FromBase64String(Sign(key, unixSeconds, what, body));
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }
}
