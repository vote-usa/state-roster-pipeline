using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Va;

/// <summary>Virginia's data payloads as source tables, for column mapping.</summary>
[StateCode("VA")]
public sealed class VaExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Xlsx(VaCollector.CandidateListRole),
    ];
}
