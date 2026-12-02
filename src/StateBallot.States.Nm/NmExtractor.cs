using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Nm;

/// <summary>New Mexico's data payloads as source tables, for column mapping.</summary>
[StateCode("NM")]
public sealed class NmExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Html(NmCollector.CandidateExportRole),
    ];
}
