using StateBallot.Core;

namespace StateBallot.Staging.Tests;

public class RegionUrlRulesTests
{
    private static RegionUrlStore.SaveUrl Request(
        string state = "ar", string[]? counties = null, string? city = null,
        string url = "https://www.sos.arkansas.gov/elections", string type = "candidate_data", string by = "tester") =>
        new(state, counties ?? [], city, url, type, by);

    [Fact]
    public void Clean_TrimsAndNormalizes()
    {
        var clean = RegionUrlStore.Clean(Request(
            state: " ar ", counties: [" Boone ", "", "Bradley", "boone"], city: "  ", url: " https://sos.ar.gov/x ", by: " Kim "));

        Assert.Equal("AR", clean.StateCode);
        Assert.Equal(["Boone", "Bradley"], clean.Counties);
        Assert.Null(clean.City);
        Assert.Equal("https://sos.ar.gov/x", clean.Url);
        Assert.Equal("Kim", clean.EditedBy);
    }

    [Theory]
    [InlineData("", "Enter a URL.")]
    [InlineData("sos.ar.gov/elections", "starting with http")]
    [InlineData("ftp://sos.ar.gov/list.csv", "starting with http")]
    [InlineData("javascript:alert(1)", "starting with http")]
    public void Clean_RefusesAnythingButAnHttpUrl(string url, string message) =>
        Assert.Contains(message, Assert.Throws<ArgumentException>(() => RegionUrlStore.Clean(Request(url: url))).Message);

    [Fact]
    public void Clean_RefusesAnUnknownType() =>
        Assert.Throws<ArgumentException>(() => RegionUrlStore.Clean(Request(type: "roster")));

    [Fact]
    public void Clean_NeedsAName() =>
        Assert.Contains("your name", Assert.Throws<ArgumentException>(() => RegionUrlStore.Clean(Request(by: " "))).Message);

    [Fact]
    public void Clean_RefusesALongCityOrCounty()
    {
        Assert.Throws<ArgumentException>(() => RegionUrlStore.Clean(Request(city: new string('x', 101))));
        Assert.Throws<ArgumentException>(() => RegionUrlStore.Clean(Request(counties: [new string('x', 101)])));
    }

    [Fact]
    public void Clean_KeepsALinkOnAWholeStateRosterUrl_AndDropsABlankOne()
    {
        var linked = RegionUrlStore.Clean(Request() with { LinkKey = " candidates-page ", LinkVariant = " General " });
        Assert.Equal(("candidates-page", "general"), (linked.LinkKey, linked.LinkVariant));

        var reference = RegionUrlStore.Clean(Request() with { LinkKey = " ", LinkVariant = "general" });
        Assert.Equal((null, ""), (reference.LinkKey, reference.LinkVariant));
    }

    [Fact]
    public void Clean_RefusesALinkOnAnOverviewUrl_OrOneForCountiesOrACity()
    {
        Assert.Contains("Candidate Data or Measure Data", Assert.Throws<ArgumentException>(() =>
            RegionUrlStore.Clean(Request(type: "official_landing") with { LinkKey = "candidates-page" })).Message);
        Assert.Contains("whole state", Assert.Throws<ArgumentException>(() =>
            RegionUrlStore.Clean(Request(counties: ["Boone"]) with { LinkKey = "candidates-page" })).Message);
        Assert.Contains("whole state", Assert.Throws<ArgumentException>(() =>
            RegionUrlStore.Clean(Request(city: "Little Rock") with { LinkKey = "candidates-page" })).Message);
    }

    [Fact]
    public void Replace_PutsTheRosterUrlInPlaceOfItsLink_AndLeavesTheOthers()
    {
        var links = new SourceLinkSet("AR",
        [
            new SourceLink { Key = "home", Url = "https://sos.ar.gov", Kind = SourceLinkKind.Home },
            new SourceLink { Key = "candidates", Variant = "general", Url = "https://sos.ar.gov/{year}/general.csv", Format = "csv" },
            new SourceLink { Key = "candidates", Variant = "primary", Url = "https://sos.ar.gov/{year}/primary.csv", Format = "csv" },
        ], [], "test");

        var replaced = LinkStore.Replace(links, [new(7, "candidates", "general", "https://new.ar.gov/{year}.csv", "kim")]);

        Assert.Equal("https://new.ar.gov/2026.csv", replaced.Url("candidates", "general", year: 2026));
        Assert.Equal("https://sos.ar.gov/2026/primary.csv", replaced.Url("candidates", "primary", year: 2026));
        Assert.Equal("https://sos.ar.gov", replaced.Url("home"));
        var link = replaced.Links.Single(l => l.Variant == "general");
        Assert.Equal("csv", link.Format);
        Assert.Contains("Roster URL 7, set by kim, in place of https://sos.ar.gov/{year}/general.csv", link.Notes);
        Assert.Equal("test with roster URL 7", replaced.Origin);
        Assert.Same(links, LinkStore.Replace(links, []));
    }

    [Fact]
    public void Replace_RefusesARosterUrlForALinkTheStateNoLongerHas()
    {
        var links = new SourceLinkSet("AR", [new SourceLink { Key = "home", Url = "https://sos.ar.gov", Kind = SourceLinkKind.Home }], [], "test");

        Assert.Contains("Roster URL 7", Assert.Throws<InvalidOperationException>(() =>
            LinkStore.Replace(links, [new(7, "candidates", "", "https://new.ar.gov/list.csv", "kim")])).Message);
    }

    [Fact]
    public void LastUsed_IsTheLatestUseOfThatUrlInThatState_InsideTheWindow()
    {
        const string url = "https://sos.ar.gov/list.csv";
        RegionUrlStore.UrlUse[] uses =
        [
            new("AR", url, new DateTime(2026, 10, 2)),
            new("AR", url, new DateTime(2026, 10, 8)),
            new("AR", url, new DateTime(2026, 10, 15)),
            new("AR", "https://sos.ar.gov/other", new DateTime(2026, 10, 20)),
            new("TX", url, new DateTime(2026, 10, 21)),
        ];

        Assert.Equal(new DateTime(2026, 10, 15), RegionUrlStore.LastUsed(uses, "AR", url));
        Assert.Equal(new DateTime(2026, 10, 8), RegionUrlStore.LastUsed(uses, "AR", url, new DateTime(2026, 10, 8), new DateTime(2026, 10, 12)));
        Assert.Null(RegionUrlStore.LastUsed(uses, "AR", url, new DateTime(2026, 10, 16)));
    }
}
