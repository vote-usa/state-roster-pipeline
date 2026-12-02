using StateBallot.Core.Raw;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Declares that every captured fetch with <see cref="Role"/> holds tabular data and how to read
/// it. A collector lists one per data payload it captures; pages it only scrapes for dates or
/// links are not listed.
/// </summary>
public sealed class SourceTableSpec
{
    private SourceTableSpec(string role, SourceFormat format, Func<CapturedFetch, IReadOnlyList<RawTable>> read)
    {
        Role = role;
        Format = format;
        Read = read;
    }

    public string Role { get; }
    public SourceFormat Format { get; }

    /// <summary>Reads one fetch's payload into its tables (one per worksheet, JSON path...).</summary>
    public Func<CapturedFetch, IReadOnlyList<RawTable>> Read { get; }

    public static SourceTableSpec Csv(string role, char delimiter = ',') =>
        new(role, SourceFormat.Csv, f => [CsvTableReader.Read(f.Text(), delimiter)]);

    /// <summary>Every worksheet of the workbook, one table each.</summary>
    public static SourceTableSpec Xlsx(string role) =>
        new(role, SourceFormat.Xlsx, f => XlsxTableReader.Read(f.Bytes()));

    /// <param name="tableIndex">Zero-based index of the &lt;table&gt; holding the data.</param>
    public static SourceTableSpec Html(string role, int tableIndex = 0) =>
        new(role, SourceFormat.Html, f => [HtmlTableReader.Read(f.Text(), tableIndex)]);

    /// <param name="recordPaths">One table per path, see <see cref="JsonTableReader"/>, e.g. "data.candidates[]".</param>
    public static SourceTableSpec Json(string role, params string[] recordPaths) =>
        new(role, SourceFormat.Json, f =>
        {
            var json = f.Text();
            return recordPaths.Select(p => JsonTableReader.Read(json, p)).ToList();
        });

    /// <summary>A payload no generic reader handles, such as a PDF laid out as a list.</summary>
    public static SourceTableSpec Custom(string role, SourceFormat format, Func<CapturedFetch, IReadOnlyList<RawTable>> read) =>
        new(role, format, read);
}
