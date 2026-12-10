using StateBallot.Core;
using StateBallot.Core.Raw;

namespace StateBallot.States.Wa;

/// <summary>Washington state collector, backed by VoteWA and sos.wa.gov.</summary>
[StateCode("WA")]
public sealed class WaCollector : IStateCollector
{
    private static readonly string[] StatewideCategoryNames =
        { "Federal Candidates", "Legislative Candidates", "Judicial Candidates", "State Candidates", "Statewide Candidates" };

    private readonly WaSourceConfig _config;
    private readonly IPublishSchedule _schedule;
    private readonly int _year;
    private readonly string _stateDataDir;
    private readonly string _inputDataRoot;
    private readonly string[] _dateFormats;
    private readonly Selectors _selectors;

    public string StateCode => "WA";

    /// <param name="stateDataDir">Per-state output directory (e.g. data/output/wa or state-roster-data/wa).</param>
    /// <param name="inputDataRoot">Pipeline data root containing input/. Inferred from data/output/&lt;xx&gt; when null.</param>
    public WaCollector(
        int year,
        string stateDataDir,
        string? inputDataRoot = null,
        WaSourceConfig? config = null,
        SourceLinkSet? links = null)
    {
        _year = year;
        _stateDataDir = stateDataDir;
        _inputDataRoot = ResolveInputDataRoot(stateDataDir, inputDataRoot);
        _config = config ?? new WaSourceConfig { Links = links ?? SourceLinkSet.Load(_inputDataRoot, StateCode) };
        _schedule = new WaPublishSchedule();
        _dateFormats = DateFormatConfig.Load(DataPaths.DateFormatsPath(_inputDataRoot, StateCode));
        _selectors = Selectors.Load(DataPaths.SelectorsPath(_inputDataRoot, StateCode));
    }

    public async Task CaptureAsync(HttpFetcher fetcher, DateOnly asOf)
    {
        Console.WriteLine($"Capturing Washington sources for {_year}...");

        var (allElections, countyCodes) = await new ElectionListScraper(_config, _dateFormats, _selectors).CaptureAsync(fetcher);
        var guideClient = new VoterGuideClient(_config);
        foreach (var election in ElectionFilters.ForTargetYear(allElections, _year, asOf))
        {
            Console.WriteLine($"  {election.Name} ({election.ElectionDate:MM/dd/yyyy})...");
            var statewideGuide = await guideClient.CaptureGuideAsync(fetcher, election.ElectionId);
            if (statewideGuide.Categories.Count == 0)
                continue;
            foreach (var code in countyCodes.Keys)
                await guideClient.CaptureGuideAsync(fetcher, election.ElectionId, code);
        }

        try
        {
            await new StatewideMeasuresScraper(_config, _selectors).CaptureAsync(fetcher);
        }
        catch (InvalidOperationException)
        {
            // The failed fetch is in the capture log, and normalize records it as a gap.
        }

        await new CountyDirectoryScraper(_config, _selectors).CaptureAsync(fetcher);
    }

    /// <summary>Every election in the year's VoteWA dropdown, past ones included. The series key comes from the name.</summary>
    public IReadOnlyList<Election> DiscoverElections(CaptureReader capture)
    {
        var (allElections, _) = new ElectionListScraper(_config, _dateFormats, _selectors).Parse(capture.Require(ElectionListScraper.Role).Text());
        var elections = SeriesKeys.AssignTo(allElections.Where(e => e.ElectionDate.Year == _year), e => "wa:" + SeriesKeys.NameWithoutYear(e.Name));
        return ElectionDiscovery.Complete(elections, StateCode);
    }

    public CollectResult Normalize(CaptureReader capture) => Normalize(capture, null);

