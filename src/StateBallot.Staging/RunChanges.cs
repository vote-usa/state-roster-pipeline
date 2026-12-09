namespace StateBallot.Staging;

/// <summary>
/// What changed in an election between two of its runs: rows added, rows removed, and rows whose values
/// changed. Runs are never overwritten, so any two runs of an election can be compared.
///
/// A row is matched first by the source's own id for it, when that id is unique in both runs, so a
/// corrected name shows as a change rather than a removal and an addition. The rest are matched on what
/// identifies them in the source (a candidate's office, district, county and name), ignoring case and
/// spacing. Rows that share that key are paired in the order they were stored.
///
/// Values are compared as stored, except that blank and missing are the same and outer spaces are ignored.
/// </summary>
public static class RunChanges
{
    /// <summary>The candidate fields that are compared, as the frontend names them.</summary>
    private static readonly IReadOnlyList<Field<ComparedCandidate>> CandidateFields =
    [
        new("name", c => c.Name),
        new("office", c => c.Office),
        new("district", c => c.District),
        new("county", c => c.County),
        new("party", c => c.Party),
        new("status", c => c.Status),
        new("filingDate", c => c.FilingDate),
        new("email", c => c.Email),
        new("phone", c => c.Phone),
        new("website", c => c.Website),
        new("occupation", c => c.Occupation),
        new("mailingAddress", c => c.MailingAddressLine),
        new("mailingCity", c => c.MailingCity),
        new("mailingZip", c => c.MailingZip),
        new("ocdDivisionId", c => c.OcdDivisionId),
    ];

    private static readonly IReadOnlyList<Field<ComparedMeasure>> MeasureFields =
    [
        new("title", m => m.Title),
        new("summary", m => m.Summary),
        new("fullTextUrl", m => m.FullTextUrl),
        new("ocdDivisionId", m => m.OcdDivisionId),
    ];

    public sealed class ComparedCandidate
    {
        public string Office { get; init; } = "";
        public string? District { get; init; }
        public string? County { get; init; }
        public string Name { get; init; } = "";
        public string? Party { get; init; }
        public string? Status { get; init; }
        public string? SourceCandidateId { get; init; }
        public string? FilingDate { get; init; }
        public string? Email { get; init; }
        public string? Phone { get; init; }
        public string? Website { get; init; }
        public string? Occupation { get; init; }
        public string? MailingAddressLine { get; init; }
        public string? MailingCity { get; init; }
        public string? MailingZip { get; init; }
        public string? OcdDivisionId { get; init; }
    }

    public sealed class ComparedMeasure
    {
        public string MeasureId { get; init; } = "";
        public string? Title { get; init; }
        public string? Summary { get; init; }
        public string? FullTextUrl { get; init; }
        public string Jurisdiction { get; init; } = "";
        public string? County { get; init; }
        public string? OcdDivisionId { get; init; }
    }

    /// <summary>The rows of one run that are compared.</summary>
    public sealed record RunRows(IReadOnlyList<ComparedCandidate> Candidates, IReadOnlyList<ComparedMeasure> Measures);

    public sealed record FieldChange(string Field, string? Before, string? After);

    public sealed record Changed<T>(T Before, T After, IReadOnlyList<FieldChange> Fields);

    /// <summary>Added and changed rows are in the newer run's order, removed rows in the older run's.</summary>
    public sealed record Changes<T>(IReadOnlyList<T> Added, IReadOnlyList<T> Removed, IReadOnlyList<Changed<T>> Changed, int Unchanged);

    private sealed record Field<T>(string Name, Func<T, string?> Value);

    public static Changes<ComparedCandidate> Candidates(IReadOnlyList<ComparedCandidate> before, IReadOnlyList<ComparedCandidate> after) =>
        Compare(before, after, c => c.SourceCandidateId, c => Key(c.Office, c.District, c.County, c.Name), CandidateFields);

    /// <summary>Measures carry no source id apart from their number, so they match on jurisdiction, county and number.</summary>
    public static Changes<ComparedMeasure> Measures(IReadOnlyList<ComparedMeasure> before, IReadOnlyList<ComparedMeasure> after) =>
        Compare(before, after, null, m => Key(m.Jurisdiction, m.County, m.MeasureId), MeasureFields);

    private static Changes<T> Compare<T>(
        IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, string?>? sourceId, Func<T, string> key, IReadOnlyList<Field<T>> fields)
    {
        // matchOf[i] is the index in before of the row that after[i] continues, or -1 for a new row.
        var matchOf = Enumerable.Repeat(-1, after.Count).ToArray();
        var matched = new bool[before.Count];

        if (sourceId is not null)
        {
            var beforeById = UniqueIndex(before, sourceId);
            var afterById = UniqueIndex(after, sourceId);
            foreach (var (id, i) in afterById)
            {
                if (beforeById.TryGetValue(id, out var b))
                {
                    matchOf[i] = b;
                    matched[b] = true;
                }
            }
        }

        var waiting = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (var b = 0; b < before.Count; b++)
        {
            if (matched[b])
                continue;
            var k = key(before[b]);
            if (!waiting.TryGetValue(k, out var queue))
                waiting[k] = queue = new Queue<int>();
            queue.Enqueue(b);
        }

        var added = new List<T>();
        var changed = new List<Changed<T>>();
        var unchanged = 0;
        for (var i = 0; i < after.Count; i++)
        {
            if (matchOf[i] < 0 && waiting.TryGetValue(key(after[i]), out var queue) && queue.Count > 0)
            {
                matchOf[i] = queue.Dequeue();
                matched[matchOf[i]] = true;
            }
            if (matchOf[i] < 0)
            {
                added.Add(after[i]);
                continue;
            }

            var old = before[matchOf[i]];
            var differences = fields
                .Where(f => Clean(f.Value(old)) != Clean(f.Value(after[i])))
                .Select(f => new FieldChange(f.Name, Clean(f.Value(old)), Clean(f.Value(after[i]))))
                .ToList();
            if (differences.Count == 0)
                unchanged++;
            else
                changed.Add(new Changed<T>(old, after[i], differences));
        }

        var removed = before.Where((_, b) => !matched[b]).ToList();
        return new Changes<T>(added, removed, changed, unchanged);
    }

    /// <summary>Row index by source id, for the ids that appear on exactly one row.</summary>
    private static Dictionary<string, int> UniqueIndex<T>(IReadOnlyList<T> rows, Func<T, string?> sourceId) =>
        rows.Select((row, i) => (Id: Clean(sourceId(row)), Index: i))
            .Where(r => r.Id is not null)
            .GroupBy(r => r.Id!, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Index, StringComparer.Ordinal);

    private static string Key(params string?[] parts) =>
        string.Join('\u001f', parts.Select(p => string.Join(' ', (p ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant()));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
