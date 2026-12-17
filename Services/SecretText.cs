using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

/// <summary>
/// Tells whether copied text looks like a secret (an API key, a token, a private key, a password in a line). The clipboard
/// history hides such copies in its list and forgets them after a few minutes. It only has to be right about the clear cases:
/// a word, a sentence, a path, a link or a file hash is never taken for a secret.
/// </summary>
public static class SecretText
{
    /// <summary>How long a secret stays in the clipboard history.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);

    // a token with a well-known prefix: GitHub, GitLab, Slack, OpenAI/Anthropic, AWS, Google, Stripe, npm, Hugging Face, Telegram bots
    private static readonly Regex Known = new(
        @"(?<![A-Za-z0-9])(" +
        @"gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_\-]{16,}|xox[abprs]-[A-Za-z0-9\-]{10,}|" +
        @"sk-[A-Za-z0-9_\-]{20,}|sk_(live|test)_[A-Za-z0-9]{16,}|rk_(live|test)_[A-Za-z0-9]{16,}|" +
        @"AKIA[0-9A-Z]{16}|ASIA[0-9A-Z]{16}|AIza[0-9A-Za-z_\-]{35}|npm_[A-Za-z0-9]{30,}|hf_[A-Za-z0-9]{30,}|" +
        @"\d{8,10}:[A-Za-z0-9_\-]{35})(?![A-Za-z0-9])", RegexOptions.Compiled);

    private static readonly Regex PrivateKey = new(@"-----BEGIN [A-Z ]*PRIVATE KEY( BLOCK)?-----", RegexOptions.Compiled);

    // header.payload.signature, each base64url (a JSON web token)
    private static readonly Regex Jwt = new(@"^eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}$", RegexOptions.Compiled);

    private static readonly Regex Bearer = new(@"\bBearer\s+[A-Za-z0-9._~+/\-]{20,}=*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // user:password@host in a link
    private static readonly Regex UrlCredentials = new(@"[a-z][a-z0-9+.\-]*://[^/\s:@]+:[^/\s@]{3,}@", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // password = value / "token": "value" / api_key: value  (the value is at least 6 characters, not a placeholder)
    private static readonly Regex Assignment = new(
        @"(?i)\b(pass(word|wd)?|pwd|secret|token|api[_\-]?key|apikey|access[_\-]?key|private[_\-]?key|auth)\b[""']?\s*[:=]\s*[""']?([^\s""',;]{6,})",
        RegexOptions.Compiled);

    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
        { "password", "changeme", "example", "xxxxxx", "******", "<password>", "<token>", "your_token", "your_api_key", "null", "undefined", "none" };

    public static bool LooksSecret(string? text) => Kind(text) != null;

    /// <summary>A short name of what it looks like ("ключ", "токен", …) or null when it is not a secret.</summary>
    public static string? Kind(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000) return null;
        var t = text.Trim();

        if (PrivateKey.IsMatch(t)) return "private-key";
        if (Known.IsMatch(t)) return "key";
        if (Jwt.IsMatch(t)) return "token";
        if (Bearer.IsMatch(t)) return "token";
        if (UrlCredentials.IsMatch(t)) return "password";

        var m = Assignment.Match(t);
        if (m.Success)
        {
            var value = m.Groups[3].Value.Trim('"', '\'');
            if (value.Length >= 6 && !Placeholders.Contains(value) && !value.StartsWith("<") && !value.StartsWith("$") && !value.StartsWith("{{")
                && !value.EndsWith("()") && !value.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return "password";
        }

        return LooksLikeRandomToken(t) ? "key" : null;
    }

    /// <summary>One long run of random-looking characters: no spaces, letters and digits mixed, high entropy.</summary>
    private static bool LooksLikeRandomToken(string t)
    {
        if (t.Length < 28 || t.Length > 256) return false;
        if (t.Any(char.IsWhiteSpace)) return false;
        if (t.Contains('\\') || t.Contains("://") || t.StartsWith('/') || t.StartsWith('.') || t.Contains('@')) return false;
        if (Regex.IsMatch(t, "^[0-9a-fA-F]+$")) return false;                 // a hash (md5, sha1, sha256), a commit
        if (!t.Any(char.IsLetter) || !t.Any(char.IsDigit)) return false;
        if (t.Any(c => c > 127)) return false;
        if (t.Count(c => c == '/') > 2 || t.Count(c => c == '.') > 3) return false;   // a path or a domain, not a token
        return Entropy(t) >= 4.0;
    }

    private static double Entropy(string s)
    {
        double h = 0;
        foreach (var g in s.GroupBy(c => c))
        {
            double p = (double)g.Count() / s.Length;
            h -= p * Math.Log2(p);
        }
        return h;
    }

    /// <summary>The text with only its first two characters and its length kept, for a list: "gh••••••••••(40)".</summary>
    public static string Mask(string text)
    {
        var t = text.Trim();
        var head = t.Length >= 6 ? t[..2] : "";
        return head + new string('•', Math.Clamp(t.Length - head.Length, 6, 14)) + $" ({t.Length})";
    }
}
