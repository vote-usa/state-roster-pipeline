namespace StateBallot.Core;

public static class ElectionDiscovery
{
    /// <summary>
    /// Finishes a collector's discovered elections: stamps the state, and refuses elections without a series
    /// key, or two with the same id and date. Series keys are kept as the collector made them.
    /// </summary>
    public static IReadOnlyList<Election> Complete(IReadOnlyList<Election> elections, string stateCode)
    {
        if (elections.FirstOrDefault(e => string.IsNullOrWhiteSpace(e.SeriesKey)) is { } unkeyed)
            throw new InvalidOperationException(
                $"{stateCode} discovered '{unkeyed.Name}' ({unkeyed.ElectionDate:yyyy-MM-dd}) without a series key.");

        if (elections.GroupBy(e => (e.ElectionId, e.ElectionDate)).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException(
                $"{stateCode} discovered election {twice.Key.ElectionId} on {twice.Key.ElectionDate:yyyy-MM-dd} more than once.");

        foreach (var election in elections)
            election.State = stateCode;
        return elections;
    }
}
