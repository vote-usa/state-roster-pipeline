using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using StateBallot.Core.Raw;

namespace StateBallot.Staging;

/// <summary>
/// Read side of roster_staging: captures, passes, runs and their rows, shaped for display.
/// Nothing here writes. Timestamps come back as UTC ISO strings and dates as yyyy-MM-dd.
/// </summary>
public sealed class StagingQueries
{
    private const string CaptureColumns =
        """
        CaptureId, StateCode, Year, Status, Source, RequestedBy,
        DATE_FORMAT(StartedAt, '%Y-%m-%dT%H:%i:%sZ') AS StartedAt,
        DATE_FORMAT(FinishedAt, '%Y-%m-%dT%H:%i:%sZ') AS FinishedAt,
        Wayback, RawDir, FetchCount, RawBytes, Version, GitSha, ErrorText
        """;

    private const string PassColumns =
        """
        PassId, CaptureId, StateCode, Year, Status, Source, RequestedBy,
        DATE_FORMAT(RequestedAt, '%Y-%m-%dT%H:%i:%sZ') AS RequestedAt,
        DATE_FORMAT(FinishedAt, '%Y-%m-%dT%H:%i:%sZ') AS FinishedAt,
        DATE_FORMAT(ElectionFilter, '%Y-%m-%d') AS ElectionFilter, Version, GitSha,
        RunCount, CandidateCount, MeasureCount, CountyBallotCount, CountyDirectoryCount,
        ProposedMeasureCount, UnassignedRowCount, GapsJson, ErrorText
        """;

    private const string RunColumns =
        """
        r.RunId, r.PassId, r.StateCode, DATE_FORMAT(r.ElectionDate, '%Y-%m-%d') AS ElectionDate,
        r.ElectionType, r.ElectionName, r.SourceElectionId, r.IsPending,
        r.CandidateCount, r.MeasureCount, r.CountyBallotCount, r.MappingGroupId, r.MappingVersionId, r.ElectionId,
        DATE_FORMAT(r.CreatedAt, '%Y-%m-%dT%H:%i:%sZ') AS CreatedAt
        """;

    private readonly StagingDb _db;
    private readonly string _dataRoot;

    /// <param name="dataRoot">Pipeline data root, used to tell whether a capture's payloads are still on disk.</param>
    public StagingQueries(StagingDb db, string dataRoot)
    {
        _db = db;
        _dataRoot = dataRoot;
    }

    public sealed class CaptureView
    {
        public int CaptureId { get; init; }
        public string StateCode { get; init; } = "";
        public int Year { get; init; }
        public string Status { get; init; } = "";
        public string Source { get; init; } = "";
        public string RequestedBy { get; init; } = "";
        public string StartedAt { get; init; } = "";
        public string? FinishedAt { get; init; }
        public string? Wayback { get; init; }
        public string? RawDir { get; init; }
        public int FetchCount { get; init; }
        public long RawBytes { get; init; }
        public string? Version { get; init; }
        public string? GitSha { get; init; }
        public string? ErrorText { get; init; }
        public string? LogText { get; init; }

        /// <summary>False once --keep-raw has pruned the payloads, after which the capture cannot be normalized.</summary>
        public bool FilesPresent { get; set; }
    }

    public sealed class FetchView
    {
        public int Seq { get; init; }
        public string? Role { get; init; }
        [JsonIgnore] public string? KeysJson { get; init; }
        public JsonElement? Keys => Parse(KeysJson);
        public string Method { get; init; } = "";
        public string Url { get; init; } = "";
        public int? Status { get; init; }
        public string? ContentType { get; init; }
        public long? Bytes { get; init; }
        public long DurationMs { get; init; }
        public string? Error { get; init; }
        [JsonIgnore] public string? FileName { get; init; }

        /// <summary>False for a fetch that failed or got a 4xx. A pruned capture still says true; check FilesPresent.</summary>
        public bool HasPayload => FileName is not null;
    }

    /// <summary>A saved payload on disk, and the content type the source sent it with.</summary>
    public sealed record PayloadFile(string Path, string ContentType);

    public sealed record SourceView(string Group, string Url, string Format, bool Hashed);

    public sealed record NextRunView(string? After, string? Reason);

    public sealed class PassView
    {
        public int PassId { get; init; }

