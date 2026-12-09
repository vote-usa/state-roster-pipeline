using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Vt;

/// <summary>Vermont's data payloads as source tables, for column mapping.</summary>
[StateCode("VT")]
public sealed class VtExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Xlsx(VtCollector.CandidateListRole),
    ];
}
