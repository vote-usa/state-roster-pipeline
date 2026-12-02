using StateBallot.Staging;
using Testcontainers.MySql;
using Xunit;

namespace StateBallot.Staging.Tests;

/// <summary>
/// Exercises ColumnMappingStore against a throwaway MySQL, like LiveCollectionIntegrationTests
/// but offline. Tagged out of the default run; execute with:
///   dotnet test --filter Category=Integration
/// </summary>
[Trait("Category", "Integration")]
public sealed class ColumnMappingStoreTests : IAsyncLifetime
{
    private readonly MySqlContainer _mysql = new MySqlBuilder("mysql:8.4")
        .WithDatabase("roster_staging")
        .WithUsername("roster")
        .WithPassword("roster")
        .Build();

    private ColumnMappingStore _store = null!;
    private RulesetStore _rulesets = null!;

    public async Task InitializeAsync()
    {
        await _mysql.StartAsync();
        var db = new StagingDb(_mysql.GetConnectionString(), _mysql.GetConnectionString());
        await new Migrator(db.StagingConnectionString).ApplyAsync();
        _store = new ColumnMappingStore(db);
        _rulesets = new RulesetStore(db);
    }

    public Task DisposeAsync() => _mysql.DisposeAsync().AsTask();

    private Task<MappingGroup> NewGroupAsync(string state = "WV", string name = "Test group") =>
        _store.CreateGroupAsync(new MappingGroup { Name = name, StateCode = state });

    private static MappingInput Col(string c) => new() { Kind = MappingInputKinds.Column, SourceColumn = c };
    private static MappingInput Val(string v) => new() { Kind = MappingInputKinds.Manual, ManualValue = v };
    private static TargetColumnMapping Map(string target, params MappingInput[] inputs) =>
        new() { TargetColumn = target, Inputs = inputs.ToList() };
    private static TargetColumnMapping Linked(string target, string column, params int[] rulesetIds) =>
        new() { TargetColumn = target, Inputs = [Col(column)], RulesetIds = rulesetIds.ToList() };
    private static TransformStep Step(string kind, params (string, string)[] p) =>
        new() { Kind = kind, Params = p.ToDictionary(x => x.Item1, x => x.Item2) };

    private async Task<int> RulesetAsync(string name, params TransformStep[] steps) =>
        (await _rulesets.CreateAsync(new Ruleset { Name = name, Steps = steps.ToList() })).RulesetId;

    private Task<MappingSnapshot> SaveAsync(int groupId, List<TargetColumnMapping> columns) =>
        _store.SaveVersionAsync(groupId, new SaveMappingVersion { SavedBy = "tester", Columns = columns });

    private async Task<List<TargetColumnMapping>> LatestAsync(int groupId) =>
        (await _store.GetSnapshotAsync(groupId, null))!.Columns;

    [Fact]
    public async Task CreateGroup_AssignsIdAndTimestamps_AndNormalizesState()
    {
        var group = await _store.CreateGroupAsync(new MappingGroup
        {
            Name = "WV General 2026", StateCode = "wv", Year = 2026, ElectionType = "General",
        });

        Assert.True(group.MappingGroupId > 0);
        Assert.Equal("WV", group.StateCode);
        Assert.Equal(2026, group.Year);
        Assert.NotEqual(default, group.CreatedAt);

        var fetched = await _store.GetGroupAsync(group.MappingGroupId);
        Assert.Equal("WV General 2026", fetched!.Name);
    }

