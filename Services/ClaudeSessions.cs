namespace DynamicIsland.Services;

public enum SessionState { Working, Waiting, Done }

/// <param name="RunStart">When the present run began (a prompt sent), kept while it waits for the user.</param>
/// <param name="Ran">How long the last run took, once it is done.</param>
public sealed record SessionInfo(string Id, string Project, string Agent, SessionState State, DateTime Since, DateTime Seen, DateTime RunStart = default, TimeSpan Ran = default);

/// <summary>
/// The agent sessions that talk to the island through the hooks: what each is doing now — working (a prompt was sent),
/// waiting for the user (a permission asked, or it has been idle with a question), or done (it stopped). Kept in memory:
/// a session that is quiet for long goes away by itself.
/// </summary>
public static class ClaudeSessions
{
    private static readonly Dictionary<string, SessionInfo> Sessions = [];

    /// <summary>A finished session stays this long, a working or waiting one this long without any word from it.</summary>
    public static readonly TimeSpan KeepDone = TimeSpan.FromMinutes(30), KeepBusy = TimeSpan.FromHours(3);

    /// <summary>Raised on a background thread when anything changed.</summary>
    public static event Action? Changed;

    /// <summary>
    /// <paramref name="evt"/> is the hook's event name, "PermissionAnswered" (a permission was answered: the agent goes
    /// on) or "Gone"; <paramref name="kind"/> the notification type of a "Notification".
    /// </summary>
    public static void Apply(string id, string project, string agent, string evt, string kind = "", DateTime? at = null)
    {
        if (string.IsNullOrEmpty(id)) id = agent + ":" + project;
        var now = at ?? DateTime.Now;
        bool changed;
        lock (Sessions)
        {
            Sessions.TryGetValue(id, out var cur);
            var state = Next(cur?.State, evt, kind);
            if (state == null && evt == "Gone") { changed = Sessions.Remove(id); }
            else if (state == null) { changed = false; if (cur != null) Sessions[id] = cur with { Seen = now }; }
            else
            {
                var since = cur != null && cur.State == state ? cur.Since : now;
                var proj = project.Length > 0 ? project : cur?.Project ?? "";
                var runStart = cur?.RunStart ?? now;
                if (cur == null || (state == SessionState.Working && cur.State == SessionState.Done)) runStart = now;
                var ran = cur?.Ran ?? default;
                if (state == SessionState.Done && cur != null && cur.State != SessionState.Done) ran = now - cur.RunStart;
                var next = new SessionInfo(id, proj, agent, state.Value, since, now, runStart, ran);
                changed = cur == null || cur.State != next.State || cur.Project != next.Project;
                Sessions[id] = next;
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>The state an event leads to (null: it says nothing about the state).</summary>
    internal static SessionState? Next(SessionState? now, string evt, string kind) => evt switch
    {
        "UserPromptSubmit" => SessionState.Working,
        "PermissionRequest" => SessionState.Waiting,
        "PermissionAnswered" => SessionState.Working,
        "Stop" => SessionState.Done,
        "PostToolUse" => SessionState.Working,
        "Notification" when kind is "permission_prompt" or "idle_prompt" or "elicitation_dialog" => SessionState.Waiting,
        _ => null,
    };

    /// <summary>The sessions now, the ones that wait first, then those that work, then the finished; the stale ones are dropped.</summary>
    public static List<SessionInfo> Snapshot(DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        lock (Sessions)
        {
            foreach (var s in Sessions.Values.ToList())
                if (now - s.Seen > (s.State == SessionState.Done ? KeepDone : KeepBusy)) Sessions.Remove(s.Id);
            return Sessions.Values.OrderBy(s => s.State == SessionState.Waiting ? 0 : s.State == SessionState.Working ? 1 : 2).ThenBy(s => s.Project).ToList();
        }
    }

    public static void Clear()
    {
        lock (Sessions) Sessions.Clear();
        Changed?.Invoke();
    }
}