        /// <summary>The recorded elections the pass was limited to. Empty means every election.</summary>
        public IReadOnlyList<int> ElectionIds { get; set; } = [];
        public int? CaptureId { get; init; }
        public string StateCode { get; init; } = "";
        public int Year { get; init; }
        public string Status { get; init; } = "";
        public string Source { get; init; } = "";
        public string RequestedBy { get; init; } = "";
        public string RequestedAt { get; init; } = "";
        public string? FinishedAt { get; init; }
        public string? ElectionFilter { get; init; }
        public string? Version { get; init; }
        public string? GitSha { get; init; }
        public int RunCount { get; init; }
        public int CandidateCount { get; init; }
        public int MeasureCount { get; init; }
        public int CountyBallotCount { get; init; }
        public int CountyDirectoryCount { get; init; }
        public int ProposedMeasureCount { get; init; }
        public int UnassignedRowCount { get; init; }
        [JsonIgnore] public string? GapsJson { get; init; }
        [JsonIgnore] public string? SourcesJson { get; init; }
        public string? Summary { get; init; }
        public string? LogText { get; init; }
        public string? ErrorText { get; init; }

        public IReadOnlyList<string> Gaps =>
            Parse(GapsJson) is { ValueKind: JsonValueKind.Array } gaps
                ? gaps.EnumerateArray().Select(g => g.ToString()).ToList()
                : [];

        /// <summary>When the collector recommends collecting again. Only filled where SourcesJson was selected.</summary>
        public NextRunView? NextRun =>
            Parse(SourcesJson) is { ValueKind: JsonValueKind.Object } sources
            && sources.TryGetProperty("next_run", out var next) && next.ValueKind == JsonValueKind.Object
                ? new NextRunView(Text(next, "recommended_after"), Text(next, "reason"))
                : null;

        /// <summary>The source URLs the pass reported, one row per URL. County ballot sources are summarized as one row.</summary>
        public IReadOnlyList<SourceView> Sources
        {
            get
            {
                var rows = new List<SourceView>();
                if (Parse(SourcesJson) is not { ValueKind: JsonValueKind.Object } sources)
                    return rows;
                foreach (var group in sources.EnumerateObject())
                {
                    if (group.Name is "gaps" or "next_run")
                        continue;
                    if (group.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in group.Value.EnumerateArray())
                            rows.Add(new SourceView(group.Name, Text(entry, "url") ?? "", Text(entry, "format") ?? "", HasHash(entry)));
                    }
                    else if (group.Value.ValueKind == JsonValueKind.Object)
                    {
                        var counties = group.Value.EnumerateObject().ToList();
                        var urls = counties.Sum(c => c.Value.ValueKind == JsonValueKind.Array ? c.Value.GetArrayLength() : 0);
                        rows.Add(new SourceView(group.Name, $"{counties.Count} counties, {urls} source URLs", "", true));
                    }
                }
                return rows;
            }
        }

