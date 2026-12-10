using Dapper;
using StateBallot.Core;
using Testcontainers.MySql;

namespace StateBallot.Staging.Tests;

/// <summary>Which mapping group version built a run, against a real MySQL. Needs Docker.</summary>
[Trait("Category", "Integration")]
public sealed class RunMappingIntegrationTests : IAsyncLifetime
{
    private readonly MySqlContainer _mysql = new MySqlBuilder("mysql:8.4")
        .WithDatabase("roster_staging")
        .WithUsername("roster")
        .WithPassword("roster")
        .Build();

    private StagingDb _db = null!;
    private ColumnMappingStore _mappings = null!;
    private int _rulesetId;
    private MappingGroup _group = null!;
    private MappingSnapshot _first = null!;
    private MappingSnapshot _second = null!;

    public async Task InitializeAsync()
    {
        await _mysql.StartAsync();
        _db = new StagingDb(_mysql.GetConnectionString(), _mysql.GetConnectionString());
        await new Migrator(_db.StagingConnectionString).ApplyAsync();
        _mappings = new ColumnMappingStore(_db);

        await using var cn = await _db.OpenStagingAsync();
        await cn.ExecuteAsync("INSERT INTO Captures (CaptureId, StateCode, Year, StartedAt) VALUES (1, 'WV', 2026, UTC_TIMESTAMP())");

        _rulesetId = (await new RulesetStore(_db).CreateAsync(new Ruleset
        {
            Name = "Trim", Steps = [new TransformStep { Kind = "trim" }],
        })).RulesetId;
        _group = await _mappings.CreateGroupAsync(new MappingGroup { Name = "WV candidates", StateCode = "WV" });
        _first = await SaveAsync([_rulesetId]);
        _second = await SaveAsync([], [new RowFilter { SourceColumn = "Status", Operator = RowFilterOperators.NotEqualTo, Value = "Withdrawn" }]);
    }

    public Task DisposeAsync() => _mysql.DisposeAsync().AsTask();

    private Task<MappingSnapshot> SaveAsync(List<int> officeRulesets, List<RowFilter>? filters = null) =>
        _mappings.SaveVersionAsync(_group.MappingGroupId, new SaveMappingVersion
        {
            SavedBy = "tester",
            Filters = filters ?? [],
            Columns =
            [
                new TargetColumnMapping { TargetColumn = "Office", Inputs = [new MappingInput { SourceColumn = "Office" }], RulesetIds = officeRulesets },
                new TargetColumnMapping { TargetColumn = "CandidateName", Inputs = [new MappingInput { SourceColumn = "Name" }] },
            ],
        });

    private static Election Election(string id, string date) => new()
    {
        State = "WV", ElectionId = id, Name = $"Election {id}", ElectionDate = DateOnly.Parse(date),
        ElectionType = "General", SeriesKey = $"wv:{id}",
    };

    [Fact]
    public async Task LoadedMapper_IsTheGroupsNewestVersion_WithItsRowFilters()
    {
        var mapper = await CandidateMapper.LoadAsync(_db, _group.MappingGroupId);

        Assert.Equal(_group.MappingGroupId, mapper.MappingGroupId);
        Assert.Equal(_second.Version!.MappingVersionId, mapper.MappingVersionId);

        CandidateRow? MapStatus(string status) => mapper.Map(new CandidateSource(Election("1", "2026-11-03"),
            new Dictionary<string, string> { ["Office"] = "Governor", ["Name"] = "Jane", ["Status"] = status }, "u"));
        Assert.Null(MapStatus("Withdrawn"));
        Assert.Equal("Jane", MapStatus("Active")!.CandidateName);
    }

    [Fact]
    public async Task Runs_RecordTheirElectionAndMappingVersion_AndRulesetRunsFollowTheVersionUsed()
    {
        var mapped = Election("1", "2026-11-03");
        var builtIn = Election("2", "2026-05-12");
        var recorded = (await new ElectionStore(_db).RecordAsync("WV", 1, [mapped, builtIn])).Elections;
        var mappedId = recorded.Single(e => e.SourceElectionId == "1").ElectionId;

        var writer = new RunWriter(_db);
        var passId = await writer.BeginPassAsync(new RunRequest("WV", 2026), 1, new BuildVersion(null, null));
        await writer.RecordPassElectionsAsync(passId, [mappedId]);
        var result = new CollectResult();
        result.Elections.AddRange([mapped, builtIn]);
        await writer.CompletePassAsync(passId, result, "", "",
            e => e.ElectionId == "1"
                ? new RunWriter.RunElection(mappedId, _group.MappingGroupId, _first.Version!.MappingVersionId)
                : new RunWriter.RunElection(null, null, null));

        var queries = new StagingQueries(_db, Path.GetTempPath());
        var runs = await queries.RunsForPassesAsync([passId]);
        var mappedRun = runs.Single(r => r.SourceElectionId == "1");
        Assert.Equal((mappedId, _group.MappingGroupId, _first.Version!.MappingVersionId),
            (mappedRun.ElectionId!.Value, mappedRun.MappingGroupId!.Value, mappedRun.MappingVersionId!.Value));
        var builtInRun = runs.Single(r => r.SourceElectionId == "2");
        Assert.Equal((null, null, null), (builtInRun.ElectionId, builtInRun.MappingGroupId, builtInRun.MappingVersionId));
        Assert.Equal([mappedId], (await queries.PassAsync(passId))!.ElectionIds);

        // The group's newest version no longer uses the ruleset, but the version the run used did.
        Assert.Equal([mappedRun.RunId], (await queries.RunsUsingRulesetsAsync([_rulesetId], 20)).Select(r => r.RunId));
        Assert.Empty(await queries.RunsUsingRulesetsAsync([_rulesetId + 1], 20));
    }
}