    [Fact]
    public async Task CreateGroup_BlankName_Throws() =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _store.CreateGroupAsync(new MappingGroup { Name = "  ", StateCode = "WV" }));

    [Fact]
    public async Task ListGroups_FiltersByState()
    {
        await NewGroupAsync("WV", "wv-a");
        await NewGroupAsync("TX", "tx-a");

        var wv = await _store.ListGroupsAsync("wv");

        Assert.All(wv, g => Assert.Equal("WV", g.StateCode));
        Assert.Contains(wv, g => g.Name == "wv-a");
        Assert.DoesNotContain(wv, g => g.Name == "tx-a");
    }

    [Fact]
    public async Task GetColumns_NewGroup_IsEmpty()
    {
        var group = await NewGroupAsync();
        Assert.Empty(await LatestAsync(group.MappingGroupId));
    }

    [Fact]
    public async Task SaveColumns_RoundTripsOrderedSources()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId,
        [
            Map("CandidateName", Col("candidateBallotName")),
            Map("MailingAddressLine", Col("mailingAddress.streetNumber"), Col("mailingAddress.street1"), Col("mailingAddress.street2")),
        ]);

        var loaded = await LatestAsync(group.MappingGroupId);

        var address = loaded.Single(c => c.TargetColumn == "MailingAddressLine");
        Assert.Equal(
            new[] { "mailingAddress.streetNumber", "mailingAddress.street1", "mailingAddress.street2" },
            address.Inputs.Select(i => i.SourceColumn));
        Assert.All(address.Inputs, i => Assert.Equal(MappingInputKinds.Column, i.Kind));
    }

    [Fact]
    public async Task SaveColumns_RoundTripsManualValues()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId,
        [
            Map("State", Val("WV")),
            Map("ElectionType", Val("General")),
        ]);

        var loaded = await LatestAsync(group.MappingGroupId);

        var state = loaded.Single(c => c.TargetColumn == "State").Inputs.Single();
        Assert.Equal(MappingInputKinds.Manual, state.Kind);
        Assert.Equal("WV", state.ManualValue);
        Assert.Null(state.SourceColumn);
    }

    [Fact]
    public async Task SaveColumns_PreservesMixedColumnAndManualOrder()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId,
        [
            Map("Office", Val("U.S. SENATE"), Col("officeName"), Val("(statewide)")),
        ]);

        var office = Assert.Single(await LatestAsync(group.MappingGroupId));
        Assert.Equal(
            new[] { ("manual", "U.S. SENATE"), ("column", "officeName"), ("manual", "(statewide)") },
            office.Inputs.Select(i => (i.Kind, (i.SourceColumn ?? i.ManualValue)!)));
    }

    [Fact]
    public async Task SaveColumns_AllowsOneSourceFeedingManyTargets()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId,
        [
            Map("County", Col("residentialAddress.countyDescription")),
            Map("ResidentialCounty", Col("residentialAddress.countyDescription")),
        ]);

        var loaded = await LatestAsync(group.MappingGroupId);

        Assert.Equal("residentialAddress.countyDescription", loaded.Single(c => c.TargetColumn == "County").Inputs.Single().SourceColumn);
        Assert.Equal("residentialAddress.countyDescription", loaded.Single(c => c.TargetColumn == "ResidentialCounty").Inputs.Single().SourceColumn);
    }

    [Fact]
    public async Task SaveVersion_AddsTheNextVersion_AndKeepsEarlierOnes()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId, [Map("Office", Col("officeName"))]);
        var second = await _store.SaveVersionAsync(group.MappingGroupId, new SaveMappingVersion
        {
            SavedBy = "  Dana  ", Note = "Use the ballot name", Columns = [Map("CandidateName", Col("candidateBallotName"))],
        });

        Assert.Equal(2, second.Version!.Version);
        Assert.Equal("Dana", second.Version.SavedBy);
        Assert.Equal("CandidateName", Assert.Single(await LatestAsync(group.MappingGroupId)).TargetColumn);
        Assert.Equal("Office", Assert.Single((await _store.GetSnapshotAsync(group.MappingGroupId, 1))!.Columns).TargetColumn);
        Assert.Equal([2, 1], (await _store.ListVersionsAsync(group.MappingGroupId)).Select(v => v.Version));
        Assert.Equal(2, (await _store.GetGroupAsync(group.MappingGroupId))!.LatestVersion);
    }

    [Fact]
    public async Task GetSnapshot_NothingSaved_IsEmpty_AndAMissingVersionIsNull()
    {
        var group = await NewGroupAsync();

        var latest = await _store.GetSnapshotAsync(group.MappingGroupId, null);

        Assert.Null(latest!.Version);
        Assert.Empty(latest.Columns);
        Assert.Empty(latest.Ignored);
        Assert.Null(await _store.GetSnapshotAsync(group.MappingGroupId, 3));
    }

    [Fact]
    public async Task SaveVersion_RoundTripsSourceTables_IgnoredColumns_AndTheRetrieve()
    {
        var group = await NewGroupAsync("CO");
        await _store.SaveVersionAsync(group.MappingGroupId, new SaveMappingVersion
        {
            CaptureId = 40,
            SavedBy = "tester",
            Columns =
            [
                Map("CandidateName", new MappingInput { Kind = MappingInputKinds.Column, SourceTable = "candidate-list: General", SourceColumn = "Candidate Name" }),
            ],
            Ignored =
            [
                new IgnoredColumn { SourceTable = "candidate-list: General", SourceColumn = "Write In?" },
                new IgnoredColumn { SourceTable = " ", SourceColumn = "(type)" },
                new IgnoredColumn { SourceTable = "candidate-list: General", SourceColumn = "Write In?" },
                new IgnoredColumn { SourceColumn = "  " },
            ],
        });

        var saved = (await _store.GetSnapshotAsync(group.MappingGroupId, null))!;

        Assert.Equal(40, saved.Version!.CaptureId);
        Assert.Equal("candidate-list: General", saved.Columns.Single().Inputs.Single().SourceTable);
        Assert.Equal(
            [("candidate-list: General", "Write In?"), (null, "(type)")],
            saved.Ignored.Select(c => (c.SourceTable, c.SourceColumn)));
    }

    [Fact]
    public async Task SaveVersion_RoundTripsRowFilters_InOrder()
    {
        var group = await NewGroupAsync("WA");
        await _store.SaveVersionAsync(group.MappingGroupId, new SaveMappingVersion
        {
            SavedBy = "tester",
            Columns = [Map("CandidateName", Col("BallotName"))],
            Filters =
            [
                new RowFilter { SourceColumn = " Type ", Operator = "Equals", Value = "Candidate" },
                new RowFilter { SourceTable = "guide: races", SourceColumn = "BallotName", Operator = "not_empty", Value = "ignored" },
            ],
        });

        var filters = (await _store.GetSnapshotAsync(group.MappingGroupId, null))!.Filters;

        Assert.Equal(
            [(null, "Type", "equals", "Candidate"), ("guide: races", "BallotName", "not_empty", null)],
            filters.Select(f => (f.SourceTable, f.SourceColumn, f.Operator, f.Value)));
    }

    [Theory]
    [InlineData("", "equals", "x")]
    [InlineData("Type", "between", "x")]
    [InlineData("Type", "contains", " ")]
    [InlineData("Type", "matches", "(")]
    public async Task SaveVersion_InvalidRowFilter_Throws(string column, string op, string value)
    {
        var group = await NewGroupAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveVersionAsync(group.MappingGroupId, new SaveMappingVersion
        {
            SavedBy = "tester",
            Filters = [new RowFilter { SourceColumn = column, Operator = op, Value = value }],
        }));
    }

    [Fact]
    public async Task SaveVersion_WithoutTheSaversName_Throws()
    {
        var group = await NewGroupAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveVersionAsync(group.MappingGroupId,
            new SaveMappingVersion { SavedBy = " ", Columns = [Map("Office", Col("officeName"))] }));
    }

    [Fact]
    public async Task CreateRuleset_InvalidRegexPattern_Throws() =>
        // Patterns are checked where steps are saved now, on the ruleset, not on the mapping.
        await Assert.ThrowsAsync<ArgumentException>(() => RulesetAsync("Bad", Step("regex_extract", ("pattern", "(unclosed"))));

    [Fact]
    public async Task SaveColumns_TrimsInputs_DropsBlanks_AndEmptyTargets_ButKeepsDuplicates()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId,
        [
            // duplicates are legitimate: each input can carry its own rulesets
            Map("Party", Col("  partyCode  "), Col("partyCode"), Col("  ")),
            Map("Email", Col(""), Val("")),
        ]);

        var loaded = await LatestAsync(group.MappingGroupId);

        Assert.Equal(new[] { "partyCode", "partyCode" }, loaded.Single(c => c.TargetColumn == "Party").Inputs.Select(i => i.SourceColumn));
        Assert.DoesNotContain(loaded, c => c.TargetColumn == "Email");
    }

    [Fact]
    public async Task SaveColumns_KeepsWhitespaceManualValuesVerbatim()
    {
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId, [Map("CandidateName", Col("first"), Val(" "), Col("last"))]);

        var name = Assert.Single(await LatestAsync(group.MappingGroupId));
        Assert.Equal(" ", name.Inputs[1].ManualValue);
    }

    [Fact]
    public async Task SaveColumns_UnknownTargetColumn_Throws()
    {
        var group = await NewGroupAsync();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SaveAsync(group.MappingGroupId, [Map("NotAColumn", Col("x"))]));
    }

    [Fact]
    public async Task SaveColumns_UnknownInputKind_Throws()
    {
        var group = await NewGroupAsync();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SaveAsync(group.MappingGroupId,
                [Map("Office", new MappingInput { Kind = "bogus", SourceColumn = "x" })]));
    }

    [Fact]
    public async Task SaveColumns_UnknownGroup_Throws() =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SaveAsync(999999, [Map("Office", Col("x"))]));

    [Fact]
    public async Task SaveColumns_RoundTripsRulesetsInOrder_AtTheTargetAndOnEachInput()
    {
        var join = await RulesetAsync("Join", Step("concat", ("separator", " ")));
        var shout = await RulesetAsync("Shout", Step("upper"));
        var group = await NewGroupAsync();
        await SaveAsync(group.MappingGroupId,
        [
            new TargetColumnMapping
            {
                TargetColumn = "CandidateName",
                Inputs =
                [
                    new MappingInput { Kind = MappingInputKinds.Column, SourceColumn = "first", RulesetIds = [shout] },
                    new MappingInput { Kind = MappingInputKinds.Column, SourceColumn = "last" },
                ],
                RulesetIds = [join, shout, join],
            },
        ]);

        var loaded = Assert.Single(await LatestAsync(group.MappingGroupId));
        Assert.Equal([join, shout, join], loaded.RulesetIds);
        Assert.Equal([shout], loaded.Inputs[0].RulesetIds);
        Assert.Empty(loaded.Inputs[1].RulesetIds);
    }

    [Fact]
    public async Task SaveColumns_UnknownRuleset_Throws()
    {
        var group = await NewGroupAsync();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            SaveAsync(group.MappingGroupId, [Linked("Office", "officeName", 999)]));
        Assert.Contains("No ruleset 999", ex.Message);
    }

    [Fact]
    public async Task SaveColumns_NonPositiveRulesetId_Throws()
    {
        var group = await NewGroupAsync();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SaveAsync(group.MappingGroupId, [Linked("Office", "officeName", 0)]));
    }

    [Fact]
    public async Task DeleteRuleset_WhileAMappingReferencesIt_Throws_NamingTheGroup()
    {
        var tidy = await RulesetAsync("Tidy", Step("trim"));
        var group = await NewGroupAsync("WV", "WV general");
        await SaveAsync(group.MappingGroupId,
            [new TargetColumnMapping { TargetColumn = "Office", Inputs = [new MappingInput { Kind = MappingInputKinds.Column, SourceColumn = "officeName", RulesetIds = [tidy] }] }]);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => _rulesets.DeleteAsync(tidy));
        Assert.Contains("mapping group 'WV general'", ex.Message);

        // A newer version without it doesn't free it: the older version still runs it.
        await SaveAsync(group.MappingGroupId, [Map("Office", Col("officeName"))]);
        await Assert.ThrowsAsync<ArgumentException>(() => _rulesets.DeleteAsync(tidy));
    }

    [Fact]
    public async Task CloneGroup_CopiesMetadataAndColumnsIntoNewGroup()
    {
        var source = await _store.CreateGroupAsync(new MappingGroup
        {
            Name = "WV General 2026", StateCode = "WV", Year = 2026, ElectionType = "General",
        });
        await SaveAsync(source.MappingGroupId,
        [
            Map("State", Val("WV")),
            Map("MailingAddressLine", Col("mailingAddress.street1"), Col("mailingAddress.street2")),
        ]);
        var withFilter = (await _store.GetSnapshotAsync(source.MappingGroupId, null))!;
        await _store.SaveVersionAsync(source.MappingGroupId, new SaveMappingVersion
        {
            SavedBy = "tester",
            Columns = withFilter.Columns,
            Filters = [new RowFilter { SourceColumn = "candidateLastName", Operator = "not_empty" }],
        });

        var clone = await _store.CloneGroupAsync(source.MappingGroupId, new MappingGroup
        {
            Name = "WV Primary 2026", StateCode = "WV", Year = 2026, ElectionType = "Primary",
        });

        Assert.NotEqual(source.MappingGroupId, clone.MappingGroupId);
        Assert.Equal("WV Primary 2026", clone.Name);
        Assert.Equal("Primary", clone.ElectionType);

        var cloned = await LatestAsync(clone.MappingGroupId);
        Assert.Equal("WV", cloned.Single(c => c.TargetColumn == "State").Inputs.Single().ManualValue);
        Assert.Equal(
            new[] { "mailingAddress.street1", "mailingAddress.street2" },
            cloned.Single(c => c.TargetColumn == "MailingAddressLine").Inputs.Select(i => i.SourceColumn));

        Assert.Equal("candidateLastName", (await _store.GetSnapshotAsync(clone.MappingGroupId, null))!.Filters.Single().SourceColumn);

        // the clone is independent: editing it leaves the source untouched
        await SaveAsync(clone.MappingGroupId, [Map("State", Val("WV"))]);
        Assert.Equal(2, (await LatestAsync(source.MappingGroupId)).Count);
    }

    [Fact]
    public async Task CloneGroup_UnknownSource_Throws() =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _store.CloneGroupAsync(999999, new MappingGroup { Name = "x", StateCode = "WV" }));

    [Fact]
    public async Task Save_LinkToADeactivatedRuleset_OnlyWhenTheGroupAlreadyHadIt()
    {
        var tidy = await RulesetAsync("Tidy", Step("trim"));
        var kept = await NewGroupAsync("WV", "kept");
        var fresh = await NewGroupAsync("WV", "fresh");
        await SaveAsync(kept.MappingGroupId, [Linked("CandidateName", "name", tidy)]);
        await _rulesets.SetActiveAsync(tidy, false);

        await SaveAsync(kept.MappingGroupId,
            [Linked("CandidateName", "name", tidy), Linked("Office", "office", tidy)]);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SaveAsync(fresh.MappingGroupId, [Linked("CandidateName", "name", tidy)]));
    }
}
