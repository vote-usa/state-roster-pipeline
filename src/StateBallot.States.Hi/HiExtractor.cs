using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Hi;

/// <summary>Hawaii's data payloads as source tables, for column mapping.</summary>
[StateCode("HI")]
public sealed class HiExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(CandidateExportClient.ExportRole),
    ];
}
