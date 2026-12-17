using System.Diagnostics;
using System.Globalization;
using MySqlConnector;
using StateBallot.Core;
using StateBallot.Core.Output;
using StateBallot.Core.Raw;
using StateBallot.States.Ca;
using StateBallot.States.Tx;
using StateBallot.States.Wa;
using StateBallot.States.Wv;

namespace StateBallot.Staging;

/// <summary>
/// Executes a run end to end in two stages: capture every payload to disk (a Captures row),
/// then normalize that capture into a pass with one run per election. Either stage can run
/// alone: --capture-only stops after the first, --normalize re-runs the second on an existing
/// capture. Files are exported only when the caller names an output root.
/// The staging database is the store of record. Files are written only when the caller
/// names an output root, which is how the data-repo export still works.
/// Shared by the CLI and the console's background job runner.
/// </summary>
public sealed class CollectorRunner
{
    // Keep project references rooted so state assemblies copy to the output directory.
    private static readonly Type[] RootedCollectors =
        [typeof(CaCollector), typeof(WaCollector), typeof(TxCollector), typeof(WvCollector)];

    private readonly StagingDb? _db;

    /// <param name="db">Required when a request asks to persist.</param>
    public CollectorRunner(StagingDb? db = null)
    {
        _ = RootedCollectors;
        _db = db;
    }

    public async Task<RunOutcome> RunAsync(RunRequest request, TextWriter log, CancellationToken ct = default)
    {
        var state = request.State.ToUpperInvariant();
        var (pipelineDataRoot, outputRoot) = ResolveRoots(request);

        var catalog = StateCatalog.LoadFromDataRoot(pipelineDataRoot);
        if (!catalog.TryGet(state, out var entry))
            throw new RunSetupException(
                $"State '{state}' is not in data/input/state_catalog.json. Known codes: {string.Join(", ", catalog.Codes.Order())}.");

        if (!StateCatalog.IsImplemented(entry.Status))
            throw new RunSetupException(
                $"State '{state}' ({entry.Name}) is in the catalog but not implemented yet. " +
                $"Implemented: {string.Join(", ", catalog.ImplementedCodes.Order())}.");

        var collectors = CollectorDiscovery.Discover();
        if (!collectors.TryGetValue(state, out var factory))
            throw new RunSetupException(
                $"State '{state}' is marked implemented in the catalog but no [StateCode(\"{state}\")] " +
                "collector was discovered. Ensure the state project is referenced and its DLL is copied to the output directory.");

        if (request.ElectionDate is { } filterDate
            && !DateOnly.TryParseExact(filterDate, "yyyy-MM-dd", out _))
            throw new RunSetupException($"--election must be yyyy-MM-dd, got '{filterDate}'.");

        if (request.Normalize is not null && request.CaptureOnly)
            throw new RunSetupException("--normalize reads an existing capture, so it cannot be combined with --capture-only.");
        if (request.Normalize is not null && request.Wayback is not null)
            throw new RunSetupException("--normalize reads an existing capture, so it cannot be combined with --wayback.");

        var persist = request.Persist && !request.DryRun;
        if (persist && _db is null)
            throw new RunSetupException("No staging database was configured. Pass --dry-run to collect without storing.");
        if (request.MappingGroupId is not null && _db is null)
            throw new RunSetupException("Normalizing with a mapping group needs the staging database.");

        if (request.ElectionIds is { Count: > 0 })
        {
            if (request.Normalize is null)
                throw new RunSetupException("Elections can only be chosen when normalizing an existing retrieve.");
            if (request.ElectionDate is not null)
                throw new RunSetupException("Choose elections or an election date, not both.");
            if (!persist)
                throw new RunSetupException("Chosen elections are recorded elections, so they need the staging database, not a dry run.");
        }

        var inputDataRoot = Path.GetFullPath(pipelineDataRoot);
        var stateOutputDir = outputRoot is null ? null : DataPaths.StateOutputDir(outputRoot, state);
        var stateRawDir = RawRetention.StateDir(inputDataRoot, state);
        var build = BuildVersion.Current;

        string captureDir;
        int? captureId;
        if (request.Normalize is { } existing)
        {
            (captureDir, captureId) = await LocateCaptureAsync(existing, state, stateRawDir, persist, ct);
            request = request with { Year = RawSink.ReadLog(captureDir).Year };
        }
        else
        {
            (captureDir, captureId) = await CaptureAsync(
                request, state, factory, stateRawDir, inputDataRoot, stateOutputDir, persist, build, log, ct);
            if (request.CaptureOnly)
                return new RunOutcome(null, Path.GetFileName(captureDir), null, [], 0, false, stateOutputDir);
        }

        return await NormalizeAsync(
            request, state, factory, captureDir, captureId, inputDataRoot, stateOutputDir, persist, build, log, ct);
    }

