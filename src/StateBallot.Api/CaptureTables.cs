using StateBallot.Core.Extraction;
using StateBallot.Core.Raw;
using StateBallot.Staging;

namespace StateBallot.Api;

/// <summary>
/// A retrieve's saved files as source tables, read with its state's extractor. Shared by the tables
/// endpoint and the mapping preview. Extracted on every call; nothing is cached.
/// </summary>
public sealed class CaptureTables(StagingQueries queries, DataRoot dataRoot)
{
    private readonly Dictionary<string, Func<string, StateExtractor>> _extractors = ExtractorDiscovery.Discover();

    /// <summary>The retrieve's tables, or why it has none, worded for the person reading the response.</summary>
    public async Task<(StagingQueries.CaptureView? Capture, IReadOnlyList<SourceTable> Tables, string? Error)> LoadAsync(
        int captureId, CancellationToken ct)
    {
        if (await queries.CaptureAsync(captureId, ct) is not { } capture)
            return (null, [], $"No retrieve {captureId}.");
        if (!capture.FilesPresent)
            return (capture, [], $"Retrieve {captureId}'s payloads are no longer on disk, so it has no tables.");
        if (!_extractors.TryGetValue(capture.StateCode, out var extractor))
            return (capture, [], $"{capture.StateCode} has no extractor.");

        var tables = extractor(dataRoot.Path).Extract(new CaptureReader(Path.Combine(dataRoot.Path, capture.RawDir!)));
        return (capture, tables, null);
    }
}
