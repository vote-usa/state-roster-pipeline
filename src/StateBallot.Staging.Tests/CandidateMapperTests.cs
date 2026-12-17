using StateBallot.Core;
using StateBallot.Staging;
using Xunit;

namespace StateBallot.Staging.Tests;

public class CandidateMapperTests
{
    private static readonly Election Primary = new()
    {
        State = "WV", ElectionId = "42", ElectionDate = new DateOnly(2026, 5, 12), ElectionType = "PRIMARY",
    };

    private static TargetColumnMapping From(string target, string column, params int[] rulesetIds) => new()
    {
        TargetColumn = target,
        Inputs = [new MappingInput { Kind = MappingInputKinds.Column, SourceColumn = column }],
        RulesetIds = rulesetIds.ToList(),
    };

    private static readonly Dictionary<int, Ruleset> Rulesets = new()
    {
        [1] = new Ruleset { RulesetId = 1, Name = "Tidy", Steps = [new TransformStep { Kind = "trim" }, new TransformStep { Kind = "upper" }] },
    };

    private static CandidateRow Map(IEnumerable<TargetColumnMapping> columns, Dictionary<string, string> fields, string? county = null) =>
        new CandidateMapper(columns, Rulesets, new MappingEvaluator())
            .Map(new CandidateSource(Primary, fields, "https://example.test/candidates", county))!;

    [Fact]
    public void Map_LeavesOutRowsTheFiltersReject()
    {
        var mapper = new CandidateMapper([From("CandidateName", "name")], Rulesets, new MappingEvaluator(),
            [new RowFilter { SourceColumn = "status", Operator = RowFilterOperators.NotEqualTo, Value = "Withdrawn" }]);
        CandidateRow? MapStatus(string status) =>
            mapper.Map(new CandidateSource(Primary, new Dictionary<string, string> { ["name"] = "Jane", ["status"] = status }, "u"));

        Assert.Null(MapStatus("withdrawn"));
        Assert.Equal("Jane", MapStatus("Active")!.CandidateName);
    }

    [Fact]
    public void Map_SetsMappedColumns_RunningTheirRulesets()
    {
        var row = Map(
            [From("CandidateName", "candidateBallotName", 1), From("Office", "officeName"), From("Party", "partyDescription")],
            new() { ["candidateBallotName"] = "  jane public ", ["officeName"] = "Governor" });

        Assert.Equal("JANE PUBLIC", row.CandidateName);
        Assert.Equal("Governor", row.Office);
        Assert.Null(row.Party);
    }

    [Fact]
    public void Map_TakesTheElectionAndSourceFromTheCollector_EvenWhenMapped()
    {
        var row = Map(
            [From("CandidateName", "name"), From("Office", "office"), From("State", "state"), From("County", "county")],
            new() { ["name"] = "Jane", ["office"] = "Governor", ["state"] = "XX", ["county"] = "Kanawha" },
            county: "Putnam");

        Assert.Equal(("WV", "2026-05-12", "PRIMARY", "42", "https://example.test/candidates", "Putnam"),
            (row.State, row.ElectionDate, row.ElectionType, row.SourceElectionId, row.SourceUrl, row.County));
    }

    [Fact]
    public void Map_CountyFromTheMapping_WhenTheCollectorHasNone() =>
        Assert.Equal("Kanawha", Map([From("County", "county")], new() { ["county"] = "Kanawha" }).County);

    [Theory]
    [InlineData("Yes", true)]
    [InlineData("n", false)]
    [InlineData("", null)]
    public void Map_Incumbent_IsReadAsYesOrNo(string value, bool? expected) =>
        Assert.Equal(expected, Map([From("Incumbent", "incumbent")], new() { ["incumbent"] = value }).Incumbent);

    [Fact]
    public void Map_Incumbent_NotYesOrNo_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Map([From("Incumbent", "incumbent")], new() { ["incumbent"] = "maybe" }));
        Assert.Contains("'maybe'", ex.Message);
    }

    [Fact]
    public void Map_RulesetFailure_NamesTheColumnAndCandidate()
    {
        var broken = new TargetColumnMapping
        {
            TargetColumn = "Office",
            Inputs = [new MappingInput { Kind = MappingInputKinds.Column, SourceColumn = "office" }],
        };
        var mapper = new CandidateMapper([broken], Rulesets, new Throws());

        var ex = Assert.Throws<InvalidOperationException>(() => mapper.Map(new CandidateSource(Primary, new Dictionary<string, string>(), "u")));
        Assert.Contains("Mapping Office failed on source candidate 1 of election 42", ex.Message);
    }

    [Fact]
    public void UnknownTargetColumn_Throws() =>
        Assert.Throws<ArgumentException>(() => new CandidateMapper([From("Nope", "x")], Rulesets, new MappingEvaluator()));

    [Fact]
    public void MissingRequired_ListsOnlyWhatTheCollectorDoesNotSupply() =>
        Assert.Equal(["Office"], CandidateMapper.MissingRequired([From("CandidateName", "name")]));

    private sealed class Throws : IMappingEvaluator
    {
        public string Evaluate(ResolvedMapping mapping, IReadOnlyDictionary<string, string> row, string? table = null) =>
            throw new FormatException("boom");

        public bool Keeps(IReadOnlyList<RowFilter> filters, IReadOnlyDictionary<string, string> row, string? table = null) => true;
    }
}
