using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Md;

/// <summary>Maryland's data payloads as source tables, for column mapping.</summary>
[StateCode("MD")]
public sealed class MdExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(MdCollector.CandidateListRole),
    ];
}
