using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Wv;

/// <summary>West Virginia's data payloads as source tables, for column mapping.</summary>
[StateCode("WV")]
public sealed class WvExtractor : StateExtractor
{
    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Json(WvCandidateClient.PageRole, "data.candidates[]"),
    ];
}