    /// <summary>
    /// Stage 1: fetch every payload the collector needs into data/raw/&lt;xx&gt;/&lt;capture-id&gt;/.
    /// Returns the capture directory and, when stored, its Captures id.
    /// </summary>
    private async Task<(string Dir, int? Id)> CaptureAsync(
        RunRequest request, string state, Func<int, string, string?, SourceLinkSet?, IStateCollector> factory, string stateRawDir,
        string inputDataRoot, string? stateOutputDir, bool persist, BuildVersion build, TextWriter log, CancellationToken ct)
    {
        var links = await LoadLinksAsync(state, inputDataRoot, persist, log, ct);
        var writer = persist ? new CaptureWriter(_db!) : null;
        int? captureId = writer is null ? null : await writer.BeginAsync(request, build, links.ToJson(), ct);
        var sink = StartCapture(stateRawDir, captureId, state, request.Year, links, log);
        var rawDir = Path.GetRelativePath(inputDataRoot, sink.Directory).Replace('\\', '/');
        log.WriteLine(captureId is null
            ? $"Dry-run capture {sink.CaptureId}, not stored"
            : $"Capture {captureId} ({StagingDb.Describe(_db!.StagingConnectionString)})");

        var captured = new StringWriter();
        try
        {
            using (ConsoleTee.Start(log, captured))
            {
                using var fetcher = new HttpFetcher { RawSink = sink };
                if (request.Wayback is not null)
                {
                    Console.WriteLine($"Wayback: rewriting fetches to web.archive.org captures near {request.Wayback}.");
                    var stamp = request.Wayback;
                    fetcher.RewriteUrl = url =>
                        url.Contains("web.archive.org", StringComparison.OrdinalIgnoreCase)
                            ? url
                            : $"https://web.archive.org/web/{stamp}id_/{url}";
                }

                var collector = factory(request.Year, stateOutputDir ?? inputDataRoot, inputDataRoot, links);
                await collector.CaptureAsync(fetcher, DateOnly.FromDateTime(sink.StartedAt));
            }
        }
        catch (Exception ex)
        {
            if (writer is not null)
                await writer.FinishAsync(captureId!.Value, sink, rawDir, captured.ToString(), ex.ToString(), CancellationToken.None);
            throw;
        }
        finally
        {
            PruneRaw(stateRawDir, request.KeepRaw, log);
        }

        if (writer is not null)
            await writer.FinishAsync(captureId!.Value, sink, rawDir, captured.ToString(), null, ct);
        log.WriteLine($"Captured {sink.Entries.Count} fetch(es), {sink.TotalBytes:N0} bytes in {sink.Directory}");
        return (sink.Directory, captureId);
    }

