using System.Text.RegularExpressions;

namespace StateBallot.Core;

public static class SeriesKeys
{
    private static readonly Regex Years = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled);
    private static readonly Regex NonWord = new("[^a-z0-9]+", RegexOptions.Compiled);

    /// <summary>A key from an election's name or type: lower case, years dropped, e.g. "GENERAL 2026" → "general".</summary>
    public static string NameWithoutYear(string text) =>
        NonWord.Replace(Years.Replace(text.ToLowerInvariant(), " "), "-").Trim('-');

    /// <summary>Sets each election's series key to what <paramref name="key"/> gives for it, and returns them.</summary>
    public static List<Election> AssignTo(IEnumerable<Election> elections, Func<Election, string> key)
    {
        var list = elections.ToList();
        foreach (var election in list)
            election.SeriesKey = key(election);
        return list;
    }
}
