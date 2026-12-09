using System.Text.Json;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Reads the records at a path in a JSON document as rows. The path names the arrays to walk
/// down, separated by dots: "[]" is a root array, "data.candidates[]" the array under
/// data.candidates, "Categories[].Races[].Candidates[]" every candidate of every race of every
/// category.
/// <para>
/// A record's own properties become columns under their JSON names, with nested objects
/// flattened as "address.city". The scalar properties of the objects the path passes through
/// become columns too, named by their full path, e.g. "$.ElectionID" or
/// "$.Categories[].Races[].Name", so each row keeps the race and election it sits in. Values
/// are the JSON text: strings unquoted, numbers and booleans as written, an array as raw JSON,
/// null as null.
/// </para>
/// </summary>
public static class JsonTableReader
{
    public static RawTable Read(string json, string recordPath)
    {
        using var doc = JsonDocument.Parse(json);
        var segments = recordPath.Split('.');

        var rows = new List<Dictionary<string, string?>>();
        Walk(doc.RootElement, segments, 0, "$", new Dictionary<string, string?>(), rows);

        var columns = new List<string>();
        foreach (var key in rows.SelectMany(r => r.Keys))
            if (!columns.Contains(key))
                columns.Add(key);

        // Context columns ("$." paths) after the record's own, in the order they appear.
        columns = [.. columns.Where(c => !c.StartsWith('$')), .. columns.Where(c => c.StartsWith('$'))];
        return new RawTable(
            recordPath == "[]" ? null : recordPath,
            columns,
            rows.Select(r => (IReadOnlyList<string?>)columns.Select(c => r.GetValueOrDefault(c)).ToArray()).ToList());
    }

    private static void Walk(
        JsonElement element, string[] segments, int index, string path,
        Dictionary<string, string?> context, List<Dictionary<string, string?>> rows)
    {
        var segment = segments[index];
        var isArray = segment.EndsWith("[]", StringComparison.Ordinal);
        var name = isArray ? segment[..^2] : segment;

        var target = element;
        if (name.Length > 0)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out target))
                return;
            // The scalars beside the property the path follows, e.g. a race's Name beside its Candidates.
            context = WithScalars(context, element, path, skip: name);
            path = $"{path}.{name}";
        }

        if (!isArray)
        {
            if (index + 1 < segments.Length)
                Walk(target, segments, index + 1, path, context, rows);
            return;
        }

        if (target.ValueKind != JsonValueKind.Array)
            return;
        path += "[]";
        foreach (var item in target.EnumerateArray())
        {
            if (index + 1 < segments.Length)
            {
                Walk(item, segments, index + 1, path, context, rows);
                continue;
            }

            var row = new Dictionary<string, string?>(StringComparer.Ordinal);
            Flatten(item, "", row);
            foreach (var (key, value) in context)
                row.TryAdd(key, value);
            rows.Add(row);
        }
    }

    private static Dictionary<string, string?> WithScalars(Dictionary<string, string?> context, JsonElement obj, string path, string skip)
    {
        var next = new Dictionary<string, string?>(context, StringComparer.Ordinal);
        foreach (var property in obj.EnumerateObject())
            if (property.Name != skip && property.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                next[$"{path}.{property.Name}"] = Text(property.Value);
        return next;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string?> into)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                Flatten(property.Value, prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}", into);
            return;
        }
        into[prefix.Length == 0 ? "(value)" : prefix] = Text(element);
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(),
    };
}