    /// <summary>Stage 2: build the result from the capture alone, then store it as a pass with one run per election.</summary>
    private async Task<RunOutcome> NormalizeAsync(
        RunRequest request, string state, Func<int, string, string?, SourceLinkSet?, IStateCollector> factory, string captureDir, int? captureId,
        string inputDataRoot, string? stateOutputDir, bool persist, BuildVersion build, TextWriter log, CancellationToken ct)
    {
        var capture = new CaptureReader(captureDir);

        // Normalize with the links the capture was fetched with, so a later edit can't change
        // what an old capture's rows say they came from. Older captures have no snapshot.
        SourceLinkSet links;
        if (capture.Log.Links is { } snapshot)
        {
            links = SourceLinkSet.FromFile(snapshot, $"capture {capture.CaptureId}", state);
            log.WriteLine($"Links: {links.Origin} snapshot");
        }
        else
        {
            links = await LoadLinksAsync(state, inputDataRoot, persist, log, ct);
        }

        RunWriter? writer = null;
        int? passId = null;
        if (persist)
        {
            writer = new RunWriter(_db!);
            passId = await writer.BeginPassAsync(request, captureId!.Value, build, ct);
            log.WriteLine($"Collection pass {passId} normalizing capture {captureId}");
        }

        // Collectors write progress with Console.WriteLine. Tee the console into a buffer
        // so the pass log can be stored. Process-global: one pass at a time per process.
        var captured = new StringWriter();
        var tee = ConsoleTee.Start(log, captured);
        try
        {
            var collector = factory(capture.Year, stateOutputDir ?? inputDataRoot, inputDataRoot, links);
            var elections = persist ? await RecordElectionsAsync(collector, state, captureId, capture, ct) : [];
            var chosen = await ChooseElectionsAsync(request, state, captureId, elections, writer, passId, ct);
            var mapping = await ChooseMappersAsync(request, elections, chosen, ct);
            var collected = mapping.Mapper is null ? collector.Normalize(capture) : collector.Normalize(capture, mapping.Mapper);
            collected.Sources.AttachPayloadHashes(capture.Log.Fetches);
            var result = KeepRequestedElections(collected, request.ElectionDate, chosen, state, captureId, capture.Year);

            var summary = new StringWriter();
            result.PrintSummary(summary);
            Console.Write(summary.ToString());

            var filesWritten = false;
            if (stateOutputDir is not null && !request.DryRun)
            {
                new ResultWriter(stateOutputDir).WriteAll(result);
                filesWritten = true;
                Console.WriteLine($"\nFiles exported to {Path.GetFullPath(stateOutputDir)}");
            }

            IReadOnlyList<ElectionRun> runs = [];
            var unassigned = 0;
            if (writer is not null)
            {
                Console.Out.Flush();
                var stored = await writer.CompletePassAsync(
                    passId!.Value, result, summary.ToString(), captured.ToString(), mapping.RunElection, ct);
                runs = stored.Runs;
                unassigned = stored.UnassignedRowCount;
                PrintRuns(passId.Value, stored);
            }
            else if (request.DryRun)
            {
                Console.WriteLine("\nDry run - nothing stored.");
            }

            return new RunOutcome(result, capture.CaptureId, passId, runs, unassigned, filesWritten, stateOutputDir);
        }
        catch (Exception ex)
        {
            if (ex is not RunSetupException)
                Console.WriteLine(
                    $"\nNormalize failed. Capture {capture.CaptureId} is kept: fix the parser and re-run " +
                    $"--normalize {capture.CaptureId} --state {state}{(request.DryRun ? " --dry-run" : "")}.");
            Console.Out.Flush();
            if (writer is not null)
                await writer.FailPassAsync(passId!.Value, ex.ToString(), captured.ToString(), CancellationToken.None);
            throw;
        }
        finally
        {
            tee.Dispose();
        }
    }

