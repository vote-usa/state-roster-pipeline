namespace StateBallot.Core;

/// <summary>One source candidate as flat fields, already tied to its election by the collector.</summary>
/// <param name="County">Set when the candidate belongs to a county ballot.</param>
public sealed record CandidateSource(
    Election Election, IReadOnlyDictionary<string, string> Fields, string SourceUrl, string? County = null);

/// <summary>Turns a source candidate into a <see cref="CandidateRow"/>, in place of a collector's own mapper.</summary>
public interface ICandidateRowMapper
{
    /// <summary>Whether this mapper builds the election's candidates. When false the collector uses its own mapper.</summary>
    bool Maps(Election election);

    /// <summary>The candidate's row, or null when the mapping leaves this source row out.</summary>
    CandidateRow? Map(CandidateSource source);
}
