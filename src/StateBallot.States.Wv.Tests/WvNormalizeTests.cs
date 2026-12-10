using System.Text;
using StateBallot.Core;
using StateBallot.Core.Raw;

namespace StateBallot.States.Wv.Tests;

public sealed class WvNormalizeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wv-capture-" + Guid.NewGuid().ToString("N"));
    private readonly string _inputRoot = Path.Combine(Path.GetTempPath(), "wv-input-" + Guid.NewGuid().ToString("N"));

    private static readonly SourceLinkSet Links = new(
        "WV",
        [new SourceLink { Key = "candidates-page", Url = "https://candidates.wvsos.gov/candidate-web-api/candidates" }],
        [],
        "test");

    public WvNormalizeTests()
    {
        var stateInput = Path.Combine(_inputRoot, "input", "wv");
        Directory.CreateDirectory(stateInput);
        File.WriteAllText(Path.Combine(stateInput, "date_formats.json"), """["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "M/d/yyyy", "MM/dd/yyyy"]""");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        if (Directory.Exists(_inputRoot))
            Directory.Delete(_inputRoot, recursive: true);
    }

    [Fact]
    public void Normalize_ReadsEveryCapturedPage()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        RecordPage(sink, 0, Candidate(101, 42, "2026-05-12", "PRIMARY", "JANE Q. PUBLIC"), Candidate(102, 42, "2026-05-12", "PRIMARY", "JOHN DOE"));
        RecordPage(sink, 1, Candidate(201, 43, "2026-11-03", "GENERAL", "ANN ROE"));

        var result = new WvCollector(2026, _dir, _inputRoot, links: Links).Normalize(new CaptureReader(_dir));

        Assert.Equal(["42", "43"], result.Elections.Select(e => e.ElectionId));
        Assert.Equal(["ANN ROE", "JANE Q. PUBLIC", "JOHN DOE"], result.Candidates.Select(c => c.CandidateName).Order());
        Assert.All(result.Candidates, c => Assert.Equal("https://candidates.wvsos.gov/candidate-web-api/candidates", c.SourceUrl));
    }

    [Fact]
    public void Normalize_WithAMapper_HandsItEachDedupedCandidate_FlatAndWithItsElection()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        var jane = Candidate(101, 42, "2026-05-12", "PRIMARY", "JANE Q. PUBLIC");
        RecordPage(sink, 0, jane, jane, Candidate(201, 43, "2026-11-03", "GENERAL", "ANN ROE"));
        var mapper = new Recording();

        IStateCollector collector = new WvCollector(2026, _dir, _inputRoot, links: Links);
        var result = collector.Normalize(new CaptureReader(_dir), mapper);

        Assert.Equal([("42", "JANE Q. PUBLIC"), ("43", "ANN ROE")],
            mapper.Seen.Select(s => (s.Election.ElectionId, s.Fields["candidateBallotName"])).OrderBy(x => x.Item1));
        Assert.Equal("Governor", mapper.Seen[0].Fields["officeName"]);
        Assert.Equal(["mapped ANN ROE", "mapped JANE Q. PUBLIC"], result.Candidates.Select(c => c.CandidateName).Order());
    }

    [Fact]
    public void Normalize_LeavesElectionsTheMapperDoesNotMap_ToTheCollector()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        RecordPage(sink, 0, Candidate(101, 42, "2026-05-12", "PRIMARY", "JANE Q. PUBLIC"), Candidate(201, 43, "2026-11-03", "GENERAL", "ANN ROE"));

        IStateCollector collector = new WvCollector(2026, _dir, _inputRoot, links: Links);
        var result = collector.Normalize(new CaptureReader(_dir), new Recording(only: "43"));

        Assert.Equal(["JANE Q. PUBLIC", "mapped ANN ROE"], result.Candidates.Select(c => c.CandidateName).Order());
    }

    [Fact]
    public void DiscoverElections_GivesNormalizesElections_KeyedByType()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        RecordPage(sink, 0, Candidate(101, 42, "2026-05-12", "PRIMARY", "JANE Q. PUBLIC"));
        RecordPage(sink, 1, Candidate(201, 43, "2026-11-03", "GENERAL", "ANN ROE"));

        IStateCollector collector = new WvCollector(2026, _dir, _inputRoot, links: Links);
        var discovered = collector.DiscoverElections(new CaptureReader(_dir));
        var normalized = collector.Normalize(new CaptureReader(_dir)).Elections;

        Assert.Equal(normalized.Select(e => (e.ElectionId, e.ElectionDate)), discovered.Select(e => (e.ElectionId, e.ElectionDate)));
        Assert.Equal(["wv:primary", "wv:general"], discovered.Select(e => e.SeriesKey));
        Assert.All(discovered, e => Assert.Equal("WV", e.State));
    }

    [Theory]
    [InlineData("06/09/2026 - TOWN OF HAMLIN MUNICIPAL", "town-of-hamlin-municipal")]
    [InlineData("05/12/2026 - PRIMARY 2026", "primary")]
    [InlineData("2026-11-03 GENERAL", "general")]
    public void SeriesName_DropsTheLeadingDate(string name, string key) =>
        Assert.Equal(key, SeriesKeys.NameWithoutYear(WvCandidateMapper.SeriesName(name)));

    [Fact]
    public void Normalize_LeavesOutCandidatesTheMapperDrops()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        RecordPage(sink, 0, Candidate(101, 42, "2026-05-12", "PRIMARY", "JANE Q. PUBLIC"), Candidate(102, 42, "2026-05-12", "PRIMARY", "JOHN DOE"));

        IStateCollector collector = new WvCollector(2026, _dir, _inputRoot, links: Links);
        var result = collector.Normalize(new CaptureReader(_dir), new Recording(drop: "JOHN DOE"));

        Assert.Equal(["mapped JANE Q. PUBLIC"], result.Candidates.Select(c => c.CandidateName));
    }

    private sealed class Recording(string? only = null, string? drop = null) : ICandidateRowMapper
    {
        public List<CandidateSource> Seen { get; } = [];

        public bool Maps(Election election) => only is null || election.ElectionId == only;

        public CandidateRow? Map(CandidateSource source)
        {
            Seen.Add(source);
            if (source.Fields["candidateBallotName"] == drop)
                return null;
            return new CandidateRow
            {
                State = "WV", ElectionDate = source.Election.ElectionDate.ToString("yyyy-MM-dd"),
                CandidateName = "mapped " + source.Fields["candidateBallotName"],
            };
        }
    }

    [Fact]
    public void Normalize_OfACaptureWithNoCandidates_Throws()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        RecordPage(sink, 0);

        Assert.Throws<InvalidOperationException>(() => new WvCollector(2026, _dir, _inputRoot, links: Links).Normalize(new CaptureReader(_dir)));
    }

    [Fact]
    public void Extract_ReadsEveryPageIntoOneCandidateTable()
    {
        var sink = new RawSink(_dir, "1", "WV", 2026);
        RecordPage(sink, 0, Candidate(101, 42, "2026-05-12", "PRIMARY", "JANE Q. PUBLIC"));
        RecordPage(sink, 1, Candidate(201, 43, "2026-11-03", "GENERAL", "ANN ROE"));

        var table = Assert.Single(new WvExtractor().Extract(new CaptureReader(_dir)));

        Assert.Equal("candidates-page: data.candidates[]", table.Name);
        Assert.Equal("(page)", table.Columns[0]);
        var name = table.Columns.ToList().IndexOf("candidateBallotName");
        Assert.Equal(["0", "1"], table.Rows.Select(r => r[0]));
        Assert.Equal(["JANE Q. PUBLIC", "ANN ROE"], table.Rows.Select(r => r[name]));
    }

    private static void RecordPage(RawSink sink, int page, params string[] candidates) =>
        sink.Record(
            "POST", "https://candidates.wvsos.gov/candidate-web-api/candidates", $"request-{page}", 200, "application/json",
            Encoding.UTF8.GetBytes($$"""{ "data": { "candidates": [{{string.Join(",", candidates)}}] } }"""),
            5, null, FetchTag.Of(WvCandidateClient.PageRole, ("page", page.ToString())));

    private static string Candidate(int id, int electionId, string date, string type, string ballotName) => $$"""
        {
            "candidateId": {{id}}, "electionId": {{electionId}}, "officeId": 7,
            "electionName": "{{date}} {{type}}", "electionDate": "{{date}}", "electionType": "{{type}}",
            "officeName": "Governor", "candidateBallotName": "{{ballotName}}", "partyDescription": "Democrat"
        }
        """;
}
