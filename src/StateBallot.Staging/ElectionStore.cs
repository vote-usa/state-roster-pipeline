using System.Globalization;
using Dapper;
using MySqlConnector;
using StateBallot.Core;

namespace StateBallot.Staging;

public static class MappingGroupSources
{
    public const string Inherited = "inherited";
    public const string Assigned = "assigned";
}

/// <summary>Elections as collectors discover them, and the mapping group each one's candidates are built with.</summary>
public sealed class ElectionStore
{
    private const string Columns =
        """
        ElectionId, StateCode, DATE_FORMAT(ElectionDate, '%Y-%m-%d') AS ElectionDate, SourceElectionId, ElectionType,
        ElectionName, SeriesKey, MappingGroupId, MappingGroupSource, FirstCaptureId, LastCaptureId,
        DATE_FORMAT(CreatedAt, '%Y-%m-%dT%H:%i:%sZ') AS CreatedAt, DATE_FORMAT(UpdatedAt, '%Y-%m-%dT%H:%i:%sZ') AS UpdatedAt
        """;

    private readonly StagingDb _db;

    public ElectionStore(StagingDb db) => _db = db;

    public sealed class ElectionRecord
    {
        public int ElectionId { get; init; }
        public string StateCode { get; init; } = "";
        public string ElectionDate { get; init; } = "";
        public string SourceElectionId { get; init; } = "";
        public string ElectionType { get; init; } = "";
        public string ElectionName { get; init; } = "";
        public string SeriesKey { get; init; } = "";
        public int? MappingGroupId { get; init; }
        public string? MappingGroupSource { get; init; }
        public int? FirstCaptureId { get; init; }
        public int? LastCaptureId { get; init; }
        public string CreatedAt { get; init; } = "";
        public string UpdatedAt { get; init; } = "";

        /// <summary>Whether this records the election with the source's id on the date (yyyy-MM-dd).</summary>
        public bool Matches(string sourceElectionId, string date) => SourceElectionId == sourceElectionId && ElectionDate == date;

        public bool Matches(Election election) =>
            Matches(election.ElectionId, election.ElectionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        public DateOnly Date() => DateOnly.ParseExact(ElectionDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public sealed record Recorded(IReadOnlyList<ElectionRecord> Elections, int Added);

    /// <summary>
    /// Adds the elections not seen before and refreshes the rest, and links each to the capture that showed it.
    /// A new election takes the mapping group of the latest earlier election in its series, or failing that
    /// the latest later one.
    /// </summary>
    public async Task<Recorded> RecordAsync(
        string stateCode, int? captureId, IReadOnlyList<Election> elections, CancellationToken ct = default)
    {
        // A concurrent discovery can add the same election first; trying again refreshes it instead.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RecordOnceAsync(stateCode, captureId, elections, ct);
            }
            catch (MySqlException ex) when (
                ex.ErrorCode is MySqlErrorCode.DuplicateKeyEntry or MySqlErrorCode.LockDeadlock && attempt < 3)
            {
            }
        }
    }

    private async Task<Recorded> RecordOnceAsync(
        string stateCode, int? captureId, IReadOnlyList<Election> elections, CancellationToken ct)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        var ids = new List<int>();
        var added = 0;

