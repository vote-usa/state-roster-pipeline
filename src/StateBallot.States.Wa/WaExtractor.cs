using StateBallot.Core;
using StateBallot.Core.Extraction;

namespace StateBallot.States.Wa;

/// <summary>Washington's data payloads as source tables, for column mapping.</summary>
[StateCode("WA")]
public sealed class WaExtractor : StateExtractor
{
    // The guide nests candidates under races under categories: one table of races (measures
    // included) and one of candidates, each row keeping the category and race it sits in.
    private const string GuideRaces = "Categories[].Races[]";
    private const string GuideCandidates = "Categories[].Races[].Candidates[]";

    protected override IReadOnlyList<SourceTableSpec> SourceTables { get; } =
    [
        SourceTableSpec.Json(VoterGuideClient.StatewideGuideRole, GuideRaces, GuideCandidates),
        SourceTableSpec.Json(VoterGuideClient.CountyGuideRole, GuideRaces, GuideCandidates),
    ];
}