    /// <summary>
    /// Finds an existing capture to normalize. A numbered capture must be a succeeded Captures
    /// row for this state when the pass will be stored. A dry-run capture is not in the
    /// database, so it can only be normalized with --dry-run.
    /// </summary>
    private async Task<(string Dir, int? Id)> LocateCaptureAsync(
        string captureName, string state, string stateRawDir, bool persist, CancellationToken ct)
    {
        int? captureId = null;
        if (captureName.StartsWith("dry-", StringComparison.Ordinal))
        {
            if (persist)
                throw new RunSetupException(
                    $"Capture {captureName} is a dry-run capture and is not recorded in staging. Normalize it with --dry-run.");
        }
        else if (int.TryParse(captureName, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            captureId = id;
            if (persist)
            {
                var info = await new CaptureWriter(_db!).GetAsync(id, ct)
                    ?? throw new RunSetupException($"No capture {id} in staging.");
                if (!string.Equals(info.StateCode, state, StringComparison.OrdinalIgnoreCase))
                    throw new RunSetupException($"Capture {id} is for {info.StateCode}, not {state}.");
                if (info.Status != "succeeded")
                    throw new RunSetupException($"Capture {id} is {info.Status}. Only a succeeded capture can be normalized.");
            }
        }
        else
        {
            throw new RunSetupException($"--normalize takes a capture id or a dry-... capture name, got '{captureName}'.");
        }

        var dir = Path.Combine(stateRawDir, captureName);
        if (!File.Exists(Path.Combine(dir, RawSink.LogFileName)))
            throw new RunSetupException(
                $"No capture files at {dir}. They may have been pruned by --keep-raw, " +
                "in which case CaptureFetches still holds the hashes but the payloads are gone.");
        var logState = RawSink.ReadLog(dir).State;
        if (!string.Equals(logState, state, StringComparison.OrdinalIgnoreCase))
            throw new RunSetupException($"Capture {captureName} is for {logState}, not {state}.");
        return (dir, captureId);
    }

    /// <summary>
    /// Opens data/raw/&lt;xx&gt;/&lt;capture-id&gt;/, or dry-&lt;utc stamp&gt; when nothing is stored.
    /// A directory left over from a database that was since recreated is moved aside, not overwritten.
    /// </summary>
    private static RawSink StartCapture(
        string stateRawDir, int? captureId, string state, int year, SourceLinkSet links, TextWriter log)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var name = captureId?.ToString(CultureInfo.InvariantCulture) ?? $"dry-{stamp}";
        var dir = Path.Combine(stateRawDir, name);
        if (Directory.Exists(dir))
        {
            var aside = $"{dir}-stale-{stamp}";
            Directory.Move(dir, aside);
            log.WriteLine($"Moved an older capture that reused this capture id to {aside}.");
        }
        return new RawSink(dir, name, state, year, links.ToFile());
    }

    /// <summary>
    /// Records the elections a stored capture shows, as a normalize would before building runs, without
    /// normalizing it. New elections inherit their series' mapping group.
    /// </summary>
    /// <param name="inputRoot">The pipeline data root holding data/raw; defaults to the repo's data/.</param>
    public async Task<ElectionStore.Recorded> DiscoverAsync(int captureId, string? inputRoot = null, CancellationToken ct = default)
    {
        var (state, discovered) = await DiscoverInCaptureAsync(captureId, inputRoot, ct);
        return await new ElectionStore(_db!).RecordAsync(state, captureId, discovered, ct);
    }

    private async Task<(string State, IReadOnlyList<Election> Elections)> DiscoverInCaptureAsync(
        int captureId, string? inputRoot, CancellationToken ct)
    {
        if (_db is null)
            throw new RunSetupException("Discovering elections needs the staging database.");

        var info = await new CaptureWriter(_db).GetAsync(captureId, ct)
            ?? throw new RunSetupException($"No capture {captureId} in staging.");
        var state = info.StateCode.ToUpperInvariant();
        if (!CollectorDiscovery.Discover().TryGetValue(state, out var factory))
            throw new RunSetupException($"{state} has no collector.");

        var inputDataRoot = Path.GetFullPath(inputRoot ?? FindDataRoot());
        var (captureDir, _) = await LocateCaptureAsync(
            captureId.ToString(CultureInfo.InvariantCulture), state, RawRetention.StateDir(inputDataRoot, state), persist: true, ct);
        var capture = new CaptureReader(captureDir);
        var links = capture.Log.Links is { } snapshot
            ? SourceLinkSet.FromFile(snapshot, $"capture {capture.CaptureId}", state)
            : await LoadLinksAsync(state, inputDataRoot, persist: true, TextWriter.Null, ct);

        try
        {
            return (state, factory(capture.Year, inputDataRoot, inputDataRoot, links).DiscoverElections(capture));
        }
        catch (NotSupportedException ex)
        {
            throw new RunSetupException(ex.Message);
        }
    }

