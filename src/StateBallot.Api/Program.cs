using System.Security.Claims;
using Microsoft.AspNetCore.Diagnostics;
using MySqlConnector;
using StateBallot.Api;
using StateBallot.Core;
using StateBallot.Staging;

// API for the run console in ../state-roster-client. Every endpoint but sign-in needs a signed-in user (AuthApi).
// It listens on localhost unless told otherwise.
var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrEmpty(builder.Configuration["urls"]))
    builder.WebHost.UseUrls("http://localhost:5080");

// ROSTER_DATA_ROOT points the console at another data/ folder, e.g. a scratch copy next to a scratch database.
var db = StagingDb.FromEnvironment();
var dataRoot = Environment.GetEnvironmentVariable("ROSTER_DATA_ROOT") is { Length: > 0 } root
    ? Path.GetFullPath(root)
    : CollectorRunner.FindDataRoot();
var queries = new StagingQueries(db, dataRoot);
var jobs = new JobStore(db);
var regionUrls = new RegionUrlStore(db);
var users = new UserStore(db);

builder.Services.AddSingleton(db);
builder.Services.AddSingleton(queries);
builder.Services.AddSingleton(jobs);
builder.Services.AddSingleton(new DataRoot(dataRoot));
builder.Services.AddSingleton<CaptureTables>();
builder.Services.AddHostedService<JobWorker>();
builder.Services.AddConsoleAuth();

// Column mapping: see MappingApi.
builder.Services.AddSingleton<ColumnMappingStore>();
builder.Services.AddSingleton<IMappingEvaluator, MappingEvaluator>();
builder.Services.AddSingleton<RulesetStore>();
builder.Services.AddSingleton<ElectionStore>();

var app = builder.Build();
app.Logger.LogInformation("Staging {Staging}, data root {DataRoot}", StagingDb.Describe(db.StagingConnectionString), dataRoot);

// Same as the CLI's --migrate, so a fresh database works with `docker compose up web` alone. A database
// that cannot be reached still lets the API start: its endpoints answer 503 and say why.
try
{
    var migrated = await new Migrator(db.StagingConnectionString, dataRoot).ApplyAsync();
    app.Logger.LogInformation("Staging schema at version {Version} ({Applied} applied now); source links: {Inserted} seeded",
        migrated.CurrentVersion, migrated.Applied, migrated.Links.Inserted);
}
catch (Exception ex)
{
    app.Logger.LogError("The staging schema could not be migrated: {Message}", ex.Message);
}

app.UseExceptionHandler(handler => handler.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var unreachable = error is MySqlException;
    context.Response.StatusCode = unreachable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new
    {
        error = unreachable
            ? $"The staging database at {StagingDb.Describe(db.StagingConnectionString)} could not be queried: {error!.Message}"
            : error?.Message ?? "Unexpected error.",
    });
}));

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

var api = app.MapGroup("/api");
api.MapAuthApi(users);

api.MapGet("/states", async (CancellationToken ct) =>
{
    var catalog = StateCatalog.LoadFromDataRoot(dataRoot);
    var captures = (await queries.LatestCapturesAsync(ct)).ToDictionary(c => c.StateCode);
    var passes = (await queries.LatestPassesAsync(ct)).ToDictionary(p => p.StateCode);
    var succeeded = (await queries.LatestSucceededPassesAsync(ct)).ToDictionary(p => p.StateCode);
    var elections = (await queries.LatestRunsAsync(ct)).ToLookup(r => r.StateCode);
    var urls = (await regionUrls.ListAllAsync(ct)).ToLookup(u => u.StateCode);

    return catalog.Codes.Order().Select(code =>
    {
        var good = succeeded.GetValueOrDefault(code);
        return new
        {
            code,
            name = catalog.Get(code).Name,
            implemented = StateCatalog.IsImplemented(catalog.Get(code).Status),
            lastCapture = captures.GetValueOrDefault(code),
            lastPass = passes.GetValueOrDefault(code),
            gapCount = good?.Gaps.Count,
            nextRun = good?.NextRun,
            sources = good?.Sources ?? [],
            urls = urls[code],
            elections = elections[code],
        };
    });
});