        foreach (var election in elections)
        {
            var args = new
            {
                StateCode = stateCode,
                ElectionDate = election.ElectionDate.ToString("yyyy-MM-dd"),
                SourceElectionId = election.ElectionId,
                election.ElectionType,
                ElectionName = election.Name,
                election.SeriesKey,
                CaptureId = captureId,
            };

            var existing = await cn.ExecuteScalarAsync<int?>(new CommandDefinition(
                """
                SELECT ElectionId FROM Elections
                WHERE StateCode = @StateCode AND ElectionDate = @ElectionDate AND SourceElectionId = @SourceElectionId
                """, args, tx, cancellationToken: ct));

            if (existing is { } id)
            {
                await cn.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE Elections SET ElectionType = @ElectionType, ElectionName = @ElectionName, SeriesKey = @SeriesKey,
                        LastCaptureId = COALESCE(@CaptureId, LastCaptureId), UpdatedAt = UTC_TIMESTAMP()
                    WHERE ElectionId = @Id
                    """, new { args.ElectionType, args.ElectionName, args.SeriesKey, args.CaptureId, Id = id }, tx, cancellationToken: ct));
                ids.Add(id);
                continue;
            }

            var inherited = await cn.ExecuteScalarAsync<int?>(new CommandDefinition(
                """
                SELECT MappingGroupId FROM Elections
                WHERE SeriesKey = @SeriesKey AND MappingGroupId IS NOT NULL
                ORDER BY ElectionDate < @ElectionDate DESC, ElectionDate DESC
                LIMIT 1
                """, args, tx, cancellationToken: ct));

            ids.Add(await cn.ExecuteScalarAsync<int>(new CommandDefinition(
                """
                INSERT INTO Elections (StateCode, ElectionDate, SourceElectionId, ElectionType, ElectionName, SeriesKey,
                    MappingGroupId, MappingGroupSource, FirstCaptureId, LastCaptureId, CreatedAt, UpdatedAt)
                VALUES (@StateCode, @ElectionDate, @SourceElectionId, @ElectionType, @ElectionName, @SeriesKey,
                    @MappingGroupId, @MappingGroupSource, @CaptureId, @CaptureId, UTC_TIMESTAMP(), UTC_TIMESTAMP());
                SELECT LAST_INSERT_ID();
                """,
                new
                {
                    args.StateCode, args.ElectionDate, args.SourceElectionId, args.ElectionType, args.ElectionName,
                    args.SeriesKey, args.CaptureId,
                    MappingGroupId = inherited,
                    MappingGroupSource = inherited is null ? null : MappingGroupSources.Inherited,
                }, tx, cancellationToken: ct)));
            added++;
        }

        if (captureId is not null)
            await cn.ExecuteAsync(new CommandDefinition(
                "INSERT IGNORE INTO CaptureElections (CaptureId, ElectionId) VALUES (@CaptureId, @ElectionId)",
                ids.Select(id => new { CaptureId = captureId, ElectionId = id }), tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        if (ids.Count == 0)
            return new Recorded([], 0);
        var rows = await cn.QueryAsync<ElectionRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM Elections WHERE ElectionId IN @Ids ORDER BY ElectionDate, SourceElectionId",
            new { Ids = ids }, cancellationToken: ct));
        return new Recorded(rows.ToList(), added);
    }

    public async Task<IReadOnlyList<ElectionRecord>> ListAsync(string? stateCode = null, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var rows = await cn.QueryAsync<ElectionRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM Elections WHERE @StateCode IS NULL OR StateCode = @StateCode ORDER BY StateCode, ElectionDate DESC, SourceElectionId",
            new { StateCode = stateCode?.ToUpperInvariant() }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>The elections recorded from the capture, newest first. Empty when none have been.</summary>
    public async Task<IReadOnlyList<ElectionRecord>> ForCaptureAsync(int captureId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var rows = await cn.QueryAsync<ElectionRecord>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM Elections
            WHERE ElectionId IN (SELECT ElectionId FROM CaptureElections WHERE CaptureId = @CaptureId)
            ORDER BY ElectionDate DESC, SourceElectionId
            """,
            new { CaptureId = captureId }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<ElectionRecord?> GetAsync(int electionId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        return await cn.QuerySingleOrDefaultAsync<ElectionRecord>(new CommandDefinition(
            $"SELECT {Columns} FROM Elections WHERE ElectionId = @Id", new { Id = electionId }, cancellationToken: ct));
    }

    /// <summary>Sets the group a person chose for the election; null means the collector's own mapping.</summary>
    public async Task<ElectionRecord?> AssignMappingGroupAsync(int electionId, int? mappingGroupId, CancellationToken ct = default)
    {
        await using (var cn = await _db.OpenStagingAsync(ct))
        {
            var updated = await cn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE Elections SET MappingGroupId = @MappingGroupId, MappingGroupSource = @Source, UpdatedAt = UTC_TIMESTAMP()
                WHERE ElectionId = @Id
                """,
                new { Id = electionId, MappingGroupId = mappingGroupId, Source = mappingGroupId is null ? null : MappingGroupSources.Assigned },
                cancellationToken: ct));
            if (updated == 0)
                return null;
        }
        return await GetAsync(electionId, ct);
    }
}