    /// <summary>Records the elections the capture shows. A collector that can't discover them yet records none.</summary>
    private async Task<IReadOnlyList<ElectionStore.ElectionRecord>> RecordElectionsAsync(
        IStateCollector collector, string state, int? captureId, CaptureReader capture, CancellationToken ct)
    {
        IReadOnlyList<Election> discovered;
        try
        {
            discovered = collector.DiscoverElections(capture);
        }
        catch (NotSupportedException ex)
        {
            Console.WriteLine($"{ex.Message} Runs are not linked to recorded elections.");
            return [];
        }

        var recorded = await new ElectionStore(_db!).RecordAsync(state, captureId, discovered, ct);
        Console.WriteLine($"Elections discovered: {recorded.Elections.Count}, {recorded.Added} new.");
        foreach (var e in recorded.Elections.Where(e => e.MappingGroupId is not null))
            Console.WriteLine($"  {e.ElectionName} ({e.ElectionDate}) maps candidates with mapping group {e.MappingGroupId} ({e.MappingGroupSource}).");
        return recorded.Elections;
    }

    /// <summary>
    /// The recorded elections the request chose, found among those this capture's discovery recorded and
    /// stored on the pass; null when the request chose none.
    /// </summary>
    private static async Task<IReadOnlyList<ElectionStore.ElectionRecord>?> ChooseElectionsAsync(
        RunRequest request, string state, int? captureId, IReadOnlyList<ElectionStore.ElectionRecord> discovered,
        RunWriter? writer, int? passId, CancellationToken ct)
    {
        if (request.ElectionIds is not { Count: > 0 } ids)
            return null;
        if (discovered.Count == 0)
            throw new RunSetupException($"{state} does not discover elections, so a normalize can't be limited to chosen ones.");

        var chosen = ids.Distinct()
            .Select(id => discovered.FirstOrDefault(e => e.ElectionId == id)
                ?? throw new RunSetupException($"Election {id} is not among the elections retrieve {captureId} shows."))
            .ToList();
        await writer!.RecordPassElectionsAsync(passId!.Value, chosen.Select(e => e.ElectionId), ct);
        Console.WriteLine($"Building only {string.Join(", ", chosen.Select(e => $"{e.ElectionName} ({e.ElectionDate})"))}.");
        return chosen;
    }

    /// <param name="Mapper">Builds candidates in place of the collector's own mapping; null when nothing does.</param>
    /// <param name="RunElection">The recorded election a run is for, and the mapping that built its candidates.</param>
    private sealed record CandidateMapping(ICandidateRowMapper? Mapper, Func<ElectionOut, RunWriter.RunElection> RunElection);

    /// <summary>
    /// The request's mapping group for every election, or else each election's own group, along with what each
    /// run records of it.
    /// </summary>
    private async Task<CandidateMapping> ChooseMappersAsync(
        RunRequest request, IReadOnlyList<ElectionStore.ElectionRecord> elections,
        IReadOnlyList<ElectionStore.ElectionRecord>? chosen, CancellationToken ct)
    {
        ElectionStore.ElectionRecord? Recorded(ElectionOut e) => elections.FirstOrDefault(r => r.Matches(e.ElectionId, e.ElectionDate));

        if (request.MappingGroupId is { } groupId)
        {
            var every = await CandidateMapper.LoadAsync(_db!, groupId, ct);
            Console.WriteLine($"Candidates are mapped with mapping group {groupId} in every election.");
            return new CandidateMapping(every, e => new RunWriter.RunElection(Recorded(e)?.ElectionId, groupId, every.MappingVersionId));
        }

        var requested = chosen
            ?? (request.ElectionDate is { } date ? elections.Where(r => r.ElectionDate == date).ToList() : elections);
        var (mapper, byGroup) = await ElectionMappersAsync(requested, ct);
        return new CandidateMapping(mapper, e =>
        {
            var record = Recorded(e);
            var built = record?.MappingGroupId is { } group ? byGroup.GetValueOrDefault(group) : null;
            return new RunWriter.RunElection(record?.ElectionId, built?.MappingGroupId, built?.MappingVersionId);
        });
    }

