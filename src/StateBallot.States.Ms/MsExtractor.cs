using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Ms;

/// <summary>Mississippi's data payloads as source tables, for column mapping.</summary>
[StateCode("MS")]
public sealed class MsExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(MsCollector.CandidateExportRole),
    ];
}
