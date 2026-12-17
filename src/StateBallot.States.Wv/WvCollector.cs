using System.Globalization;
using StateBallot.Core;
using StateBallot.Core.Raw;

namespace StateBallot.States.Wv;

/// <summary>West Virginia state collector, backed by the WV SOS candidate-web-api.</summary>
[StateCode("WV")]
public sealed class WvCollector : IStateCollector
{
    private readonly WvSourceConfig _config;
    private readonly IPublishSchedule _schedule;
    private readonly int _year;
    private readonly string[] _dateFormats;

    public string StateCode => "WV";

    /// <param name="stateDataDir">Per-state output directory (data/output/&lt;xx&gt;/). Inputs are under data/input/&lt;xx&gt;/,
    /// including date_formats.json.</param>
    public WvCollector(
        int year, string stateDataDir, string? inputDataRoot = null, WvSourceConfig? config = null, SourceLinkSet? links = null)
    {
        _year = year;
        _schedule = new WvPublishSchedule();

        var dataRoot = ResolveInputDataRoot(stateDataDir, inputDataRoot);
        _config = config ?? new WvSourceConfig { Links = links ?? SourceLinkSet.Load(dataRoot, StateCode) };
        _dateFormats = DateFormatConfig.Load(DataPaths.DateFormatsPath(dataRoot, StateCode));
    }

    public async Task CaptureAsync(HttpFetcher fetcher, DateOnly asOf)
    {
        Console.WriteLine($"Capturing West Virginia sources for {_year}...");
        await new WvCandidateClient(_config).CaptureAllAsync(fetcher, _year);
    }

    public IReadOnlyList<Election> DiscoverElections(CaptureReader capture) =>
        ElectionDiscovery.Complete(ElectionsOf(ParseCandidates(capture)), StateCode);

    private static List<WestVirginiaCandidate> ParseCandidates(CaptureReader capture) =>
        capture.All(WvCandidateClient.PageRole)
            .SelectMany(page => WvCandidateClient.ParsePage(page.Text()))
            .ToList();

    // WV has no election catalog; each candidate carries its election's fields.
    private List<Election> ElectionsOf(IEnumerable<WestVirginiaCandidate> candidates) => SeriesKeys.AssignTo(
        candidates
            .GroupBy(c => c.ElectionId)
            .Select(g => WvCandidateMapper.ToElection(g.First(), _dateFormats))
            .OrderBy(e => e.ElectionDate)
            .ThenBy(e => e.ElectionId, StringComparer.Ordinal),
        e => "wv:" + SeriesKeys.NameWithoutYear(WvCandidateMapper.SeriesName(e.Name)));

    public CollectResult Normalize(CaptureReader capture) => Normalize(capture, null);

    public CollectResult Normalize(CaptureReader capture, ICandidateRowMapper? candidates)
    {
        Console.WriteLine($"Normalizing West Virginia capture {capture.CaptureId} for {_year}...");

        // WV's API takes electionYear as a server-side filter with no further date
        // granularity (no "upcoming only" option), unlike WA/TX's dropdown/catalog
        // sources - so, same as those states' whole-year back-fill mode, every
        // election the API returns for the year is taken as-is.
        var rawCandidates = ParseCandidates(capture);
        Console.WriteLine($"  Candidates returned for {_year}: {rawCandidates.Count}");

        if (rawCandidates.Count == 0)
            throw new InvalidOperationException(
                $"No candidates returned for {_year} from {_config.CandidatesUrl}. " +
                "If this is early in the year, filing may not be open yet.");

        var deduped = Deduplicator.RemoveDuplicates(rawCandidates, WvCandidateMapper.DeduplicationKey);
        Console.WriteLine($"  After deduplication: {deduped.Count}");

        var elections = ElectionsOf(deduped);

        var result = new CollectResult();
        result.Elections.AddRange(elections);

        var electionsById = elections.ToDictionary(e => e.ElectionId, StringComparer.Ordinal);
        foreach (var candidate in deduped)
        {
            var election = electionsById[candidate.ElectionId.ToString(CultureInfo.InvariantCulture)];
            var row = candidates?.Maps(election) != true
                ? WvCandidateMapper.ToCandidateRow(candidate, election, _config.CandidatesUrl)
                : candidates.Map(new CandidateSource(election, RecordFlattener.Flatten(candidate), _config.CandidatesUrl));
            if (row is not null)
                result.Candidates.Add(row);
        }

        CollectResultSorter.Sort(result);
        BuildSourcesManifest(result);
        return result;
    }

    private void BuildSourcesManifest(CollectResult result)
    {
        var sources = result.Sources;
        sources.StatewideCandidates = [new SourceEntry(_config.CandidatesUrl, "json (POST, paginated)")];
        sources.VerificationOnly = _config.VerificationSources(_year);
        sources.NextRun = _schedule.Recommend(result, _year);
    }

    private static string ResolveInputDataRoot(string stateDataDir, string? inputDataRoot)
    {
        if (!string.IsNullOrWhiteSpace(inputDataRoot))
            return Path.GetFullPath(inputDataRoot);
        return DataPaths.TryInferPipelineDataRoot(stateDataDir)
            ?? throw new InvalidOperationException(
                $"Cannot infer input data root from output dir '{stateDataDir}'. " +
                "Pass inputDataRoot (CLI --input-root) when writing outside data/output/<xx>.");
    }
}
