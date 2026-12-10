using System.Globalization;
using StateBallot.Core;

namespace StateBallot.Staging;

/// <summary>Maps each election's candidates with that election's own mapping group. Elections without one are left to the collector.</summary>
public sealed class ElectionCandidateMappers : ICandidateRowMapper
{
    private readonly IReadOnlyDictionary<(string ElectionId, DateOnly Date), ICandidateRowMapper> _byElection;

    public ElectionCandidateMappers(IReadOnlyDictionary<(string ElectionId, DateOnly Date), ICandidateRowMapper> byElection) =>
        _byElection = byElection;

    public bool Maps(Election election) => _byElection.TryGetValue((election.ElectionId, election.ElectionDate), out var mapper) && mapper.Maps(election);

    public CandidateRow? Map(CandidateSource source) =>
        _byElection[(source.Election.ElectionId, source.Election.ElectionDate)].Map(source);

    /// <summary>Stands in for a mapping group that couldn't be loaded: fails only once an election using it is built.</summary>
    public static ICandidateRowMapper Unusable(string reason) => new UnusableMapper(reason);

    private sealed class UnusableMapper(string reason) : ICandidateRowMapper
    {
        public bool Maps(Election election) => throw new RunSetupException(
            $"{election.Name} ({election.ElectionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}): {reason}");

        public CandidateRow? Map(CandidateSource source) => throw new InvalidOperationException(reason);
    }
}