api.MapGet("/states/{code}", async (string code, CancellationToken ct) =>
{
    code = code.ToUpperInvariant();
    var catalog = StateCatalog.LoadFromDataRoot(dataRoot);
    if (!catalog.TryGet(code, out var entry))
        return Results.NotFound(new { error = $"No state {code} in the catalog." });

    var good = await queries.LatestSucceededPassAsync(code, ct);
    return Results.Ok(new
    {
        code,
        name = entry.Name,
        implemented = StateCatalog.IsImplemented(entry.Status),
        gaps = good?.Gaps ?? [],
        nextRun = good?.NextRun,
        sources = good?.Sources ?? [],
        captures = await queries.CapturesAsync(code, ct),
        passes = await queries.PassesAsync(code, ct),
        runs = await queries.RunsAsync(code, ct),
    });
});

api.MapGet("/captures/{id:int}", async (int id, CancellationToken ct) =>
    await queries.CaptureAsync(id, ct) is { } capture
        ? Results.Ok(new
        {
            capture,
            fetches = await queries.FetchesAsync(id, ct),
            passes = await queries.PassesForCaptureAsync(id, ct),
            runs = await queries.RunsForCaptureAsync(id, ct),
        })
        : Results.NotFound(new { error = $"No retrieve {id}." }));

// A fetch's payload exactly as it was saved. It is served from the console's own origin, so a scraped page
// is sandboxed: its scripts cannot run, or call this API. A PDF is not, because browsers will not show a
// sandboxed PDF, and a PDF viewer runs no page scripts.
api.MapGet("/captures/{id:int}/fetches/{seq:int}/payload", async (int id, int seq, HttpResponse response, CancellationToken ct) =>
{
    if (await queries.PayloadAsync(id, seq, ct) is not { } payload)
        return Results.NotFound(new { error = $"Retrieve {id} has no saved payload for fetch {seq}. The fetch failed, or the payloads were pruned." });

    response.Headers.XContentTypeOptions = "nosniff";
    if (!payload.ContentType.Contains("pdf", StringComparison.OrdinalIgnoreCase))
        response.Headers.ContentSecurityPolicy = "sandbox";
    return Results.File(payload.Path, payload.ContentType, enableRangeProcessing: true);
});

// The retrieve's data payloads as tables exactly as the source has them, the input for column mapping.
// Extracted from the files on each request. Every table carries its full column list and row count;
// rows are paged by offset and limit, and table picks one table by name.
api.MapGet("/captures/{id:int}/tables", async (int id, string? table, int? offset, int? limit, CaptureTables captureTables, CancellationToken ct) =>
{
    var (capture, tables, error) = await captureTables.LoadAsync(id, ct);
    if (error is not null)
        return Results.NotFound(new { error });
    if (table is not null)
    {
        tables = tables.Where(t => t.Name == table).ToList();
        if (tables.Count == 0)
            return Results.NotFound(new { error = $"Retrieve {id} has no table '{table}'." });
    }

    var skip = Math.Max(0, offset ?? 0);
    var take = Math.Clamp(limit ?? 20, 0, 500);
    return Results.Ok(new
    {
        captureId = id,
        stateCode = capture!.StateCode,
        tables = tables.Select(t => new
        {
            t.Name,
            t.Role,
            t.Part,
            format = t.Format.ToString().ToLowerInvariant(),
            t.Fetches,
            t.Columns,
            rowCount = t.Rows.Count,
            offset = skip,
            rows = t.Rows.Skip(skip).Take(take),
        }),
    });
});

api.MapGet("/runs/{id:int}", async (int id, CancellationToken ct) =>
    await queries.RunAsync(id, ct) is { } run
        ? Results.Ok(new { run, pass = await queries.PassAsync(run.PassId, ct) })
        : Results.NotFound(new { error = $"No run {id}." }));

