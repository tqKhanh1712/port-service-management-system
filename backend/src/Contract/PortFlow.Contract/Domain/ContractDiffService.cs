using System.Text.Json;
using PortFlow.Contract.Api;

namespace PortFlow.Contract.Domain;
public static class ContractDiffService
{
    public static IReadOnlyList<FieldChange> Diff(string before, string after)
    {
        using var l = JsonDocument.Parse(before);
        using var r = JsonDocument.Parse(after);
        var left = Flatten(l.RootElement);
        var right = Flatten(r.RootElement);
        var result = new List<FieldChange>();
        foreach (var key in left.Keys.Concat(right.Keys).Distinct())
        {
            left.TryGetValue(key, out var a);
            right.TryGetValue(key, out var b);
            bool same = a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number ? a.GetDecimal() == b.GetDecimal() : Text(a) == Text(b);
            if (!same)
                result.Add(new(key, Value(a), Value(b), null, null));
        }

        var oldFiles = Names(l.RootElement);
        var newFiles = Names(r.RootElement);
        var added = newFiles.Except(oldFiles).ToList();
        var removed = oldFiles.Except(newFiles).ToList();
        if (added.Count + removed.Count > 0)
            result.Add(new("attachments", null, null, added, removed));
        return result;
    }

    private static string? Text(JsonElement e) => e.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : e.ToString();
    private static object? Value(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? null : e.Clone();
    private static List<string> Names(JsonElement e) => e.TryGetProperty("attachments", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.ToString()).ToList() : [];
    private static Dictionary<string, JsonElement> Flatten(JsonElement root)
    {
        var f = new Dictionary<string, JsonElement>();
        foreach (var p in root.EnumerateObject())
        {
            if (p.Name == "attachments")
                continue;
            if (p.Name == "services" && p.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in p.Value.EnumerateArray())
                    f[$"services[{s.GetProperty("serviceCode").GetString()}].mandatory"] = s.GetProperty("mandatory");
            }
            else if (p.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var n in p.Value.EnumerateObject())
                    f[p.Name + "." + n.Name] = n.Value;
            }
            else
                f[p.Name] = p.Value;
        }

        return f;
    }
}
