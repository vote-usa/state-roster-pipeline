using System.Globalization;
using StateBallot.Core;

namespace StateBallot.Staging;

/// <summary>Narrows a collector result to one election date, or to chosen elections.</summary>
public static class CollectResultFilter
{
    /// <summary>
    /// Keeps only the rows for <paramref name="electionDate"/>. County directory rows and
    /// undated statewide measures are state-level, not election-scoped, so they are kept.
    /// </summary>
    public static CollectResult ToElectionDate(CollectResult result, string electionDate)
    {
        var filtered = new CollectResult
        {
            CountyCodes = result.CountyCodes,
            Sources = result.Sources,
        };

        filtered.Elections.AddRange(result.Elections.Where(e => Iso(e.ElectionDate) == electionDate));
        filtered.PendingElections.AddRange(result.PendingElections.Where(e => Iso(e.ElectionDate) == electionDate));
        filtered.Candidates.AddRange(result.Candidates.Where(c => c.ElectionDate == electionDate));
        filtered.Measures.AddRange(result.Measures.Where(m => m.ElectionDate == electionDate));
        filtered.StatewideProposedMeasures.AddRange(
            result.StatewideProposedMeasures.Where(m => m.ElectionDate is null || m.ElectionDate == electionDate));
        filtered.CountyBallots.AddRange(result.CountyBallots.Where(b => b.ElectionDate == electionDate));
        filtered.CountyDirectory.AddRange(result.CountyDirectory);
        filtered.Gaps.AddRange(result.Gaps);

        return filtered;
    }

    /// <summary>
    /// Keeps only <paramref name="keep"/> (elections of <paramref name="result"/>) and their rows. A row is matched by
    /// its source election id and date, or by date and type when it has no id. State-level rows are kept.
    /// </summary>
    public static CollectResult ToElections(CollectResult result, IReadOnlyCollection<Election> keep)
    {
        bool Kept(string? sourceId, string? date, string? type) => keep.Any(e =>
            Iso(e.ElectionDate) == date
            && (string.IsNullOrEmpty(sourceId) ? type is null || e.ElectionType == type : e.ElectionId == sourceId));

        var filtered = new CollectResult
        {
            CountyCodes = result.CountyCodes,
            Sources = result.Sources,
        };

        filtered.Elections.AddRange(keep);
        filtered.PendingElections.AddRange(result.PendingElections.Where(e => Kept(e.ElectionId, Iso(e.ElectionDate), null)));
        filtered.Candidates.AddRange(result.Candidates.Where(c => Kept(c.SourceElectionId, c.ElectionDate, c.ElectionType)));
        filtered.Measures.AddRange(result.Measures.Where(m => Kept(m.SourceElectionId, m.ElectionDate, null)));
        filtered.StatewideProposedMeasures.AddRange(
            result.StatewideProposedMeasures.Where(m => m.ElectionDate is null || Kept(m.SourceElectionId, m.ElectionDate, null)));
        filtered.CountyBallots.AddRange(result.CountyBallots.Where(b => Kept(null, b.ElectionDate, b.ElectionType)));
        filtered.CountyDirectory.AddRange(result.CountyDirectory);
        filtered.Gaps.AddRange(result.Gaps);

        return filtered;
    }

    /// <summary>Election dates present in a result, ascending.</summary>
    public static IReadOnlyList<string> ElectionDates(CollectResult result) =>
        result.Elections.Select(e => Iso(e.ElectionDate)).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