        private static bool HasHash(JsonElement entry) =>
            entry.ValueKind == JsonValueKind.Object
            && entry.TryGetProperty("payload_sha256", out var hashes)
            && hashes.ValueKind == JsonValueKind.Array && hashes.GetArrayLength() > 0;
    }

    public sealed class RunView
    {
        public int RunId { get; init; }
        public int PassId { get; init; }
        public string StateCode { get; init; } = "";
        public string ElectionDate { get; init; } = "";
        public string ElectionType { get; init; } = "";
        public string ElectionName { get; init; } = "";
        public string SourceElectionId { get; init; } = "";
        public bool IsPending { get; init; }
        public int CandidateCount { get; init; }
        public int MeasureCount { get; init; }
        public int CountyBallotCount { get; init; }
        public int? MappingGroupId { get; init; }
        public int? MappingVersionId { get; init; }

        /// <summary>The recorded election, when the collector discovered it.</summary>
        public int? ElectionId { get; init; }
        public string CreatedAt { get; init; } = "";

        /// <summary>Runs stored for the same election. Only filled by <see cref="LatestRunsAsync"/>.</summary>
        public long RunCount { get; init; }
    }

    public sealed class CandidateView
    {
        public string Office { get; init; } = "";
        public string? District { get; init; }
        public string? County { get; init; }
        public string Name { get; init; } = "";
        public string? Party { get; init; }
        public string? Status { get; init; }
        public string? OcdDivisionId { get; init; }
        public string? SourceOfficeType { get; init; }
    }

    public sealed class MeasureView
    {
        public string MeasureId { get; init; } = "";
        public string? Title { get; init; }
        public string Jurisdiction { get; init; } = "";
        public string? County { get; init; }
    }

    public sealed class CountyBallotView
    {
        public string County { get; init; } = "";
        public int CandidateCount { get; init; }
        public int MeasureCount { get; init; }
    }

    public sealed record Page<T>(long Total, IReadOnlyList<T> Rows);

    /// <summary>The newest capture of each state.</summary>
    public Task<IReadOnlyList<CaptureView>> LatestCapturesAsync(CancellationToken ct = default) =>
        CapturesWhereAsync("CaptureId IN (SELECT MAX(CaptureId) FROM Captures GROUP BY StateCode)", null, ct);

    public Task<IReadOnlyList<CaptureView>> CapturesAsync(string stateCode, CancellationToken ct = default) =>
        CapturesWhereAsync("StateCode = @StateCode ORDER BY CaptureId DESC", new { StateCode = stateCode }, ct);

    public Task<IReadOnlyList<CaptureView>> RecentCapturesAsync(int limit, CancellationToken ct = default) =>
        CapturesWhereAsync("1 = 1 ORDER BY CaptureId DESC LIMIT @Limit", new { Limit = limit }, ct);

    public async Task<CaptureView?> CaptureAsync(int captureId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var capture = await cn.QuerySingleOrDefaultAsync<CaptureView>(new CommandDefinition(
            $"SELECT {CaptureColumns}, LogText FROM Captures WHERE CaptureId = @CaptureId",
            new { CaptureId = captureId }, cancellationToken: ct));
        if (capture is not null)
            capture.FilesPresent = FilesPresent(capture.RawDir);
        return capture;
    }

    public async Task<IReadOnlyList<FetchView>> FetchesAsync(int captureId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        return (await cn.QueryAsync<FetchView>(new CommandDefinition(
            """
            SELECT Seq, Role, KeysJson, Method, Url, Status, ContentType, Bytes, DurationMs, Error, FileName
            FROM CaptureFetches WHERE CaptureId = @CaptureId ORDER BY Seq
            """,
            new { CaptureId = captureId }, cancellationToken: ct))).AsList();
    }

    /// <summary>
    /// The file a fetch's payload was saved to, or null when there is none: the fetch failed, the capture's
    /// payloads were pruned, or the stored path would lead outside data/raw.
    /// </summary>
    public async Task<PayloadFile?> PayloadAsync(int captureId, int seq, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var (rawDir, fileName, contentType) = await cn.QuerySingleOrDefaultAsync<(string?, string?, string?)>(new CommandDefinition(
            """
            SELECT c.RawDir, f.FileName, f.ContentType
            FROM CaptureFetches f JOIN Captures c ON c.CaptureId = f.CaptureId
            WHERE f.CaptureId = @CaptureId AND f.Seq = @Seq
            """,
            new { CaptureId = captureId, Seq = seq }, cancellationToken: ct));
        if (rawDir is null || fileName is null)
            return null;

        var rawRoot = Path.GetFullPath(Path.Combine(_dataRoot, "raw")) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(_dataRoot, rawDir, fileName));
        if (!path.StartsWith(rawRoot, StringComparison.Ordinal) || !File.Exists(path))
            return null;
        return new PayloadFile(path, contentType ?? "application/octet-stream");
    }

    /// <summary>The newest pass of each state, any status.</summary>
    public Task<IReadOnlyList<PassView>> LatestPassesAsync(CancellationToken ct = default) =>
        PassesWhereAsync(PassColumns, "PassId IN (SELECT MAX(PassId) FROM CollectionPasses GROUP BY StateCode)", null, ct);

    /// <summary>The newest succeeded pass of each state, with its sources so gaps and the next-run advice are available.</summary>
    public Task<IReadOnlyList<PassView>> LatestSucceededPassesAsync(CancellationToken ct = default) =>
        PassesWhereAsync(
            $"{PassColumns}, SourcesJson",
            "PassId IN (SELECT MAX(PassId) FROM CollectionPasses WHERE Status = 'succeeded' GROUP BY StateCode)", null, ct);

    /// <summary>One state's newest succeeded pass, with its sources.</summary>
    public async Task<PassView?> LatestSucceededPassAsync(string stateCode, CancellationToken ct = default) =>
        (await PassesWhereAsync(
            $"{PassColumns}, SourcesJson",
            "StateCode = @StateCode AND Status = 'succeeded' ORDER BY PassId DESC LIMIT 1", new { StateCode = stateCode }, ct)).SingleOrDefault();

    public Task<IReadOnlyList<PassView>> PassesAsync(string stateCode, CancellationToken ct = default) =>
        PassesWhereAsync(PassColumns, "StateCode = @StateCode ORDER BY PassId DESC", new { StateCode = stateCode }, ct);

    public Task<IReadOnlyList<PassView>> PassesForCaptureAsync(int captureId, CancellationToken ct = default) =>
        PassesWhereAsync(PassColumns, "CaptureId = @CaptureId ORDER BY PassId DESC", new { CaptureId = captureId }, ct);

    public Task<IReadOnlyList<PassView>> RecentPassesAsync(int limit, CancellationToken ct = default) =>
        PassesWhereAsync(PassColumns, "1 = 1 ORDER BY PassId DESC LIMIT @Limit", new { Limit = limit }, ct);

    public async Task<PassView?> PassAsync(int passId, CancellationToken ct = default) =>
        (await PassesWhereAsync(
            $"{PassColumns}, SourcesJson, Summary, LogText", "PassId = @PassId", new { PassId = passId }, ct)).SingleOrDefault();

    /// <summary>
    /// The newest run of every election, with how many runs that election has. An election is a
    /// state, date, type and source election id, because two elections can share a date and a type.
    /// Elections on one date keep the order they were first stored in, however often they are re-run.
    /// </summary>
    public async Task<IReadOnlyList<RunView>> LatestRunsAsync(CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        return (await cn.QueryAsync<RunView>(new CommandDefinition(
            $"""
            SELECT * FROM (
                SELECT {RunColumns},
                    ROW_NUMBER() OVER (PARTITION BY r.StateCode, r.ElectionDate, r.ElectionType, r.SourceElectionId ORDER BY r.RunId DESC) AS Newest,
                    COUNT(*) OVER (PARTITION BY r.StateCode, r.ElectionDate, r.ElectionType, r.SourceElectionId) AS RunCount,
                    MIN(r.RunId) OVER (PARTITION BY r.StateCode, r.ElectionDate, r.ElectionType, r.SourceElectionId) AS FirstRunId
                FROM Runs r) ranked
            WHERE Newest = 1 ORDER BY StateCode, ElectionDate, FirstRunId
            """,
            cancellationToken: ct))).AsList();
    }

    public Task<IReadOnlyList<RunView>> RunsAsync(string stateCode, CancellationToken ct = default) =>
        RunsWhereAsync("r.StateCode = @StateCode", new { StateCode = stateCode }, ct);

    public Task<IReadOnlyList<RunView>> RunsForCaptureAsync(int captureId, CancellationToken ct = default) =>
        RunsWhereAsync(
            "r.PassId IN (SELECT PassId FROM CollectionPasses WHERE CaptureId = @CaptureId)", new { CaptureId = captureId }, ct);

    public Task<IReadOnlyList<RunView>> RunsForPassesAsync(IEnumerable<int> passIds, CancellationToken ct = default) =>
        RunsWhereAsync("r.PassId IN @PassIds", new { PassIds = passIds.DefaultIfEmpty(-1).ToArray() }, ct);

    public async Task<RunView?> RunAsync(int runId, CancellationToken ct = default) =>
        (await RunsWhereAsync("r.RunId = @RunId", new { RunId = runId }, ct)).SingleOrDefault();

    /// <summary>
    /// One page of a run's candidates. A search matches any of office, district, county, name, party
    /// or filing status. With a county, the rows are that county's ballot as the source published it
    /// (statewide races included), which carries no filing status.
    /// </summary>
    public async Task<Page<CandidateView>> CandidatesAsync(
        int runId, string? search, int offset, int limit, string? county = null, CancellationToken ct = default)
    {
        var byCounty = !string.IsNullOrWhiteSpace(county);
        var from = byCounty
            ? "RunCountyBallotCandidates c JOIN RunCountyBallots b ON b.RunCountyBallotId = c.RunCountyBallotId"
            : "RunCandidates c";
        var where = byCounty ? "c.RunId = @RunId AND b.County = @County" : "c.RunId = @RunId";
        var searched = byCounty
            ? "CONCAT_WS(' ', c.Office, c.District, c.CandidateName, c.Party)"
            : "CONCAT_WS(' ', c.Office, c.District, c.County, c.CandidateName, c.Party, c.Status)";
        if (!string.IsNullOrWhiteSpace(search))
            where += $" AND {searched} LIKE @Search";
        var columns = byCounty
            ? "c.Office, c.District, b.County, c.CandidateName AS Name, c.Party, NULL AS Status, c.OcdDivisionId, c.SourceOfficeType"
            : "c.Office, c.District, c.County, c.CandidateName AS Name, c.Party, c.Status, c.OcdDivisionId, c.SourceOfficeType";
        var order = byCounty ? "c.Id" : "c.RunCandidateId";
        var args = new { RunId = runId, County = county, Search = $"%{EscapeLike(search)}%", Offset = offset, Limit = limit };

        await using var cn = await _db.OpenStagingAsync(ct);
        var total = await cn.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT COUNT(*) FROM {from} WHERE {where}", args, cancellationToken: ct));
        var rows = await cn.QueryAsync<CandidateView>(new CommandDefinition(
            $"SELECT {columns} FROM {from} WHERE {where} ORDER BY {order} LIMIT @Limit OFFSET @Offset",
            args, cancellationToken: ct));
        return new Page<CandidateView>(total, rows.AsList());
    }

    /// <summary>One page of a run's measures, or of one county's ballot measures when a county is given.</summary>
    public async Task<Page<MeasureView>> MeasuresAsync(
        int runId, int offset, int limit, string? county = null, CancellationToken ct = default)
    {
        var byCounty = !string.IsNullOrWhiteSpace(county);
        var from = byCounty
            ? "RunCountyBallotMeasures m JOIN RunCountyBallots b ON b.RunCountyBallotId = m.RunCountyBallotId"
            : "RunMeasures m";
        var where = byCounty ? "m.RunId = @RunId AND b.County = @County" : "m.RunId = @RunId";
        var columns = byCounty ? "m.MeasureId, m.Title, m.Jurisdiction, b.County" : "m.MeasureId, m.Title, m.Jurisdiction, m.County";
        var order = byCounty ? "m.Id" : "m.RunMeasureId";
        var args = new { RunId = runId, County = county, Offset = offset, Limit = limit };

        await using var cn = await _db.OpenStagingAsync(ct);
        var total = await cn.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT COUNT(*) FROM {from} WHERE {where}", args, cancellationToken: ct));
        var rows = await cn.QueryAsync<MeasureView>(new CommandDefinition(
            $"SELECT {columns} FROM {from} WHERE {where} ORDER BY {order} LIMIT @Limit OFFSET @Offset",
            args, cancellationToken: ct));
        return new Page<MeasureView>(total, rows.AsList());
    }

    /// <summary>The runs of the same election stored before this one, newest first. See <see cref="LatestRunsAsync"/> for what an election is.</summary>
    public Task<IReadOnlyList<RunView>> EarlierRunsAsync(RunView run, CancellationToken ct = default) =>
        RunsWhereAsync(
            """
            r.StateCode = @StateCode AND r.ElectionDate = @ElectionDate AND r.ElectionType = @ElectionType
            AND r.SourceElectionId = @SourceElectionId AND r.RunId < @RunId
            """,
            new { run.StateCode, run.ElectionDate, run.ElectionType, run.SourceElectionId, run.RunId }, ct);

    /// <summary>Every candidate and measure of a run, in stored order, with the values <see cref="RunChanges"/> compares.</summary>
    public async Task<RunChanges.RunRows> RunRowsAsync(int runId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var candidates = await cn.QueryAsync<RunChanges.ComparedCandidate>(new CommandDefinition(
            """
            SELECT Office, District, County, CandidateName AS Name, Party, Status, SourceCandidateId, FilingDate,
                Email, Phone, Website, Occupation, MailingAddressLine, MailingCity, MailingZip, OcdDivisionId
            FROM RunCandidates WHERE RunId = @RunId ORDER BY RunCandidateId
            """,
            new { RunId = runId }, cancellationToken: ct));
        var measures = await cn.QueryAsync<RunChanges.ComparedMeasure>(new CommandDefinition(
            """
            SELECT MeasureId, Title, Summary, FullTextUrl, Jurisdiction, County, OcdDivisionId
            FROM RunMeasures WHERE RunId = @RunId ORDER BY RunMeasureId
            """,
            new { RunId = runId }, cancellationToken: ct));
        return new RunChanges.RunRows(candidates.AsList(), measures.AsList());
    }

    public async Task<IReadOnlyList<CountyBallotView>> CountyBallotsAsync(int runId, CancellationToken ct = default)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        return (await cn.QueryAsync<CountyBallotView>(new CommandDefinition(
            "SELECT County, CandidateCount, MeasureCount FROM RunCountyBallots WHERE RunId = @RunId ORDER BY County",
            new { RunId = runId }, cancellationToken: ct))).AsList();
    }

    private async Task<IReadOnlyList<CaptureView>> CapturesWhereAsync(string where, object? args, CancellationToken ct)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var captures = (await cn.QueryAsync<CaptureView>(new CommandDefinition(
            $"SELECT {CaptureColumns} FROM Captures WHERE {where}", args, cancellationToken: ct))).AsList();
        foreach (var capture in captures)
            capture.FilesPresent = FilesPresent(capture.RawDir);
        return captures;
    }

    private async Task<IReadOnlyList<PassView>> PassesWhereAsync(string columns, string where, object? args, CancellationToken ct)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var passes = (await cn.QueryAsync<PassView>(new CommandDefinition(
            $"SELECT {columns} FROM CollectionPasses WHERE {where}", args, cancellationToken: ct))).AsList();
        if (passes.Count == 0)
            return passes;
        var chosen = (await cn.QueryAsync<(int PassId, int ElectionId)>(new CommandDefinition(
                "SELECT PassId, ElectionId FROM PassElections WHERE PassId IN @Ids ORDER BY ElectionId",
                new { Ids = passes.Select(p => p.PassId).ToArray() }, cancellationToken: ct)))
            .ToLookup(x => x.PassId, x => x.ElectionId);
        foreach (var pass in passes)
            pass.ElectionIds = chosen[pass.PassId].ToList();
        return passes;
    }

    /// <summary>
    /// Runs built with a mapping version that references any of the rulesets, at a target column
    /// or on an input, newest first.
    /// </summary>
    public Task<IReadOnlyList<RunView>> RunsUsingRulesetsAsync(IEnumerable<int> rulesetIds, int limit, CancellationToken ct = default) =>
        RunsWhereAsync(
            """
            r.MappingVersionId IN (
                SELECT t.MappingVersionId FROM TargetMappings t
                WHERE (EXISTS (SELECT 1 FROM TargetMappingRulesets tr WHERE tr.TargetMappingId = t.TargetMappingId AND tr.RulesetId IN @Ids)
                    OR EXISTS (SELECT 1 FROM MappingInputs i JOIN MappingInputRulesets ir ON ir.MappingInputId = i.MappingInputId
                               WHERE i.TargetMappingId = t.TargetMappingId AND ir.RulesetId IN @Ids)))
            """,
            new { Ids = rulesetIds.DefaultIfEmpty(-1).ToArray() }, ct, limit);

    private async Task<IReadOnlyList<RunView>> RunsWhereAsync(string where, object? args, CancellationToken ct)
    {
        return await RunsWhereAsync(where, args, ct, null);
    }

    private async Task<IReadOnlyList<RunView>> RunsWhereAsync(string where, object? args, CancellationToken ct, int? limit)
    {
        await using var cn = await _db.OpenStagingAsync(ct);
        var top = limit is { } n ? $" LIMIT {n}" : "";
        return (await cn.QueryAsync<RunView>(new CommandDefinition(
            $"SELECT {RunColumns} FROM Runs r WHERE {where} ORDER BY r.RunId DESC{top}", args, cancellationToken: ct))).AsList();
    }

    // The same test CollectorRunner makes before it will normalize a capture.
    private bool FilesPresent(string? rawDir) =>
        rawDir is not null && File.Exists(Path.Combine(_dataRoot, rawDir, RawSink.LogFileName));

    private static string EscapeLike(string? text) =>
        (text ?? "").Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
