using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Reads delimited text as written: the first record is the header, every field keeps its
/// whitespace, and a row of empty fields is still a row. Unlike <see cref="DelimitedTableParser"/>,
/// nothing is dropped or keyed case-insensitively. Blank lines are not rows.
/// </summary>
public static class CsvTableReader
{
    public static RawTable Read(string text, char delimiter = ',')
    {
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter.ToString(),
            HasHeaderRecord = false,
            TrimOptions = TrimOptions.None,
            MissingFieldFound = null,
            BadDataFound = null,
        };
        using var reader = new StringReader(text.TrimStart('﻿'));
        using var csv = new CsvReader(reader, config);

        var records = new List<string[]>();
        while (csv.Read())
            records.Add(csv.Parser.Record ?? []);

        if (records.Count == 0)
            return new RawTable(null, [], []);

        // A row with more fields than the header keeps them, under "(column N)".
        var width = records.Max(r => r.Length);
        var headers = records[0].Concat(Enumerable.Repeat("", width - records[0].Length)).ToList();
        return RawTable.FromCells(null, headers, records.Skip(1).Select(r => (IReadOnlyList<string?>)r));
    }
}
