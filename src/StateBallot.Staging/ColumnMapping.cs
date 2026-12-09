namespace StateBallot.Staging;

public sealed class MappingGroup
{
    public int MappingGroupId { get; set; }
    public string Name { get; set; } = "";
    public string StateCode { get; set; } = "";
    public int? Year { get; set; }
    public string? ElectionType { get; set; }
    public string? Party { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>The newest saved version's number, null until the group's mapping is first saved.</summary>
    public int? LatestVersion { get; set; }
}

/// <summary>
/// One saved state of a group's mapping. Saving never edits a version: it adds the next one,
/// so earlier versions stay readable as the header map's history.
/// </summary>
public sealed class MappingVersion
{
    public int MappingVersionId { get; set; }
    public int MappingGroupId { get; set; }
    public int Version { get; set; }

    /// <summary>The retrieve whose tables the mapping was made against, when it was saved from one.</summary>
    public int? CaptureId { get; set; }

    public string SavedBy { get; set; } = "";
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>A version and what it holds: the target mappings, the source columns marked ignored and the row filters.</summary>
public sealed record MappingSnapshot(MappingVersion? Version, List<TargetColumnMapping> Columns, List<IgnoredColumn> Ignored, List<RowFilter> Filters);

/// <summary>What a save sends: the whole mapping, which becomes the group's next version.</summary>
public sealed class SaveMappingVersion
{
    public int? CaptureId { get; set; }
    public string? SavedBy { get; set; }
    public string? Note { get; set; }
    public List<TargetColumnMapping> Columns { get; set; } = new();
    public List<IgnoredColumn> Ignored { get; set; } = new();
    public List<RowFilter> Filters { get; set; } = new();
}

/// <summary>
/// A test on one source column that decides whether a row is a candidate. A row is mapped only when it
/// passes every filter that applies to it; a filter applies to the tables that have its column.
/// </summary>
public sealed class RowFilter
{
    /// <summary>The extracted table the filter is for. Null applies it to every table that has the column.</summary>
    public string? SourceTable { get; set; }

    public string SourceColumn { get; set; } = "";

    /// <summary>One of <see cref="RowFilterOperators"/>, e.g. "equals".</summary>
    public string Operator { get; set; } = RowFilterOperators.EqualTo;

    /// <summary>What the cell is compared with. Unused by "empty" and "not_empty".</summary>
    public string? Value { get; set; }
}

/// <summary>A source column deliberately left unmapped, so the mapping screen stops listing it as to be matched.</summary>
public sealed class IgnoredColumn
{
    /// <summary>The extracted table's name, e.g. "candidate-list: Sheet1". Null matches the column in any table.</summary>
    public string? SourceTable { get; set; }

    public string SourceColumn { get; set; } = "";
}

public static class MappingInputKinds
{
    public const string Column = "column";
    public const string Manual = "manual";
}

public sealed class MappingInput
{
    public string Kind { get; set; } = MappingInputKinds.Column;

    /// <summary>The extracted table the column is read from, e.g. "candidate-list: Sheet1". Null reads it from whichever table the row comes from.</summary>
    public string? SourceTable { get; set; }

    public string? SourceColumn { get; set; }
    public string? ManualValue { get; set; }

    /// <summary>Rulesets run in order on this input alone, before the inputs are combined.</summary>
    public List<int> RulesetIds { get; set; } = new();
}

public sealed class TransformStep
{
    public string Kind { get; set; } = "";
    public Dictionary<string, string> Params { get; set; } = new();
}

public sealed class TargetColumnMapping
{
    public string TargetColumn { get; set; } = "";
    public List<MappingInput> Inputs { get; set; } = new();

    /// <summary>Rulesets run in order on the inputs to produce the target value. Empty = pass the single input through.</summary>
    public List<int> RulesetIds { get; set; } = new();
}
