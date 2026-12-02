using AngleSharp.Html.Parser;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Reads one &lt;table&gt;: its first row is the header, every later row is data. A cell's text
/// is what the browser shows, so runs of markup whitespace become one space and a &lt;br&gt; is a
/// space, the same as <see cref="HtmlTableParser"/>. A row shorter than the header has null cells.
/// </summary>
public static class HtmlTableReader
{
    public static RawTable Read(string html, int tableIndex = 0)
    {
        var document = new HtmlParser().ParseDocument(html);
        var trs = document.QuerySelectorAll("table").ElementAtOrDefault(tableIndex)?.QuerySelectorAll("tr").ToList();
        if (trs is null || trs.Count == 0)
            return new RawTable(null, [], []);

        var cells = trs.Select(tr => tr.QuerySelectorAll("th, td").Select(HtmlTableParser.CellText).ToList()).ToList();
        var width = cells.Max(r => r.Count);
        var headers = cells[0].Concat(Enumerable.Repeat("", width - cells[0].Count)).ToList();
        return RawTable.FromCells(null, headers, cells.Skip(1).Select(r => (IReadOnlyList<string?>)r));
    }
}
