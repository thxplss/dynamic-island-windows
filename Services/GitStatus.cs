using System.Diagnostics;
using System.IO;

namespace DynamicIsland.Services;

/// <summary>Where a repository stands: its branch, what is not sent yet (ahead) or not taken yet (behind), what is not committed.</summary>
/// <remarks><see cref="Remote"/> is the origin's address and <see cref="Head"/> the commit the branch is on (for the GitHub checks).</remarks>
public sealed record RepoInfo(string Name, string Path, string Branch, int Ahead, int Behind, int Dirty, bool Ok, string Remote = "", string Head = "");

/// <summary>
/// The git repositories the owner listed, looked at every 30 seconds with plain `git status` (nothing is fetched, so
/// "behind" is as of the last fetch). Only paths that are folders are looked at, and only the user's own `git`.
/// </summary>
public static class GitStatus
{
    public static IReadOnlyList<RepoInfo> Latest { get; private set; } = [];
    /// <summary>Raised on a background thread.</summary>
    public static event Action? Changed;

    private static CancellationTokenSource? _cts;
    private static Func<IReadOnlyList<string>> _repos = () => [];
    private static readonly SemaphoreSlim Wake = new(0);

    public static void Start(Func<IReadOnlyList<string>> repos)
    {
        _repos = repos;
        if (_cts != null) { Poke(); return; }
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(() => Loop(cts.Token));
    }

    public static void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        Latest = [];
    }

    public static void Poke() => Wake.Release();

    private static async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var paths = _repos().Select(p => p.Trim().Trim('"')).Where(p => p.Length > 0 && !p.StartsWith('#')).Distinct().Take(8).ToList();
                var list = await Task.WhenAll(paths.Select(p => Task.Run(() => Read(p), ct)));
                if (ct.IsCancellationRequested) return;
                var changed = !list.SequenceEqual(Latest);
                Latest = list;
                if (changed) Changed?.Invoke();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Write("git status: " + ex.GetType().Name + ": " + ex.Message); }
            try { await Wake.WaitAsync(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static RepoInfo Read(string path)
    {
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        if (name.Length == 0) name = path;
        if (!Directory.Exists(path)) return new RepoInfo(name, path, "", 0, 0, 0, false);
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            foreach (var a in new[] { "-C", path, "--no-optional-locks", "status", "--porcelain=2", "--branch" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return new RepoInfo(name, path, "", 0, 0, 0, false);
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return new RepoInfo(name, path, "", 0, 0, 0, false); }
            if (p.ExitCode != 0) return new RepoInfo(name, path, "", 0, 0, 0, false);
            return Parse(name, path, output.GetAwaiter().GetResult()) with { Remote = Remote(path) };
        }
        catch (Exception ex)
        {
            Log.Write("git status: " + ex.GetType().Name);
            return new RepoInfo(name, path, "", 0, 0, 0, false);
        }
    }

    /// <summary>`git status --porcelain=2 --branch`: "# branch.head x", "# branch.ab +1 -2", then a line for every changed file.</summary>
    internal static RepoInfo Parse(string name, string path, string text)
    {
        string branch = "", head = ""; int ahead = 0, behind = 0, dirty = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("# branch.head ")) branch = line["# branch.head ".Length..];
            else if (line.StartsWith("# branch.oid ")) head = line["# branch.oid ".Length..];
            else if (line.StartsWith("# branch.ab "))
            {
                foreach (var part in line["# branch.ab ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.StartsWith('+') && int.TryParse(part[1..], out var a)) ahead = a;
                    else if (part.StartsWith('-') && int.TryParse(part[1..], out var b)) behind = b;
                }
            }
            else if (line.Length > 0 && !line.StartsWith('#')) dirty++;
        }
        return new RepoInfo(name, path, branch, ahead, behind, dirty, true, "", head == "(initial)" ? "" : head);
    }

    private static readonly Dictionary<string, (string Url, DateTime At)> Remotes = [];

    /// <summary>The origin's address, read again every 10 minutes ("" when there is none).</summary>
    private static string Remote(string path)
    {
        lock (Remotes)
            if (Remotes.TryGetValue(path, out var hit) && DateTime.Now - hit.At < TimeSpan.FromMinutes(10)) return hit.Url;
        string url = "";
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-C", path, "config", "--get", "remote.origin.url" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p != null)
            {
                var output = p.StandardOutput.ReadToEndAsync();
                if (p.WaitForExit(5000)) url = p.ExitCode == 0 ? output.GetAwaiter().GetResult().Trim() : "";
                else try { p.Kill(); } catch { }
            }
        }
        catch { }
        lock (Remotes) Remotes[path] = (url, DateTime.Now);
        return url;
    }
}
