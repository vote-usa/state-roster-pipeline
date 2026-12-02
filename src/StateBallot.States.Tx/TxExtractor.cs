using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Tx;

/// <summary>Texas's data payloads as source tables, for column mapping.</summary>
[StateCode("TX")]
public sealed class TxExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Json(TxElectionClient.Role, "[]"),
        SourceTableSpec.Json(TxCandidateClient.Role, "[]"),
    ];
}
