using System.Text.Json;

namespace StateBallot.Core;

/// <summary>
/// Flattens a parsed source record into source columns keyed by JSON path ("mailingAddress.city").
/// Arrays are kept as their raw JSON, and nulls are left out.
/// </summary>
public static class RecordFlattener
{
    public static Dictionary<string, string> Flatten<T>(T record)
    {
        var row = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonSerializer.SerializeToDocument(record);
        AddFields(doc.RootElement, "", row);
        return row;
    }

    private static void AddFields(JsonElement element, string prefix, Dictionary<string, string> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    AddFields(property.Value, prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}", into);
                break;
            case JsonValueKind.Array:
                into[prefix] = element.GetRawText();
                break;
            case JsonValueKind.Null or JsonValueKind.Undefined:
                break;
            default:
                into[prefix] = element.ToString();
                break;
        }
    }
}
