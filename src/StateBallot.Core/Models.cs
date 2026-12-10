namespace StateBallot.Core;

/// <summary>An upcoming election in the target state.</summary>
public sealed class Election
{
    /// <summary>Two-letter state code, e.g. "WA".</summary>
    public string State { get; set; } = "";

    /// <summary>The source system's identifier for the election (e.g. VoteWA election id).</summary>
    public string ElectionId { get; set; } = "";

    public string Name { get; set; } = "";
    public DateOnly ElectionDate { get; set; }
    public string ElectionType { get; set; } = "";
    public string Jurisdiction { get; set; } = "state";
    public string SourceUrl { get; set; } = "";

    /// <summary>
    /// The recurring election this is one instance of: the same in every year, and on its own enough to identify
    /// the series, so unique across every source. Opaque: compare it whole, never parse it. Its form is up to
    /// each collector; a prefix such as "wa:" in some keys is that collector's habit, not a format.
    /// </summary>
    public string SeriesKey { get; set; } = "";
}

/// <summary>
/// Canonical candidate shape shared by every state. Fields a given state's source
/// doesn't publish are left null - never invented (see README conventions).
/// </summary>
public sealed class CandidateRow
{
    public string State { get; set; } = "";
    public string ElectionDate { get; set; } = "";
    public string ElectionType { get; set; } = "";
    public string Office { get; set; } = "";
    public string? District { get; set; }
    public string? County { get; set; }
    public string CandidateName { get; set; } = "";
    public string? Party { get; set; }
    public bool? Incumbent { get; set; }
    public string SourceUrl { get; set; } = "";

    /// <summary>The source system's identifier for the candidate, e.g. TX idCandidate.</summary>
    public string? SourceCandidateId { get; set; }

    /// <summary>
    /// The source system's election id this row was collected for. Runs are per election,
    /// and a date plus a type cannot always identify one: TX ran two special elections on
    /// 2026-11-03, both typed Special.
    /// </summary>
    public string? SourceElectionId { get; set; }
    public string? FilingDate { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? CampaignPhone { get; set; }
    public string? Website { get; set; }
    public string? Occupation { get; set; }
    public string? MailingAddressLine { get; set; }
    public string? MailingCity { get; set; }
    public string? MailingState { get; set; }
    public string? MailingZip { get; set; }
    public string? ResidentialCity { get; set; }
    public string? ResidentialCounty { get; set; }

    /// <summary>
    /// Raw filing status as the source publishes it (e.g. "Active", "Withdrawn -
    /// 02/19/2026", "Deceased - 10/23/2025", "Seeking the Nomination") - not
    /// normalized into a closed set, since the vocabulary and whether a date is
    /// embedded varies per source (see the "never invented" convention above).
    /// </summary>
    public string? Status { get; set; }

    /// <summary>
    /// The source system's identifier for the office/race (e.g. TX idOffice, WV officeId,
    /// VoteWA RaceID). Used to alias scraped offices to VoteUSA office keys.
    /// </summary>
    public string? SourceOfficeId { get; set; }

    /// <summary>The source system's office classification code or name, verbatim (e.g. TX cdOfficeType, VoteWA CategoryCode).</summary>
    public string? SourceOfficeType { get; set; }

    /// <summary>Local jurisdiction name as published by the source for sub-county races (e.g. "City Of Quincy").</summary>
    public string? LocalJurisdiction { get; set; }

    /// <summary>Name parts as published by the source. Null when the source only publishes a ballot name.</summary>
    public string? FirstName { get; set; }
    public string? MiddleName { get; set; }
    public string? LastName { get; set; }
    public string? Suffix { get; set; }
}

public sealed class MeasureRow
{
    public string State { get; set; } = "";
    public string? ElectionDate { get; set; }

    /// <summary>The source system's election id this measure was collected for, when known.</summary>
    public string? SourceElectionId { get; set; }
    public string MeasureId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Summary { get; set; }
    public string? FullTextUrl { get; set; }
    public string Jurisdiction { get; set; } = "";
    public string? County { get; set; }
    public string SourceUrl { get; set; } = "";
}

public sealed class CountyDirectoryRow
{
    public string State { get; set; } = "";
    public string CountyName { get; set; } = "";
    public string? CountyFips { get; set; }
    public string? ElectionsOfficeUrl { get; set; }
    public string? Address { get; set; }
    public string? Phone { get; set; }
}

/// <summary>One county's full ballot for one election.</summary>
public sealed class CountyBallot
{
    public string State { get; set; } = "";
    public string CountyName { get; set; } = "";
    public string ElectionDate { get; set; } = "";
    public string ElectionType { get; set; } = "";
    public List<CandidateRow> Candidates { get; set; } = new();
    public List<MeasureRow> Measures { get; set; } = new();
    public string SourceUrl { get; set; } = "";
}
