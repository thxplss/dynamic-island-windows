using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace DynamicIsland.Services;

/// <summary>How much of a Claude plan's limits is used: the 5-hour window and the week, each with when it starts over.</summary>
public sealed record ClaudeLimits(double? FiveHour, DateTime? FiveHourResets, double? Week, DateTime? WeekResets, DateTime At)
{
    /// <summary>The same, with a window whose time has passed left out (it has started over; the next answer says how far).</summary>
    public ClaudeLimits AsOf(DateTime now) => this with
    {
        FiveHour = FiveHourResets is { } f && f <= now ? null : FiveHour,
        FiveHourResets = FiveHourResets is { } f2 && f2 <= now ? null : FiveHourResets,
        Week = WeekResets is { } w && w <= now ? null : Week,
        WeekResets = WeekResets is { } w2 && w2 <= now ? null : WeekResets,
    };

    public bool Any => FiveHour != null || Week != null;
}

/// <summary>
/// Claude Code tells a status line how much of the plan's limits is used (rate_limits, with a Claude subscription, after the
/// session's first answer). Atoll becomes that status line: DynamicIsland.exe --statusline passes the JSON to the island
/// and then runs the status line that was there before, so the terminal looks the same. The island keeps the newest.
/// </summary>
public static class ClaudeUsage
{
    public static ClaudeLimits? Latest { get; private set; }
    /// <summary>Raised on the bridge's thread.</summary>
    public static event Action<ClaudeLimits>? Changed;

    private const string Flag = "--statusline";
    /// <summary>"From 70 %": the pill shows the limits from here.</summary>
    public const double High = 70;

    /// <summary>What the pill shows for the limits now (the bigger of the two), or null.</summary>
    internal static (string Window, double Percent)? PillPick(ClaudeLimits? l, string mode, DateTime now)
    {
        if (mode == "off" || l == null) return null;
        l = l.AsOf(now);
        (string, double)? pick = null;
        if (l.FiveHour is { } h) pick = ("5h", h);
        if (l.Week is { } w && (pick == null || w > pick.Value.Item2)) pick = ("7d", w);
        if (pick == null || mode == "high" && pick.Value.Item2 < High) return null;
        return pick;
    }

    /// <summary>A status line's JSON: the limits in it, or null when it has none (an API key, or before the first answer).</summary>
    internal static ClaudeLimits? Parse(JsonObject json, DateTime now)
    {
        if (json["rate_limits"] is not JsonObject rl) return null;
        static (double?, DateTime?) Window(JsonNode? w)
        {
            if (w is not JsonObject o) return (null, null);
            double? pct = o["used_percentage"] is JsonValue p && p.TryGetValue<double>(out var d) ? Math.Clamp(d, 0, 100) : null;
            DateTime? at = o["resets_at"] is JsonValue r && r.TryGetValue<long>(out var s) && s > 0 ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : null;
            return (pct, at);
        }
        var (h, hAt) = Window(rl["five_hour"]);
        var (w, wAt) = Window(rl["seven_day"]);
        var limits = new ClaudeLimits(h, hAt, w, wAt, now).AsOf(now);
        return limits.Any ? limits : null;
    }

    /// <summary>The bridge got a status line's JSON.</summary>
    internal static void Apply(JsonObject json)
    {
        var limits = Parse(json, DateTime.Now);
        if (limits == null) return;
        Latest = limits;
        Changed?.Invoke(limits);
    }

    // ------------------------------------------------------------------ the status line in ~/.claude/settings.json

    /// <summary>Where the status line that was there before ours is kept, to run it and to put it back.</summary>
    private static string PreviousPath => Path.Combine(Path.GetDirectoryName(ClaudeBridge.TokenPath)!, "statusline-before.json");

    internal static bool IsOurs(string? command) => command != null && command.Contains("DynamicIsland.exe", StringComparison.OrdinalIgnoreCase) && command.Contains(Flag, StringComparison.Ordinal);

    /// <summary>Only the installed app (not the Store one, whose exe can't be started from outside) can be the status line.</summary>
    public static bool CanInstall => ClaudeHooks.UseExe;

    public static bool IsInstalled
    {
        get
        {
            try { return IsOurs(ClaudeHooks.Load()["statusLine"]?["command"]?.GetValue<string>()); }
            catch { return false; }
        }
    }