    /// <summary>
    /// The result narrowed to the elections the request chose, or to its election date. Fails when a chosen
    /// election was not built, or no election is on the date.
    /// </summary>
    private static CollectResult KeepRequestedElections(
        CollectResult collected, string? electionDate, IReadOnlyList<ElectionStore.ElectionRecord>? chosen,
        string state, int? captureId, int year)
    {
        if (chosen is not null)
        {
            var unbuilt = chosen.Where(r => !collected.Elections.Any(r.Matches)).ToList();
            if (unbuilt.Count > 0)
                throw new RunSetupException(
                    $"{state} built nothing for {string.Join(", ", unbuilt.Select(r => $"election {r.ElectionId} ({r.ElectionName}, {r.ElectionDate})"))} " +
                    $"from retrieve {captureId}. Its data may not be in the retrieve.");
            return CollectResultFilter.ToElections(collected, collected.Elections.Where(e => chosen.Any(r => r.Matches(e))).ToList());
        }

        if (electionDate is not { } wanted)
            return collected;

        var available = CollectResultFilter.ElectionDates(collected);
        var result = CollectResultFilter.ToElectionDate(collected, wanted);
        if (result.Elections.Count == 0)
            throw new RunSetupException(
                $"No {state} election on {wanted} for {year}. " +
                $"Found: {(available.Count == 0 ? "none" : string.Join(", ", available))}.");
        Console.WriteLine($"Filtered to the {wanted} election.");
        return result;
    }

    private static void PrintRuns(int passId, RunWriter.PassResult stored)
    {
        Console.WriteLine($"\nPass {passId} stored {stored.Runs.Count} election run(s):");
        foreach (var run in stored.Runs)
        {
            var pending = run.IsPending ? ", pending at the source" : "";
            Console.WriteLine(
                $"  run {run.RunId}  {run.ElectionDate}  {run.ElectionType,-16} " +
                $"{run.CandidateCount} candidate(s), {run.MeasureCount} measure(s), " +
                $"{run.CountyBallotCount} county ballot(s){pending}");
        }
        if (stored.UnassignedRowCount > 0)
            Console.WriteLine($"  {stored.UnassignedRowCount} row(s) could not be matched to an election, see PassUnassignedRows.");
    }

    /// <summary>
    /// A mapper for the elections that have a mapping group, or null when none does, and the groups that loaded.
    /// A group that can't be loaded fails the pass only when the collector builds that election's candidates.
    /// </summary>
    private async Task<(ICandidateRowMapper? Mapper, IReadOnlyDictionary<int, CandidateMapper> ByGroup)> ElectionMappersAsync(
        IReadOnlyList<ElectionStore.ElectionRecord> elections, CancellationToken ct)
    {
        var loaded = new Dictionary<int, ICandidateRowMapper>();
        var byElection = new Dictionary<(string, DateOnly), ICandidateRowMapper>();
        foreach (var election in elections.Where(e => e.MappingGroupId is not null))
        {
            var groupId = election.MappingGroupId!.Value;
            if (!loaded.TryGetValue(groupId, out var mapper))
            {
                try
                {
                    mapper = await CandidateMapper.LoadAsync(_db!, groupId, ct);
                }
                catch (RunSetupException ex)
                {
                    mapper = ElectionCandidateMappers.Unusable(ex.Message);
                }
                loaded[groupId] = mapper;
            }
            byElection[(election.SourceElectionId, election.Date())] = mapper;
        }

        var usable = loaded.Where(g => g.Value is CandidateMapper).ToDictionary(g => g.Key, g => (CandidateMapper)g.Value);
        return (byElection.Count == 0 ? null : new ElectionCandidateMappers(byElection), usable);
    }