// With county, both return that county's ballot as the source published it instead of the run's own rows.
api.MapGet("/runs/{id:int}/candidates", (int id, string? q, string? county, int? offset, int? limit, CancellationToken ct) =>
    queries.CandidatesAsync(id, q, Math.Max(0, offset ?? 0), Math.Clamp(limit ?? 100, 1, 500), county, ct));

api.MapGet("/runs/{id:int}/measures", (int id, string? county, int? offset, int? limit, CancellationToken ct) =>
    queries.MeasuresAsync(id, Math.Max(0, offset ?? 0), Math.Clamp(limit ?? 100, 1, 500), county, ct));

// What changed since an earlier run of the same election: the run just before it unless `against` names
// one. The earlier runs are listed for picking another. The first run of an election has nothing to compare with.
api.MapGet("/runs/{id:int}/changes", async (int id, int? against, CancellationToken ct) =>
{
    if (await queries.RunAsync(id, ct) is not { } run)
        return Results.NotFound(new { error = $"No run {id}." });

    var earlier = await queries.EarlierRunsAsync(run, ct);
    var before = against is null ? earlier.FirstOrDefault() : earlier.FirstOrDefault(r => r.RunId == against);
    if (against is not null && before is null)
        return Results.BadRequest(new { error = $"Run {against} is not an earlier run of this election." });
    if (before is null)
        return Results.Ok(new { run, against = before, earlier, candidates = (object?)null, measures = (object?)null });

    var now = await queries.RunRowsAsync(run.RunId, ct);
    var then = await queries.RunRowsAsync(before.RunId, ct);
    return Results.Ok(new
    {
        run,
        against = before,
        earlier,
        candidates = RunChanges.Candidates(then.Candidates, now.Candidates),
        measures = RunChanges.Measures(then.Measures, now.Measures),
    });
});

api.MapGet("/runs/{id:int}/county-ballots",(int id, CancellationToken ct) => queries.CountyBallotsAsync(id, ct));

api.MapGet("/activity", async (CancellationToken ct) =>
{
    var passes = await queries.RecentPassesAsync(50, ct);
    return new
    {
        captures = await queries.RecentCapturesAsync(50, ct),
        passes,
        runs = await queries.RunsForPassesAsync(passes.Select(p => p.PassId), ct),
    };
});

api.MapGet("/jobs", async (CancellationToken ct) =>
{
    var recent = await jobs.RecentAsync(50, ct);
    return new
    {
        jobs = recent,
        runs = await queries.RunsForPassesAsync(recent.Where(j => j.PassId is not null).Select(j => j.PassId!.Value), ct),
    };
});

api.MapGet("/jobs/{id:int}", async (int id, CancellationToken ct) =>
    await jobs.GetAsync(id, ct) is { } job ? Results.Ok(job) : Results.NotFound(new { error = $"No job {id}." }));

