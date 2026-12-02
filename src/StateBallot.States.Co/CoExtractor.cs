using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Co;

/// <summary>Colorado's data payloads as source tables, for column mapping.</summary>
[StateCode("CO")]
public sealed class CoExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Xlsx(CoCollector.CandidateListRole),
    ];
}
