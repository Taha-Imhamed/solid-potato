using System.Text.Json;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>Small JSON helpers that never throw on missing or mistyped properties.</summary>
internal static class Js
{
    public static JsonElement Prop(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    public static JsonElement Path(this JsonElement e, params string[] names)
    {
        foreach (string n in names) e = e.Prop(n);
        return e;
    }

    public static string Str(this JsonElement e, string name) => e.Prop(name) switch
    {
        { ValueKind: JsonValueKind.String } s => s.GetString() ?? "",
        { ValueKind: JsonValueKind.Number } n => n.GetRawText(),
        _ => ""
    };

    public static double Num(this JsonElement e, string name, double fallback = 0)
    {
        var v = e.Prop(name);
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d)) return d;
        return fallback;
    }

    public static IEnumerable<JsonElement> Items(this JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();
}
