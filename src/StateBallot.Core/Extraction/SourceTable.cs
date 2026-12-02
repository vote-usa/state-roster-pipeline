namespace StateBallot.Core.Extraction;

public enum SourceFormat { Csv, Xlsx, Html, Json, Pdf }

/// <summary>One captured fetch a table's rows came from.</summary>
public sealed record SourceTableFetch(int Seq, string Url, IReadOnlyDictionary<string, string> Keys);

/// <summary>
/// One table read out of a capture exactly as the source has it: the source's own column
/// headers in their order and each cell's text unchanged, with nothing trimmed, renamed,
/// filtered or mapped. Turning these columns into canonical fields is the mapping step's job.
/// <para>
/// Every fetch of a role (one per election, county, page...) lands in the same table. When
/// the fetches carry keys, the table starts with one column per key, named <c>(key)</c>,
/// holding the key of the fetch the row came from, e.g. <c>(type)</c> = "Primary", so a row
/// keeps the context the capture fetched it in.
/// </para>
/// <para>
/// A cell is null when the source has no value there at all (a JSON property that is
/// missing or null, a short CSV or HTML row, a column only another fetch has) and "" when
/// the source has an empty value. A blank header becomes <c>(column N)</c> and a repeated
/// one gets a " (2)", " (3)"... suffix, so every column can be referred to by name.
/// </para>
/// </summary>
public sealed class SourceTable
{
    /// <summary>The capture role the rows came from, e.g. "candidate-list".</summary>
    public required string Role { get; init; }

    /// <summary>Which part of each payload: the worksheet name, the JSON record path, or null for the whole payload.</summary>
    public string? Part { get; init; }

    public required SourceFormat Format { get; init; }
    public required IReadOnlyList<SourceTableFetch> Fetches { get; init; }
    public required IReadOnlyList<string> Columns { get; init; }

    /// <summary>One entry per source row, each aligned with <see cref="Columns"/>.</summary>
    public required IReadOnlyList<IReadOnlyList<string?>> Rows { get; init; }

    /// <summary>"candidate-list", or "candidate-filing-list: Retention" for one part of a payload.</summary>
    public string Name => Part is null ? Role : $"{Role}: {Part}";
}

/// <summary>A reader's output for one payload, before the extractor merges fetches.</summary>
/// <param name="Part">The worksheet or JSON path the rows came from; null for the whole payload.</param>
public sealed record RawTable(string? Part, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows)
{
    /// <summary>Builds a table from header cells and row cells, naming blank and repeated headers.</summary>
    public static RawTable FromCells(string? part, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        var columns = SourceColumnNames.Unique(headers);
        var aligned = rows
            .Select(r => (IReadOnlyList<string?>)Enumerable.Range(0, columns.Count).Select(i => i < r.Count ? r[i] : null).ToArray())
            .ToList();
        return new RawTable(part, columns, aligned);
    }
}

public static class SourceColumnNames
{
    /// <summary>Keeps each header as written, naming a blank one "(column N)" and suffixing repeats " (2)", " (3)"...</summary>
    public static List<string> Unique(IReadOnlyList<string> headers)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>(headers.Count);
        for (var i = 0; i < headers.Count; i++)
        {
            var name = string.IsNullOrWhiteSpace(headers[i]) ? $"(column {i + 1})" : headers[i];
            var candidate = name;
            for (var n = 2; !used.Add(candidate); n++)
                candidate = $"{name} ({n})";
            names.Add(candidate);
        }
        return names;
    }
}
