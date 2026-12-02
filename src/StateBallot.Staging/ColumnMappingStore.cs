using System.Text.RegularExpressions;
using Dapper;

namespace StateBallot.Staging;

public sealed class ColumnMappingStore
{
    private const string GroupSelect =
        """
        SELECT MappingGroupId, Name, StateCode, Year, ElectionType, Party, Description, CreatedAt, UpdatedAt,
            (SELECT MAX(v.Version) FROM MappingVersions v WHERE v.MappingGroupId = MappingGroups.MappingGroupId) AS LatestVersion
        FROM MappingGroups
        """;

    private const string VersionSelect =
        "SELECT MappingVersionId, MappingGroupId, Version, CaptureId, SavedBy, Note, CreatedAt FROM MappingVersions";

    private static readonly IReadOnlyDictionary<string, int> CatalogOrder = CandidateTargetColumns.All
        .Select((c, i) => (c.Name, i))
        .ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);

    private readonly StagingDb _db;

    public ColumnMappingStore(StagingDb db) => _db = db;

    public async Task<IReadOnlyList<MappingGroup>> ListGroupsAsync(string? stateCode = null, CancellationToken ct = default)
    {
        var state = stateCode is null ? null : NormalizeState(stateCode);
        await using var cn = await _db.OpenStagingAsync(ct);
        var groups = await cn.QueryAsync<MappingGroup>(new CommandDefinition(
            $"{GroupSelect} WHERE (@State IS NULL OR StateCode = @State) ORDER BY MappingGroupId DESC",
            new { State = state },
            cancellationToken: ct));
        return groups.ToList();
    }

    public async Task<MappingGroup?> GetGroupAsync(int groupId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        return await ReadGroupAsync(cn, groupId, ct);
    }

    public async Task<MappingGroup> CreateGroupAsync(MappingGroup group, CancellationToken ct = default)
    {
        var g = Normalize(group);
        await using var cn = await _db.OpenStagingAsync(ct);
        var id = await cn.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            INSERT INTO MappingGroups (Name, StateCode, Year, ElectionType, Party, Description, CreatedAt, UpdatedAt)
            VALUES (@Name, @StateCode, @Year, @ElectionType, @Party, @Description, UTC_TIMESTAMP(), UTC_TIMESTAMP());
            SELECT LAST_INSERT_ID();
            """,
            new { g.Name, g.StateCode, g.Year, g.ElectionType, g.Party, g.Description },
            cancellationToken: ct));
        return (await ReadGroupAsync(cn, id, ct))!;
    }

    public async Task<MappingGroup> CloneGroupAsync(int sourceGroupId, MappingGroup target, CancellationToken ct = default)
    {
        if (await GetGroupAsync(sourceGroupId, ct) is null)
            throw new ArgumentException($"No mapping group with id {sourceGroupId}.", nameof(sourceGroupId));

        var latest = await GetSnapshotAsync(sourceGroupId, null, ct);
        var created = await CreateGroupAsync(target, ct);
        if (latest?.Version is { } version)
        {
            await SaveVersionAsync(created.MappingGroupId, new SaveMappingVersion
            {
                CaptureId = version.CaptureId,
                SavedBy = version.SavedBy,
                Note = $"Cloned from group {sourceGroupId} version {version.Version}.",
                Columns = latest.Columns,
                Ignored = latest.Ignored,
                Filters = latest.Filters,
            }, ct);
            created = (await GetGroupAsync(created.MappingGroupId, ct))!;
        }
        return created;
    }

    /// <summary>The group's saved versions, newest first.</summary>
    public async Task<IReadOnlyList<MappingVersion>> ListVersionsAsync(int groupId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var versions = await cn.QueryAsync<MappingVersion>(new CommandDefinition(
            $"{VersionSelect} WHERE MappingGroupId = @Id ORDER BY Version DESC",
            new { Id = groupId }, cancellationToken: ct));
        return versions.ToList();
    }

    /// <summary>
    /// One version of the group's mapping, the newest when <paramref name="version"/> is null.
    /// A group with nothing saved yet gives an empty snapshot; a version that doesn't exist gives null.
    /// </summary>
    public async Task<MappingSnapshot?> GetSnapshotAsync(int groupId, int? version, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var found = await cn.QuerySingleOrDefaultAsync<MappingVersion>(new CommandDefinition(
            version is null
                ? $"{VersionSelect} WHERE MappingGroupId = @Id ORDER BY Version DESC LIMIT 1"
                : $"{VersionSelect} WHERE MappingGroupId = @Id AND Version = @Version",
            new { Id = groupId, Version = version }, cancellationToken: ct));

        if (found is null)
            return version is null ? new MappingSnapshot(null, [], [], []) : null;

        return new MappingSnapshot(
            found,
            await ReadColumnsAsync(cn, found.MappingVersionId, ct),
            await ReadIgnoredAsync(cn, found.MappingVersionId, ct),
            await ReadFiltersAsync(cn, found.MappingVersionId, ct));
    }

    private static async Task<List<TargetColumnMapping>> ReadColumnsAsync(
        System.Data.Common.DbConnection cn, int versionId, CancellationToken ct)
    {
        var targets = (await cn.QueryAsync<(int TargetMappingId, string TargetColumn)>(new CommandDefinition(
            "SELECT TargetMappingId, TargetColumn FROM TargetMappings WHERE MappingVersionId = @Id",
            new { Id = versionId }, cancellationToken: ct))).ToList();

        var inputs = await cn.QueryAsync<(int MappingInputId, int TargetMappingId, string Kind, string? SourceTable, string? SourceColumn, string? ManualValue)>(new CommandDefinition(
            """
            SELECT i.MappingInputId, i.TargetMappingId, i.Kind, i.SourceTable, i.SourceColumn, i.ManualValue
            FROM MappingInputs i JOIN TargetMappings t ON i.TargetMappingId = t.TargetMappingId
            WHERE t.MappingVersionId = @Id ORDER BY i.TargetMappingId, i.Position
            """,
            new { Id = versionId }, cancellationToken: ct));

        var targetRulesets = await cn.QueryAsync<(int TargetMappingId, int RulesetId)>(new CommandDefinition(
            """
            SELECT r.TargetMappingId, r.RulesetId
            FROM TargetMappingRulesets r JOIN TargetMappings t ON r.TargetMappingId = t.TargetMappingId
            WHERE t.MappingVersionId = @Id ORDER BY r.Position
            """,
            new { Id = versionId }, cancellationToken: ct));

        var inputRulesets = await cn.QueryAsync<(int MappingInputId, int RulesetId)>(new CommandDefinition(
            """
            SELECT r.MappingInputId, r.RulesetId
            FROM MappingInputRulesets r
            JOIN MappingInputs i ON r.MappingInputId = i.MappingInputId
            JOIN TargetMappings t ON i.TargetMappingId = t.TargetMappingId
            WHERE t.MappingVersionId = @Id ORDER BY r.Position
            """,
            new { Id = versionId }, cancellationToken: ct));

        var byTarget = targets.ToDictionary(
            t => t.TargetMappingId,
            t => new TargetColumnMapping { TargetColumn = t.TargetColumn });
        var inputById = new Dictionary<int, MappingInput>();

        foreach (var i in inputs)
        {
            var input = new MappingInput { Kind = i.Kind, SourceTable = i.SourceTable, SourceColumn = i.SourceColumn, ManualValue = i.ManualValue };
            inputById[i.MappingInputId] = input;
            byTarget[i.TargetMappingId].Inputs.Add(input);
        }

        foreach (var r in targetRulesets)
            byTarget[r.TargetMappingId].RulesetIds.Add(r.RulesetId);
        foreach (var r in inputRulesets)
            inputById[r.MappingInputId].RulesetIds.Add(r.RulesetId);

        return byTarget.Values
            .OrderBy(c => CatalogOrder.GetValueOrDefault(c.TargetColumn, int.MaxValue))
            .ThenBy(c => c.TargetColumn, StringComparer.Ordinal)
            .ToList();
    }

    private static async Task<List<IgnoredColumn>> ReadIgnoredAsync(
        System.Data.Common.DbConnection cn, int versionId, CancellationToken ct) =>
        (await cn.QueryAsync<IgnoredColumn>(new CommandDefinition(
            "SELECT SourceTable, SourceColumn FROM IgnoredColumns WHERE MappingVersionId = @Id ORDER BY Position",
            new { Id = versionId }, cancellationToken: ct))).ToList();

    private static async Task<List<RowFilter>> ReadFiltersAsync(
        System.Data.Common.DbConnection cn, int versionId, CancellationToken ct) =>
        (await cn.QueryAsync<RowFilter>(new CommandDefinition(
            "SELECT SourceTable, SourceColumn, Operator, Value FROM RowFilters WHERE MappingVersionId = @Id ORDER BY Position",
            new { Id = versionId }, cancellationToken: ct))).ToList();

    /// <summary>Saves the whole mapping as the group's next version. Earlier versions are left as they were.</summary>
    public async Task<MappingSnapshot> SaveVersionAsync(int groupId, SaveMappingVersion save, CancellationToken ct = default)
    {
        var entries = Clean(save.Columns);
        var ignored = CleanIgnored(save.Ignored);
        var filters = save.Filters.Select(CleanFilter).ToList();
        var savedBy = (save.SavedBy ?? "").Trim();
        if (savedBy.Length is 0 or > 100)
            throw new ArgumentException("A saved mapping needs the saver's name (up to 100 characters).", nameof(save));

        await using var cn = await _db.OpenStagingAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);

        // Also locks the group's row, so two saves can't both take the same next version number.
        var touched = await cn.ExecuteAsync(new CommandDefinition(
            "UPDATE MappingGroups SET UpdatedAt = UTC_TIMESTAMP() WHERE MappingGroupId = @Id",
            new { Id = groupId },
            transaction: tx, cancellationToken: ct));
        if (touched == 0)
            throw new ArgumentException($"No mapping group with id {groupId}.", nameof(groupId));

        // RulesetStore already refuses loops, so only existence and deactivation are checked here.
        var links = entries.SelectMany(RulesetSteps.RulesetIds).Distinct().ToList();
        if (links.Count > 0)
        {
            var found = (await cn.QueryAsync<Ruleset>(new CommandDefinition(
                "SELECT RulesetId, Name, IsActive FROM Rulesets WHERE RulesetId IN @Ids FOR UPDATE",
                new { Ids = links },
                transaction: tx, cancellationToken: ct))).ToList();
            var missing = links.Except(found.Select(r => r.RulesetId)).ToList();
            if (missing.Count > 0)
                throw new ArgumentException($"No ruleset {string.Join(", ", missing)}.", nameof(save));

            // A deactivated ruleset the latest version already runs may stay; it can't be newly added.
            var linkedBefore = await cn.QueryAsync<int>(new CommandDefinition(
                $"""
                SELECT m.RulesetId FROM ({RulesetStore.MappingReferences}) m
                WHERE m.MappingVersionId = (SELECT MappingVersionId FROM MappingVersions WHERE MappingGroupId = @Id ORDER BY Version DESC LIMIT 1)
                """,
                new { Id = groupId },
                transaction: tx, cancellationToken: ct));
            RulesetSteps.RefuseNewInactiveLinks(links, linkedBefore, found);
        }

        var versionId = await cn.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            INSERT INTO MappingVersions (MappingGroupId, Version, CaptureId, SavedBy, Note, CreatedAt)
            SELECT @Id, COALESCE(MAX(Version), 0) + 1, @CaptureId, @SavedBy, @Note, UTC_TIMESTAMP()
            FROM MappingVersions WHERE MappingGroupId = @Id;
            SELECT LAST_INSERT_ID();
            """,
            new { Id = groupId, save.CaptureId, SavedBy = savedBy, Note = Blank(save.Note) },
            transaction: tx, cancellationToken: ct));

        for (var position = 0; position < ignored.Count; position++)
            await cn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO IgnoredColumns (MappingVersionId, SourceTable, SourceColumn, Position)
                VALUES (@VersionId, @SourceTable, @SourceColumn, @Position)
                """,
                new { VersionId = versionId, ignored[position].SourceTable, ignored[position].SourceColumn, Position = position },
                transaction: tx, cancellationToken: ct));

        for (var position = 0; position < filters.Count; position++)
            await cn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO RowFilters (MappingVersionId, SourceTable, SourceColumn, Operator, Value, Position)
                VALUES (@VersionId, @SourceTable, @SourceColumn, @Operator, @Value, @Position)
                """,
                new { VersionId = versionId, filters[position].SourceTable, filters[position].SourceColumn, filters[position].Operator, filters[position].Value, Position = position },
                transaction: tx, cancellationToken: ct));

        foreach (var entry in entries)
        {
            var targetId = await cn.ExecuteScalarAsync<int>(new CommandDefinition(
                """
                INSERT INTO TargetMappings (MappingVersionId, TargetColumn) VALUES (@VersionId, @TargetColumn);
                SELECT LAST_INSERT_ID();
                """,
                new { VersionId = versionId, entry.TargetColumn },
                transaction: tx, cancellationToken: ct));

            for (var position = 0; position < entry.Inputs.Count; position++)
            {
                var input = entry.Inputs[position];
                var inputId = await cn.ExecuteScalarAsync<int>(new CommandDefinition(
                    """
                    INSERT INTO MappingInputs (TargetMappingId, Kind, SourceTable, SourceColumn, ManualValue, Position)
                    VALUES (@TargetMappingId, @Kind, @SourceTable, @SourceColumn, @ManualValue, @Position);
                    SELECT LAST_INSERT_ID();
                    """,
                    new { TargetMappingId = targetId, input.Kind, input.SourceTable, input.SourceColumn, input.ManualValue, Position = position },
                    transaction: tx, cancellationToken: ct));

                if (input.RulesetIds.Count > 0)
                    await cn.ExecuteAsync(new CommandDefinition(
                        "INSERT INTO MappingInputRulesets (MappingInputId, RulesetId, Position) VALUES (@MappingInputId, @RulesetId, @Position)",
                        input.RulesetIds.Select((id, p) => new { MappingInputId = inputId, RulesetId = id, Position = p }).ToList(),
                        transaction: tx, cancellationToken: ct));
            }

            if (entry.RulesetIds.Count > 0)
                await cn.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO TargetMappingRulesets (TargetMappingId, RulesetId, Position) VALUES (@TargetMappingId, @RulesetId, @Position)",
                    entry.RulesetIds.Select((id, p) => new { TargetMappingId = targetId, RulesetId = id, Position = p }).ToList(),
                    transaction: tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        return (await GetSnapshotAsync(groupId, null, ct))!;
    }

    private static async Task<MappingGroup?> ReadGroupAsync(
        System.Data.Common.DbConnection cn, int groupId, CancellationToken ct) =>
        await cn.QuerySingleOrDefaultAsync<MappingGroup>(new CommandDefinition(
            $"{GroupSelect} WHERE MappingGroupId = @Id", new { Id = groupId }, cancellationToken: ct));

    private static MappingGroup Normalize(MappingGroup group)
    {
        if (string.IsNullOrWhiteSpace(group.Name))
            throw new ArgumentException("A mapping group needs a name.", nameof(group));
        return new MappingGroup
        {
            MappingGroupId = group.MappingGroupId,
            Name = group.Name.Trim(),
            StateCode = NormalizeState(group.StateCode),
            Year = group.Year,
            ElectionType = Blank(group.ElectionType),
            Party = Blank(group.Party),
            Description = Blank(group.Description),
        };
    }

    private static List<TargetColumnMapping> Clean(List<TargetColumnMapping> columns)
    {
        var cleaned = new List<TargetColumnMapping>();
        foreach (var column in columns)
        {
            if (!CandidateTargetColumns.Contains(column.TargetColumn))
                throw new ArgumentException(
                    $"'{column.TargetColumn}' is not a candidate target column.", nameof(columns));

            var inputs = column.Inputs
                .Select(CleanInput)
                .OfType<MappingInput>()
                .ToList();

            if (inputs.Count == 0)
                continue;

            cleaned.Add(new TargetColumnMapping
            {
                TargetColumn = column.TargetColumn,
                Inputs = inputs,
                RulesetIds = CleanRulesetIds(column.RulesetIds),
            });
        }

        return cleaned;
    }

    private static List<int> CleanRulesetIds(List<int>? ids)
    {
        var list = ids ?? [];
        if (list.Any(id => id <= 0))
            throw new ArgumentException($"Ruleset ids must be positive, got {string.Join(", ", list.Where(id => id <= 0))}.", nameof(ids));
        return list.ToList();
    }

    private static List<IgnoredColumn> CleanIgnored(List<IgnoredColumn> ignored) =>
        ignored
            .Where(c => !string.IsNullOrWhiteSpace(c.SourceColumn))
            .Select(c => new IgnoredColumn { SourceTable = Blank(c.SourceTable), SourceColumn = c.SourceColumn.Trim() })
            .DistinctBy(c => (c.SourceTable, c.SourceColumn))
            .ToList();

    private static RowFilter CleanFilter(RowFilter filter)
    {
        var column = Blank(filter.SourceColumn)
            ?? throw new ArgumentException("A row filter needs a column.", nameof(filter));
        var name = (filter.Operator ?? "").Trim().ToLowerInvariant();
        if (!RowFilterOperators.TryGet(name, out var op))
            throw new ArgumentException($"Unknown row filter operator '{filter.Operator}'.", nameof(filter));

        // Kept verbatim, like manual values; comparisons trim it when they run.
        var value = op.NeedsValue ? filter.Value ?? "" : null;
        if (op.NeedsValue && name is not (RowFilterOperators.EqualTo or RowFilterOperators.NotEqualTo) && value!.Trim().Length == 0)
            throw new ArgumentException($"The row filter on '{column}' needs a value to test for.", nameof(filter));

        if (name is RowFilterOperators.Matches or RowFilterOperators.NotMatches)
        {
            try
            {
                _ = new Regex(value!);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"The row filter on '{column}' has an invalid pattern: {ex.Message}", nameof(filter));
            }
        }

        return new RowFilter { SourceTable = Blank(filter.SourceTable), SourceColumn = column, Operator = name, Value = value };
    }

    private static MappingInput? CleanInput(MappingInput input)
    {
        var kind = (input.Kind ?? "").Trim().ToLowerInvariant();
        var rulesetIds = CleanRulesetIds(input.RulesetIds);
        return kind switch
        {
            MappingInputKinds.Column => Blank(input.SourceColumn) is { } c
                ? new MappingInput { Kind = MappingInputKinds.Column, SourceTable = Blank(input.SourceTable), SourceColumn = c, RulesetIds = rulesetIds } : null,
            // Kept verbatim: a manual " " or ", " is a real value, e.g. a separator input.
            MappingInputKinds.Manual => !string.IsNullOrEmpty(input.ManualValue)
                ? new MappingInput { Kind = MappingInputKinds.Manual, ManualValue = input.ManualValue, RulesetIds = rulesetIds } : null,
            _ => throw new ArgumentException($"Unknown mapping input kind '{input.Kind}'.", nameof(input)),
        };
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeState(string stateCode)
    {
        var state = (stateCode ?? "").Trim().ToUpperInvariant();
        if (state.Length != 2)
            throw new ArgumentException($"State code must be two letters, got '{stateCode}'.", nameof(stateCode));
        return state;
    }
}