// The console calls a capture a "retrieve", so the messages a person reads here do too.
// Queues a run and returns at once. Everything that can be refused is refused here, so a queued job is one that can start.
api.MapPost("/jobs", async (StartJob body, ClaimsPrincipal user, ColumnMappingStore mappings, ElectionStore elections, CancellationToken ct) =>
{
    IResult Refuse(string error) => Results.BadRequest(new { error });

    var state = (body.StateCode ?? "").Trim().ToUpperInvariant();
    var catalog = StateCatalog.LoadFromDataRoot(dataRoot);
    if (!catalog.TryGet(state, out var entry))
        return Refuse($"No state '{state}' in the catalog.");
    if (!StateCatalog.IsImplemented(entry.Status) || !CollectorDiscovery.Discover().ContainsKey(state))
        return Refuse($"{entry.Name} has no collector yet.");

    var kind = body.Kind;
    if (kind is not (JobStore.Capture or JobStore.Normalize or JobStore.Both))
        return Refuse($"Kind must be {JobStore.Capture}, {JobStore.Normalize} or {JobStore.Both}.");

    string? election = null;
    if (kind != JobStore.Capture && !string.IsNullOrWhiteSpace(body.ElectionFilter))
    {
        if (!DateOnly.TryParseExact(body.ElectionFilter, "yyyy-MM-dd", out _))
            return Refuse($"The election date must be yyyy-MM-dd, got '{body.ElectionFilter}'.");
        election = body.ElectionFilter;
    }

    if (body.MappingGroupId is { } groupId)
    {
        if (kind == JobStore.Capture)
            return Refuse("A mapping group is only used when normalizing.");
        if (await mappings.GetGroupAsync(groupId, ct) is not { } group)
            return Refuse($"No mapping group {groupId}.");
        if (group.StateCode != state)
            return Refuse($"Mapping group '{group.Name}' is for {group.StateCode}, not {state}.");
        if (CandidateMapper.MissingRequired((await mappings.GetSnapshotAsync(groupId, null, ct))!.Columns) is { Count: > 0 } missing)
            return Refuse($"Mapping group '{group.Name}' does not map {string.Join(", ", missing)}.");
    }

    int year;
    int? normalizeCaptureId = null;
    if (kind == JobStore.Normalize)
    {
        if (body.NormalizeCaptureId is not { } captureId)
            return Refuse("Choose the retrieve to normalize.");
        var capture = await queries.CaptureAsync(captureId, ct);
        if (capture is null)
            return Refuse($"No retrieve {captureId}.");
        if (capture.StateCode != state)
            return Refuse($"Retrieve {captureId} is for {capture.StateCode}, not {state}.");
        if (capture.Status != "succeeded")
            return Refuse($"Retrieve {captureId} is {capture.Status}. Only a succeeded retrieve can be normalized.");
        if (!capture.FilesPresent)
            return Refuse($"Retrieve {captureId}'s payloads are no longer on disk, so it cannot be normalized.");
        normalizeCaptureId = captureId;
        year = capture.Year;
    }
    else
    {
        if (body.Year is not (>= 2000 and <= 2100))
            return Refuse("Enter the election year.");
        year = body.Year.Value;
    }

    var electionIds = body.ElectionIds?.Distinct().ToList() ?? [];
    if (electionIds.Count > 0)
    {
        if (kind != JobStore.Normalize)
            return Refuse(kind == JobStore.Both
                ? "Elections can only be chosen for a normalize job. A retrieve-and-normalize job doesn't know its elections until the retrieve finishes."
                : "Elections can only be chosen for a normalize job.");
        if (election is not null)
            return Refuse("Choose elections or an election date, not both.");
        var inRetrieve = (await elections.ForCaptureAsync(normalizeCaptureId!.Value, ct)).Select(e => e.ElectionId).ToHashSet();
        if (electionIds.Where(id => !inRetrieve.Contains(id)).ToList() is [var missing, ..])
            return Refuse($"Election {missing} is not in retrieve {normalizeCaptureId}.");
    }

    if (await jobs.ActiveForStateAsync(state, ct) is { } active)
        return Results.Conflict(new { error = $"{entry.Name} already has job {active.JobId} {active.Status}. Wait for it to finish." });

    var jobId = await jobs.EnqueueAsync(new JobStore.NewJob(state, year, kind, normalizeCaptureId, election, user.UserName(), body.MappingGroupId, electionIds), ct);
    return Results.Accepted($"/api/jobs/{jobId}", await jobs.GetAsync(jobId, ct));
});

api.MapRegionUrlApi(regionUrls, dataRoot);
api.MapRulesetApi();
api.MapElectionApi();

app.MapMappingApi();

app.Run();

internal sealed record StartJob(
    string? StateCode, int? Year, string? Kind, int? NormalizeCaptureId, string? ElectionFilter, int? MappingGroupId,
    IReadOnlyList<int>? ElectionIds);
