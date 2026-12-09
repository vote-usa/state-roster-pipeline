using System.Globalization;
using System.Text.RegularExpressions;

namespace StateBallot.Staging;

/// <summary>An input with the steps its rulesets run, in order.</summary>
public sealed record ResolvedInput(MappingInput Input, List<TransformStep> Steps);

/// <summary>A mapping with its rulesets replaced by the steps they run (<see cref="RulesetSteps.Resolve"/>).</summary>
public sealed record ResolvedMapping(List<ResolvedInput> Inputs, List<TransformStep> Steps)
{
    /// <summary>Manual-value inputs with no steps of their own, run through <paramref name="steps"/>.</summary>
    public static ResolvedMapping OfValues(IEnumerable<string?> values, List<TransformStep> steps) => new(
        values.Select(v => new ResolvedInput(new MappingInput { Kind = MappingInputKinds.Manual, ManualValue = v ?? "" }, [])).ToList(),
        steps);
}

public interface IMappingEvaluator
{
    /// <param name="table">The extracted table the row comes from. An input that names another table reads "".</param>
    string Evaluate(ResolvedMapping mapping, IReadOnlyDictionary<string, string> row, string? table = null);

    /// <summary>Whether the row passes every filter that applies to it. A filter for another table, or on a column the row lacks, doesn't apply.</summary>
    bool Keeps(IReadOnlyList<RowFilter> filters, IReadOnlyDictionary<string, string> row, string? table = null);
}

// Produces a target column's value from one source row: each input runs its own steps, then the
// target's steps run on all of them. The single evaluator used both by the editor's preview and by an
// actual conversion run - the behaviour a saved mapping promises.
public sealed class MappingEvaluator : IMappingEvaluator
{
    // A pattern that backtracks badly on one cell fails that cell instead of hanging the request.
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public string Evaluate(ResolvedMapping mapping, IReadOnlyDictionary<string, string> row, string? table = null)
    {
        var values = mapping.Inputs.Select(input => EvaluateInput(input, row, table)).ToList();
        return Reduce(RunPipeline(mapping.Steps, values));
    }

    public bool Keeps(IReadOnlyList<RowFilter> filters, IReadOnlyDictionary<string, string> row, string? table = null) =>
        filters.All(filter =>
            (filter.SourceTable is not null && table is not null && filter.SourceTable != table)
            || !row.TryGetValue(filter.SourceColumn, out var cell)
            || Passes(filter, cell ?? ""));

    private static bool Passes(RowFilter filter, string cell)
    {
        var value = (filter.Value ?? "").Trim();
        var text = cell.Trim();
        return filter.Operator switch
        {
            RowFilterOperators.EqualTo => string.Equals(text, value, StringComparison.OrdinalIgnoreCase),
            RowFilterOperators.NotEqualTo => !string.Equals(text, value, StringComparison.OrdinalIgnoreCase),
            RowFilterOperators.Contains => text.Contains(value, StringComparison.OrdinalIgnoreCase),
            RowFilterOperators.NotContains => !text.Contains(value, StringComparison.OrdinalIgnoreCase),
            RowFilterOperators.Matches => Pattern(filter).IsMatch(text),
            RowFilterOperators.NotMatches => !Pattern(filter).IsMatch(text),
            RowFilterOperators.Empty => text.Length == 0,
            RowFilterOperators.NotEmpty => text.Length > 0,
            _ => true, // unknown operators cannot be saved, so this is unreachable in practice
        };
    }

    private static Regex Pattern(RowFilter filter) =>
        new(filter.Value ?? "", RegexOptions.IgnoreCase, RegexTimeout);

    private static string EvaluateInput(ResolvedInput input, IReadOnlyDictionary<string, string> row, string? table) =>
        Reduce(RunPipeline(input.Steps, [Resolve(input.Input, row, table)]));

    private static List<string> RunPipeline(List<TransformStep> steps, List<string> values)
    {
        foreach (var step in steps)
            values = Apply(step, values);
        return values;
    }

    private static string Reduce(List<string> values) =>
        values.Count switch { 0 => "", 1 => values[0], _ => string.Concat(values) };

    private static string Resolve(MappingInput input, IReadOnlyDictionary<string, string> row, string? table)
    {
        if (input.Kind == MappingInputKinds.Manual)
            return input.ManualValue ?? "";
        if (input.SourceTable is not null && table is not null && input.SourceTable != table)
            return "";
        return input.SourceColumn is { } col && row.TryGetValue(col, out var value) && value is not null ? value : "";
    }

    private static List<string> Apply(TransformStep step, List<string> values)
    {
        switch (step.Kind)
        {
            case TransformKinds.Concat:
                return [string.Join(Param(step, "separator", ""), values)];
            case TransformKinds.Coalesce:
                return [values.FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? ""];
            case TransformKinds.Passthrough:
                return values;
            case TransformKinds.Trim:
                return values.Select(v => v.Trim()).ToList();
            case TransformKinds.Upper:
                return values.Select(v => v.ToUpperInvariant()).ToList();
            case TransformKinds.Lower:
                return values.Select(v => v.ToLowerInvariant()).ToList();
            case TransformKinds.RegexReplace:
            {
                var options = IsTrue(Param(step, "ignoreCase", "false")) ? RegexOptions.IgnoreCase : RegexOptions.None;
                var regex = new Regex(Param(step, "pattern", ""), options, RegexTimeout);
                var replacement = Param(step, "replacement", "");
                return values.Select(v => regex.Replace(v, replacement)).ToList();
            }
            case TransformKinds.RegexExtract:
            {
                var regex = new Regex(Param(step, "pattern", ""), RegexOptions.None, RegexTimeout);
                var group = int.TryParse(Param(step, "group", "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var g) ? g : 0;
                return values.Select(v =>
                {
                    var match = regex.Match(v);
                    return match.Success && group >= 0 && group < match.Groups.Count ? match.Groups[group].Value : "";
                }).ToList();
            }
            case TransformKinds.Ruleset:
                throw new InvalidOperationException(
                    "A ruleset step has to be expanded with RulesetSteps.Expand before the pipeline is evaluated.");
            default:
                return values; // unknown kinds cannot be saved, so this is unreachable in practice
        }
    }

    private static string Param(TransformStep step, string name, string fallback) =>
        step.Params.TryGetValue(name, out var value) && value is not null ? value : fallback;

    private static bool IsTrue(string value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
