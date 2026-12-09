using System.Globalization;
using System.Text.RegularExpressions;
using StateBallot.Core;
using StateBallot.Core.Extraction;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace StateBallot.States.Ca;

/// <summary>
/// Parses California's "Official Certified List of Candidates" PDFs (used for
/// both statewide elections and special vacancy elections). Candidate pages
/// have a four-line header, then an office heading, then repeating pairs of
/// "Ballot Name[*] Party" and a ballot-designation line:
///
///   Official Certified List of Candidates
///   Statewide Direct Primary Election - June 2, 2026
///   3/26/2026
///   Page 1 of 53
///   Governor
///   Akinyemi Agbede Democratic
///   Mathematician
///   ...
/// </summary>
public sealed class CertifiedListPdfParser
{
    /// <summary>Extracts candidate rows; election fields and source URL are stamped by the caller.</summary>
    public static List<CandidateRow> Parse(byte[] pdfBytes, string sourceUrl, CaSelectors selectors)
    {
        var candidates = Entries(pdfBytes, selectors)
            .Select(e => ToCandidateRow(e.Candidate, e.Office, sourceUrl, selectors))
            .ToList();

        ScrapeGuard.RequireAny(candidates, () =>
            $"No candidates parsed from certified list PDF at {sourceUrl} " +
            $"(candidate pattern '{selectors.CertListCandidateLine}'). The PDF layout may have changed.");

        return candidates;
    }

    /// <summary>
    /// The list as a table, one row per candidate entry. The PDF has no column headers, so the
    /// columns are named after what each printed line is. "Candidate" is the name as printed,
    /// incumbent asterisk included.
    /// </summary>
    public static RawTable ReadTable(byte[] pdfBytes, CaSelectors selectors) =>
        RawTable.FromCells(
            null,
            ["Page", "Office", "Candidate", "Party", "Ballot Designation"],
            Entries(pdfBytes, selectors).Select(e => (IReadOnlyList<string?>)
            [
                e.Page.ToString(CultureInfo.InvariantCulture),
                e.Office,
                e.Candidate.Value[..e.Candidate.Groups["party"].Index].TrimEnd(),
                e.Candidate.Groups["party"].Value,
                e.Designation,
            ]));

    /// <summary>Each candidate line with the office heading above it and the designation line below it.</summary>
    private static IEnumerable<(int Page, string Office, Match Candidate, string? Designation)> Entries(byte[] pdfBytes, CaSelectors selectors)
    {
        using var pdf = PdfDocument.Open(pdfBytes);

        foreach (var page in pdf.GetPages())
        {
            var lines = ContentOrderTextExtractor.GetText(page)
                .Split('\n')
                .Select(l => l.Replace('\u00a0', ' ').Trim())
                .Where(l => l.Length > 0)
                .ToList();

            // Only candidate pages carry the list header; the first page is the
            // Secretary of State's certification letter.
            if (!lines.Any(l => l.StartsWith("Official Certified List of Candidates", StringComparison.OrdinalIgnoreCase)))
                continue;

            string? office = null;
            (string Office, Match Candidate)? pending = null;
            foreach (var line in lines)
            {
                if (selectors.CertListSkipLine.IsMatch(line) || selectors.CertListElectionLine.IsMatch(line))
                    continue;

                if (pending is { } entry)
                {
                    // Ballot designation line ("Mathematician", "No Ballot Designation", ...).
                    yield return (page.Number, entry.Office, entry.Candidate, line);
                    pending = null;
                    continue;
                }

                var match = selectors.CertListCandidateLine.Match(line);
                if (match.Success && office is not null)
                {
                    pending = (office, match);
                }
                else
                {
                    // Any non-candidate line at this point is an office heading
                    // (offices repeat in the page header when a list spans pages).
                    office = line;
                }
            }

            if (pending is { } last)
                yield return (page.Number, last.Office, last.Candidate, null);
        }
    }

    internal static CandidateRow ToCandidateRow(Match match, string office, string sourceUrl, CaSelectors selectors)
    {
        var party = match.Groups["party"].Value;
        return new CandidateRow
        {
            Office = OfficePart(office, selectors),
            District = DistrictPart(office, selectors),
            County = null,
            CandidateName = match.Groups["name"].Value.Trim(),
            Party = party == "Unknown" ? null : party,
            Incumbent = match.Groups["incumbent"].Success ? true : null,
            SourceUrl = sourceUrl,
        };
    }

    private static string OfficePart(string office, CaSelectors selectors)
    {
        var match = selectors.OfficeWithDistrict.Match(office);
        return match.Success ? match.Groups["office"].Value.Trim() : office;
    }

    private static string? DistrictPart(string office, CaSelectors selectors)
    {
        var match = selectors.OfficeWithDistrict.Match(office);
        return match.Success ? match.Groups["district"].Value : null;
    }
}