    /// <summary>
    /// The state's links for a capture. A stored run reads them from the staging database, with any
    /// roster URL that replaces a link in its place, and fails when the state has none there. A dry run uses the database when it can reach it
    /// and the state has rows, otherwise the seed file, so it still works with no database.
    /// </summary>
    private async Task<SourceLinkSet> LoadLinksAsync(
        string state, string inputDataRoot, bool persist, TextWriter log, CancellationToken ct)
    {
        string? fallbackReason = null;
        if (_db is not null)
        {
            var connection = persist
                ? _db.StagingConnectionString
                : new MySqlConnectionStringBuilder(_db.StagingConnectionString) { ConnectionTimeout = 3 }.ConnectionString;
            try
            {
                if (await new LinkStore(connection).LoadForCaptureAsync(state, ct) is { } fromDb)
                {
                    log.WriteLine($"Links: {fromDb.Origin} ({fromDb.Links.Count} links, {fromDb.Parameters.Count} parameters)");
                    return fromDb;
                }
                if (persist)
                    throw new RunSetupException(
                        $"No {state} source links in {StagingDb.Describe(connection)}. Run --migrate to seed them " +
                        $"from {DataPaths.SourceLinksPath(inputDataRoot, state)}.");
                fallbackReason = "no rows in the staging database";
            }
            catch (MySqlException ex) when (persist && ex.ErrorCode == MySqlErrorCode.NoSuchTable)
            {
                throw new RunSetupException(
                    $"The staging database has no SourceLinks table. Run --migrate first. ({ex.Message})");
            }
            catch (MySqlException ex) when (!persist)
            {
                fallbackReason = $"staging database unavailable: {ex.Message}";
            }
        }

        var fromFile = SourceLinkSet.Load(inputDataRoot, state);
        log.WriteLine($"Links: {fromFile.Origin}{(fallbackReason is null ? "" : $" ({fallbackReason})")}");
        return fromFile;
    }

    private static void PruneRaw(string stateRawDir, int keep, TextWriter log)
    {
        try
        {
            foreach (var removed in RawRetention.Prune(stateRawDir, keep))
                log.WriteLine($"Pruned raw capture {removed} (--keep-raw {keep}).");
        }
        catch (IOException ex)
        {
            log.WriteLine($"Warning: could not prune raw captures in {stateRawDir}: {ex.Message}");
        }
    }

    /// <summary>
    /// Inputs come from --input-root, else --out, else the repo data/ folder. The output root
    /// is null unless the caller asked for files with --output-root or --out.
    /// </summary>
    private static (string PipelineDataRoot, string? OutputRoot) ResolveRoots(RunRequest request)
    {
        var pipelineDataRoot = request.InputRoot ?? request.LegacyOutRoot ?? FindDataRoot();
        var outputRoot = request.OutputRoot
            ?? (request.LegacyOutRoot is not null ? DataPaths.OutputRoot(request.LegacyOutRoot) : null);

        // A data-repo checkout passed as --input-root has no catalog; fall back to the repo's.
        try
        {
            StateCatalog.LoadFromDataRoot(pipelineDataRoot);
        }
        catch (InvalidOperationException ex)
        {
            var repoData = FindDataRoot();
            if (repoData == pipelineDataRoot)
                throw new RunSetupException(ex.Message);
            pipelineDataRoot = repoData;
        }

        return (pipelineDataRoot, outputRoot);
    }

    /// <summary>Walks up from the executable to the repo root (has src/ and data/ side by side).</summary>
    public static string FindDataRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "src")) && Directory.Exists(Path.Combine(d.FullName, "data")))
                return Path.Combine(d.FullName, "data");
        }
        return Path.Combine(Environment.CurrentDirectory, "data");
    }

    /// <summary>Points Console.Out at both the log and a buffer until disposed.</summary>
    private sealed class ConsoleTee : IDisposable
    {
        private readonly TextWriter _original;

        private ConsoleTee(TextWriter log, TextWriter buffer)
        {
            _original = Console.Out;
            Console.SetOut(new TeeTextWriter(log, buffer));
        }

        public static ConsoleTee Start(TextWriter log, TextWriter buffer) => new(log, buffer);

        public void Dispose()
        {
            Console.Out.Flush();
            Console.SetOut(_original);
        }
    }

    /// <summary>Writes to two writers; used to keep console output while capturing it.</summary>
    private sealed class TeeTextWriter(TextWriter a, TextWriter b) : TextWriter
    {
        public override System.Text.Encoding Encoding => a.Encoding;
        public override void Write(char value) { a.Write(value); b.Write(value); }
        public override void Write(string? value) { a.Write(value); b.Write(value); }
        public override void WriteLine(string? value) { a.WriteLine(value); b.WriteLine(value); }
        public override void Flush() { a.Flush(); b.Flush(); }
    }
}
