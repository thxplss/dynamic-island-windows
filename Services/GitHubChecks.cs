using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace DynamicIsland.Services;

/// <summary>What GitHub says about a branch: its newest workflow run and the open pull request it is the head of.</summary>
public sealed record BranchChecks(string RunStatus, string RunConclusion, string RunUrl, string RunName, long RunId,
                                  int PrNumber, string PrUrl, bool PrDraft)
{
    public static readonly BranchChecks None = new("", "", "", "", 0, 0, "", false);

    /// <summary>"running", "ok", "failed", or "" when the branch has no run.</summary>
    public string Ci => RunId == 0 ? ""
        : RunStatus != "completed" ? "running"
        : RunConclusion is "success" or "skipped" or "neutral" ? "ok"
        : RunConclusion is "cancelled" ? "cancelled"
        : "failed";
}

/// <summary>A run that the island saw running and that has now finished.</summary>
public sealed record RunFinished(string Repo, string Branch, string Ci, string Url, string Name);

/// <summary>
/// The newest GitHub Actions run and the open pull request of every listed repository's current branch, for the Git tile.
/// Read with the REST API: with a token (GH_TOKEN / GITHUB_TOKEN, or the GitHub CLI's own `gh auth token`) every 90 s,
/// without one every 10 minutes or more (3 a branch), so the 60 anonymous requests an hour are never used up. Answers that did not change
/// come back as 304 thanks to their ETag. Nothing is written to GitHub.
/// </summary>
public static class GitHubChecks
{
    public static IReadOnlyDictionary<string, BranchChecks> Latest => _latest;
    /// <summary>Raised on a background thread.</summary>
    public static event Action? Changed;
    /// <summary>A run seen running has finished. Raised on a background thread.</summary>
    public static event Action<RunFinished>? Finished;

