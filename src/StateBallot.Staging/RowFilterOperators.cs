namespace StateBallot.Staging;

public sealed record RowFilterOperator(string Name, string Summary, bool NeedsValue);

// The tests a row filter may use. Every test trims the cell first; text comparisons also trim the value,
// and all of them ignore case. Drives both save-time validation and the editor's operator list.
public static class RowFilterOperators
{
    public const string EqualTo = "equals";
    public const string NotEqualTo = "not_equals";
    public const string Contains = "contains";
    public const string NotContains = "not_contains";
    public const string Matches = "matches";
    public const string NotMatches = "not_matches";
    public const string Empty = "empty";
    public const string NotEmpty = "not_empty";

    public static IReadOnlyList<RowFilterOperator> All { get; } =
    [
        new(EqualTo, "is", true),
        new(NotEqualTo, "is not", true),
        new(Contains, "contains", true),
        new(NotContains, "does not contain", true),
        new(Matches, "matches pattern", true),
        new(NotMatches, "does not match pattern", true),
        new(Empty, "is empty", false),
        new(NotEmpty, "is not empty", false),
    ];

    private static readonly Dictionary<string, RowFilterOperator> ByName =
        All.ToDictionary(o => o.Name, StringComparer.Ordinal);

    public static bool TryGet(string name, out RowFilterOperator op) => ByName.TryGetValue(name, out op!);
}
