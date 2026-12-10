using StateBallot.Core;

namespace StateBallot.Core.Tests;

public class SeriesKeysTests
{
    [Theory]
    [InlineData("GENERAL 2026", "general")]
    [InlineData("King Conservation District 2026", "king-conservation-district")]
    [InlineData("April Special", "april-special")]
    [InlineData("NON-PARTISAN", "non-partisan")]
    [InlineData("2026 Primary Election", "primary-election")]
    public void NameWithoutYear_LowersAndDropsYears(string text, string key) => Assert.Equal(key, SeriesKeys.NameWithoutYear(text));

    [Fact]
    public void AssignTo_SetsTheKeyTheCollectorComputes()
    {
        var election = new Election { Name = "GENERAL 2026" };
        Assert.Equal("general", Assert.Single(SeriesKeys.AssignTo([election], e => SeriesKeys.NameWithoutYear(e.Name))).SeriesKey);
    }

    [Fact]
    public void Complete_StampsTheState_AndKeepsTheKeyAsTheCollectorMadeIt()
    {
        var election = new Election { ElectionId = "899", ElectionDate = new DateOnly(2026, 11, 3), SeriesKey = "votesmart:general" };

        Assert.Equal("votesmart:general", Assert.Single(ElectionDiscovery.Complete([election], "WA")).SeriesKey);
        Assert.Equal("WA", election.State);
    }

    [Fact]
    public void Complete_RefusesAnElectionWithoutASeriesKey()
    {
        var election = new Election { ElectionId = "1", Name = "General", ElectionDate = new DateOnly(2026, 11, 3) };
        var ex = Assert.Throws<InvalidOperationException>(() => ElectionDiscovery.Complete([election], "WV"));
        Assert.Contains("series key", ex.Message);
    }

    [Fact]
    public void Complete_RefusesTheSameElectionTwice()
    {
        Election Make() => new() { ElectionId = "1", ElectionDate = new DateOnly(2026, 11, 3), SeriesKey = "general" };
        Assert.Throws<InvalidOperationException>(() => ElectionDiscovery.Complete([Make(), Make()], "WV"));
    }
}