    public CollectResult Normalize(CaptureReader capture, ICandidateRowMapper? candidates)
    {
        Console.WriteLine($"Normalizing Washington capture {capture.CaptureId} for {_year}...");

        var (allElections, countyCodes) = new ElectionListScraper(_config, _dateFormats, _selectors).Parse(capture.Require(ElectionListScraper.Role).Text());
        Console.WriteLine($"  Elections listed on VoteWA: {allElections.Count}; counties: {countyCodes.Count}");

        var electionsInYear = allElections.Where(e => e.ElectionDate.Year == _year).ToList();
        if (electionsInYear.Count == 0)
            throw new InvalidOperationException(
                $"No elections found for {_year} in the VoteWA election dropdown. " +
                "If this is early in the year the dropdown may not list the year's elections yet.");

        var targetElections = ElectionFilters.ForTargetYear(allElections, _year, capture.AsOf);

        var result = new CollectResult { CountyCodes = countyCodes };

        if (targetElections.Count == 0)
        {
            // Elections exist for the year, they've just all already happened as of
            // today - not a broken source, nothing to fail loudly about.
            result.Gaps.Add(
                $"All {electionsInYear.Count} election(s) listed for {_year} have already passed as of " +
                $"{capture.AsOf:yyyy-MM-dd}; nothing upcoming to collect this run.");
        }

        RowHelpers.StampState(targetElections, StateCode);
        result.Elections.AddRange(targetElections);

        foreach (var election in targetElections)
        {
            Console.WriteLine($"  {election.Name} ({election.ElectionDate:MM/dd/yyyy})...");
            var statewideGuide = VoterGuideClient.ParseGuide(
                capture.Require(VoterGuideClient.StatewideGuideRole, ("election", election.ElectionId)).Text(),
                _config.VoterGuideUrl(election.ElectionId));

            if (statewideGuide.Categories.Count == 0)
            {
                result.Gaps.Add(
                    $"{election.Name} ({election.ElectionDate:yyyy-MM-dd}): VoteWA voters' guide is not published yet " +
                    "(candidates/measures are certified closer to the election). Re-run later to fill in this election.");
                result.PendingElections.Add(election);
                continue;
            }

            // Map RaceID -> counties whose filtered guide includes it, so local
            // races can be attributed to counties.
            var raceCounties = new Dictionary<string, SortedSet<string>>();
            foreach (var (code, countyName) in countyCodes)
            {
                var countyGuide = VoterGuideClient.ParseGuide(
                    capture.Require(VoterGuideClient.CountyGuideRole, ("election", election.ElectionId), ("county", code)).Text(),
                    _config.VoterGuideUrl(election.ElectionId, code));
                var ballot = BuildCountyBallot(election, countyName, code, countyGuide, candidates);
                if (ballot.Candidates.Count > 0 || ballot.Measures.Count > 0)
                    result.CountyBallots.Add(ballot);

                foreach (var race in countyGuide.Categories.SelectMany(c => c.Races))
                {
                    if (race.RaceID is null) continue;
                    if (!raceCounties.TryGetValue(race.RaceID, out var set))
                        raceCounties[race.RaceID] = set = new SortedSet<string>(StringComparer.Ordinal);
                    set.Add(countyName);
                }
            }

            foreach (var category in statewideGuide.Categories)
            {
                var isMeasureCategory = string.Equals(category.Name?.Trim(), "Measures", StringComparison.OrdinalIgnoreCase);
                var isStatewideCategory = StatewideCategoryNames.Contains(category.Name?.Trim(), StringComparer.OrdinalIgnoreCase);

                foreach (var race in category.Races)
                {
                    var isStatewideRace = isStatewideCategory || (isMeasureCategory && WaMapper.IsStatewideMeasure(race));
                    var county = AttributeCounty(race, raceCounties, isStatewideRace);
                    if (isMeasureCategory)
                    {
                        result.Measures.Add(WaMapper.ToMeasureRow(
                            StateCode, election, race, county, _config.VoterGuideUrl(election.ElectionId)));
                    }
                    else
                    {
                        foreach (var candidate in race.Candidates.Where(c => !string.IsNullOrWhiteSpace(c.BallotName)))
                            if (ToCandidateRow(candidates, election, category, race, candidate, county, isStatewideRace) is { } row)
                                result.Candidates.Add(row);
                    }
                }
            }
        }

        // Every target election's guide can be pending
        // (e.g. after the primary, before the general guide is published). The
        // elections still publish with gaps, and next_run says when to re-run.
        if (targetElections.Count > 0 && result.PendingElections.Count == targetElections.Count)
            Console.WriteLine("  Note: no target election's voters' guide is published yet; see gaps.");

        // Statewide proposed measures from the SoS page (not yet certified to a ballot).
        var measuresPage = capture.Require(StatewideMeasuresScraper.Role);
        try
        {
            var statewideMeasures = new StatewideMeasuresScraper(_config, _selectors).Parse(measuresPage.Text(), _year);
            if (statewideMeasures.Count == 0)
                result.Gaps.Add(
                    $"Statewide measures: the SoS proposed-measures page lists no measures for {_year} " +
                    "(it only covers the current filing cycle, so back-fill years come up empty).");
            foreach (var measure in statewideMeasures)
            {
                RowHelpers.StampState(measure, StateCode);
                result.StatewideProposedMeasures.Add(measure);
            }
        }
        catch (InvalidOperationException ex)
        {
            result.Gaps.Add($"Statewide measures: {ex.Message}");
        }

        var fipsPath = DataPaths.CountyFipsPath(_inputDataRoot, StateCode);
        var directory = new CountyDirectoryScraper(_config, _selectors).Parse(
            capture.Require(CountyDirectoryScraper.Role).Text(), countyCodes.Values.ToList(), fipsPath);
        RowHelpers.StampState(directory, StateCode);
        result.CountyDirectory.AddRange(directory);

        CollectResultSorter.Sort(result);
        BuildSourcesManifest(result);
        return result;
    }

