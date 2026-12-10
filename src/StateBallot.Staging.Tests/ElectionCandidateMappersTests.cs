using StateBallot.Core;
using StateBallot.Staging;
using Xunit;

namespace StateBallot.Staging.Tests;

public class ElectionCandidateMappersTests
{
    private static Election Election(string id) => new()
    {
        State = "WA", ElectionId = id, Name = $"Election {id}", ElectionDate = new DateOnly(2026, 11, 3), ElectionType = "General",
    };

    private static readonly CandidateMapper Working = new(
        [new TargetColumnMapping { TargetColumn = "CandidateName", Inputs = [new MappingInput { SourceColumn = "name" }] }],
        new Dictionary<int, Ruleset>(), new MappingEvaluator());

    private static ElectionCandidateMappers Mappers() => new(new Dictionary<(string, DateOnly), ICandidateRowMapper>
    {
        [("1", new DateOnly(2026, 11, 3))] = Working,
        [("2", new DateOnly(2026, 11, 3))] = ElectionCandidateMappers.Unusable("Mapping group 'x' does not map Office."),
    });

    [Fact]
    public void EachElectionUsesItsOwnMapper_AndOthersAreLeftToTheCollector()
    {
        var mappers = Mappers();

        Assert.True(mappers.Maps(Election("1")));
        Assert.False(mappers.Maps(Election("3")));
        var source = new CandidateSource(Election("1"), new Dictionary<string, string> { ["name"] = "Jane" }, "u");
        Assert.Equal("Jane", mappers.Map(source)!.CandidateName);
    }

    [Fact]
    public void AGroupThatCouldNotLoad_FailsOnlyWhenItsElectionIsBuilt()
    {
        var mappers = Mappers();

        Assert.True(mappers.Maps(Election("1")));
        var ex = Assert.Throws<RunSetupException>(() => mappers.Maps(Election("2")));
        Assert.Equal("Election 2 (2026-11-03): Mapping group 'x' does not map Office.", ex.Message);
    }
}
