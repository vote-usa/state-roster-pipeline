using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Wy;

/// <summary>Wyoming's data payloads as source tables, for column mapping.</summary>
[StateCode("WY")]
public sealed class WyExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(WyCollector.CandidateListRole),
    ];
}
