using System.IO;
using System.Text;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// A tiny parser for Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf, localconfig.vdf):
/// "key" "value" pairs and "key" { ... } blocks. Keys are case-insensitive.
/// </summary>
internal sealed class VdfNode
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string Get(string key) => Values.TryGetValue(key, out var v) ? v : "";

    public long GetLong(string key) => long.TryParse(Get(key), out long v) ? v : 0;

    public VdfNode? Child(string key) => Children.TryGetValue(key, out var c) ? c : null;

    /// <summary>Follows a path of child keys, e.g. Path("Software", "Valve", "Steam", "apps").</summary>
    public VdfNode? Path(params string[] keys)
    {
        VdfNode? node = this;
        foreach (string key in keys)
        {
            node = node?.Child(key);
            if (node == null) return null;
        }
        return node;
    }

    public static VdfNode? Load(string file)
    {
        try
        {
            return Parse(File.ReadAllText(file, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    public static VdfNode Parse(string text)
    {
        var root = new VdfNode();
        var stack = new Stack<VdfNode>();
        stack.Push(root);
        string? pendingKey = null;
        int i = 0;

        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
            }
            else if (c == '{')
            {
                var child = new VdfNode();
                if (pendingKey != null) stack.Peek().Children[pendingKey] = child;
                stack.Push(child);
                pendingKey = null;
                i++;
            }
            else if (c == '}')
            {
                if (stack.Count > 1) stack.Pop();
                pendingKey = null;
                i++;
            }
            else
            {
                string token = c == '"' ? ReadQuoted(text, ref i) : ReadBare(text, ref i);
                if (pendingKey == null)
                {
                    pendingKey = token;
                }
                else
                {
                    stack.Peek().Values[pendingKey] = token;
                    pendingKey = null;
                }
            }
        }
        return root;
    }

    private static string ReadQuoted(string text, ref int i)
    {
        var sb = new StringBuilder();
        i++; // opening quote
        while (i < text.Length && text[i] != '"')
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                char next = text[i + 1];
                sb.Append(next switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', _ => next });
                i += 2;
                continue;
            }
            sb.Append(text[i]);
            i++;
        }
        i++; // closing quote
        return sb.ToString();
    }

    private static string ReadBare(string text, ref int i)
    {
        int start = i;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"') i++;
        if (i == start) i++; // never stall on an odd character
        return text[start..i];
    }
}