    private static Dictionary<string, BranchChecks> _latest = [];
    private static CancellationTokenSource? _cts;
    private static readonly SemaphoreSlim Wake = new(0);
    private static readonly Dictionary<string, (string ETag, string Body)> Cache = [];
    private static readonly HttpClient Http = CreateClient();
    private static string? _token;
    private static DateTime _tokenAt = DateTime.MinValue;
    private static DateTime _quietUntil = DateTime.MinValue;
    private static string _lastHeads = "";
    private static DateTime _lastFetch = DateTime.MinValue;

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Atoll-Git");   // GitHub requires a user agent; nothing personal in it
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return http;
    }

    /// <summary>The key of a branch in <see cref="Latest"/>.</summary>
    public static string Key(string slug, string branch) => slug + "@" + branch;

    public static void Start()
    {
        if (_cts != null) { Poke(); return; }
        var cts = _cts = new CancellationTokenSource();
        GitStatus.Changed += OnGitChanged;
        _ = Task.Run(() => Loop(cts.Token));
    }

    public static void Stop()
    {
        GitStatus.Changed -= OnGitChanged;
        _cts?.Cancel();
        _cts = null;
        _latest = [];
    }

    public static void Poke() { if (Wake.CurrentCount == 0) Wake.Release(); }

    /// <summary>A push, a commit or a switch of branch: look at GitHub now rather than at the next turn.</summary>
    private static void OnGitChanged()
    {
        var heads = string.Join("|", GitStatus.Latest.Select(r => r.Remote + "@" + r.Branch + "#" + r.Head + "+" + r.Ahead));
        if (heads == _lastHeads) return;
        _lastHeads = heads;
        Poke();
    }

    private static async Task Loop(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), ct).ContinueWith(_ => { });
        while (!ct.IsCancellationRequested)
        {
            bool anyRunning = false;
            int count = 0;
            try
            {
                if (DateTime.Now >= _quietUntil)
                {
                    if (DateTime.Now - _tokenAt > TimeSpan.FromMinutes(30)) { _token = await Task.Run(ReadToken, ct); _tokenAt = DateTime.Now; }
                    var targets = GitStatus.Latest
                        .Select(r => (Slug: Slug(r.Remote), r.Branch))
                        .Where(t => t.Slug.Length > 0 && t.Branch.Length > 0 && !t.Branch.StartsWith('('))
                        .Distinct().ToList();
                    count = targets.Count;
                    _lastFetch = DateTime.Now;
                    var next = new Dictionary<string, BranchChecks>();
                    foreach (var (slug, branch) in targets)
                    {
                        var key = Key(slug, branch);
                        var now = await ReadBranch(slug, branch, ct) ?? (_latest.TryGetValue(key, out var old) ? old : BranchChecks.None);
                        next[key] = now;
                        if (now.Ci == "running") anyRunning = true;
                        if (_latest.TryGetValue(key, out var before) && before.Ci == "running" && before.RunId == now.RunId && now.Ci is "ok" or "failed")
                            Finished?.Invoke(new RunFinished(slug.Split('/')[1], branch, now.Ci, now.RunUrl, now.RunName));
                    }
                    bool changed = next.Count != _latest.Count || next.Any(kv => !_latest.TryGetValue(kv.Key, out var v) || v != kv.Value);
                    _latest = next;
                    if (changed) Changed?.Invoke();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Write("github checks: " + ex.GetType().Name + ": " + ex.Message); }

            // a run in progress is looked at more often, so its end shows soon
            // without a token two requests a branch must stay well under 60 an hour
            var wait = _token != null ? (anyRunning ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(90))
                                      : TimeSpan.FromMinutes(Math.Max(anyRunning ? 3 : 10, count * 3));
            if (_quietUntil > DateTime.Now) wait = _quietUntil - DateTime.Now;
            try
            {
                // a poke (a push, a new branch) comes in at most every 20 s
                await Wake.WaitAsync(wait, ct);
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
                while (Wake.CurrentCount > 0) await Wake.WaitAsync(ct);
                var least = _token != null ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(3);
                var since = DateTime.Now - _lastFetch;
                if (since < least) await Task.Delay(least - since, ct);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private static async Task<BranchChecks?> ReadBranch(string slug, string branch, CancellationToken ct)
    {
        var b = Uri.EscapeDataString(branch);
        var runs = await Get($"https://api.github.com/repos/{slug}/actions/runs?branch={b}&per_page=1&exclude_pull_requests=true", ct);
        if (runs == null) return null;
        var pulls = await Get($"https://api.github.com/repos/{slug}/pulls?head={Uri.EscapeDataString(slug.Split('/')[0] + ":" + branch)}&state=open&per_page=1", ct);
        return Parse(runs, pulls);
    }

    /// <summary>The newest run from /actions/runs and the first pull request from /pulls (either may be missing).</summary>
    internal static BranchChecks Parse(string runsJson, string? pullsJson)
    {
        string status = "", conclusion = "", url = "", name = ""; long id = 0;
        using (var doc = JsonDocument.Parse(runsJson))
        {
            if (doc.RootElement.TryGetProperty("workflow_runs", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
            {
                var run = list[0];
                id = run.TryGetProperty("id", out var i) && i.TryGetInt64(out var l) ? l : 0;
                status = Str(run, "status");
                conclusion = Str(run, "conclusion");
                url = Str(run, "html_url");
                name = Str(run, "name");
            }
        }
        int number = 0; string prUrl = ""; bool draft = false;
        if (!string.IsNullOrEmpty(pullsJson))
        {
            using var doc = JsonDocument.Parse(pullsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var pr = doc.RootElement[0];
                number = pr.TryGetProperty("number", out var n) && n.TryGetInt32(out var k) ? k : 0;
                prUrl = Str(pr, "html_url");
                draft = pr.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
            }
        }
        // only github.com pages are ever opened from the tile
        if (!SafeShell.IsOnHost(url, ["github.com"])) url = "";
        if (!SafeShell.IsOnHost(prUrl, ["github.com"])) prUrl = "";
        return new BranchChecks(status, conclusion, url, name, id, number, prUrl, draft);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>"owner/repo" from a github.com remote (https, ssh or scp style); "" for anything else.</summary>
    internal static string Slug(string? remote)
    {
        if (string.IsNullOrWhiteSpace(remote)) return "";
        var r = remote.Trim();
        string path;
        if (r.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) path = r["git@github.com:".Length..];
        else if (Uri.TryCreate(r, UriKind.Absolute, out var u) && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                 && u.Scheme is "https" or "http" or "ssh" or "git") path = u.AbsolutePath.TrimStart('/');
        else return "";
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        var parts = path.Trim('/').Split('/');
        if (parts.Length != 2) return "";
        static bool Ok(string s) => s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
        return Ok(parts[0]) && Ok(parts[1]) ? parts[0] + "/" + parts[1] : "";
    }

    private static async Task<string?> Get(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (_token != null) req.Headers.Authorization = new("Bearer", _token);
        if (Cache.TryGetValue(url, out var hit)) req.Headers.TryAddWithoutValidation("If-None-Match", hit.ETag);
        try
        {
            using var res = await Http.SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.NotModified && Cache.TryGetValue(url, out hit)) return hit.Body;
            if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                && res.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0")
            {
                var reset = res.Headers.TryGetValues("X-RateLimit-Reset", out var r) && long.TryParse(r.FirstOrDefault(), out var s)
                    ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : DateTime.Now.AddMinutes(15);
                _quietUntil = reset > DateTime.Now.AddHours(1) ? DateTime.Now.AddHours(1) : reset.AddSeconds(5);
                Log.Write($"github checks: rate limit, quiet until {_quietUntil:HH:mm}");
                return null;
            }
            if (res.StatusCode == HttpStatusCode.Unauthorized && _token != null) { _token = null; _tokenAt = DateTime.Now; return null; }
            if (!res.IsSuccessStatusCode) return null;   // 404: a private repository without a token, or no Actions
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.Headers.ETag is { } etag) { if (Cache.Count > 64) Cache.Clear(); Cache[url] = (etag.ToString(), body); }
            return body;
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>A token from the environment or from the GitHub CLI if it is installed and signed in; null otherwise.</summary>
    private static string? ReadToken()
    {
        foreach (var name in new[] { "GH_TOKEN", "GITHUB_TOKEN" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } t) return t.Trim();
        try
        {
            var psi = new ProcessStartInfo("gh")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            psi.ArgumentList.Add("auth"); psi.ArgumentList.Add("token");
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
            var token = output.GetAwaiter().GetResult().Trim();
            return p.ExitCode == 0 && token.Length > 0 && !token.Contains(' ') ? token : null;
        }
        catch { return null; }   // no GitHub CLI
    }
}
