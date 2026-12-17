using System.Globalization;
using System.Reflection;
using StateBallot.Core;

namespace StateBallot.Staging;

/// <summary>
/// Builds candidates with a saved mapping group. The election, state, source URL and, for a county
/// ballot, the county always come from the collector, since matching rows to elections depends on them.
/// </summary>
public sealed class CandidateMapper : ICandidateRowMapper
{
    public static readonly IReadOnlySet<string> FromCollector = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(CandidateRow.State), nameof(CandidateRow.ElectionDate), nameof(CandidateRow.ElectionType),
        nameof(CandidateRow.SourceUrl), nameof(CandidateRow.SourceElectionId),
    };

    private static readonly Dictionary<string, PropertyInfo> Properties = typeof(CandidateRow)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite)
        .ToDictionary(p => p.Name, StringComparer.Ordinal);

    private sealed record Column(PropertyInfo Property, bool Required, ResolvedMapping Mapping);

    private readonly List<Column> _columns;
    private readonly IMappingEvaluator _evaluator;
    private readonly IReadOnlyList<RowFilter> _filters;
    private int _mapped;

    /// <param name="filters">Source rows that fail any of these are left out.</param>
    public CandidateMapper(
        IEnumerable<TargetColumnMapping> columns, IReadOnlyDictionary<int, Ruleset> rulesets, IMappingEvaluator evaluator,
        IReadOnlyList<RowFilter>? filters = null)
    {
        _filters = filters ?? [];
        var required = CandidateTargetColumns.All.ToDictionary(c => c.Name, c => c.Required, StringComparer.Ordinal);
        _columns = columns
            .Where(c => !FromCollector.Contains(c.TargetColumn))
            .Select(c => new Column(
                Properties.TryGetValue(c.TargetColumn, out var property)
                    ? property
                    : throw new ArgumentException($"'{c.TargetColumn}' is not a candidate column."),
                required[c.TargetColumn],
                RulesetSteps.Resolve(c, rulesets)))
            .ToList();
        _evaluator = evaluator;
    }

    /// <summary>Required candidate columns the collector does not supply and the mapping leaves out.</summary>
    public static IReadOnlyList<string> MissingRequired(IEnumerable<TargetColumnMapping> columns)
    {
        var mapped = columns.Select(c => c.TargetColumn).ToHashSet(StringComparer.Ordinal);
        return CandidateTargetColumns.All
            .Where(c => c.Required && !FromCollector.Contains(c.Name) && !mapped.Contains(c.Name))
            .Select(c => c.Name)
            .ToList();
    }

    public static async Task<CandidateMapper> LoadAsync(StagingDb db, int groupId, CancellationToken ct = default)
    {
        var store = new ColumnMappingStore(db);
        var group = await store.GetGroupAsync(groupId, ct)
            ?? throw new RunSetupException($"No mapping group {groupId}.");
        var snapshot = (await store.GetSnapshotAsync(groupId, null, ct))!;
        if (MissingRequired(snapshot.Columns) is { Count: > 0 } missing)
            throw new RunSetupException($"Mapping group '{group.Name}' does not map {string.Join(", ", missing)}.");

        return new CandidateMapper(snapshot.Columns, await new RulesetStore(db).ByIdAsync(ct), new MappingEvaluator(), snapshot.Filters)
        {
            MappingGroupId = groupId,
            MappingVersionId = snapshot.Version?.MappingVersionId,
        };
    }

    public int? MappingGroupId { get; init; }
    public int? MappingVersionId { get; init; }

    public bool Maps(Election election) => true;

    public CandidateRow? Map(CandidateSource source)
    {
        _mapped++;
        if (!_evaluator.Keeps(_filters, source.Fields))
            return null;

        var row = new CandidateRow();
        foreach (var column in _columns)
        {
            string value;
            try
            {
                value = _evaluator.Evaluate(column.Mapping, source.Fields);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Mapping {column.Property.Name} failed on source candidate {_mapped} of election {source.Election.ElectionId}: {ex.Message}", ex);
            }
            column.Property.SetValue(row, Convert(column, value, source));
        }

        row.State = source.Election.State;
        row.ElectionDate = source.Election.ElectionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        row.ElectionType = source.Election.ElectionType;
        row.SourceElectionId = source.Election.ElectionId;
        row.SourceUrl = source.SourceUrl;
        if (source.County is not null)
            row.County = source.County;
        return row;
    }

    private object? Convert(Column column, string value, CandidateSource source)
    {
        if (column.Property.PropertyType == typeof(string))
            return value.Length == 0 && !column.Required ? null : value;

        if (column.Property.PropertyType == typeof(bool?))
            return value.Trim().ToLowerInvariant() switch
            {
                "" => null,
                "true" or "yes" or "y" or "1" => true,
                "false" or "no" or "n" or "0" => false,
                _ => throw new InvalidOperationException(
                    $"{column.Property.Name} must be yes or no, got '{value}' on source candidate {_mapped} of election {source.Election.ElectionId}."),
            };

        throw new InvalidOperationException($"{column.Property.Name} ({column.Property.PropertyType.Name}) cannot be mapped.");
    }
}
