using Dapper;
using StateBallot.Core;
using Testcontainers.MySql;

namespace StateBallot.Staging.Tests;

/// <summary>Recorded elections against a real MySQL. Needs Docker.</summary>
[Trait("Category", "Integration")]
public sealed class ElectionStoreIntegrationTests : IAsyncLifetime
{
    private readonly MySqlContainer _mysql = new MySqlBuilder("mysql:8.4")
        .WithDatabase("roster_staging")
        .WithUsername("roster")
        .WithPassword("roster")
        .Build();

    private StagingDb _db = null!;
    private ElectionStore _elections = null!;

    public async Task InitializeAsync()
    {
        await _mysql.StartAsync();
        _db = new StagingDb(_mysql.GetConnectionString(), _mysql.GetConnectionString());
        await new Migrator(_db.StagingConnectionString).ApplyAsync();
        _elections = new ElectionStore(_db);
        await using var cn = await _db.OpenStagingAsync();
        await cn.ExecuteAsync("INSERT INTO Captures (StateCode, Year, StartedAt) VALUES ('WA', 2026, UTC_TIMESTAMP()), ('WA', 2026, UTC_TIMESTAMP()), ('WA', 2026, UTC_TIMESTAMP())");
    }

    public Task DisposeAsync() => _mysql.DisposeAsync().AsTask();

    private static Election Election(string id, string date, string series) => new()
    {
        State = "WA", ElectionId = id, Name = $"{series} {date[..4]}", ElectionDate = DateOnly.Parse(date),
        ElectionType = series, SeriesKey = $"wa:{series}",
    };

    [Fact]
    public async Task Recording_AddsNewElections_RefreshesKnownOnes_AndInheritsTheSeriesGroup()
    {
        var group = await new ColumnMappingStore(_db).CreateGroupAsync(new MappingGroup { Name = "WA general", StateCode = "WA" });

        var first = await _elections.RecordAsync("WA", 1, [Election("800", "2025-11-04", "general"), Election("801", "2025-08-05", "primary")]);
        Assert.Equal(2, first.Added);
        var lastGeneral = first.Elections.Single(e => e.SourceElectionId == "800");
        Assert.Null(lastGeneral.MappingGroupId);

        var assigned = await _elections.AssignMappingGroupAsync(lastGeneral.ElectionId, group.MappingGroupId);
        Assert.Equal(MappingGroupSources.Assigned, assigned!.MappingGroupSource);

        var second = await _elections.RecordAsync("WA", 2,
            [Election("800", "2025-11-04", "general"), Election("899", "2026-11-03", "general"), Election("898", "2026-08-04", "primary")]);
        Assert.Equal(2, second.Added);

        var again = second.Elections.Single(e => e.SourceElectionId == "800");
        Assert.Equal((lastGeneral.ElectionId, 1, 2), (again.ElectionId, again.FirstCaptureId!.Value, again.LastCaptureId!.Value));

        var nextGeneral = second.Elections.Single(e => e.SourceElectionId == "899");
        Assert.Equal(group.MappingGroupId, nextGeneral.MappingGroupId);
        Assert.Equal(MappingGroupSources.Inherited, nextGeneral.MappingGroupSource);
        Assert.Null(second.Elections.Single(e => e.SourceElectionId == "898").MappingGroupId);

        Assert.Equal(4, (await _elections.ListAsync("wa")).Count);
        Assert.Equal(["800", "801"], (await _elections.ForCaptureAsync(1)).Select(e => e.SourceElectionId));
        Assert.Equal(["899", "898", "800"], (await _elections.ForCaptureAsync(2)).Select(e => e.SourceElectionId));
        Assert.Empty(await _elections.ForCaptureAsync(3));

        var otherState = await _elections.RecordAsync("WV", null,
            [new Election { ElectionId = "19080", ElectionDate = new DateOnly(2026, 11, 3), Name = "GENERAL 2026", SeriesKey = "wv:general" }]);
        Assert.Null(Assert.Single(otherState.Elections).MappingGroupId);
    }

    [Fact]
    public async Task RecordingTheSameElectionsAtOnce_AddsEachOnce()
    {
        var elections = Enumerable.Range(0, 20).Select(i => Election($"{900 + i}", "2026-11-03", $"race-{i}")).ToList();

        var recorded = await Task.WhenAll(Enumerable.Range(1, 3).Select(capture => _elections.RecordAsync("WA", capture, elections)));

        Assert.Equal(20, recorded.Sum(r => r.Added));
        Assert.All(recorded, r => Assert.Equal(
            recorded[0].Elections.Select(e => e.ElectionId), r.Elections.Select(e => e.ElectionId)));
        Assert.Equal(20, (await _elections.ListAsync("WA")).Count);
    }
}
