using System.IO;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>One look at a watched thing: whether it answered and how fast (<see cref="NoMs"/>: no time known).</summary>
public readonly record struct NetSample(DateTime At, bool Up, int Ms);

/// <summary>A time without an answer: from the first look that failed to the first that did (To is null while it lasts).</summary>
public sealed class NetOutage
{
    public string Label { get; set; } = "";
    public DateTime From { get; set; }
    public DateTime? To { get; set; }
}

public sealed record NetSummary(int Count, bool Up, int LastMs, int AvgMs, int MinMs, int MaxMs, double LossPercent);

/// <summary>
/// What the network tile remembers: the last two hours of looks per watched thing (in memory) and the outages (a file, the last 200),
/// so "it was down at 14:20 for three minutes" can still be told after the island restarted.
/// </summary>
public static class NetHistory
{
    public const int NoMs = -1;
    public const int MaxSamples = 720;                 // two hours at one look in ten seconds
    public const int DownAfter = 3;                    // failed looks in a row before it counts as an outage (as NetStatus)
    public const int MaxOutages = 200;

    private sealed class Line
    {
        public readonly List<NetSample> Samples = [];
        public int Fails;
        public DateTime? FirstFail;
        public NetOutage? Open;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Line> Lines = new(StringComparer.OrdinalIgnoreCase);
    private static List<NetOutage> _outages = [];
    private static bool _loaded;

    internal static string FilePath { get; set; } = Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "net-history.json");
    public static event Action? Changed;

    public static void Record(string label, bool up, int ms = NoMs, DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        bool outageChanged = false;
        lock (Gate)
        {
            EnsureLoaded();
            if (!Lines.TryGetValue(label, out var l)) Lines[label] = l = new Line();
            l.Samples.Add(new NetSample(now, up, up ? ms : NoMs));
            if (l.Samples.Count > MaxSamples) l.Samples.RemoveRange(0, l.Samples.Count - MaxSamples);
            if (up)
            {
                if (l.Open != null) { l.Open.To = now; l.Open = null; outageChanged = true; }
                l.Fails = 0; l.FirstFail = null;
            }
            else
            {
                l.Fails++;
                l.FirstFail ??= now;
                if (l.Fails == DownAfter && l.Open == null)
                {
                    l.Open = new NetOutage { Label = label, From = l.FirstFail.Value };
                    _outages.Add(l.Open);
                    if (_outages.Count > MaxOutages) _outages.RemoveRange(0, _outages.Count - MaxOutages);
                    outageChanged = true;
                }
            }
            if (outageChanged) Save();
        }
        if (outageChanged) Changed?.Invoke();
    }

    public static IReadOnlyList<string> Labels
    {
        get { lock (Gate) return Lines.Keys.ToList(); }
    }

    /// <summary>How long ago the oldest look still kept was made (zero when there are none).</summary>
    public static TimeSpan Span(string label, DateTime? now = null)
    {
        lock (Gate)
        {
            if (!Lines.TryGetValue(label, out var l) || l.Samples.Count == 0) return TimeSpan.Zero;
            return (now ?? DateTime.Now) - l.Samples[0].At;
        }
    }

    public static NetSummary? Summary(string label, TimeSpan window, DateTime? now = null)
    {
        lock (Gate)
        {
            if (!Lines.TryGetValue(label, out var l) || l.Samples.Count == 0) return null;
            var from = (now ?? DateTime.Now) - window;
            var s = l.Samples.Where(x => x.At >= from).ToList();
            if (s.Count == 0) return null;
            var ms = s.Where(x => x.Up && x.Ms >= 0).Select(x => x.Ms).ToList();
            int down = s.Count(x => !x.Up);
            return new NetSummary(s.Count, s[^1].Up, s[^1].Up ? s[^1].Ms : NoMs,
                ms.Count > 0 ? (int)Math.Round(ms.Average()) : NoMs, ms.Count > 0 ? ms.Min() : NoMs, ms.Count > 0 ? ms.Max() : NoMs,
                100.0 * down / s.Count);
        }
    }

    /// <summary>The window cut into <paramref name="points"/> equal parts, for a small graph: the average time of the answers in each part,
    /// and a part counts as down when most of its looks failed. A part with no looks is left out of the end it falls on.</summary>
    public static IReadOnlyList<NetSample> Graph(string label, TimeSpan window, int points, DateTime? now = null)
    {
        lock (Gate)
        {
            if (points < 1 || !Lines.TryGetValue(label, out var l)) return [];
            var end = now ?? DateTime.Now;
            var start = end - window;
            var step = window.TotalSeconds / points;
            var result = new List<NetSample>();
            for (int i = 0; i < points; i++)
            {
                var a = start.AddSeconds(i * step);
                var b = start.AddSeconds((i + 1) * step);
                var part = l.Samples.Where(x => x.At >= a && x.At < b).ToList();
                if (part.Count == 0) { result.Add(new NetSample(a, true, NoMs - 1)); continue; }       // NoMs - 1: nothing looked at then
                bool up = part.Count(x => x.Up) * 2 > part.Count;
                var ms = part.Where(x => x.Up && x.Ms >= 0).Select(x => x.Ms).ToList();
                result.Add(new NetSample(a, up, up && ms.Count > 0 ? (int)Math.Round(ms.Average()) : NoMs));
            }
            return result;
        }
    }

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<NetOutage> Outages(string? label = null, int max = 5)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _outages.Where(o => label == null || o.Label.Equals(label, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(o => o.From).Take(max).Select(o => new NetOutage { Label = o.Label, From = o.From, To = o.To }).ToList();
        }
    }

    // ------------------------------------------------------------------ the file

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            var saved = doc.RootElement.TryGetProperty("SavedAt", out var sa) && sa.TryGetDateTime(out var d) ? d : DateTime.Now;
            _outages = doc.RootElement.GetProperty("Outages").Deserialize<List<NetOutage>>() ?? [];
            // one that was still going when the island stopped: it is not known when it ended; it is closed where the file was last written
            foreach (var o in _outages.Where(o => o.To == null)) o.To = saved < o.From ? o.From : saved;
        }
        catch (Exception ex) { Log.Write("net history: unreadable (" + ex.GetType().Name + ")"); _outages = []; }
    }

    private static void Save()
    {
        if (Settings.ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new { SavedAt = DateTime.Now, Outages = _outages }, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Write("net history: not saved (" + ex.GetType().Name + ")"); }
    }

    /// <summary>Tests: forget everything and read the file again next time.</summary>
    internal static void Reset(bool forgetFile = true)
    {
        lock (Gate)
        {
            Lines.Clear();
            _outages = [];
            _loaded = !forgetFile ? false : true;
        }
    }
}
