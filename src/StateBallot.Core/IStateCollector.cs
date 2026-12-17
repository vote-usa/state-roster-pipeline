using StateBallot.Core.Raw;

namespace StateBallot.Core;

/// <summary>
/// One implementation per state, in two stages. <see cref="CaptureAsync"/> fetches every
/// payload the state needs, tagging each with a <see cref="FetchTag"/>, and parses only what
/// it needs to decide what to fetch next. <see cref="Normalize"/> builds the result from the
/// saved capture alone and never touches the network, so it can be re-run against the same
/// evidence. Mark the class with <see cref="StateCodeAttribute"/> and expose a public
/// constructor (int year, string stateDataDir[, string? inputDataRoot]) for discovery.
/// </summary>
public interface IStateCollector
{
    /// <summary>Two-letter state code, e.g. "WA".</summary>
    string StateCode { get; }

    /// <param name="asOf">"Today" for upcoming-election filtering: the capture's start date.</param>
    Task CaptureAsync(HttpFetcher fetcher, DateOnly asOf);

    /// <summary>
    /// Every election the capture shows, including ones <see cref="Normalize(CaptureReader)"/> skips, such as
    /// past ones, each with a <see cref="Election.SeriesKey"/> unique across every source. Finish the list with
    /// <see cref="ElectionDiscovery.Complete"/>.
    /// Elections are recorded from this before a normalize, so it must give the same
    /// <see cref="Election.ElectionId"/> and date that normalize does.
    /// </summary>
    IReadOnlyList<Election> DiscoverElections(CaptureReader capture) =>
        throw new NotSupportedException($"{StateCode} does not discover elections yet.");

    /// <summary>Builds the result from the capture and the input files. Fills <see cref="CollectResult.Sources"/>.</summary>
    CollectResult Normalize(CaptureReader capture);

    /// <summary>
    /// As <see cref="Normalize(CaptureReader)"/>, but each candidate is built by <paramref name="candidates"/>
    /// from its source fields instead of the collector's own mapper.
    /// </summary>
    CollectResult Normalize(CaptureReader capture, ICandidateRowMapper candidates) =>
        throw new NotSupportedException($"{StateCode} cannot normalize with a mapping group yet.");
}
