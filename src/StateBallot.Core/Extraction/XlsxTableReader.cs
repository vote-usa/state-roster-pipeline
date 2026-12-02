using ClosedXML.Excel;

namespace StateBallot.Core.Extraction;

/// <summary>
/// Reads every worksheet of a workbook, one table per sheet named after it. A sheet's first
/// used row is its header. Each cell is read as Excel displays it (dates and numbers in the
/// cell's own format), untrimmed. Fully empty rows are skipped.
/// </summary>
public static class XlsxTableReader
{
    public static List<RawTable> Read(byte[] xlsxBytes)
    {
        using var stream = new MemoryStream(xlsxBytes);
        using var workbook = new XLWorkbook(stream);

        var tables = new List<RawTable>();
        foreach (var sheet in workbook.Worksheets)
        {
            var range = sheet.RangeUsed();
            if (range is null)
            {
                tables.Add(new RawTable(sheet.Name, [], []));
                continue;
            }

            var first = range.FirstColumn().ColumnNumber();
            var last = range.LastColumn().ColumnNumber();
            var rows = range.RowsUsed()
                .Select(r => r.Cells(first, last).Select(c => c.GetFormattedString()).ToList())
                .ToList();

            tables.Add(RawTable.FromCells(sheet.Name, rows[0], rows.Skip(1).Select(r => (IReadOnlyList<string?>)r)));
        }
        return tables;
    }
}
