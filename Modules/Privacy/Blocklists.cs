using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>An adlist (blocklist URL) the user subscribes to.</summary>
public sealed class Adlist
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string Comment { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Count { get; set; }
    public DateTime? UpdatedUtc { get; set; }
    public string? Error { get; set; }
}

/// <summary>An allow or deny entry: exact name, wildcard (name and all subdomains) or regular expression.</summary>
public sealed class DomainRule
{
    public string Id { get; set; } = "";
    /// <summary>allow or deny.</summary>
    public string Type { get; set; } = "deny";
    /// <summary>exact, wildcard or regex.</summary>
    public string Kind { get; set; } = "exact";
    public string Value { get; set; } = "";
    public string Comment { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime AddedUtc { get; set; }
}

/// <summary>What the filter decided for a name.</summary>
internal enum FilterVerdict { None, Blocked, BlockedByRule, AllowedByRule, AllowedByList }

/// <summary>
/// An immutable snapshot of every rule, swapped atomically when adlists or rules change, so the proxy never
/// locks. Order: allow rules, then deny rules, then list exceptions, then gravity. Gravity entries match
/// the name and its subdomains ("ads.example.com" also blocks "x.ads.example.com").
/// </summary>
internal sealed class FilterSnapshot
{
    public static readonly FilterSnapshot Empty = new(new(), new(), Array.Empty<DomainRule>());

    private readonly HashSet<string> _gravity;
    private readonly HashSet<string> _listAllowed;
    private readonly HashSet<string> _allowExact = new(StringComparer.Ordinal), _denyExact = new(StringComparer.Ordinal);
    private readonly HashSet<string> _allowWild = new(StringComparer.Ordinal), _denyWild = new(StringComparer.Ordinal);
    private readonly Regex[] _allowRegex, _denyRegex;

    public FilterSnapshot(HashSet<string> gravity, HashSet<string> listAllowed, IEnumerable<DomainRule> rules)
    {
        _gravity = gravity;
        _listAllowed = listAllowed;
        var allowRx = new List<Regex>();
        var denyRx = new List<Regex>();
        foreach (var r in rules.Where(r => r.Enabled && r.Value.Length > 0))
        {
            bool allow = r.Type == "allow";
            switch (r.Kind)
            {
                case "regex":
                    if (TryRegex(r.Value, out var rx, out _)) (allow ? allowRx : denyRx).Add(rx!);
                    break;
                case "wildcard":
                    (allow ? _allowWild : _denyWild).Add(r.Value);
                    break;
                default:
                    (allow ? _allowExact : _denyExact).Add(r.Value);
                    break;
            }
        }
        _allowRegex = allowRx.ToArray();
        _denyRegex = denyRx.ToArray();
    }

    public int Count => _gravity.Count;

    public FilterVerdict Check(string name)
    {
        if (name.Length == 0) return FilterVerdict.None;
        if (_allowExact.Contains(name) || MatchesSuffix(_allowWild, name, true) || AnyRegex(_allowRegex, name)) return FilterVerdict.AllowedByRule;
        if (_denyExact.Contains(name) || MatchesSuffix(_denyWild, name, true) || AnyRegex(_denyRegex, name)) return FilterVerdict.BlockedByRule;
        if (_gravity.Count == 0) return FilterVerdict.None;
        if (MatchesSuffix(_listAllowed, name, false)) return FilterVerdict.AllowedByList;
        return MatchesSuffix(_gravity, name, false) ? FilterVerdict.Blocked : FilterVerdict.None;
    }

    private static bool AnyRegex(Regex[] list, string name)
    {
        foreach (var rx in list)
        {
            try { if (rx.IsMatch(name)) return true; }
            catch (RegexMatchTimeoutException) { }
        }
        return false;
    }

    /// <summary>True if the name or a parent domain is in the set (never the bare TLD unless allowed).</summary>
    private static bool MatchesSuffix(HashSet<string> set, string name, bool allowTld)
    {
        if (set.Count == 0) return false;
        string current = name;
        while (true)
        {
            if (set.Contains(current)) return true;
            int dot = current.IndexOf('.');
            if (dot < 0) return false;
            current = current[(dot + 1)..];
            if (!allowTld && current.IndexOf('.') < 0) return false;
        }
    }

