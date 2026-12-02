using StateBallot.Core.Raw;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Reads a capture's data payloads into <see cref="SourceTable"/>s using a collector's specs.
/// Like normalize it never touches the network. Fetches that saved no payload are skipped.
/// </summary>
public static class SourceTableExtractor
{
    public static List<SourceTable> Extract(CaptureReader capture, IEnumerable<SourceTableSpec> specs)
    {
        var tables = new List<SourceTable>();
        foreach (var spec in specs)
        {
            var parts = new List<(SourceTableFetch Fetch, RawTable Table)>();
            foreach (var fetch in capture.All(spec.Role).Where(f => f.HasPayload))
            {
                var source = new SourceTableFetch(
                    fetch.Entry.Seq, fetch.Url,
                    fetch.Entry.Keys is { } keys ? new SortedDictionary<string, string>(keys) : new SortedDictionary<string, string>());
                foreach (var table in spec.Read(fetch))
                    parts.Add((source, table));
            }

            // Keep the order parts first appear in, e.g. the workbook's sheet order.
            foreach (var group in parts.GroupBy(p => p.Table.Part))
                tables.Add(Merge(spec, group.Key, group.ToList()));
        }
        return tables;
    }

    /// <summary>One table from every fetch's copy of a part, with a "(key)" column per fetch key.</summary>
    private static SourceTable Merge(SourceTableSpec spec, string? part, List<(SourceTableFetch Fetch, RawTable Table)> parts)
    {
        var fetches = parts.Select(p => p.Fetch).Distinct().ToList();
        var keyNames = fetches.SelectMany(f => f.Keys.Keys).Distinct().Order(StringComparer.Ordinal).ToList();

        var sourceColumns = new List<string>();
        foreach (var column in parts.SelectMany(p => p.Table.Columns))
            if (!sourceColumns.Contains(column))
                sourceColumns.Add(column);

        var keyColumns = keyNames.Select(k => $"({k})").ToList();
        var columns = SourceColumnNames.Unique([.. keyColumns, .. sourceColumns]);

        var rows = new List<IReadOnlyList<string?>>();
        foreach (var (fetch, table) in parts)
        {
            var positions = sourceColumns.Select(c => table.Columns.ToList().IndexOf(c)).ToArray();
            foreach (var row in table.Rows)
            {
                var cells = new string?[columns.Count];
                for (var k = 0; k < keyNames.Count; k++)
                    cells[k] = fetch.Keys.GetValueOrDefault(keyNames[k]);
                for (var c = 0; c < positions.Length; c++)
                    cells[keyNames.Count + c] = positions[c] >= 0 ? row[positions[c]] : null;
                rows.Add(cells);
            }
        }

        return new SourceTable
        {
            Role = spec.Role,
            Part = part,
            Format = spec.Format,
            Fetches = fetches,
            Columns = columns,
            Rows = rows,
        };
    }
}
