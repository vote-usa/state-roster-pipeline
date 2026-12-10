using StateBallot.Staging;

namespace StateBallot.Api;

/// <summary>Elections as collectors discovered them, and the mapping group each one uses. Refusals answer 400 with { error }.</summary>
public static class ElectionApi
{
    public static void MapElectionApi(this IEndpointRouteBuilder api)
    {
        IResult NoElection(int id) => Results.NotFound(new { error = $"No election {id}." });

        api.MapGet("/elections", async (string? state, ElectionStore store, CancellationToken ct) =>
            Results.Ok(await store.ListAsync(state, ct)));

        // Records the elections a retrieve shows without normalizing it, as a normalize would first.
        // Answers { elections, added }: every election the retrieve shows, and how many were new.
        api.MapPost("/captures/{id:int}/discover", async (int id, StagingDb db, DataRoot dataRoot, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await new CollectorRunner(db).DiscoverAsync(id, dataRoot.Path, ct));
            }
            catch (Exception ex) when (ex is RunSetupException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // The elections recorded from a retrieve (by discover or a normalize), newest first. Read from the
        // database, so it still answers once the retrieve's files are pruned; [] until one is recorded.
        api.MapGet("/captures/{id:int}/elections", async (int id, StagingQueries queries, ElectionStore store, CancellationToken ct) =>
            await queries.CaptureAsync(id, ct) is null
                ? Results.NotFound(new { error = $"No retrieve {id}." })
                : Results.Ok(await store.ForCaptureAsync(id, ct)));

        api.MapGet("/elections/{id:int}", async (int id, ElectionStore store, CancellationToken ct) =>
            await store.GetAsync(id, ct) is { } election ? Results.Ok(election) : NoElection(id));

        // { "mappingGroupId": null } goes back to the collector's own mapping.
        api.MapPut("/elections/{id:int}/mapping-group", async (
            int id, AssignMappingGroup body, ElectionStore store, ColumnMappingStore mappings, CancellationToken ct) =>
        {
            if (await store.GetAsync(id, ct) is not { } election)
                return NoElection(id);

            if (body.MappingGroupId is { } groupId)
            {
                if (await mappings.GetGroupAsync(groupId, ct) is not { } group)
                    return Results.BadRequest(new { error = $"No mapping group {groupId}." });
                if (group.StateCode != election.StateCode)
                    return Results.BadRequest(new { error = $"Mapping group '{group.Name}' is for {group.StateCode}, not {election.StateCode}." });
                if (CandidateMapper.MissingRequired((await mappings.GetSnapshotAsync(groupId, null, ct))!.Columns) is { Count: > 0 } missing)
                    return Results.BadRequest(new { error = $"Mapping group '{group.Name}' does not map {string.Join(", ", missing)}." });
            }

            return await store.AssignMappingGroupAsync(id, body.MappingGroupId, ct) is { } updated ? Results.Ok(updated) : NoElection(id);
        });
    }
}

public sealed record AssignMappingGroup(int? MappingGroupId);