    public static void Install()
    {
        var root = ClaudeHooks.Load();
        var before = root["statusLine"] as JsonObject;
        if (before != null && !IsOurs(before["command"]?.GetValue<string>()))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreviousPath)!);
            File.WriteAllText(PreviousPath, before.ToJsonString());
        }
        root["statusLine"] = new JsonObject
        {
            ["type"] = "command",
            ["command"] = $"\"{Environment.ProcessPath}\" {Flag}",
            ["padding"] = before?["padding"]?.DeepClone() ?? 0,
        };
        ClaudeHooks.Save(root);
    }

    /// <summary>Puts back the status line that was there before (or none).</summary>
    public static void Uninstall()
    {
        var root = ClaudeHooks.Load();
        if (!IsOurs(root["statusLine"]?["command"]?.GetValue<string>())) return;
        var before = Previous();
        if (before != null) root["statusLine"] = before;
        else root.Remove("statusLine");
        ClaudeHooks.Save(root);
        try { File.Delete(PreviousPath); } catch { }
    }

    private static JsonObject? Previous()
    {
        try { return File.Exists(PreviousPath) ? JsonNode.Parse(File.ReadAllText(PreviousPath)) as JsonObject : null; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ DynamicIsland.exe --statusline

    public static bool IsStatusLine(string[] args) => args.Length > 0 && args[0] == Flag;

    /// <summary>
    /// What Claude Code runs for its status line: the JSON goes to the island (a second at most, and nothing happens if
    /// it isn't running), then the status line that was there before prints what it always did; with none, a short line.
    /// </summary>
    public static int RunStatusLine()
    {
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        string body;
        try
        {
            using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            body = stdin.ReadToEnd();
        }
        catch { return 0; }

        var send = Task.Run(() => Send(body));
        string line = "";
        try
        {
            var before = Previous()?["command"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(before) && !IsOurs(before)) line = RunPrevious(before, body);
            else if (JsonNode.Parse(body) is JsonObject json) line = DefaultLine(json);
        }
        catch (Exception e) { HookRelay.Write("claude", "statusline", e.GetType().Name + ": " + e.Message); }
        stdout.Write(line);
        send.Wait(TimeSpan.FromSeconds(1));
        return 0;
    }

    private static void Send(string body)
    {
        try
        {
            var token = "";
            try { if (File.Exists(ClaudeBridge.TokenPath)) token = File.ReadAllText(ClaudeBridge.TokenPath).Trim(); } catch { }
            if (token.Length == 0) return;
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMilliseconds(900) };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{ClaudeBridge.Port}/usage")
            {
                Content = new StringContent(body, new UTF8Encoding(false), "application/json"),
            };
            request.Headers.Add("X-Island-Token", token);
            using var _ = http.Send(request);
        }
        catch { /* the island is not running: the status line still shows */ }
    }

    /// <summary>The user's own status line, run the way Claude Code runs it (Git Bash, or cmd), with the same JSON.</summary>
    private static string RunPrevious(string command, string body)
    {
        var bash = ClaudeHooks.GitBash();
        var psi = new ProcessStartInfo
        {
            FileName = bash ?? "cmd.exe", UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        if (bash != null) { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(command); }
        else psi.Arguments = $"/d /s /c \"{command}\"";
        using var p = Process.Start(psi);
        if (p == null) return "";
        var output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        try { p.StandardInput.Write(body); p.StandardInput.Close(); } catch (IOException) { }
        if (!p.WaitForExit(5000)) { try { p.Kill(entireProcessTree: true); } catch { } return ""; }
        return output.Result;
    }

    /// <summary>With no status line of its own before: the model, the folder, and the plan's limits.</summary>
    internal static string DefaultLine(JsonObject json)
    {
        var parts = new List<string>();
        if (json["model"]?["display_name"]?.GetValue<string>() is { Length: > 0 } model) parts.Add(model);
        var dir = json["workspace"]?["current_dir"]?.GetValue<string>() ?? json["cwd"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(dir)) parts.Add(dir.TrimEnd('\\', '/').Split('\\', '/')[^1]);   // Git Bash may send either slash
        if (Parse(json, DateTime.Now) is { } l)
        {
            if (l.FiveHour is { } h) parts.Add($"5h {h:0}%");
            if (l.Week is { } w) parts.Add($"7d {w:0}%");
        }
        return string.Join(" · ", parts);
    }
}
