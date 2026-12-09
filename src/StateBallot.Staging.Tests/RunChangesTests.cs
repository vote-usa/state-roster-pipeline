using Candidate = StateBallot.Staging.RunChanges.ComparedCandidate;
using Measure = StateBallot.Staging.RunChanges.ComparedMeasure;

namespace StateBallot.Staging.Tests;

public class RunChangesTests
{
    [Fact]
    public void Candidates_ReportAddedRemovedAndChanged()
    {
        Candidate[] before =
        [
            new() { Office = "Governor", Name = "Ann Able", Party = "R", Status = "Active" },
            new() { Office = "Governor", Name = "Bob Baker", Party = "D", Status = "Active" },
            new() { Office = "Land Commissioner", Name = "Cy Cole", Party = "D" },
        ];
        Candidate[] after =
        [
            new() { Office = "Governor", Name = "Ann Able", Party = "R", Status = "Active" },
            new() { Office = "Governor", Name = "Bob Baker", Party = "D", Status = "Withdrawn - 02/19/2026" },
            new() { Office = "Governor", Name = "Dee Diaz", Party = "L" },
        ];

        var changes = RunChanges.Candidates(before, after);

        Assert.Equal(["Dee Diaz"], changes.Added.Select(c => c.Name));
        Assert.Equal(["Cy Cole"], changes.Removed.Select(c => c.Name));
        var bob = Assert.Single(changes.Changed);
        Assert.Equal("Bob Baker", bob.After.Name);
        Assert.Equal([new RunChanges.FieldChange("status", "Active", "Withdrawn - 02/19/2026")], bob.Fields);
        Assert.Equal(1, changes.Unchanged);
    }

    [Fact]
    public void SourceId_TurnsARenameIntoAChange()
    {
        Candidate[] before = [new() { Office = "Mayor", Name = "Jon Smith", SourceCandidateId = "77" }];
        Candidate[] after = [new() { Office = "Mayor", Name = "John Smith", SourceCandidateId = "77" }];

        var changes = RunChanges.Candidates(before, after);

        Assert.Empty(changes.Added);
        Assert.Empty(changes.Removed);
        Assert.Equal([new RunChanges.FieldChange("name", "Jon Smith", "John Smith")], Assert.Single(changes.Changed).Fields);
    }

    [Fact]
    public void RepeatedSourceId_FallsBackToTheRowsKey()
    {
        // A source that reuses an id for two rows cannot pair them by it.
        Candidate[] before =
        [
            new() { Office = "Mayor", Name = "Ann Able", SourceCandidateId = "1" },
            new() { Office = "Council", Name = "Ann Able", SourceCandidateId = "1" },
        ];
        Candidate[] after =
        [
            new() { Office = "Council", Name = "Ann Able", SourceCandidateId = "1", Party = "D" },
            new() { Office = "Mayor", Name = "Ann Able", SourceCandidateId = "1" },
        ];

        var changes = RunChanges.Candidates(before, after);

        Assert.Equal(1, changes.Unchanged);
        Assert.Equal("Council", Assert.Single(changes.Changed).After.Office);
    }

    [Fact]
    public void Matching_IgnoresCaseAndSpacing_AndBlankEqualsMissing()
    {
        Candidate[] before = [new() { Office = "State  Senate", District = "12", Name = "ann able", Email = "" }];
        Candidate[] after = [new() { Office = "State Senate", District = "12 ", Name = "Ann Able", Email = null }];

        var changes = RunChanges.Candidates(before, after);

        // Matched, but the name's case is still a change the source made.
        var row = Assert.Single(changes.Changed);
        Assert.Equal(["name", "office"], row.Fields.Select(f => f.Field));
    }

    [Fact]
    public void SameKeyRows_PairInStoredOrder()
    {
        Candidate[] before =
        [
            new() { Office = "Judge", Name = "Pat Lee", Party = "R" },
            new() { Office = "Judge", Name = "Pat Lee", Party = "D" },
        ];
        Candidate[] after = [new() { Office = "Judge", Name = "Pat Lee", Party = "R" }];

        var changes = RunChanges.Candidates(before, after);

        Assert.Equal(1, changes.Unchanged);
        Assert.Equal("D", Assert.Single(changes.Removed).Party);
    }

    [Fact]
    public void Measures_MatchOnJurisdictionCountyAndNumber()
    {
        Measure[] before =
        [
            new() { MeasureId = "Prop A", Jurisdiction = "City of Austin", Title = "Transit bond" },
            new() { MeasureId = "Prop A", Jurisdiction = "Travis County", Title = "Parks" },
        ];
        Measure[] after =
        [
            new() { MeasureId = "Prop A", Jurisdiction = "City of Austin", Title = "Transit bond, 2026" },
            new() { MeasureId = "Prop B", Jurisdiction = "Travis County", Title = "Libraries" },
        ];

        var changes = RunChanges.Measures(before, after);

        Assert.Equal([new RunChanges.FieldChange("title", "Transit bond", "Transit bond, 2026")], Assert.Single(changes.Changed).Fields);
        Assert.Equal("Prop B", Assert.Single(changes.Added).MeasureId);
        Assert.Equal("Travis County", Assert.Single(changes.Removed).Jurisdiction);
    }

    [Fact]
    public void IdenticalRuns_HaveNoChanges()
    {
        Candidate[] rows = [new() { Office = "Governor", Name = "Ann Able" }];

        var changes = RunChanges.Candidates(rows, rows);

        Assert.Empty(changes.Added);
        Assert.Empty(changes.Removed);
        Assert.Empty(changes.Changed);
        Assert.Equal(1, changes.Unchanged);
    }
}
