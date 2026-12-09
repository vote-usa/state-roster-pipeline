using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Sc;

/// <summary>South Carolina's data payloads as source tables, for column mapping.</summary>
[StateCode("SC")]
public sealed class ScExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Json(ScCollector.ElectionsRole, "[]"),
        SourceTableSpec.Html(ScCollector.CandidateSearchRole),
    ];
}
