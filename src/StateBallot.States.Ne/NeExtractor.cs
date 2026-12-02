using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Ne;

/// <summary>Nebraska's data payloads as source tables, for column mapping.</summary>
[StateCode("NE")]
public sealed class NeExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Xlsx(NeCollector.CandidateFilingListRole),
    ];
}