    private CandidateRow? ToCandidateRow(
        ICandidateRowMapper? mapper, Election election, GuideCategory category, GuideRace race, GuideCandidate candidate,
        string? county, bool isStatewide)
    {
        var url = _config.VoterGuideUrl(election.ElectionId);
        return mapper?.Maps(election) != true
            ? WaMapper.ToCandidateRow(StateCode, election, category, race, candidate, county, url, _selectors, isStatewide)
            : mapper.Map(new CandidateSource(election, WaMapper.SourceFields(category, race, candidate), url, county));
    }

    private CountyBallot BuildCountyBallot(
        Election election, string countyName, string countyCode, GuideResponse guide, ICandidateRowMapper? candidates)
    {
        var ballot = new CountyBallot
        {
            State = StateCode,
            CountyName = countyName,
            ElectionDate = election.ElectionDate.ToString("yyyy-MM-dd"),
            ElectionType = election.ElectionType,
            SourceUrl = _config.VoterGuideUrl(election.ElectionId, countyCode),
        };

        foreach (var category in guide.Categories)
        {
            var isMeasureCategory = string.Equals(category.Name?.Trim(), "Measures", StringComparison.OrdinalIgnoreCase);
            var isStatewideCategory = StatewideCategoryNames.Contains(category.Name?.Trim(), StringComparer.OrdinalIgnoreCase);
            foreach (var race in category.Races)
            {
                if (isMeasureCategory)
                    ballot.Measures.Add(WaMapper.ToMeasureRow(
                        StateCode, election, race, countyName, _config.VoterGuideUrl(election.ElectionId)));
                else
                    foreach (var candidate in race.Candidates.Where(c => !string.IsNullOrWhiteSpace(c.BallotName)))
                        if (ToCandidateRow(candidates, election, category, race, candidate, countyName, isStatewideCategory) is { } row)
                            ballot.Candidates.Add(row);
            }
        }

        ballot.Candidates.Sort(CollectResultSorter.CompareCandidates);
        ballot.Measures.Sort(CollectResultSorter.CompareMeasures);
        return ballot;
    }

    private static string? AttributeCounty(
        GuideRace race, Dictionary<string, SortedSet<string>> raceCounties, bool isStatewideCategory)
    {
        if (isStatewideCategory)
            return null;
        if (race.RaceID is not null && raceCounties.TryGetValue(race.RaceID, out var counties) && counties.Count > 0)
            return string.Join("; ", counties);
        return null;
    }

    private void BuildSourcesManifest(CollectResult result)
    {
        var publishedElections = result.Elections
            .Where(e => result.PendingElections.All(p => p.ElectionId != e.ElectionId))
            .ToList();

        var sources = result.Sources;
        sources.Elections = [new SourceEntry(_config.CandidateListUrl, "html")];
        sources.StatewideCandidates = publishedElections
            .Select(e => new SourceEntry(_config.VoterGuideUrl(e.ElectionId), "json"))
            .ToList();
        sources.StatewideMeasures = [new SourceEntry(_config.StatewideMeasuresUrl, "html")];
        sources.LocalMeasures = publishedElections
            .Select(e => new SourceEntry(_config.VoterGuideUrl(e.ElectionId), "json"))
            .ToList();
        sources.CountyDirectory =
        [
            new SourceEntry(_config.CountyElectionsOfficesUrl, "html"),
            new SourceEntry("data/input/wa/county_fips.json (U.S. Census county FIPS codes)", "json"),
        ];
        sources.CountyBallots = result.CountyCodes.ToDictionary(
            kv => kv.Value,
            kv => publishedElections
                .Select(e => new SourceEntry(_config.VoterGuideUrl(e.ElectionId, kv.Key), "json"))
                .ToList(),
            StringComparer.Ordinal);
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
