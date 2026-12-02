using ClosedXML.Excel;
using StateBallot.Core.Extraction;

namespace StateBallot.Core.Tests;

public class SourceTableReaderTests
{
    [Fact]
    public void Csv_KeepsHeadersAndValuesAsWritten()
    {
        var table = CsvTableReader.Read("﻿Name, Party ,Name,\n  Ann Roe ,DEM,x,\n,,,\n\nBob,REP\n");

        Assert.Equal(["Name", " Party ", "Name (2)", "(column 4)"], table.Columns);
        Assert.Equal(3, table.Rows.Count); // the blank line is not a row, the row of empty fields is
        Assert.Equal(["  Ann Roe ", "DEM", "x", ""], table.Rows[0]);
        Assert.Equal(["", "", "", ""], table.Rows[1]);
        Assert.Equal(["Bob", "REP", null, null], table.Rows[2]);
    }

    [Fact]
    public void Csv_RowWiderThanTheHeader_KeepsTheExtraFields()
    {
        var table = CsvTableReader.Read("A,B\n1,2,3\n");

        Assert.Equal(["A", "B", "(column 3)"], table.Columns);
        Assert.Equal(["1", "2", "3"], table.Rows[0]);
    }

    [Fact]
    public void Xlsx_ReadsEverySheetAsDisplayed()
    {
        using var workbook = new XLWorkbook();
        var candidates = workbook.Worksheets.Add("Candidates");
        candidates.Cell(1, 1).Value = "Name";
        candidates.Cell(1, 2).Value = "Zip";
        candidates.Cell(1, 3).Value = "Filed";
        candidates.Cell(2, 1).Value = " Ann Roe ";
        candidates.Cell(2, 2).Value = 5402;
        candidates.Cell(2, 2).Style.NumberFormat.Format = "00000";
        candidates.Cell(2, 3).Value = new DateTime(2026, 2, 3);
        candidates.Cell(2, 3).Style.NumberFormat.Format = "m/d/yyyy";
        var retention = workbook.Worksheets.Add("Retention");
        retention.Cell(1, 1).Value = "Judge";
        retention.Cell(2, 1).Value = "Pat Doe";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        var tables = XlsxTableReader.Read(stream.ToArray());

        Assert.Equal(["Candidates", "Retention"], tables.Select(t => t.Part));
        Assert.Equal(["Name", "Zip", "Filed"], tables[0].Columns);
        Assert.Equal([" Ann Roe ", "05402", "2/3/2026"], tables[0].Rows[0]);
        Assert.Equal(["Pat Doe"], tables[1].Rows[0]);
    }

    [Fact]
    public void Html_ReadsTheChosenTableAsDisplayed()
    {
        const string html = """
            <table><tr><td>layout</td></tr></table>
            <table>
              <tr><th>Contest</th><th>Name</th><th></th></tr>
              <tr><td>Judicial Retention<br/>District   Judge</td><td> Ann </td><td>x</td></tr>
              <tr><td>Governor</td></tr>
            </table>
            """;

        var table = HtmlTableReader.Read(html, tableIndex: 1);

        Assert.Equal(["Contest", "Name", "(column 3)"], table.Columns);
        Assert.Equal(["Judicial Retention District Judge", "Ann", "x"], table.Rows[0]);
        Assert.Equal(["Governor", null, null], table.Rows[1]);
    }

    [Fact]
    public void Json_RootArray_FlattensNestedObjects()
    {
        const string json = """
            [
              { "id": 1, "name": "Ann", "active": true, "address": { "city": "Austin" }, "tags": ["a", "b"] },
              { "id": 2, "name": null, "extra": "only here" }
            ]
            """;

        var table = JsonTableReader.Read(json, "[]");

        Assert.Null(table.Part);
        Assert.Equal(["id", "name", "active", "address.city", "tags", "extra"], table.Columns);
        Assert.Equal(["1", "Ann", "true", "Austin", """["a", "b"]""", null], table.Rows[0]);
        Assert.Equal(["2", null, null, null, null, "only here"], table.Rows[1]);
    }

    [Fact]
    public void Json_NestedPath_KeepsTheContextEachRecordSitsIn()
    {
        const string json = """
            {
              "ElectionID": "899",
              "Categories": [
                { "Name": "Federal", "Races": [
                  { "RaceID": "1", "Name": "US Senate", "Candidates": [ { "BallotName": "Ann" }, { "BallotName": "Bob" } ] },
                  { "RaceID": "2", "Name": "Measure 1", "Candidates": [] }
                ] }
              ]
            }
            """;

        var candidates = JsonTableReader.Read(json, "Categories[].Races[].Candidates[]");
        var races = JsonTableReader.Read(json, "Categories[].Races[]");

        Assert.Equal(["BallotName", "$.ElectionID", "$.Categories[].Name", "$.Categories[].Races[].RaceID", "$.Categories[].Races[].Name"], candidates.Columns);
        Assert.Equal(["Bob", "899", "Federal", "1", "US Senate"], candidates.Rows[1]);
        Assert.Equal(2, candidates.Rows.Count);
        Assert.Equal(["1", "2"], races.Rows.Select(r => r[races.Columns.ToList().IndexOf("RaceID")]));
    }
}
