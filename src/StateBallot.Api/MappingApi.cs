using StateBallot.Staging;

namespace StateBallot.Api;

public static class MappingApi
{
    public static void MapMappingApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/targets", () =>
            Results.Ok(CandidateTargetColumns.All.Select(c => new { c.Name, c.Required })));

        app.MapGet("/api/filter-operators", () => Results.Ok(RowFilterOperators.All));

        // Runs the current (possibly unsaved) mapping over a page of one of a retrieve's tables, using the
        // real evaluator. An input that names a different table reads "" here. Rows the filters drop are still
        // mapped, so the screen can show them, and come back with kept false; keptCount covers the whole table.
        // Rulesets run as they are saved now; a missing ruleset or a loop fails its column on every row.
        app.MapPost("/api/preview", async (PreviewRequest req, IMappingEvaluator evaluator, CaptureTables captureTables, RulesetStore rulesets, CancellationToken ct) =>
        {
            var (_, tables, error) = await captureTables.LoadAsync(req.CaptureId, ct);
            if (error is not null)
                return Results.NotFound(new { error });
            if (tables.FirstOrDefault(t => t.Name == req.Table) is not { } table)
                return Results.NotFound(new { error = $"Retrieve {req.CaptureId} has no table '{req.Table}'." });

            var skip = Math.Max(0, req.Offset ?? 0);
            var take = Math.Clamp(req.Limit ?? 20, 0, 500);
            var filters = req.Filters ?? [];
            Dictionary<string, string> RowOf(IReadOnlyList<string?> cells)
            {
                var row = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var i = 0; i < table.Columns.Count; i++)
                    row[table.Columns[i]] = cells[i] ?? "";
                return row;
            }

            int keptCount;
            try
            {
                keptCount = filters.Count == 0 ? table.Rows.Count : table.Rows.Count(cells => evaluator.Keeps(filters, RowOf(cells), table.Name));
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return Results.BadRequest(new { error = $"A row filter can't run: {ex.Message}" });
            }

            var columns = req.Columns ?? [];
            var byId = columns.Any(c => RulesetSteps.RulesetIds(c).Any()) ? await rulesets.ByIdAsync(ct) : new Dictionary<int, Ruleset>();
            var resolved = columns.Select(c =>
            {
                try
                {
                    return (c.TargetColumn, Mapping: (ResolvedMapping?)RulesetSteps.Resolve(c, byId), Error: (string?)null);
                }
                catch (ArgumentException ex)
                {
                    return (c.TargetColumn, Mapping: (ResolvedMapping?)null, Error: (string?)ex.Message);
                }
            }).ToList();

            var page = table.Rows.Skip(skip).Take(take).Select(RowOf).ToList();
            var kept = page.Select(row => evaluator.Keeps(filters, row, table.Name)).ToList();
            var rows = page.Select(row => resolved.Select(c =>
            {
                if (c.Mapping is null)
                    return new { targetColumn = c.TargetColumn, value = (string?)null, error = c.Error };
                try
                {
                    return new { targetColumn = c.TargetColumn, value = (string?)evaluator.Evaluate(c.Mapping, row, table.Name), error = (string?)null };
                }
                catch (Exception ex)
                {
                    return new { targetColumn = c.TargetColumn, value = (string?)null, error = (string?)ex.Message };
                }
            }).ToList());

            return Results.Ok(new { table = table.Name, rowCount = table.Rows.Count, keptCount, offset = skip, rows, kept });
        });

        app.MapGet("/api/groups", async (string? state, ColumnMappingStore store, CancellationToken ct) =>
            Results.Ok(await store.ListGroupsAsync(state, ct)));

        app.MapPost("/api/groups", async (MappingGroup group, ColumnMappingStore store, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await store.CreateGroupAsync(group, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // The new group starts with a copy of the source group's newest version.
        app.MapPost("/api/groups/{id:int}/clone", async (int id, MappingGroup target, ColumnMappingStore store, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await store.CloneGroupAsync(id, target, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // The header map's history, newest first.
        app.MapGet("/api/groups/{id:int}/versions", async (int id, ColumnMappingStore store, CancellationToken ct) =>
        {
            if (await store.GetGroupAsync(id, ct) is null)
                return Results.NotFound(new { error = $"No mapping group {id}." });
            return Results.Ok(await store.ListVersionsAsync(id, ct));
        });

        // One version's columns and ignored columns, the newest when version is left out. A group with nothing
        // saved yet answers with version null and empty lists.
        app.MapGet("/api/groups/{id:int}/mapping", async (int id, int? version, ColumnMappingStore store, CancellationToken ct) =>
        {
            if (await store.GetGroupAsync(id, ct) is null)
                return Results.NotFound(new { error = $"No mapping group {id}." });
            return await store.GetSnapshotAsync(id, version, ct) is { } snapshot
                ? Results.Ok(snapshot)
                : Results.NotFound(new { error = $"Mapping group {id} has no version {version}." });
        });

        // Saves the whole mapping as the group's next version.
        app.MapPost("/api/groups/{id:int}/versions", async (int id, SaveMappingVersion save, ColumnMappingStore store, StagingQueries queries, CancellationToken ct) =>
        {
            if (await store.GetGroupAsync(id, ct) is not { } group)
                return Results.NotFound(new { error = $"No mapping group {id}." });
            if (save.CaptureId is { } captureId)
            {
                var capture = await queries.CaptureAsync(captureId, ct);
                if (capture is null)
                    return Results.BadRequest(new { error = $"No retrieve {captureId}." });
                if (capture.StateCode != group.StateCode)
                    return Results.BadRequest(new { error = $"Retrieve {captureId} is for {capture.StateCode}, not {group.StateCode}." });
            }

            try
            {
                return Results.Ok(await store.SaveVersionAsync(id, save, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }
}

public record PreviewRequest(List<TargetColumnMapping>? Columns, List<RowFilter>? Filters, int CaptureId, string Table, int? Offset, int? Limit);
