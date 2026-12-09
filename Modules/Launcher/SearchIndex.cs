using System.IO;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Launcher;

/// <summary>Something the search can open.</summary>
internal sealed class SearchItem
{
    /// <summary>Stable key: "fav:&lt;id&gt;", "app:&lt;hash&gt;", "store:&lt;hash&gt;", "game:&lt;id&gt;", "group:&lt;id&gt;", "url:...", "path:...", "web:...".</summary>
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    /// <summary>favourite, app, store, game, group, url, path, web.</summary>
    public string Kind { get; init; } = "";
    /// <summary>What UserLauncher opens (path, URL, shell: name, launch URI).</summary>
    public string Target { get; init; } = "";
    public string Args { get; init; } = "";
    /// <summary>Shell parsing name or image file for the popup icon.</summary>
    public string IconSource { get; init; } = "";
    /// <summary>URL for the page (icons.local), may be null.</summary>
    public string? IconUrl { get; init; }
    /// <summary>Fallback icon name for the page.</summary>
    public string Glyph { get; init; } = "app-window";
    /// <summary>Extra words to match (exe name, platform).</summary>
    public string Keywords { get; init; } = "";
    public int BaseBoost { get; init; }
    /// <summary>Identity for removing duplicates (e.g. a shortcut's resolved exe); defaults to Target.</summary>
    public string? Dedupe { get; init; }
    /// <summary>Shown because it was used recently (popup default list).</summary>
    public bool IsRecent { get; init; }
    public double Score { get; set; }
}

internal static class SearchRanking
{
    private static readonly Regex UrlLike = new(@"^(https?://\S+|www\.\S+|[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,24}(:\d+)?(/\S*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Score of one text against the query: prefix &gt; word start &gt; initials &gt; contains &gt; in order. 0 = no match.</summary>
    public static double Match(string text, string query)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return 0;
        string t = text.ToLowerInvariant();
        string q = query.ToLowerInvariant();

        if (t == q) return 1000;
        if (t.StartsWith(q, StringComparison.Ordinal)) return 850 - Math.Min(100, t.Length - q.Length);

        // Word starts ("code" in "Visual Studio Code", "studio" ...).
        var words = SplitWords(text);
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i].StartsWith(q, StringComparison.Ordinal)) return 650 - i * 10 - Math.Min(60, words[i].Length - q.Length);
        }

        // Initials ("vsc" -> Visual Studio Code).
        if (q.Length >= 2 && words.Count >= q.Length)
        {
            string initials = string.Concat(words.Select(w => w[0]));
            if (initials.StartsWith(q, StringComparison.Ordinal)) return 560;
        }

        int index = t.IndexOf(q, StringComparison.Ordinal);
        if (index >= 0) return 420 - Math.Min(100, index * 4);

        // Letters in order, tight spans score higher ("ntpd" -> notepad).
        if (q.Length >= 3)
        {
            int pos = -1, first = -1;
            foreach (char c in q)
            {
                pos = t.IndexOf(c, pos + 1);
                if (pos < 0) return 0;
                if (first < 0) first = pos;
            }
            int span = pos - first + 1;
            if (span <= q.Length * 3) return 200 - Math.Min(120, (span - q.Length) * 8);
        }
        return 0;
    }

    private static List<string> SplitWords(string text)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        char prev = '\0';
        foreach (char c in text)
        {
            bool separator = !char.IsLetterOrDigit(c);
            bool camel = char.IsUpper(c) && char.IsLower(prev);
            if ((separator || camel) && current.Length > 0)
            {
                words.Add(current.ToString().ToLowerInvariant());
                current.Clear();
            }
            if (!separator) current.Append(c);
            prev = c;
        }
        if (current.Length > 0) words.Add(current.ToString().ToLowerInvariant());
        return words;
    }

    /// <summary>
    /// Ranks items for a query. Every space-separated term must match the title or keywords.
    /// Recently used items get a boost that fades with age and grows with use count.
    /// </summary>
    public static List<SearchItem> Rank(IEnumerable<SearchItem> items, string query, IReadOnlyDictionary<string, (int Count, DateTime Last)> usage, int max)
    {
        query = (query ?? "").Trim();
        var results = new List<SearchItem>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (query.Length == 0) return results;
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        foreach (var item in items)
        {
            double total = 0;
            bool ok = true;
            for (int i = 0; i < terms.Length; i++)
            {
                double s = Match(item.Title, terms.Length == 1 ? query : terms[i]);
                if (s == 0 && !string.IsNullOrEmpty(item.Keywords)) s = Match(item.Keywords, terms[i]) * 0.55;
                if (s == 0) { ok = false; break; }
                total += s;
            }
            if (!ok) continue;
            // Whole-query prefix beats a multi-term match.
            if (terms.Length > 1) total = Math.Max(total / terms.Length, Match(item.Title, query));

            total += item.BaseBoost + UsageBoost(item, usage);
            item.Score = total;
            results.Add(item);
        }

        var ordered = results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Title.Length)
            .Where(r => r.Target.Length == 0 || seenTargets.Add(r.Kind == "group" ? r.Key : (r.Dedupe ?? r.Target)))
            .Take(max)
            .ToList();

        foreach (var extra in Extras(query))
        {
            if (extra.Kind == "web") ordered.Add(extra);
            else ordered.Insert(0, extra);
        }
        return ordered;
    }

    public static double UsageBoost(SearchItem item, IReadOnlyDictionary<string, (int Count, DateTime Last)> usage)
    {
        if (!usage.TryGetValue(item.Target.ToLowerInvariant(), out var u)) return 0;
        double days = Math.Max(0, (DateTime.UtcNow - u.Last).TotalDays);
        double recency = 160 * Math.Exp(-days / 7);
        double frequency = Math.Min(120, Math.Log(1 + u.Count) * 40);
        return recency + frequency;
    }

    /// <summary>A typed URL or path, and a web search as the last resort.</summary>
    private static IEnumerable<SearchItem> Extras(string query)
    {
        string q = query.Trim();
        if (!q.Contains(' ') && UrlLike.IsMatch(q) && !q.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            string url = q.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? q : "https://" + q;
            yield return new SearchItem
            {
                Key = "url:" + url, Title = "Open " + q, Subtitle = url, Kind = "url", Target = url, Glyph = "globe", Score = 5000
            };
        }
        else if (q.Length > 2 && (q[1] == ':' || q.StartsWith(@"\\", StringComparison.Ordinal) || q.StartsWith('%')))
        {
            string path = Environment.ExpandEnvironmentVariables(q.Trim('"'));
            bool exists = false;
            try { exists = File.Exists(path) || Directory.Exists(path); } catch { }
            if (exists)
            {
                yield return new SearchItem
                {
                    Key = "path:" + path, Title = "Open " + Path.GetFileName(path.TrimEnd('\\')), Subtitle = path, Kind = "path",
                    Target = path, IconSource = path, Glyph = Directory.Exists(path) ? "folder" : "app-window", Score = 5000
                };
            }
        }

        yield return new SearchItem
        {
            Key = "web:" + q, Title = "Search the web for “" + q + "”", Subtitle = "Opens your default browser", Kind = "web",
            Target = "https://www.bing.com/search?q=" + Uri.EscapeDataString(q), Glyph = "search", Score = 0
        };
    }
}