    public static bool TryRegex(string pattern, out Regex? regex, out string? error)
    {
        regex = null;
        error = null;
        if (pattern.Length > 500) { error = "The expression is too long."; return false; }
        try
        {
            regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(25));
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>Downloads, caches and parses adlists ("gravity").</summary>
internal sealed class Blocklists
{
    /// <summary>Well-known lists offered by default (only StevenBlack is on at first).</summary>
    public static readonly (string Url, string Comment, bool Enabled)[] Defaults =
    {
        ("https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts", "StevenBlack unified hosts (ads + malware)", true),
        ("https://small.oisd.nl/domainswild2", "OISD small (ads, tracking, malware)", false),
        ("https://adguardteam.github.io/AdGuardSDNSFilter/Filters/filter.txt", "AdGuard DNS filter", false)
    };

    public static readonly TimeSpan RefreshAge = TimeSpan.FromDays(7);
    private const long MaxDownloadBytes = 40L * 1024 * 1024;

    private readonly string _folder;

    public Blocklists(string folder)
    {
        _folder = folder;
    }

    public static string IdFor(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url.Trim()));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public static List<Adlist> DefaultAdlists() => Defaults
        .Select(d => new Adlist { Id = IdFor(d.Url), Url = d.Url, Comment = d.Comment, Enabled = d.Enabled }).ToList();

    public static bool IsValidUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

    public string PathFor(string id) => Path.Combine(_folder, id + ".txt");

    public bool NeedsRefresh(Adlist list) =>
        !File.Exists(PathFor(list.Id)) || list.UpdatedUtc == null || DateTime.UtcNow - list.UpdatedUtc.Value > RefreshAge;

    public void Delete(string id)
    {
        try { File.Delete(PathFor(id)); } catch { }
    }

    /// <summary>Downloads a list to its cache file (atomically). Returns (error, domain count).</summary>
    public async Task<(string? Error, int Count)> DownloadAsync(Adlist list, CancellationToken ct)
    {
        if (!IsValidUrl(list.Url)) return ("Not an http(s) address.", 0);
        Directory.CreateDirectory(_folder);
        string tmp = PathFor(list.Id) + ".download";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0");
            using var response = await http.GetAsync(list.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxDownloadBytes) throw new InvalidDataException("The list is too large (over 40 MB).");
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = File.Create(tmp))
            {
                var buffer = new byte[81920];
                long total = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > MaxDownloadBytes) throw new InvalidDataException("The list is too large (over 40 MB).");
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            // Sanity check before replacing a good cached copy: a captive portal page parses to nothing.
            var (blocked, allowed) = ParseFile(tmp);
            if (blocked.Count + allowed.Count == 0) throw new InvalidDataException("No domains found: this does not look like a blocklist.");
            File.Move(tmp, PathFor(list.Id), true);
            return (null, blocked.Count);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            try { File.Delete(tmp); } catch { }
            return (ex is HttpRequestException { StatusCode: { } code } ? $"HTTP {(int)code}" : ex.Message, 0);
        }
    }

    /// <summary>Parses a cached list: (blocked domains, allowed exceptions).</summary>
    public (HashSet<string> Blocked, HashSet<string> Allowed) Load(string id)
    {
        var path = PathFor(id);
        try
        {
            return File.Exists(path) ? ParseFile(path) : (new HashSet<string>(), new HashSet<string>());
        }
        catch
        {
            return (new HashSet<string>(), new HashSet<string>());
        }
    }

