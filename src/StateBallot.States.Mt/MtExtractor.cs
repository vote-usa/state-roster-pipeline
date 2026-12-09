using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Mt;

/// <summary>Montana's data payloads as source tables, for column mapping.</summary>
[StateCode("MT")]
public sealed class MtExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(MtCollector.CandidateExportRole),
    ];
}
