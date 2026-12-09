using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Sd;

/// <summary>South Dakota's data payloads as source tables, for column mapping.</summary>
[StateCode("SD")]
public sealed class SdExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Csv(SdCollector.CandidateExportRole),
    ];
}