    public static (HashSet<string> Blocked, HashSet<string> Allowed) ParseFile(string path)
    {
        var blocked = new HashSet<string>(StringComparer.Ordinal);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path)) ParseLine(line, blocked, allowed);
        return (blocked, allowed);
    }

    /// <summary>
    /// Understands hosts files ("0.0.0.0 ads.example.com"), plain or wildcard domain lists ("ads.example.com",
    /// "*.ads.example.com") and the DNS subset of Adblock syntax ("||ads.example.com^", "@@||ok.example.com^"),
    /// the formats Pi-hole adlists use. Anything else (cosmetic rules, regexes, rules with modifiers) is ignored.
    /// </summary>
    public static void ParseLine(string raw, HashSet<string> blocked, HashSet<string> allowed)
    {
        var line = raw.AsSpan().Trim();
        if (line.IsEmpty || line[0] is '#' or '!' or '[' or '/') return;
        // Cosmetic and scriptlet rules (example.com##.ad, #@#, #?#, #$#) are not DNS rules.
        if (line.Contains("##", StringComparison.Ordinal) || line.Contains("#@#", StringComparison.Ordinal)
            || line.Contains("#?#", StringComparison.Ordinal) || line.Contains("#$#", StringComparison.Ordinal)) return;
        int hash = line.IndexOf('#');
        if (hash > 0 && line[0] != '|' && line[0] != '@') line = line[..hash].TrimEnd();

        bool exception = false;
        if (line.StartsWith("@@"))
        {
            exception = true;
            line = line[2..];
        }

        if (line.StartsWith("||"))
        {
            line = line[2..];
            int caret = line.IndexOf('^');
            if (caret < 0) return;
            var rest = line[(caret + 1)..];
            // Allow "^" alone or "^$important"; skip rules scoped by other modifiers ($client, $dnstype, ...).
            if (!rest.IsEmpty && !rest.SequenceEqual("|") && !rest.SequenceEqual("$important")) return;
            AddDomain(line[..caret], exception ? allowed : blocked);
            return;
        }
        if (exception) return;

        int space = line.IndexOfAny(' ', '\t');
        if (space > 0)
        {
            // hosts format: address then one or more names.
            var address = line[..space];
            if (!(address.SequenceEqual("0.0.0.0") || address.SequenceEqual("127.0.0.1") || address.SequenceEqual("::") || address.SequenceEqual("::1"))) return;
            foreach (var part in line[space..].ToString().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                AddDomain(part, blocked);
            return;
        }

        if (line.StartsWith("*.")) line = line[2..];
        else if (line.StartsWith(".")) line = line[1..];
        AddDomain(line, blocked);
    }

    private static readonly HashSet<string> NeverBlock = new(StringComparer.Ordinal)
    {
        "localhost", "localhost.localdomain", "local", "broadcasthost", "ip6-localhost", "ip6-loopback",
        "ip6-localnet", "ip6-mcastprefix", "ip6-allnodes", "ip6-allrouters", "ip6-allhosts", "0.0.0.0"
    };

    private static void AddDomain(ReadOnlySpan<char> span, HashSet<string> set)
    {
        span = span.Trim().TrimEnd('.');
        if (span.Length < 3 || span.Length > 253 || span.IndexOf('.') <= 0) return;
        foreach (char c in span)
        {
            if (!(c is >= 'a' and <= 'z' || c is >= 'A' and <= 'Z' || c is >= '0' and <= '9' || c is '-' or '.' or '_')) return;
        }
        string domain = span.ToString().ToLowerInvariant();
        if (NeverBlock.Contains(domain) || domain.Contains("..")) return;
        set.Add(domain);
    }

    /// <summary>Normalises a domain typed by the user (accepts URLs, "*.x.com", "||x.com^"). Null if invalid.</summary>
    public static string? NormalizeUserDomain(string input)
    {
        string s = (input ?? "").Trim().ToLowerInvariant();
        if (s.Contains("://")) s = s[(s.IndexOf("://", StringComparison.Ordinal) + 3)..];
        int slash = s.IndexOfAny(new[] { '/', '?', '#' });
        if (slash >= 0) s = s[..slash];
        int colon = s.LastIndexOf(':');
        if (colon > 0 && s.IndexOf(':') == colon) s = s[..colon];
        s = s.Trim('|', '^', '@').TrimStart('*', '.').TrimEnd('.');
        var set = new HashSet<string>();
        AddDomain(s, set);
        return set.FirstOrDefault();
    }
}
