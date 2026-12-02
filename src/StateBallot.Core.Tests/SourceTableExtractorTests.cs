using System.Text;
using StateBallot.Core.Extraction;
using StateBallot.Core.Raw;

namespace StateBallot.Core.Tests;

public sealed class SourceTableExtractorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "extract-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void FetchesOfARole_MergeIntoOneTable_WithTheirKeysAsColumns()
    {
        var sink = new RawSink(_dir, "1", "MD", 2026);
        Record(sink, "https://sos.example.gov/primary.csv", "Name,Party\nAnn,DEM\n", FetchTag.Of("candidate-list", ("type", "Primary")));
        Record(sink, "https://sos.example.gov/general.csv", "Name,Office\nBob,Governor\n", FetchTag.Of("candidate-list", ("type", "General")));
        Record(sink, "https://sos.example.gov/elections", "<p>not data</p>", FetchTag.Of("elections-page"));

        var table = Assert.Single(SourceTableExtractor.Extract(new CaptureReader(_dir), [SourceTableSpec.Csv("candidate-list")]));

        Assert.Equal("candidate-list", table.Name);
        Assert.Equal(SourceFormat.Csv, table.Format);
        Assert.Equal([1, 2], table.Fetches.Select(f => f.Seq));
        Assert.Equal(["(type)", "Name", "Party", "Office"], table.Columns);
        Assert.Equal(["Primary", "Ann", "DEM", null], table.Rows[0]);
        Assert.Equal(["General", "Bob", null, "Governor"], table.Rows[1]);
    }

    [Fact]
    public void AFetchWithNoPayload_IsSkipped()
    {
        var sink = new RawSink(_dir, "1", "NC", 2026);
        sink.Record("GET", "https://sos.example.gov/list.csv", null, 404, null, null, 5, null, FetchTag.Of("candidate-listing"));

        Assert.Empty(SourceTableExtractor.Extract(new CaptureReader(_dir), [SourceTableSpec.Csv("candidate-listing")]));
    }

    private static void Record(RawSink sink, string url, string body, FetchTag tag) =>
        sink.Record("GET", url, null, 200, "text/csv; charset=utf-8", Encoding.UTF8.GetBytes(body), 5, null, tag);
}
