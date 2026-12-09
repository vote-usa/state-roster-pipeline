using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Nc;

/// <summary>North Carolina's data payloads as source tables, for column mapping.</summary>
[StateCode("NC")]
public sealed class NcExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(NcCollector.CandidateListingRole),
    ];
}
